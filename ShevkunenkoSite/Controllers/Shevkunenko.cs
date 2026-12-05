namespace ShevkunenkoSite.Controllers;

public class Shevkunenko(
    IPageInfoRepository pageContext
        ) : Controller
{
    public IActionResult Index() => View();

    public async Task<IActionResult> Biography()
    {
        var pageInfoModel =
            await pageContext.GetPageInfoByPathAsync(HttpContext);

        return View(pageInfoModel);
    }

    public IActionResult Press() =>
        Redirect("https://shevkunenko.ru/pressa/index.htm");

    [AllowAnonymous]
    public IActionResult Error(int id = 404)
    {
        if (id is < 400 or > 599)
        {
            id = 404;
        }

        Response.StatusCode = id;

        return View("Error404", id);
    }
}
