// Ignore Spelling: Reklama

namespace ShevkunenkoSite.Views.Shared.Components.Code;

public class ReklamaBottom : ViewComponent
{
    public IViewComponentResult Invoke()
    {
        if (HttpContext.Request.Host.ToString().Contains("sergeyshef.site"))
        {
            return View("SergeyshefSiteBottom");
        }
        else
        {
            return View();
        }
    }
}