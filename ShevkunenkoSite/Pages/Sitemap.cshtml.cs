using System.Globalization;
using System.Text;
using System.Xml.Linq;

namespace ShevkunenkoSite.Pages;

public class SitemapModel(
    IPageInfoRepository pageinfoContext) : PageModel
{
    private const string SiteUrl =
        "https://shevkunenko.ru";

    private static readonly XNamespace SitemapNamespace =
        "http://www.sitemaps.org/schemas/sitemap/0.9";

    public async Task<IActionResult> OnGetAsync()
    {
        var pages = await pageinfoContext
            .PagesInfoNoTracking
            .ToListAsync(HttpContext.RequestAborted);

        XElement urlSet = new(
            SitemapNamespace + "urlset");

        HashSet<string> addedUrls =
            new(StringComparer.Ordinal);

        foreach (var page in pages
            .OrderByDescending(p => p.PageLastmod))
        {
            if (IsAdminPath(page.PageFullPath))
            {
                continue;
            }

            var location = GetCanonicalUrl(
                page.PageFullPathWithData);

            if (location is null ||
                !addedUrls.Add(location))
            {
                continue;
            }

            XElement url = new(
                SitemapNamespace + "url",

                new XElement(
                    SitemapNamespace + "loc",
                    location));

            if (page.PageLastmod != default &&
                page.PageLastmod.Date <= DateTime.UtcNow.Date)
            {
                url.Add(
                    new XElement(
                        SitemapNamespace + "lastmod",
                        page.PageLastmod.ToString(
                            "yyyy-MM-dd",
                            CultureInfo.InvariantCulture)));
            }

            urlSet.Add(url);
        }

        XDocument document = new(
            new XDeclaration("1.0", "UTF-8", null),
            urlSet);

        string xml =
            document.Declaration + "\n" +
            document.ToString();

        return Content(
            xml,
            "application/xml",
            Encoding.UTF8);
    }

    #region Проверка административных страниц

    private static bool IsAdminPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        string pathOnly = path.Split('?', '#')[0];

        return pathOnly
            .Split(
                '/',
                StringSplitOptions.RemoveEmptyEntries)
            .Any(segment =>
                string.Equals(
                    segment,
                    "admin",
                    StringComparison.OrdinalIgnoreCase));
    }

    #endregion

    #region Формирование канонического URL

    private static string? GetCanonicalUrl(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        path = path.Trim();

        if (!path.StartsWith('/') ||
            path.StartsWith("//"))
        {
            return null;
        }

        if (!Uri.TryCreate(
                SiteUrl + path,
                UriKind.Absolute,
                out var uri))
        {
            return null;
        }

        if (!string.Equals(
                uri.Host,
                "shevkunenko.ru",
                StringComparison.OrdinalIgnoreCase) ||
            uri.Scheme != Uri.UriSchemeHttps ||
            !uri.IsDefaultPort ||
            !string.IsNullOrEmpty(uri.UserInfo))
        {
            return null;
        }

        if (IsAdminPath(
                Uri.UnescapeDataString(uri.AbsolutePath)))
        {
            return null;
        }

        if (!string.IsNullOrEmpty(uri.Fragment))
        {
            return null;
        }

        // Канонический адрес главной страницы
        if (string.Equals(
                uri.AbsolutePath.TrimEnd('/'),
                "/index",
                StringComparison.OrdinalIgnoreCase) &&
            string.IsNullOrEmpty(uri.Query))
        {
            return SiteUrl + "/";
        }

        return uri.AbsoluteUri;
    }

    #endregion
}
