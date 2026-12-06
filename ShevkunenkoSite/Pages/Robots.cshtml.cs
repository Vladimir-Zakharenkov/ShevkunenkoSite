using System.Text;

namespace ShevkunenkoSite.Pages;

public class RobotsModel : PageModel
{
    private const string RobotsContent = """
        User-agent: *
        Disallow: /Admin$
        Disallow: /Admin/
        Disallow: /admin$
        Disallow: /admin/
        Disallow: /sass/
        Disallow: /images/admin/

        Sitemap: https://shevkunenko.ru/sitemap.xml
        Sitemap: https://shevkunenko.ru/sitemap-images.xml
        """;

    public IActionResult OnGet() =>
        Content(
            RobotsContent + "\n",
            "text/plain",
            Encoding.UTF8);
}