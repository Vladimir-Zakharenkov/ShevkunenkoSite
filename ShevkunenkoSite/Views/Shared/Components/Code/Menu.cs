namespace ShevkunenkoSite.Views.Shared.Components.Code;

[ViewComponent]
public class Menu : ViewComponent
{
    public IViewComponentResult Invoke()
    {
        return HttpContext.Request.Path.StartsWithSegments(
            "/admin",
            StringComparison.OrdinalIgnoreCase)
            ? View("Admin")
            : View("Default");
    }
}