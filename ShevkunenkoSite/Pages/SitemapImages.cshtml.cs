
using System.Text;

namespace ShevkunenkoSite.Pages;

[AllowAnonymous]
public class SitemapImagesModel(
    ImageSitemapService imageSitemapService) : PageModel
{
    public async Task<IActionResult> OnGetAsync()
    {
        string xml = await imageSitemapService
            .GetXmlAsync(HttpContext.RequestAborted);

        return Content(
            xml,
            "application/xml",
            Encoding.UTF8);
    }
}