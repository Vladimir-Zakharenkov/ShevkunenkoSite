namespace ShevkunenkoSite.Services.Infrastructure.Pdf;

/// <summary>
/// Текст одной исходной страницы статьи и соответствующая HTML-версия.
/// PageUrl нужен для преобразования относительных ссылок в абсолютные.
/// </summary>
public sealed record ArticlePdfPage(
    string PlainText,
    string? HtmlText,
    Uri? PageUrl);
