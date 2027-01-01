using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using HtmlAgilityPack;

namespace ShevkunenkoSite.Services.Infrastructure.Pdf;

/// <summary>
/// Один фрагмент текста PDF (с URL или без него).
/// </summary>
internal sealed record PdfTextRun(
    string Text,
    string? Url = null,
    bool Bold = false,
    bool Italic = false);

internal enum PdfTextAlignment
{
    Left,
    Center,
    Right,
    Justify
}

internal sealed record PdfTextParagraph(
    IReadOnlyList<PdfTextRun> Runs,
    PdfTextAlignment? Alignment = null,
    int HeadingLevel = 0)
{
    public bool IsHeading => HeadingLevel > 0
        || (Alignment == PdfTextAlignment.Center
            && Runs.Count > 0
            && Runs.Where(run => !string.IsNullOrWhiteSpace(run.Text))
                .All(run => run.Bold));
}

/// <summary>
/// Подготавливает абзацы и гиперссылки. Не загружает сайты или изображения.
/// </summary>
internal static partial class ArticlePdfText
{
    [GeneratedRegex(@"\bhttps?://[^\s<>""«»“”]+",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex WebUrlRegex();

    internal static IEnumerable<PdfTextParagraph> GetParagraphs(
        ArticlePdfPage page,
        string title,
        string author,
        CancellationToken cancellationToken)
    {
        // HTML имеет приоритет: форматирование необходимо сохранять
        // даже на страницах, где нет ни одной ссылки.
        if (!string.IsNullOrWhiteSpace(page.HtmlText))
        {
            var paragraphs = ParseHtml(page.HtmlText, page.PageUrl, cancellationToken);
            RemoveLeadingHeading(paragraphs, title, author);

            if (paragraphs.Count > 0)
            {
                foreach (var paragraph in paragraphs)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    // Самостоятельно написанные URL также становятся ссылками.
                    var runs = new List<PdfTextRun>();

                    foreach (var run in paragraph.Runs)
                    {
                        if (run.Url is null)
                        {
                            runs.AddRange(LinkPlainText(run.Text, run.Bold, run.Italic));
                        }
                        else
                        {
                            runs.Add(run);
                        }
                    }

                    yield return paragraph with { Runs = runs };
                }

                yield break;
            }
        }

        // Если пригодного HTML-текста нет, используем TXT.
        foreach (string line in page.PlainText.Replace("\r\n", "\n")
                     .Replace('\r', '\n').Split('\n'))
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (string.IsNullOrWhiteSpace(line))
            {
                yield return new PdfTextParagraph([]);
                continue;
            }

            yield return new PdfTextParagraph([.. LinkPlainText(line.Trim().Replace("\t", "    "))]);
        }
    }

