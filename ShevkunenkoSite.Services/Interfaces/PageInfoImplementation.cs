namespace ShevkunenkoSite.Services.Interfaces;

using Microsoft.AspNetCore.Http;
using System.Text;

public class PageInfoImplementation(SiteDbContext siteContext) : IPageInfoRepository
{
    #region Константы путей

    // Вынесено из "магических строк". Имена публичные, чтобы при необходимости
    // можно было использовать их в других местах без дублирования.
    private const string DefaultPagePath = "/shevkunenko/index";
    private const string NotFoundPagePath = "/shevkunenko/error404";

    #endregion

    #region Инициализация PagesInfo

    /// <summary>
    /// Отслеживаемый запрос — оставлен для обратной совместимости.
    /// </summary>
    public IQueryable<PageInfoModel> PagesInfo => BuildPageQuery(tracking: true);

    /// <summary>
    /// Запрос без tracking — рекомендуется для отображения.
    /// </summary>
    public IQueryable<PageInfoModel> PagesInfoNoTracking => BuildPageQuery(tracking: false);

    /// <summary>
    /// Базовый запрос без автоматической загрузки связанных сущностей.
    /// Для выборочной загрузки в DetailsPage.
    /// </summary>
    public IQueryable<PageInfoModel> PagesInfoBaseNoTracking => siteContext.PageInfo.AsNoTracking();

    private IQueryable<PageInfoModel> BuildPageQuery(bool tracking)
    {
        IQueryable<PageInfoModel> query = siteContext.PageInfo
            .Include(iconType => iconType.IconType).ThenInclude(icon => icon.IconList)
            .Include(image => image.ImageFileModel)
            .Include(text => text.TextInfo)
                .ThenInclude(book => book != null ? book.BooksAndArticlesModel : null)
                .ThenInclude(articleLogo => articleLogo!.LogoOfArticle != null ? articleLogo.LogoOfArticle : null)
            .Include(background => background.BackgroundFileModel)
            .Include(audioFile => audioFile.AudioInfo)
            // TODO: убрать nullable для картинки фильма
            .Include(movie => movie.MovieFile)
                .ThenInclude(movieImage => movieImage != null ? movieImage.ImageFileModel : null)
            .Include(movie => movie.MovieFile)
                .ThenInclude(moviePoster => moviePoster != null ? moviePoster.MoviePoster : null);

        return tracking ? query : query.AsNoTracking();
    }

    #endregion

    #region Определить страницу в базе данных по запросу

    /// <summary>
    /// Определяет страницу по HTTP-запросу (путь + query-строка).
    /// Оставлено для обратной совместимости — используется в middleware/контроллерах.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// Бросается, если страница не найдена и в БД отсутствует error404-страница.
    /// </exception>
    public async Task<PageInfoModel> GetPageInfoByPathAsync(
        HttpContext httpContext,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(httpContext);

        string pagePath = NormalizePath(httpContext.Request.Path.ToString());
        string routData = BuildRouteData(httpContext.Request.Query);

        PageInfoModel? page = await FindPageCoreAsync(pagePath, routData, cancellationToken);
        if (page != null)
        {
            return page;
        }

        throw new InvalidOperationException(
            $"Страница с путём '{pagePath}' не найдена в базе данных, и error404-страница отсутствует.");
    }

