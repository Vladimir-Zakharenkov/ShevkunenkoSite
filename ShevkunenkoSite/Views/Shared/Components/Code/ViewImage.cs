
namespace ShevkunenkoSite.Views.Shared.Components.Code;

public class ViewImage(
    IImageFileRepository imageFileContext
    ) : ViewComponent
{
    private static readonly HashSet<string> AllowedIconTypes =
    [
        "webhd",
        "webimage",
        "webicon300",
        "webicon200",
        "webicon100",

        "webhdAI",
        "webimageAI",
        "webicon300AI",
        "webicon200AI",
        "webicon100AI",

        "hd",
        "image",
        "icon300",
        "icon200",
        "icon100"
    ];

    public async Task<IViewComponentResult> InvokeAsync(
        string? imageId = null,
        string? cssClass = null,
        string? iconType = null,
        ImageFileModel? imageItem = null,
        bool priority = false,
        string? sizes = null)
    {
        ImageFileModel? image = imageItem;

        if (image is null)
        {
            var query = imageFileContext.ImageFiles
                .AsNoTracking();

            if (Guid.TryParse(imageId, out Guid imageGuid))
            {
                image = await query.FirstOrDefaultAsync(
                    img => img.ImageFileModelId == imageGuid);
            }
            else if (!string.IsNullOrWhiteSpace(imageId))
            {
                image = await query.FirstOrDefaultAsync(img =>
                    img.WebImageFileName == imageId
                    || img.ImageFileName == imageId
                    || img.WebImageFileNameAI == imageId);
            }

            image ??= await query.FirstOrDefaultAsync(
                img => img.ImageFileModelId == DataConfig.NoImage);
        }

        if (image is null)
        {
            throw new InvalidOperationException(
                $"Не найдено изображение NoImage " +
                $"с Id = {DataConfig.NoImage}");
        }

        ViewImageViewModel vm = new()
        {
            ImageItem = image,

            IconType = ResolveIconType(image, iconType),

            CssClass = string.IsNullOrWhiteSpace(cssClass)
                ? "img-fluid w-100"
                : $"img-fluid w-100 {cssClass}",

            Priority = priority,

            Sizes = sizes
        };

        return View(vm);
    }

    /// <summary>
    /// Проверяет тип запрошенного файла. Если AI-файл нужного размера
    /// отсутствует, использует оригинал. Для больших изображений допускает
    /// замену обычной AI-версии на HD AI и наоборот.
    /// </summary>
    private static string ResolveIconType(ImageFileModel image, string? iconType)
    {
        if (iconType is null || !AllowedIconTypes.Contains(iconType))
        {
            return "webimage";
        }

        return iconType switch
        {
            "webimageAI" => !string.IsNullOrWhiteSpace(image.WebImageFileNameAI)
                ? "webimageAI"
                : !string.IsNullOrWhiteSpace(image.WebImageHDFileNameAI)
                    ? "webhdAI"
                    : "webimage",

            "webhdAI" => !string.IsNullOrWhiteSpace(image.WebImageHDFileNameAI)
                ? "webhdAI"
                : !string.IsNullOrWhiteSpace(image.WebImageFileNameAI)
                    ? "webimageAI"
                    : "webhd",

            "webicon300AI" => !string.IsNullOrWhiteSpace(image.WebIconFileNameAI)
                ? "webicon300AI"
                : "webicon300",

            "webicon200AI" => !string.IsNullOrWhiteSpace(image.WebIcon200FileNameAI)
                ? "webicon200AI"
                : "webicon200",

            "webicon100AI" => !string.IsNullOrWhiteSpace(image.WebIcon100FileNameAI)
                ? "webicon100AI"
                : "webicon100",

            _ => iconType
        };
    }
}