    private static List<PdfTextParagraph> ParseHtml(
        string html,
        Uri? pageUrl,
        CancellationToken cancellationToken)
    {
        // HtmlAgilityPack разбирает HTML-строку локально.
        var document = new HtmlDocument();
        document.LoadHtml(html.TrimStart('\uFEFF'));

        var root = document.DocumentNode.SelectSingleNode("//body")
            ?? document.DocumentNode;

        var result = new HtmlParagraphBuilder();
        var stack = new Stack<(HtmlNode Node, string? Url, HtmlFormat Format, bool Exit)>();
        stack.Push((root, null, default, false));

        // Итеративный обход: не расходуем стек вызовов на вложенные HTML-теги.
        while (stack.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (node, inheritedUrl, inheritedFormat, exit) = stack.Pop();

            if (node is HtmlTextNode textNode)
            {
                result.AppendText(WebUtility.HtmlDecode(textNode.Text), inheritedUrl, inheritedFormat);
                continue;
            }

            if (node.NodeType == HtmlNodeType.Comment)
            {
                continue;
            }

            string tag = node.Name.ToLowerInvariant();

            if (tag is "head" or "script" or "style" or "template" or "noscript"
                || node.Attributes["hidden"] is not null
                || string.Equals(node.GetAttributeValue("aria-hidden", ""),
                    "true", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            bool block = tag is "p" or "div" or "section" or "article"
                or "header" or "footer" or "aside" or "main" or "blockquote"
                or "h1" or "h2" or "h3" or "h4" or "h5" or "h6"
                or "ul" or "ol" or "li" or "dl" or "dt" or "dd"
                or "table" or "thead" or "tbody" or "tfoot" or "tr" or "td" or "th"
                or "pre" or "figure" or "figcaption" or "address" or "center";

            if (exit || tag is "br" or "hr")
            {
                result.FinishParagraph();
                continue;
            }

            if (block)
            {
                result.FinishParagraph();
                stack.Push((node, inheritedUrl, inheritedFormat, true));
            }

            HtmlFormat format = ReadFormat(node, tag, inheritedFormat);
            string? url = inheritedUrl;

            if (tag == "a")
            {
                string href = WebUtility.HtmlDecode(node.GetAttributeValue("href", ""));
                url = ResolveUrl(href, pageUrl);
            }

            // Изображения и видео не переносятся в текстовую версию PDF.
            if (tag is "img" or "picture" or "video" or "audio" or "iframe"
                or "object" or "embed" or "svg" or "canvas" or "input")
            {
                continue;
            }

            for (int i = node.ChildNodes.Count - 1; i >= 0; i--)
            {
                stack.Push((node.ChildNodes[i], url, format, false));
            }
        }

        result.FinishParagraph();
        return result.Paragraphs;
    }

    // Только поддерживаемые свойства текста, а не полный CSS-движок.
    private readonly record struct HtmlFormat(
        PdfTextAlignment? Alignment,
        bool Bold,
        bool Italic,
        int HeadingLevel);

    private static HtmlFormat ReadFormat(
        HtmlNode node, string tag, HtmlFormat inherited)
    {
        var format = inherited;

        if (tag is "h1" or "h2" or "h3" or "h4" or "h5" or "h6")
        {
            format = format with
            {
                HeadingLevel = tag[1] - '0',
                Bold = true,
                Alignment = PdfTextAlignment.Center
            };
        }

        if (tag is "b" or "strong")
        {
            format = format with { Bold = true };
        }

        if (tag is "i" or "em")
        {
            format = format with { Italic = true };
        }

        if (tag == "center")
        {
            format = format with { Alignment = PdfTextAlignment.Center };
        }

        // HTML-атрибут align (в том числе в старых HTML-страницах).
        var alignment = ParseAlignment(node.GetAttributeValue("align", ""));
        if (alignment is not null)
        {
            format = format with { Alignment = alignment };
        }

        // Основные классы Bootstrap и распространённые старые варианты.
        foreach (string cssClass in node.GetAttributeValue("class", "")
                     .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            format = cssClass.ToLowerInvariant() switch
            {
                "text-center" => format with { Alignment = PdfTextAlignment.Center },
                "text-left" or "text-start" => format with { Alignment = PdfTextAlignment.Left },
                "text-right" or "text-end" => format with { Alignment = PdfTextAlignment.Right },
                "text-justify" => format with { Alignment = PdfTextAlignment.Justify },
                "fw-bold" or "fw-bolder" or "fw-semibold" or "font-weight-bold"
                    or "font-weight-bolder" => format with { Bold = true },
                "fw-normal" or "fw-light" or "fw-lighter" or "font-weight-normal"
                    or "font-weight-light" => format with { Bold = false },
                "fst-italic" or "font-italic" => format with { Italic = true },
                "fst-normal" => format with { Italic = false },
                _ => format
            };
        }

        // Встроенные стили, которые в том числе создаёт CKEditor.
        foreach (string declaration in node.GetAttributeValue("style", "")
                     .Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            int colon = declaration.IndexOf(':');
            if (colon < 0)
            {
                continue;
            }

            string property = declaration[..colon].Trim().ToLowerInvariant();
            string value = declaration[(colon + 1)..].Trim().ToLowerInvariant();
            if (value.EndsWith("!important", StringComparison.Ordinal))
            {
                value = value[..(value.Length - "!important".Length)].TrimEnd();
            }

            if (property == "text-align")
            {
                alignment = ParseAlignment(value);
                if (alignment is not null)
                {
                    format = format with { Alignment = alignment };
                }
            }
            else if (property == "font-weight")
            {
                if (value is "bold" or "bolder")
                {
                    format = format with { Bold = true };
                }
                else if (value is "normal" or "lighter")
                {
                    format = format with { Bold = false };
                }
                else if (int.TryParse(value, out int weight))
                {
                    format = format with { Bold = weight >= 600 };
                }
            }
            else if (property == "font-style")
            {
                if (value is "italic" or "oblique")
                {
                    format = format with { Italic = true };
                }
                else if (value == "normal")
                {
                    format = format with { Italic = false };
                }
            }
        }

        return format;
    }

    private static PdfTextAlignment? ParseAlignment(string value) =>
        value.Trim().ToLowerInvariant() switch
        {
            "center" => PdfTextAlignment.Center,
            "left" or "start" => PdfTextAlignment.Left,
            "right" or "end" => PdfTextAlignment.Right,
            "justify" => PdfTextAlignment.Justify,
            _ => null
        };

    private static string? ResolveUrl(string href, Uri? pageUrl)
    {
        href = href.Trim();

        if (href.Length == 0 || href.Any(char.IsControl))
        {
            return null;
        }

        Uri? uri;

        bool parsed = pageUrl is not null
            ? Uri.TryCreate(pageUrl, href, out uri)
            : Uri.TryCreate(href, UriKind.Absolute, out uri);

        if (!parsed || uri is null || !uri.IsAbsoluteUri)
        {
            return null;
        }

        // Разрешаем только обычные веб-ссылки и почтовые ссылки.
        // javascript:, data:, file: и прочие потенциально нежелательные
        // схемы не становятся активными действиями PDF.
        if (uri.Scheme is "http" or "https")
        {
            return uri.Host.Length > 0 && uri.UserInfo.Length == 0
                ? uri.AbsoluteUri
                : null;
        }

        return uri.Scheme == "mailto" && uri.AbsoluteUri.Length > "mailto:".Length
            ? uri.AbsoluteUri
            : null;
    }

    private static IEnumerable<PdfTextRun> LinkPlainText(
        string text, bool bold = false, bool italic = false)
    {
        int offset = 0;

        foreach (Match match in WebUrlRegex().Matches(text))
        {
            string label = TrimUrlPunctuation(match.Value);
            string? url = ResolveUrl(label, null);

            if (url is null)
            {
                continue;
            }

            if (match.Index > offset)
            {
                yield return new PdfTextRun(text[offset..match.Index], null, bold, italic);
            }

            yield return new PdfTextRun(label, url, bold, italic);
            offset = match.Index + label.Length;
        }

        if (offset < text.Length)
        {
            yield return new PdfTextRun(text[offset..], null, bold, italic);
        }
    }

    private static string TrimUrlPunctuation(string value)
    {
        // Не включаем пунктуацию после URL в сам адрес. Скобки,
        // входящие в URL (например, название статьи Wikipedia), сохраняем.
        string url = value.TrimEnd('.', ',', ';', ':', '!', '?', '\'');
        while (url.EndsWith(')') && url.Count(ch => ch == ')') > url.Count(ch => ch == '('))
        {
            url = url[..^1].TrimEnd('.', ',', ';', ':', '!', '?');
        }

        while (url.EndsWith(']') && url.Count(ch => ch == ']') > url.Count(ch => ch == '['))
        {
            url = url[..^1].TrimEnd('.', ',', ';', ':', '!', '?');
        }

        return url;
    }

    private static void RemoveLeadingHeading(
        List<PdfTextParagraph> paragraphs, string title, string author)
    {
        static string Normalize(string text) =>
            string.Join(" ", text.Trim().TrimStart('\uFEFF')
                .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

        title = Normalize(title);
        author = Normalize(author);

        bool TryMatch(int index, string heading, out int next)
        {
            next = index;

            if (string.IsNullOrWhiteSpace(heading))
            {
                return false;
            }

            var text = new StringBuilder();

            for (int i = index; i < paragraphs.Count; i++)
            {
                string part = Normalize(string.Concat(paragraphs[i].Runs.Select(run => run.Text)));

                if (part.Length == 0)
                {
                    continue;
                }

                if (text.Length > 0)
                {
                    text.Append(' ');
                }
                text.Append(part);

                string candidate = text.ToString();

                if (string.Equals(candidate, heading, StringComparison.OrdinalIgnoreCase))
                {
                    next = i + 1;
                    return true;
                }

                if (!heading.StartsWith(candidate + " ", StringComparison.OrdinalIgnoreCase))
                {
                    break;
                }
            }

            return false;
        }

        int first = 0;

        if (TryMatch(first, title, out int afterTitle))
        {
            first = afterTitle;

            if (TryMatch(first, author, out int afterAuthor))
            {
                first = afterAuthor;
            }
        }
        else if (TryMatch(first, author, out int afterLeadingAuthor)
                 && TryMatch(afterLeadingAuthor, title, out int afterAuthorAndTitle))
        {
            first = afterAuthorAndTitle;
        }

        if (first > 0)
        {
            paragraphs.RemoveRange(0, first);
        }
    }

    private sealed class HtmlParagraphBuilder
    {
        public List<PdfTextParagraph> Paragraphs { get; } = [];

        private List<PdfTextRun> _runs = [];
        private readonly StringBuilder _buffer = new();
        private string? _runUrl;
        private bool _runBold;
        private bool _runItalic;
        private bool _pendingSpace;
        private PdfTextAlignment? _alignment;
        private int _headingLevel;

        public void AppendText(string text, string? url, HtmlFormat format)
        {
            foreach (char ch in text)
            {
                if (ch == '\uFEFF')
                {
                    continue;
                }

                if (char.IsWhiteSpace(ch))
                {
                    _pendingSpace = _runs.Count > 0 || _buffer.Length > 0;
                    continue;
                }

                if (_runs.Count == 0 && _buffer.Length == 0)
                {
                    _alignment = format.Alignment;
                    _headingLevel = format.HeadingLevel;
                }

                if (_pendingSpace)
                {
                    // Пробел внутри одной ссылки остаётся частью ссылки.
                    Append(' ',
                        string.Equals(_runUrl, url, StringComparison.Ordinal) ? url : null,
                        _runBold && format.Bold,
                        _runItalic && format.Italic);
                    _pendingSpace = false;
                }

                Append(ch, url, format.Bold, format.Italic);
            }
        }

        private void Append(char ch, string? url, bool bold, bool italic)
        {
            if (!string.Equals(_runUrl, url, StringComparison.Ordinal)
                || _runBold != bold || _runItalic != italic)
            {
                FinishRun();
                _runUrl = url;
                _runBold = bold;
                _runItalic = italic;
            }

            _buffer.Append(ch);
        }

        private void FinishRun()
        {
            if (_buffer.Length == 0)
            {
                return;
            }

            _runs.Add(new PdfTextRun(_buffer.ToString(), _runUrl, _runBold, _runItalic));
            _buffer.Clear();
        }

        public void FinishParagraph()
        {
            FinishRun();

            if (_runs.Count > 0)
            {
                Paragraphs.Add(new PdfTextParagraph(_runs, _alignment, _headingLevel));
                _runs = [];
            }

            _runUrl = null;
            _runBold = false;
            _runItalic = false;
            _pendingSpace = false;
            _alignment = null;
            _headingLevel = 0;
        }
    }
}
