using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using HtmlAgilityPack;

namespace ShevkunenkoSite.Services.Infrastructure.Pdf;

/// <summary>
/// Один фрагмент текста PDF (с URL или без него).
/// </summary>
internal sealed record PdfTextRun(string Text, string? Url = null);

/// <summary>
/// Подготавливает абзацы и гиперссылки. Не загружает сайты или изображения.
/// </summary>
internal static partial class ArticlePdfText
{
    [GeneratedRegex(@"\bhttps?://[^\s<>""«»“”]+",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex WebUrlRegex();

    internal static IEnumerable<IReadOnlyList<PdfTextRun>> GetParagraphs(
        ArticlePdfPage page,
        string title,
        string author,
        CancellationToken cancellationToken)
    {
        // Сохраняем прежнее отображение TXT для страниц без HTML-ссылок.
        // Если есть ссылки, берём весь видимый HTML-текст этой страницы:
        // это сохраняет их точное положение даже при отличиях HTML от TXT.
        if (!string.IsNullOrWhiteSpace(page.HtmlText))
        {
            var paragraphs = ParseHtml(page.HtmlText, page.PageUrl, cancellationToken);
            RemoveLeadingHeading(paragraphs, title, author);

            if (paragraphs.Any(p => p.Any(run => run.Url is not null)))
            {
                foreach (var paragraph in paragraphs)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    // Самостоятельно написанные URL также становятся ссылками.
                    var runs = new List<PdfTextRun>();

                    foreach (var run in paragraph)
                    {
                        if (run.Url is null)
                        {
                            runs.AddRange(LinkPlainText(run.Text));
                        }
                        else
                        {
                            runs.Add(run);
                        }
                    }

                    yield return runs;
                }

                yield break;
            }
        }

        // Отсутствует HTML или пригодные ссылки в нём: оставляем TXT.
        foreach (string line in page.PlainText.Replace("\r\n", "\n")
                     .Replace('\r', '\n').Split('\n'))
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (string.IsNullOrWhiteSpace(line))
            {
                yield return [];
                continue;
            }

            yield return [.. LinkPlainText(line.Trim().Replace("\t", "    "))];
        }
    }

    private static List<List<PdfTextRun>> ParseHtml(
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
        var stack = new Stack<(HtmlNode Node, string? Url, bool Exit)>();
        stack.Push((root, null, false));

        // Итеративный обход: не расходуем стек вызовов на вложенные HTML-теги.
        while (stack.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (node, inheritedUrl, exit) = stack.Pop();

            if (node is HtmlTextNode textNode)
            {
                result.AppendText(WebUtility.HtmlDecode(textNode.Text), inheritedUrl);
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
                or "pre" or "figure" or "figcaption" or "address";

            if (exit || tag is "br" or "hr")
            {
                result.FinishParagraph();
                continue;
            }

            if (block)
            {
                result.FinishParagraph();
                stack.Push((node, inheritedUrl, true));
            }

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
                stack.Push((node.ChildNodes[i], url, false));
            }
        }

        result.FinishParagraph();
        return result.Paragraphs;
    }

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

    private static IEnumerable<PdfTextRun> LinkPlainText(string text)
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
                yield return new PdfTextRun(text[offset..match.Index]);
            }

            yield return new PdfTextRun(label, url);
            offset = match.Index + label.Length;
        }

        if (offset < text.Length)
        {
            yield return new PdfTextRun(text[offset..]);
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
        List<List<PdfTextRun>> paragraphs, string title, string author)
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
                string part = Normalize(string.Concat(paragraphs[i].Select(run => run.Text)));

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
        public List<List<PdfTextRun>> Paragraphs { get; } = [];

        private List<PdfTextRun> _runs = [];
        private readonly StringBuilder _buffer = new();
        private string? _runUrl;
        private bool _pendingSpace;

        public void AppendText(string text, string? url)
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

                if (_pendingSpace)
                {
                    // Пробел внутри одной ссылки остаётся её частью.
                    // Между обычным текстом и ссылкой — обычный пробел.
                    Append(' ', string.Equals(_runUrl, url, StringComparison.Ordinal)
                        ? url : null);
                    _pendingSpace = false;
                }

                Append(ch, url);
            }
        }

        private void Append(char ch, string? url)
        {
            if (!string.Equals(_runUrl, url, StringComparison.Ordinal))
            {
                FinishRun();
                _runUrl = url;
            }

            _buffer.Append(ch);
        }

        private void FinishRun()
        {
            if (_buffer.Length == 0)
            {
                return;
            }

            _runs.Add(new PdfTextRun(_buffer.ToString(), _runUrl));
            _buffer.Clear();
        }

        public void FinishParagraph()
        {
            FinishRun();

            if (_runs.Count > 0)
            {
                Paragraphs.Add(_runs);
                _runs = [];
            }

            _runUrl = null;
            _pendingSpace = false;
        }
    }
}
