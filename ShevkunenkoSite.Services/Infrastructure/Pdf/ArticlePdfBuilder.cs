using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using MigraDoc.DocumentObjectModel;
using MigraDoc.Rendering;

namespace ShevkunenkoSite.Services.Infrastructure.Pdf;

/// <summary>
/// Формирует текстовую PDF-версию статьи в памяти.
/// Не читает БД и не создаёт временных файлов.
/// </summary>
public static class ArticlePdfBuilder
{
    private const string FontName = "Times New Roman";

    public static byte[] Create(
        string title,
        string author,
        IReadOnlyList<string> pageBodies,
        CancellationToken cancellationToken = default)
    {
        var pages = pageBodies
            .Select(text => new ArticlePdfPage(text, null, null))
            .ToArray();

        return Create(title, author, pages, cancellationToken);
    }

    public static byte[] Create(
        string title,
        string author,
        IReadOnlyList<ArticlePdfPage> pages,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var document = new Document();
        document.Info.Title = title;
        document.Info.Author = author;

        // Основной текст: читаемый шрифт с поддержкой кириллицы.
        var normal = document.Styles[StyleNames.Normal]!;
        normal.Font.Name = FontName;
        normal.Font.Size = Unit.FromPoint(12);
        normal.Font.Color = Colors.Black;
        normal.ParagraphFormat.Alignment = ParagraphAlignment.Justify;
        normal.ParagraphFormat.FirstLineIndent = Unit.FromCentimeter(0.7);
        normal.ParagraphFormat.LineSpacingRule = LineSpacingRule.AtLeast;
        normal.ParagraphFormat.LineSpacing = Unit.FromPoint(15);
        normal.ParagraphFormat.SpaceAfter = Unit.FromPoint(4);
        normal.ParagraphFormat.WidowControl = true;
        normal.ParagraphFormat.KeepTogether = false;
        normal.ParagraphFormat.KeepWithNext = false;

        // Настоящие ссылки видны в PDF: синий цвет и подчёркивание.
        var linkStyle = document.Styles[StyleNames.Hyperlink]!;
        linkStyle.Font.Color = Colors.Blue;
        linkStyle.Font.Underline = Underline.Single;

        var section = document.AddSection();
        section.PageSetup.PageFormat = PageFormat.A4;
        section.PageSetup.Orientation = Orientation.Portrait;
        section.PageSetup.TopMargin = Unit.FromCentimeter(2);
        section.PageSetup.BottomMargin = Unit.FromCentimeter(2);
        section.PageSetup.LeftMargin = Unit.FromCentimeter(2);
        section.PageSetup.RightMargin = Unit.FromCentimeter(2);
        section.PageSetup.FooterDistance = Unit.FromCentimeter(0.9);

        // Заголовок добавляется в тело документа, а не в колонтитул.
        // Поэтому он не повторяется на следующих страницах.
        var heading = section.AddParagraph(title);
        heading.Format.Font.Name = FontName;
        heading.Format.Font.Size = Unit.FromPoint(18);
        heading.Format.Font.Bold = true;
        heading.Format.Alignment = ParagraphAlignment.Center;
        heading.Format.FirstLineIndent = Unit.FromPoint(0);
        heading.Format.LineSpacingRule = LineSpacingRule.Single;
        heading.Format.SpaceAfter = Unit.FromPoint(8);
        heading.Format.KeepWithNext = true;
        heading.Format.KeepTogether = true;

        if (!string.IsNullOrWhiteSpace(author))
        {
            var byline = section.AddParagraph(author);
            byline.Format.Font.Size = Unit.FromPoint(13);
            byline.Format.Font.Italic = true;
            byline.Format.Alignment = ParagraphAlignment.Center;
            byline.Format.FirstLineIndent = Unit.FromPoint(0);
            byline.Format.SpaceAfter = Unit.FromPoint(14);
            byline.Format.KeepWithNext = true;
        }

        // Колонтитул рассчитывается по фактическим листам PDF.
        var footer = section.Footers.Primary.AddParagraph();
        footer.Format.Font.Name = FontName;
        footer.Format.Font.Size = Unit.FromPoint(10);
        footer.Format.Alignment = ParagraphAlignment.Center;
        footer.Format.FirstLineIndent = Unit.FromPoint(0);
        footer.Format.LineSpacingRule = LineSpacingRule.Single;
        footer.Format.SpaceAfter = Unit.FromPoint(0);
        footer.AddText("Страница ");
        footer.AddPageField();
        footer.AddText(" из ");
        footer.AddNumPagesField();

        // Сохраняем основные стили HTML и кликабельные ссылки.
        // При отсутствии пригодного HTML используем прежний TXT.
        bool hasBody = false;

        foreach (ArticlePdfPage page in pages)
        {
            cancellationToken.ThrowIfCancellationRequested();

            bool extraSpace = hasBody;

            foreach (var item in ArticlePdfText.GetParagraphs(page, title, author, cancellationToken))
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (item.Runs.Count == 0)
                {
                    extraSpace = hasBody;
                    continue;
                }

                var paragraph = section.AddParagraph();

                if (extraSpace)
                {
                    paragraph.Format.SpaceBefore = Unit.FromPoint(8);
                }

                if (item.Alignment is { } alignment)
                {
                    paragraph.Format.Alignment = alignment switch
                    {
                        PdfTextAlignment.Left => ParagraphAlignment.Left,
                        PdfTextAlignment.Center => ParagraphAlignment.Center,
                        PdfTextAlignment.Right => ParagraphAlignment.Right,
                        _ => ParagraphAlignment.Justify
                    };

                    if (alignment != PdfTextAlignment.Justify)
                    {
                        paragraph.Format.FirstLineIndent = Unit.FromPoint(0);
                    }
                }

                if (item.IsHeading)
                {
                    // Подзаголовки отделяются от основного текста и не
                    // остаются внизу страницы без следующего абзаца.
                    paragraph.Format.Font.Size = Unit.FromPoint(14);
                    paragraph.Format.FirstLineIndent = Unit.FromPoint(0);
                    paragraph.Format.SpaceBefore = Unit.FromPoint(10);
                    paragraph.Format.SpaceAfter = Unit.FromPoint(8);
                    paragraph.Format.KeepTogether = true;
                    paragraph.Format.KeepWithNext = true;
                }

                foreach (var run in item.Runs)
                {
                    if (run.Url is not null)
                    {
                        var hyperlink = paragraph.AddHyperlink(run.Url, HyperlinkType.Url);

                        if (run.Bold || run.Italic)
                        {
                            var formatted = hyperlink.AddFormattedText(run.Text);
                            formatted.Font.Bold = run.Bold;
                            formatted.Font.Italic = run.Italic;
                        }
                        else
                        {
                            hyperlink.AddText(run.Text);
                        }
                    }
                    else if (run.Bold || run.Italic)
                    {
                        var formatted = paragraph.AddFormattedText(run.Text);
                        formatted.Font.Bold = run.Bold;
                        formatted.Font.Italic = run.Italic;
                    }
                    else
                    {
                        paragraph.AddText(run.Text);
                    }
                }

                hasBody = true;
                extraSpace = false;
            }
        }

        cancellationToken.ThrowIfCancellationRequested();

        // MigraDoc сам переносит строки и создаёт столько страниц,
        // сколько нужно. Все данные остаются в оперативной памяти.
        var renderer = new PdfDocumentRenderer
        {
            Document = document
        };

        renderer.RenderDocument();

        cancellationToken.ThrowIfCancellationRequested();

        using var pdf = renderer.PdfDocument;
        using var stream = new MemoryStream();

        pdf.Save(stream, false);

        return stream.ToArray();
    }
}