    /// <summary>
    /// Определяет страницу по пути и строке запроса без зависимости от HttpContext.
    /// Возвращает null, если страница не найдена (включая отсутствие error404).
    /// </summary>
    public async Task<PageInfoModel?> FindPageByPathAsync(
        string path,
        string? routData,
        CancellationToken cancellationToken = default)
    {
        string pagePath = NormalizePath(path);
        string normalizedRoutData = NormalizeRouteData(routData);

        try
        {
            return await FindPageCoreAsync(pagePath, normalizedRoutData, cancellationToken);
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    private async Task<PageInfoModel?> FindPageCoreAsync(
        string pagePath,
        string routData,
        CancellationToken cancellationToken)
    {
        if (!string.IsNullOrEmpty(routData))
        {
            string? currentRoutData = routData;

            while (!string.IsNullOrEmpty(currentRoutData))
            {
                PageInfoModel? page = await FindPageWithRouteDataAsync(
                    pagePath, currentRoutData, cancellationToken);

                if (page != null)
                {
                    return page;
                }

                currentRoutData = TrimLastRouteParameter(currentRoutData);
            }
        }

        return await FindPageWithoutRouteDataAsync(pagePath, cancellationToken);
    }

    #endregion

    #region Вспомогательные методы поиска

    private static string NormalizePath(string? path)
    {
        string result = (path ?? string.Empty).ToLowerInvariant().TrimEnd('/');

        if (result.Length == 0)
        {
            return string.Empty;
        }

        return result[0] == '/' ? result : "/" + result;
    }

    private static string NormalizeRouteData(string? routData)
    {
        if (string.IsNullOrEmpty(routData))
        {
            return string.Empty;
        }

        string result = routData.TrimEnd('&');
        return result[0] == '?' ? result : "?" + result;
    }

    private static string BuildRouteData(IQueryCollection pageQuery)
    {
        if (pageQuery.Count == 0)
        {
            return string.Empty;
        }

        StringBuilder routData = new();

        foreach (var item in pageQuery)
        {
            foreach (string? value in item.Value)
            {
                if (value is null)
                {
                    continue;
                }

                routData.Append(routData.Length == 0 ? '?' : '&');
                routData.Append(item.Key).Append('=').Append(value);
            }
        }

        return routData.ToString();
    }

    private static string TrimLastRouteParameter(string routData)
    {
        if (routData.Contains("videohosting=https://vk.com", StringComparison.Ordinal))
        {
            int idx = routData.LastIndexOf("videohosting=https://vk.com", StringComparison.Ordinal);
            int cut = idx > 0 ? idx - 1 : 0;
            return cut > 0 ? routData[..cut] : string.Empty;
        }

        if (routData.Contains("videohosting=https://vkvideo.ru", StringComparison.Ordinal))
        {
            int idx = routData.LastIndexOf("videohosting=https://vkvideo.ru", StringComparison.Ordinal);
            int cut = idx > 0 ? idx - 1 : 0;
            return cut > 0 ? routData[..cut] : string.Empty;
        }

        int lastAmp = routData.LastIndexOf('&');
        return lastAmp >= 0 ? routData[..lastAmp] : string.Empty;
    }

    private async Task<PageInfoModel?> FindPageWithRouteDataAsync(
        string pagePath,
        string routData,
        CancellationToken cancellationToken = default)
    {
        string pathWithIndex = pagePath + "/index";

        return await PagesInfo.FirstOrDefaultAsync(
            p => (p.PageFullPath == pagePath
                  || p.PageFullPath == pathWithIndex
                  || p.PagePathNickName == pagePath
                  || p.PagePathNickName2 == pagePath
                  || p.PagePathNickName3 == pagePath
                  || p.PagePathNickName4 == pagePath
                  || p.PagePathNickName5 == pagePath
                  || p.PagePathNickName6 == pagePath
                  || p.PagePathNickName == pathWithIndex
                  || p.PagePathNickName2 == pathWithIndex
                  || p.PagePathNickName3 == pathWithIndex
                  || p.PagePathNickName4 == pathWithIndex
                  || p.PagePathNickName5 == pathWithIndex
                  || p.PagePathNickName6 == pathWithIndex)
                 && p.RoutData == routData,
            cancellationToken);
    }

    private async Task<PageInfoModel?> FindPageWithoutRouteDataAsync(
        string pagePath,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(pagePath))
        {
            return await GetPageOrThrowAsync(DefaultPagePath, cancellationToken);
        }

        string pathWithIndex = pagePath + "/index";

        // NoTracking, но с полным набором Include — навигационные свойства нужны шаблону.
        List<PageInfoModel> candidates = await PagesInfoNoTracking
            .Where(p => p.PageFullPath == pagePath
                     || p.PageFullPath == pathWithIndex
                     || p.PagePathNickName == pagePath
                     || p.PagePathNickName2 == pagePath
                     || p.PagePathNickName3 == pagePath
                     || p.PagePathNickName4 == pagePath
                     || p.PagePathNickName5 == pagePath
                     || p.PagePathNickName6 == pagePath
                     || p.PagePathNickName == pathWithIndex
                     || p.PagePathNickName2 == pathWithIndex
                     || p.PagePathNickName3 == pathWithIndex
                     || p.PagePathNickName4 == pathWithIndex
                     || p.PagePathNickName5 == pathWithIndex
                     || p.PagePathNickName6 == pathWithIndex)
            .ToListAsync(cancellationToken);

        PageInfoModel? byFullPath = candidates.FirstOrDefault(p => p.PageFullPath == pagePath);

        if (byFullPath != null)
        {
            if (!string.IsNullOrEmpty(byFullPath.RoutData)
                && !byFullPath.PageFullPath.EndsWith("/index", StringComparison.Ordinal))
            {
                return await GetPageOrThrowAsync(NotFoundPagePath, cancellationToken);
            }

            return byFullPath;
        }

        PageInfoModel? byNickName = candidates.FirstOrDefault(
            p => p.PagePathNickName == pagePath
              || p.PagePathNickName2 == pagePath
              || p.PagePathNickName3 == pagePath
              || p.PagePathNickName4 == pagePath
              || p.PagePathNickName5 == pagePath
              || p.PagePathNickName6 == pagePath);

        if (byNickName != null)
        {
            return byNickName;
        }

        PageInfoModel? byFullPathWithIndex = candidates.FirstOrDefault(
            p => p.PageFullPath == pathWithIndex);

        if (byFullPathWithIndex != null)
        {
            return byFullPathWithIndex;
        }

        PageInfoModel? byNickNameWithIndex = candidates.FirstOrDefault(
            p => p.PagePathNickName == pathWithIndex
              || p.PagePathNickName2 == pathWithIndex
              || p.PagePathNickName3 == pathWithIndex
              || p.PagePathNickName4 == pathWithIndex
              || p.PagePathNickName5 == pathWithIndex
              || p.PagePathNickName6 == pathWithIndex);

        if (byNickNameWithIndex != null)
        {
            return byNickNameWithIndex;
        }

        return await GetPageOrThrowAsync(NotFoundPagePath, cancellationToken);
    }

    /// <summary>
    /// Возвращает страницу по полному пути или бросает InvalidOperationException.
    /// Использует NoTracking + полный набор Include: результат идёт в UI.
    /// </summary>
    private async Task<PageInfoModel> GetPageOrThrowAsync(
        string fullPath,
        CancellationToken cancellationToken = default)
    {
        PageInfoModel? page = await PagesInfoNoTracking.FirstOrDefaultAsync(
            p => p.PageFullPath == fullPath,
            cancellationToken);

        return page ?? throw new InvalidOperationException(
            $"Страница с путём '{fullPath}' не найдена в базе данных.");
    }

    #endregion

    #region Поиск по идентификатору

    public async Task<PageInfoModel?> GetPageByIdAsync(
        Guid pageId,
        CancellationToken cancellationToken = default)
    {
        return await PagesInfoNoTracking.FirstOrDefaultAsync(
            p => p.PageInfoModelId == pageId,
            cancellationToken);
    }

    public async Task<bool> PageExistsAsync(
        Guid pageId,
        CancellationToken cancellationToken = default)
    {
        return await siteContext.PageInfo.AnyAsync(
            p => p.PageInfoModelId == pageId,
            cancellationToken);
    }

    #endregion

    #region Сохранить изменения

    public async Task SaveChangesInPageAsync()
    {
        _ = await siteContext.SaveChangesAsync();
    }

    public async Task SaveChangesInPageAsync(CancellationToken cancellationToken = default)
    {
        _ = await siteContext.SaveChangesAsync(cancellationToken);
    }

    #endregion

    #region Добавить страницу

    public async Task AddNewPageAsync(PageInfoModel page)
    {
        _ = await siteContext.PageInfo.AddAsync(page);
        await SaveChangesInPageAsync();
    }

    public async Task AddNewPageWithoutSaveAsync(
        PageInfoModel page,
        CancellationToken cancellationToken = default)
    {
        _ = await siteContext.PageInfo.AddAsync(page, cancellationToken);
    }

    #endregion

    #region Удалить страницу

    public async Task DeletePageAsync(Guid pageId)
    {
        PageInfoModel? pageToDelete = await siteContext.PageInfo
            .FirstOrDefaultAsync(i => i.PageInfoModelId == pageId);

        if (pageToDelete != null)
        {
            _ = siteContext.PageInfo.Remove(pageToDelete);
            _ = await siteContext.SaveChangesAsync();
        }
    }

    public async Task<bool> DeletePageWithoutSaveAsync(
        Guid pageId,
        CancellationToken cancellationToken = default)
    {
        PageInfoModel? pageToDelete = await siteContext.PageInfo
            .FirstOrDefaultAsync(i => i.PageInfoModelId == pageId, cancellationToken);

        if (pageToDelete == null)
        {
            return false;
        }

        _ = siteContext.PageInfo.Remove(pageToDelete);
        return true;
    }

    #endregion
}
