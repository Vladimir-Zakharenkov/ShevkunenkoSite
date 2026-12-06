
namespace ShevkunenkoSite.Models.ViewModels;

public class ViewImageViewModel
{
    #region Свойства

    public ImageFileModel ImageItem { get; set; } = default!;

    public string IconType { get; set; } = "webimage";

    public string CssClass { get; set; } = "img-fluid w-100";

    public bool Priority { get; set; }

    public string? Sizes { get; set; }

    public bool HasImage =>
        GetImageData().ContentFileName is not null;

    public string AltText =>
        string.IsNullOrWhiteSpace(ImageItem.ImageAltTitle)
            ? ImageItem.ImageCaption
            : ImageItem.ImageAltTitle;

    public string? TitleText =>
        Empty(ImageItem.ImageAltTitle);

    public string Loading =>
        Priority ? "eager" : "lazy";

    public string FetchPriority =>
        Priority ? "high" : "auto";

    #endregion

    #region Внутренние типы

    private enum ImageFamily
    {
        WebP,
        WebPAI,
        Png
    }

    private readonly record struct ImageVariant(
        string? FileName,
        uint? Width,
        uint? Height);

    #endregion

    #region Группы изображений

    private ImageVariant[] GetVariants(ImageFamily family)
    {
        var i = ImageItem;

        return family switch
        {
            ImageFamily.WebPAI =>
            [
                new(i.WebIcon100FileNameAI,
                    i.WebIcon100WidthAI,
                    i.WebIcon100HeightAI),

                new(i.WebIcon200FileNameAI,
                    i.WebIcon200WidthAI,
                    i.WebIcon200HeightAI),

                new(i.WebIconFileNameAI,
                    i.WebIconWidthAI,
                    i.WebIconHeightAI),

                new(i.WebImageFileNameAI,
                    i.WebImageWidthAI,
                    i.WebImageHeightAI),

                new(i.WebImageHDFileNameAI,
                    i.WebImageHDWidthAI,
                    i.WebImageHDHeightAI)
            ],

            ImageFamily.Png =>
            [
                new(i.Icon100FileName,
                    i.Icon100Width,
                    i.Icon100Height),

                new(i.Icon200FileName,
                    i.Icon200Width,
                    i.Icon200Height),

                new(i.IconFileName,
                    i.IconWidth,
                    i.IconHeight),

                new(i.ImageFileName,
                    i.ImageWidth,
                    i.ImageHeight),

                new(i.ImageHDFileName,
                    i.ImageHDWidth,
                    i.ImageHDHeight)
            ],

            _ =>
            [
                new(i.WebIcon100FileName,
                    i.WebIcon100Width,
                    i.WebIcon100Height),

                new(i.WebIcon200FileName,
                    i.WebIcon200Width,
                    i.WebIcon200Height),

                new(i.WebIconFileName,
                    i.WebIconWidth,
                    i.WebIconHeight),

                new(i.WebImageFileName,
                    i.WebImageWidth,
                    i.WebImageHeight),

                new(i.WebImageHDFileName,
                    i.WebImageHDWidth,
                    i.WebImageHDHeight)
            ]
        };
    }

    #endregion

    #region Определение типа изображения

    private (ImageFamily Family, int Index) GetImageType()
    {
        return IconType switch
        {
            "webicon100" => (ImageFamily.WebP, 0),
            "webicon200" => (ImageFamily.WebP, 1),
            "webicon300" => (ImageFamily.WebP, 2),
            "webimage" => (ImageFamily.WebP, 3),
            "webhd" => (ImageFamily.WebP, 4),

            "webicon100AI" => (ImageFamily.WebPAI, 0),
            "webicon200AI" => (ImageFamily.WebPAI, 1),
            "webicon300AI" => (ImageFamily.WebPAI, 2),
            "webimageAI" => (ImageFamily.WebPAI, 3),
            "webhdAI" => (ImageFamily.WebPAI, 4),

            "icon100" => (ImageFamily.Png, 0),
            "icon200" => (ImageFamily.Png, 1),
            "icon300" => (ImageFamily.Png, 2),
            "image" => (ImageFamily.Png, 3),
            "hd" => (ImageFamily.Png, 4),

            _ => (ImageFamily.WebP, 3)
        };
    }

