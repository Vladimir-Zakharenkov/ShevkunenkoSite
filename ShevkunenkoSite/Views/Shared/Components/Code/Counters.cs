namespace ShevkunenkoSite.Views.Shared.Components.Code;

public class Counters : ViewComponent
{
    public IViewComponentResult Invoke()
    {
        if (HttpContext.Request.Host.ToString().Contains("shevkunenko.site"))
        {
            return View("ShevkunenkoSite");
        }
        else if (HttpContext.Request.Host.ToString().Contains("sergeyshef.ru"))
        {
            return View("SergeyshefRu");
        }
        else if (HttpContext.Request.Host.ToString().Contains("sergeyshef.site"))
        {
            return View("SergeyshefSite");
        }
        else if (HttpContext.Request.Host.ToString().Contains("vladimirz.asuscomm.com"))
        {
            return View("AsusComm");
        }
        else if (HttpContext.Request.Host.ToString().Contains("shevkunenko.space"))
        {
            return View("ShevkunenkoSpace");
        }
        else
        {
            return View();
        }
    }
}