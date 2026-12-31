namespace ShevkunenkoSite.Services.Extensions;

public static class ImageFileModelExtension
{
    /// <summary>
    /// Поиск картинок по заголовку, описанию, тегам и всем 15 именам файлов.
    /// Фильтрация выполняется на стороне SQL Server (IQueryable).
    /// При пустом запросе возвращается исходная выборка.
    /// </summary>
    public static IQueryable<ImageFileModel> ImageSearch(
        this IQueryable<ImageFileModel> source,
        string? imageSearchString)
    {
        if (string.IsNullOrWhiteSpace(imageSearchString))
        {
            return source;
        }

        string search = imageSearchString.Trim();

        // Ищем подстроку буквально: %, _ и [ в имени файла
        // не должны интерпретироваться как шаблонные символы SQL LIKE.
        const string escape = "~";

        string escapedSearch = search
            .Replace("~", "~~")
            .Replace("%", "~%")
            .Replace("_", "~_")
            .Replace("[", "~[");

        string pattern = $"%{escapedSearch}%";

        // Регистр определяется правилами сравнения (collation) SQL Server.
        return source.Where(img =>
            // Заголовок, описание и фильтр поиска.
            EF.Functions.Like(img.ImageCaption, pattern, escape) ||
            EF.Functions.Like(img.ImageDescription, pattern, escape) ||
            EF.Functions.Like(img.SearchFilter, pattern, escape) ||

            // WebP: HD, основное изображение и три размера иконок.
            EF.Functions.Like(img.WebImageHDFileName, pattern, escape) ||
            EF.Functions.Like(img.WebImageFileName, pattern, escape) ||
            EF.Functions.Like(img.WebIconFileName, pattern, escape) ||
            EF.Functions.Like(img.WebIcon200FileName, pattern, escape) ||
            EF.Functions.Like(img.WebIcon100FileName, pattern, escape) ||

            // WebP AI: все пять размеров.
            EF.Functions.Like(img.WebImageHDFileNameAI, pattern, escape) ||
            EF.Functions.Like(img.WebImageFileNameAI, pattern, escape) ||
            EF.Functions.Like(img.WebIconFileNameAI, pattern, escape) ||
            EF.Functions.Like(img.WebIcon200FileNameAI, pattern, escape) ||
            EF.Functions.Like(img.WebIcon100FileNameAI, pattern, escape) ||

            // Исходные изображения: HD, основной размер и три иконки.
            EF.Functions.Like(img.ImageHDFileName, pattern, escape) ||
            EF.Functions.Like(img.ImageFileName, pattern, escape) ||
            EF.Functions.Like(img.IconFileName, pattern, escape) ||
            EF.Functions.Like(img.Icon200FileName, pattern, escape) ||
            EF.Functions.Like(img.Icon100FileName, pattern, escape));
    }
}