    #endregion

    #region Выбор основного изображения с fallback

    private (ImageVariant[] Variants, int Index)?
        ResolveImage()
    {
        var (family, index) = GetImageType();

        var variants = GetVariants(family);

        if (Empty(variants[index].FileName) is not null)
        {
            return (variants, index);
        }

        var fallbackFamily = family switch
        {
            ImageFamily.WebPAI => ImageFamily.WebP,
            ImageFamily.WebP => ImageFamily.Png,
            ImageFamily.Png => ImageFamily.WebP,

            _ => ImageFamily.WebP
        };

        variants = GetVariants(fallbackFamily);

        if (Empty(variants[index].FileName) is not null)
        {
            return (variants, index);
        }

        return null;
    }

    #endregion

    #region Данные основного изображения

    public (string? ContentFileName,
            string? ThumbnailFileName,
            uint? Width,
            uint? Height) GetImageData()
    {
        var resolved = ResolveImage();

        if (resolved is null)
        {
            return (null, null, null, null);
        }

        var (variants, index) = resolved.Value;

        var main = variants[index];

        var thumbnail = index > 0
            ? Empty(variants[index - 1].FileName)
            : null;

        return
        (
            main.FileName,
            thumbnail ?? main.FileName,
            main.Width,
            main.Height
        );
    }

    #endregion

    #region Формирование URL

    private string? BuildImageUrl(string? fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
        {
            return null;
        }

        return $"{ImageItem.ImagePath.TrimEnd('/')}/" +
               Uri.EscapeDataString(fileName);
    }

    public string? GetContentUrl() =>
        BuildImageUrl(GetImageData().ContentFileName);

    public string? GetThumbnailUrl() =>
        BuildImageUrl(GetImageData().ThumbnailFileName);

    #endregion

    #region Адаптивные изображения — srcset

    public string? GetSrcSet(
        Func<string, string>? addVersion = null)
    {
        var resolved = ResolveImage();

        if (resolved is null)
        {
            return null;
        }

        var (variants, index) = resolved.Value;

        var main = variants[index];

        if (main.Width is not > 0 ||
            main.Height is not > 0)
        {
            return null;
        }

        double aspectRatio =
            (double)main.Width.Value /
            main.Height.Value;

        var candidates = variants

            // Только заполненные записи
            .Where(x =>
                !string.IsNullOrWhiteSpace(x.FileName) &&
                x.Width is > 0 &&
                x.Height is > 0)

            // Сохранение пропорций изображения
            .Where(x =>
                Math.Abs(
                    (double)x.Width!.Value /
                    x.Height!.Value /
                    aspectRatio - 1) <= 0.01)

            // Основной файл имеет преимущество
            // при совпадении ширины
            .OrderByDescending(x =>
                x.FileName == main.FileName)

            // Исключение одинаковых размеров
            .DistinctBy(x => x.Width)

            // Сортировка по ширине
            .OrderBy(x => x.Width)

            .Select(x =>
            {
                string url = BuildImageUrl(x.FileName)!;

                if (addVersion is not null)
                {
                    url = addVersion(url);
                }

                return $"{url} {x.Width}w";
            })

            .ToArray();

        return candidates.Length > 1
            ? string.Join(", ", candidates)
            : null;
    }

    #endregion

    #region Адаптивные изображения — sizes

    public string? GetSizes()
    {
        if (!string.IsNullOrWhiteSpace(Sizes))
        {
            return Sizes;
        }

        var data = GetImageData();

        if (data.Width is not > 0)
        {
            return null;
        }

        return $"(max-width: {data.Width}px) " +
               $"100vw, {data.Width}px";
    }

    #endregion

    #region Вспомогательные методы

    private static string? Empty(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value;

    #endregion
}
