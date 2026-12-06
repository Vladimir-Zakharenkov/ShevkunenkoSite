using AngleSharp.Html.Parser;
using System.Text;
using System.Threading;
using System.Diagnostics;
using Microsoft.Extensions.Logging;
using System.Xml.Linq;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Caching.Memory;

namespace ShevkunenkoSite.Services;

public class ImageSitemapService(
    IImageFileRepository imageContext,
    IPageInfoRepository pageContext,
    IFilmFileRepository filmContext,
    ITextInfoRepository textContext,
    IMovieFileRepository movieContext,
    IWebHostEnvironment environment,
    LinkGenerator links,
    IMemoryCache cache,
    ILogger<ImageSitemapService> logger)
{
    #region Константы

    private const string SiteUrl =
        "https://shevkunenko.ru";

    private const string SiteHost =
        "shevkunenko.ru";

    private const string CacheKey =
        "ImageSitemap.Xml.v6.0";

    private const int MaxUrls = 50_000;

    private const int MaxImagesPerUrl = 1000;

    private const int MaxXmlSize =
        50 * 1024 * 1024;

    private static readonly TimeSpan CacheDuration =
        TimeSpan.FromHours(1);

    private static readonly XNamespace Ns =
        "http://www.sitemaps.org/schemas/sitemap/0.9";

    private static readonly XNamespace ImgNs =
        "http://www.google.com/schemas/sitemap-image/1.1";

    #endregion

    // Один генератор на процесс; DbContext остаётся scoped.
    private static readonly SemaphoreSlim BuildGate = new(1, 1);
    private static readonly object CacheSync = new();
    private static long cacheGeneration;

    // Кэши только на время одного построения XML.
    private readonly Dictionary<(Guid, string), string?> imageUrlCache = new();
    private readonly Dictionary<string, string?> staticUrlCache = new(StringComparer.Ordinal);

    #region Формирование Image Sitemap

    public async Task<string> GetXmlAsync(
        CancellationToken cancellationToken = default)
    {
        #region Получение XML из кэша

        if (cache.TryGetValue<string>(
                CacheKey, out var cached)
            && cached is not null)
        {
            return cached;
        }

        #endregion

        await BuildGate.WaitAsync(cancellationToken);
        try
        {
            long generation;
            lock (CacheSync)
            {
                if (cache.TryGetValue<string>(CacheKey, out cached) && cached is not null)
                    return cached;
                generation = cacheGeneration;
            }

            var timer = Stopwatch.StartNew();
            string xml = await BuildXmlAsync(generation, cancellationToken);
            logger.LogInformation("Image Sitemap 6.0 generated in {ElapsedMs} ms", timer.ElapsedMilliseconds);
            return xml;
        }
        finally
        {
            imageUrlCache.Clear();
            staticUrlCache.Clear();
            BuildGate.Release();
        }
    }

    private async Task<string> BuildXmlAsync(long generation, CancellationToken cancellationToken)
    {
        #region Инициализация

        var excluded = GetExcludedImageIds();

        var entries =
            new Dictionary<string, HashSet<string>>(
                StringComparer.Ordinal);

        #endregion

        #region Этап 1. Фотографии книг и кадры фильмов

        await AddAlbumImagesAsync(
            entries,
            excluded,
            cancellationToken);

        #endregion

        #region Этап 2. Основные изображения страниц

        await AddPageImagesAsync(
            entries,
            excluded,
            cancellationToken);

        #endregion

        await AddFilmImagesAsync(entries, excluded, cancellationToken);
        await AddBookImagesAsync(entries, cancellationToken);
        // Общая выборка для трёх этапов обработки видео.
        var movies = await movieContext.MovieFiles.AsNoTracking()
            .Include(m => m.ImageForHeadSeries)
            .Include(m => m.TextInfoModel)
            .Include(m => m.MoviePoster)
            .Include(m => m.ImageFileModel)
            .ToListAsync(cancellationToken);
        await AddMovieImagesAsync(entries, excluded, movies, cancellationToken);

        #region Этап 4. Галереи и связанные материалы

        await AddAlbumGalleryImagesAsync(entries, excluded, cancellationToken);
        await AddRefPagesImagesAsync(entries, excluded, cancellationToken);
        await AddVideoCardImagesAsync(entries, excluded, movies, cancellationToken);
        await AddMovieGalleryImagesAsync(entries, excluded, movies, cancellationToken);

        #endregion

        #region Проверка количества URL

        if (entries.Count > MaxUrls)
        {
            throw new InvalidOperationException(
                $"Image Sitemap содержит {entries.Count} URL. " +
                $"Максимально допустимое количество: {MaxUrls}.");
        }

        #endregion

        #region Формирование XML

        string xml = BuildXml(entries);

        #endregion

        #region Проверка размера XML

        if (Encoding.UTF8.GetByteCount(xml) > MaxXmlSize)
        {
            throw new InvalidOperationException(
                "Размер Image Sitemap превышает 50 МБ.");
        }

        #endregion

        #region Сохранение XML в кэше

        cancellationToken.ThrowIfCancellationRequested();
        lock (CacheSync)
        {
            if (generation == cacheGeneration)
                cache.Set(CacheKey, xml, CacheDuration);
        }
        logger.LogInformation("Image Sitemap: {Pages} pages, {Images} image entries, {Bytes} bytes",
            entries.Count, entries.Values.Sum(v => Math.Min(v.Count, MaxImagesPerUrl)),
            Encoding.UTF8.GetByteCount(xml));

        #endregion

        return xml;
    }

    #endregion

    #region Этап 1. Фотографии книг и кадры фильмов

    private async Task AddAlbumImagesAsync(
        Dictionary<string, HashSet<string>> entries,
        HashSet<Guid> excluded,
        CancellationToken cancellationToken)
    {
        var images = await imageContext.ImageFiles
            .AsNoTracking()
            .Where(i => i.SearchFilter != null)
            .ToListAsync(cancellationToken);

        foreach (var image in images)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (excluded.Contains(image.ImageFileModelId))
            {
                continue;
            }

            if (string.IsNullOrWhiteSpace(image.SearchFilter))
            {
                continue;
            }

            string? imageUrl = GetImageUrl(
                image,
                "webimageAI");

            if (imageUrl is null)
            {
                continue;
            }

            string[] filters = image.SearchFilter.Split(
                ',',
                StringSplitOptions.RemoveEmptyEntries |
                StringSplitOptions.TrimEntries);

            foreach (string filter in filters)
            {
                // Фотографии из альбомов книг
                AddAlbumEntry(
                    entries,
                    image,
                    imageUrl,
                    filter,
                    "#album#",
                    false);

                // Кадры из альбомов фильмов
                AddAlbumEntry(
                    entries,
                    image,
                    imageUrl,
                    filter,
                    "#film-album#",
                    true);
            }
        }
    }

    #endregion

    #region Формирование адреса отдельной фотографии

    private void AddAlbumEntry(
        Dictionary<string, HashSet<string>> entries,
        ImageFileModel image,
        string imageUrl,
        string filter,
        string marker,
        bool isFilm)
    {
        int index = filter.IndexOf(
            marker,
            StringComparison.OrdinalIgnoreCase);

        if (index <= 0)
        {
            return;
        }

        string caption = filter[..index].Trim();

        if (string.IsNullOrWhiteSpace(caption))
        {
            return;
        }

        string? path = isFilm
            ? links.GetPathByName(
                "album_photo_film",
                new
                {
                    filmCaption = caption,
                    imageId = image.ImageFileModelId
                })
            : links.GetPathByName(
                "album_photo",
                new
                {
                    albumCaption = caption,
                    imageId = image.ImageFileModelId
                });

        string? pageUrl = GetPageUrl(path);

        if (pageUrl is null)
        {
            return;
        }

        AddEntry(
            entries,
            pageUrl,
            imageUrl);
    }

    #endregion

    #region Этап 2. Основные изображения страниц

    private async Task AddPageImagesAsync(
        Dictionary<string, HashSet<string>> entries,
        HashSet<Guid> excluded,
        CancellationToken cancellationToken)
    {
        var pages = await pageContext
            .PagesInfoBaseNoTracking
            .Include(p => p.ImageFileModel)
            .Include(p => p.ImagePageHeading)
            .ToListAsync(cancellationToken);

        foreach (var page in pages)
        {
            cancellationToken.ThrowIfCancellationRequested();

            string? pageUrl = GetPageUrl(
                page.PageFullPathWithData);

            if (pageUrl is null)
            {
                continue;
            }

            // Изображение под заголовком страницы
            AddPageImage(
                entries,
                excluded,
                pageUrl,
                page.ImagePageHeading,
                "webimage");

            // Основное изображение страницы
            AddPageImage(
                entries,
                excluded,
                pageUrl,
                page.ImageFileModel,
                "webimage");
        }
    }

    #endregion

    #region Этап 3. Изображения фильмов и HTML-страниц книг

    private async Task AddFilmImagesAsync(
        Dictionary<string, HashSet<string>> entries,
        HashSet<Guid> excluded,
        CancellationToken cancellationToken)
    {
        var films = await filmContext.FilmFiles.AsNoTracking()
            .Include(f => f.FullFilm).ThenInclude(f => f!.FilmImage)
            .Include(f => f.FullFilm).ThenInclude(f => f!.FilmPoster)
            .ToListAsync(cancellationToken);

        foreach (var film in films)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(film.FilmCaption)) continue;
            var pageUrl = GetPageUrl(links.GetPathByName("film",
                new { filmCaption = film.FilmCaption }));
            if (pageUrl is null || film.FullFilm is null) continue;

            // Изображения полной версии, реально выводимые в Film.cshtml.
            AddPageImage(entries, excluded, pageUrl,
                film.FullFilm.FilmImage, "webicon100");
            AddPageImage(entries, excluded, pageUrl,
                film.FullFilm.FilmPoster, "webicon300AI");
        }
    }

    private async Task AddBookImagesAsync(
        Dictionary<string, HashSet<string>> entries,
        CancellationToken cancellationToken)
    {
        var texts = await textContext.Texts.AsNoTracking()
            .Include(t => t.BooksAndArticlesModel)
            .Where(t => t.BooksAndArticlesModelId != null && t.SequenceNumber != null)
            .ToListAsync(cancellationToken);
        var parser = new HtmlParser();
        string root = Path.GetFullPath(environment.WebRootPath);
        string rootPrefix = Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar;
        var comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

        foreach (var text in texts)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var book = text.BooksAndArticlesModel;
            if (book is null || text.SequenceNumber is not int number || number < 0
                || (book.NumberOfPages is int max && number > max)
                || string.IsNullOrWhiteSpace(book.CaptionOfText)
                || string.IsNullOrWhiteSpace(text.HtmlFileName)) continue;

            // Повторяем путь чтения HTML из BooksController.
            string filePath = Path.GetFullPath(root + DataConfig.TextsFolderPath
                + text.FolderForText + text.HtmlFileName);
            if (!filePath.StartsWith(rootPrefix, comparison) || !File.Exists(filePath)) continue;

            var pageUrl = GetPageUrl(links.GetPathByName("pages_of_book", new
            {
                bookCaption = book.CaptionOfText.Replace(' ', '-'),
                pageNumber = number
            }));
            if (pageUrl is null) continue;

            string html = await File.ReadAllTextAsync(filePath, cancellationToken);
            var document = await parser.ParseDocumentAsync(html, cancellationToken);
            foreach (var img in document.QuerySelectorAll("img[src]"))
            {
                string? src = img.GetAttribute("src");
                if (string.IsNullOrWhiteSpace(src) || src.StartsWith("~/")) continue;
                if (!Uri.TryCreate(new Uri(pageUrl), src.Trim(), out var uri)
                    || !IsValidSiteUri(uri)) continue;
                // Убираем параметры версионирования статических файлов.
                var clean = new UriBuilder(uri) { Query = string.Empty };
                string? imageUrl = GetStaticImageUrl(clean.Uri);
                if (imageUrl is not null) AddEntry(entries, pageUrl, imageUrl);
            }
        }
    }

    #endregion

    #region Этап 3.4. Изображения страниц видеоматериалов

    private async Task AddMovieImagesAsync(
        Dictionary<string, HashSet<string>> entries,
        HashSet<Guid> excluded,
        List<MovieFileModel> movies,
        CancellationToken cancellationToken)
    {


        // Series.cshtml: заголовок берётся из первой серии.
        foreach (var group in movies.Where(m =>
                     !string.IsNullOrEmpty(m.SeriesSearchFilter))
                     .GroupBy(m => m.SeriesSearchFilter))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var first = group.OrderBy(m => m.MoviePart).First();
            var routeMovie = group.OrderBy(m => m.MoviePart)
                .FirstOrDefault(m => m.MovieTotalParts > 1);
            if (routeMovie is null) continue;

            string? pageUrl = GetPageUrl(links.GetPathByAction(
                "Movie", "AllVideo", new
                {
                    area = "",
                    movieId = routeMovie.MovieFileModelId,
                    pageOfSeries = true
                }));
            if (pageUrl is not null)
                AddPageImage(entries, excluded, pageUrl,
                    first.ImageForHeadSeries, "webimage");
        }

        // Movie.cshtml: HTML статьи внутри блока «Пресса».
        var parser = new HtmlParser();
        string root = Path.GetFullPath(environment.WebRootPath);
        string prefix = Path.TrimEndingDirectorySeparator(root)
            + Path.DirectorySeparatorChar;
        var comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

        foreach (var movie in movies)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(movie.TextInfoModel?.HtmlFileName))
                continue;
            string? pageUrl = GetPageUrl(links.GetPathByAction(
                "Movie", "AllVideo", new { area = "", movieId = movie.MovieFileModelId }));
            if (pageUrl is null) continue;

            // Путь соответствует AllVideoController.Movie.
            string filePath = Path.GetFullPath(root + DataConfig.TextsFolderPath
                + movie.TextInfoModel.HtmlFileName);
            if (!filePath.StartsWith(prefix, comparison) || !File.Exists(filePath))
                continue;

            string html = await File.ReadAllTextAsync(filePath, cancellationToken);
            var document = await parser.ParseDocumentAsync(html, cancellationToken);
            foreach (var img in document.QuerySelectorAll("img[src]"))
            {
                string? src = img.GetAttribute("src");
                if (string.IsNullOrWhiteSpace(src) || src.StartsWith("~/")) continue;
                if (!Uri.TryCreate(new Uri(pageUrl), src.Trim(), out var uri)
                    || !IsValidSiteUri(uri)) continue;
                var clean = new UriBuilder(uri) { Query = string.Empty };
                string? imageUrl = GetStaticImageUrl(clean.Uri);
                if (imageUrl is not null) AddEntry(entries, pageUrl, imageUrl);
            }
        }
    }

    #endregion


    #region Этап 4.1–4.3. Фотоальбомы и пагинация

    private async Task AddAlbumGalleryImagesAsync(
        Dictionary<string, HashSet<string>> entries,
        HashSet<Guid> excluded,
        CancellationToken cancellationToken)
    {
        int pageSize = new PhotoAlbumViewModel().ItemsPerPage;
        if (pageSize <= 0)
            throw new InvalidOperationException("Некорректный размер страницы альбома.");

        var filters = await imageContext.ImageFiles.AsNoTracking()
            .Where(i => i.SearchFilter != null)
            .Select(i => i.SearchFilter)
            .Distinct()
            .ToListAsync(cancellationToken);

        foreach (bool isFilm in new[] { false, true })
        {
            string marker = isFilm ? "#film-album#" : "#album#";
            var captions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var filter in filters)
            {
                foreach (string part in (filter ?? string.Empty).Split(',',
                    StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    int index = part.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
                    if (index > 0) captions.Add(part[..index].Trim());
                }
            }

            foreach (string caption in captions)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (string.IsNullOrWhiteSpace(caption)) continue;

                string key = caption + marker;
                var query = imageContext.ImageFiles.AsNoTracking()
                    .Where(i => i.SearchFilter != null);

                var ordered = isFilm
                    ? query.Where(i => i.SearchFilter!.ToLower().Contains(key.ToLower()))
                        .OrderBy(i => i.SortOfPicture).ThenBy(i => i.ImageFileModelId)
                    : query.Where(i => i.SearchFilter!.Contains(key))
                        .OrderBy(i => i.SortOfPicture);

                var images = await ordered.ToListAsync(cancellationToken);

                int pageNumber = 0;
                foreach (var batch in images.Chunk(pageSize))
                {
                    pageNumber++;
                    string? path = isFilm
                        ? links.GetPathByName("album_paging_film",
                            new { filmCaption = caption, pageNumber })
                        : links.GetPathByName("album_paging",
                            new { albumCaption = caption, pageNumber });

                    string? pageUrl = GetPageUrl(path);
                    if (pageUrl is null) continue;

                    foreach (var image in batch)
                        AddPageImage(entries, excluded, pageUrl, image, "webicon300AI");
                }
            }
        }
    }

    #endregion

    #region Этап 4.4. RefPages: фотографии и карточки видео

    private async Task AddRefPagesImagesAsync(
        Dictionary<string, HashSet<string>> entries,
        HashSet<Guid> excluded,
        CancellationToken cancellationToken)
    {
        var pages = await pageContext.PagesInfoBaseNoTracking
            .Where(p => p.PhotoLinks || p.VideoLinks)
            .ToListAsync(cancellationToken);

        // Повторяем SQL-фильтры компонентов, включая правила сравнения БД.
        var photoCache = new Dictionary<string, List<ImageFileModel>>(StringComparer.Ordinal);
        var movieCache = new Dictionary<string, List<MovieFileModel>>(StringComparer.Ordinal);

        foreach (var page in pages)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string? pageUrl = GetPageUrl(page.PageFullPathWithData);
            if (pageUrl is null) continue;

            if (page.PhotoLinks && !string.IsNullOrEmpty(page.PhotoFilterOut))
            {
                foreach (string filter in page.PhotoFilterOut.Split(',',
                    StringSplitOptions.RemoveEmptyEntries))
                {
                    if (!photoCache.TryGetValue(filter, out var images))
                    {
                        string key = filter + ',';
                        images = await imageContext.ImageFiles.AsNoTracking()
                            .Where(i => i.SearchFilter != null && i.SearchFilter.Contains(key))
                            .ToListAsync(cancellationToken);
                        photoCache.Add(filter, images);
                    }

                    foreach (var image in images)
                        AddPageImage(entries, excluded, pageUrl, image, "webicon100");
                }
            }

            if (page.VideoLinks && !string.IsNullOrEmpty(page.VideoFilterOut))
            {
                foreach (string filter in page.VideoFilterOut.Split(',',
                    StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    if (!movieCache.TryGetValue(filter, out var movies))
                    {
                        // RefPages проверяет наличие фильтра с запятой.
                        string key = filter + ',';
                        bool exists = await movieContext.MovieFiles.AsNoTracking()
                            .AnyAsync(m => m.SearchFilter.Contains(key), cancellationToken);

                        // VideoLinks затем выбирает основной список без запятой.
                        movies = exists
                            ? await movieContext.MovieFiles.AsNoTracking()
                                .Include(m => m.MoviePoster)
                                .Include(m => m.ImageFileModel)
                                .Where(m => m.MovieInMainList && m.SearchFilter.Contains(filter))
                                .ToListAsync(cancellationToken)
                            : new List<MovieFileModel>();

                        movieCache.Add(filter, movies);
                    }

                    // VideoLinks переключает весь список на обычные изображения,
                    // если хотя бы у одного видео нет постера.
                    bool isImage = movies.Any(m => m.MoviePosterId == null);
                    foreach (var movie in movies)
                        AddPageImage(entries, excluded, pageUrl,
                            isImage ? movie.ImageFileModel : movie.MoviePoster, "webicon300");
                }
            }
        }
    }

    #endregion

    #region Этап 4.5. VideoCard: список видео, серии и полные версии

    private async Task AddVideoCardImagesAsync(
        Dictionary<string, HashSet<string>> entries,
        HashSet<Guid> excluded,
        List<MovieFileModel> movies,
        CancellationToken cancellationToken)
    {


        int pageSize = DataConfig.NumberOfItemsPerPage;
        if (pageSize <= 0)
            throw new InvalidOperationException("Некорректный размер списка видео.");

        // Основной список AllVideo.Index: IsImage = false.
        var mainList = await movieContext.MovieFiles.AsNoTracking()
            .Include(m => m.MoviePoster)
            .Where(m => m.MovieInMainList)
            .OrderBy(m => m.MovieDatePublished)
            .ToListAsync(cancellationToken);

        int pageNumber = 0;
        foreach (var batch in mainList.Chunk(pageSize))
        {
            cancellationToken.ThrowIfCancellationRequested();
            pageNumber++;
            string? pageUrl = GetPageUrl(links.GetPathByName("pagination", new { pageNumber }));
            if (pageUrl is null) continue;

            foreach (var movie in batch)
                AddPageImage(entries, excluded, pageUrl, movie.MoviePoster, "webicon300");
        }

        // Series.cshtml: карточки всех серий.
        foreach (var group in movies.Where(m => !string.IsNullOrEmpty(m.SeriesSearchFilter))
                     .GroupBy(m => m.SeriesSearchFilter))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var routeMovie = group.OrderBy(m => m.MoviePart)
                .FirstOrDefault(m => m.MovieTotalParts > 1);
            if (routeMovie is null) continue;

            string? pageUrl = GetPageUrl(links.GetPathByAction("Movie", "AllVideo",
                new { area = "", movieId = routeMovie.MovieFileModelId, pageOfSeries = true }));
            if (pageUrl is null) continue;

            foreach (var movie in group)
                AddPageImage(entries, excluded, pageUrl, movie.ImageFileModel, "webicon300");
        }

        // Movie.cshtml: карточка полной версии фильма.
        var byId = movies.ToDictionary(m => m.MovieFileModelId);
        foreach (var movie in movies)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (movie.FullMovieID is not Guid id || !byId.TryGetValue(id, out var full))
                continue;

            string? pageUrl = GetPageUrl(links.GetPathByAction("Movie", "AllVideo",
                new { area = "", movieId = movie.MovieFileModelId }));
            if (pageUrl is not null)
                AddPageImage(entries, excluded, pageUrl, full.ImageFileModel, "webicon300");
        }
    }

    #endregion

    #region Этап 4.6. Карусели, страницы кадров и связанные видео

    private async Task AddMovieGalleryImagesAsync(
        Dictionary<string, HashSet<string>> entries,
        HashSet<Guid> excluded,
        List<MovieFileModel> movies,
        CancellationToken cancellationToken)
    {

        var imageCache = new Dictionary<string, List<ImageFileModel>>(StringComparer.Ordinal);
        var relatedCache = new Dictionary<(string, bool), List<MovieFileModel>>();

        async Task<List<ImageFileModel>> FindImagesAsync(string filter)
        {
            if (!imageCache.TryGetValue(filter, out var result))
            {
                result = await imageContext.ImageFiles.AsNoTracking()
                    .Where(i => i.SearchFilter != null && i.SearchFilter.Contains(filter))
                    .OrderBy(i => i.SortOfPicture).ThenBy(i => i.ImageFileModelId)
                    .ToListAsync(cancellationToken);
                imageCache.Add(filter, result);
            }
            return result;
        }

        async Task<List<MovieFileModel>> FindMoviesAsync(string filter, bool all)
        {
            var key = (filter, all);
            if (!relatedCache.TryGetValue(key, out var result))
            {
                result = await movieContext.MovieFiles.AsNoTracking()
                    .Include(m => m.MoviePoster).Include(m => m.ImageFileModel)
                    .Where(m => (all || m.MovieInMainList) && m.SearchFilter.Contains(filter))
                    .ToListAsync(cancellationToken);
                relatedCache.Add(key, result);
            }
            return result;
        }

        async Task AddRelatedAsync(string pageUrl, string filters, bool all,
            bool? isImage, string iconType, bool split)
        {
            // В LinksBelow1/2 null означает CardOfPage, а не VideoCard.
            if (isImage is null || string.IsNullOrEmpty(filters)) return;
            var keys = split
                ? filters.Split(',', StringSplitOptions.RemoveEmptyEntries)
                    .Select(f => f.Trim() + ",").Distinct(StringComparer.Ordinal)
                : new[] { filters }.AsEnumerable();
            foreach (string key in keys)
            {
                foreach (var related in await FindMoviesAsync(key, all))
                    AddPageImage(entries, excluded, pageUrl,
                        isImage == true ? related.ImageFileModel : related.MoviePoster,
                        iconType);
            }
        }

        foreach (var movie in movies)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(movie.MovieCaption)) continue;
            string? movieUrl = GetPageUrl(links.GetPathByAction("Movie", "AllVideo",
                new { area = "", movieId = movie.MovieFileModelId }));
            if (movieUrl is null) continue;

            await AddRelatedAsync(movieUrl, movie.SearchFilter1, movie.AllMoviesFromDB1,
                movie.IsImage1, movie.IconType1 ?? "webicon300", true);
            await AddRelatedAsync(movieUrl, movie.SearchFilter2, movie.AllMoviesFromDB2,
                movie.IsImage2, "webicon300", true);

            bool interview = movie.MovieCaption.Contains("Интервью");
            string frameFilter = movie.MovieCaption is "Пропавшая экспедиция - 1" or "Пропавшая экспедиция - 2"
                ? "Пропавшая экспедиция - альбом,"
                : interview ? "Криминальная звезда," : movie.MovieCaption;
            var frames = await FindImagesAsync(frameFilter);
            var framePages = new Dictionary<Guid, ImageFileModel>();

            // Frames.cshtml: ссылки на все кадры из выборки контроллера.
            foreach (var frame in frames) framePages.TryAdd(frame.ImageFileModelId, frame);

            if (movie.Carousel)
            {
                var carousel = await FindImagesAsync(interview
                    ? "Криминальная звезда," : movie.MovieCaption + ",");
                int count = carousel.Count >= 18 ? 18 : carousel.Count >= 12 ? 12 : carousel.Count;
                foreach (var frame in carousel.Take(count))
                {
                    AddPageImage(entries, excluded, movieUrl, frame, "webicon300");
                    framePages.TryAdd(frame.ImageFileModelId, frame);
                }
            }

            // Список LinksBelow3 одинаков для всех страниц кадров данного видео.
            var related3 = !string.IsNullOrEmpty(movie.SearchFilter3) && movie.IsImage3 != null
                ? await FindMoviesAsync(movie.SearchFilter3, movie.AllMoviesFromDB3)
                : new List<MovieFileModel>();

            foreach (var frame in framePages.Values)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (excluded.Contains(frame.ImageFileModelId)) continue;
                string? mainImage = GetImageUrl(frame, "webimage");
                if (mainImage is null) continue;
                string? pageUrl = GetPageUrl(links.GetPathByAction("Movie", "AllVideo",
                    new { area = "", movieId = movie.MovieFileModelId, imageId = frame.ImageFileModelId }));
                if (pageUrl is null) continue;
                AddEntry(entries, pageUrl, mainImage);
                foreach (var related in related3)
                    AddPageImage(entries, excluded, pageUrl,
                        movie.IsImage3 == true ? related.ImageFileModel : related.MoviePoster,
                        "webicon300");
            }
        }
    }

    #endregion

    #region Универсальный метод добавления изображения

    private void AddPageImage(
        Dictionary<string, HashSet<string>> entries,
        HashSet<Guid> excluded,
        string pageUrl,
        ImageFileModel? image,
        string iconType = "webimage")
    {
        if (image is null ||
            excluded.Contains(image.ImageFileModelId))
        {
            return;
        }

        string? imageUrl = GetImageUrl(
            image,
            iconType);

        if (imageUrl is null)
        {
            return;
        }

        AddEntry(
            entries,
            pageUrl,
            imageUrl);
    }

    #endregion

    #region Добавление записи в словарь

    private static void AddEntry(
        Dictionary<string, HashSet<string>> entries,
        string pageUrl,
        string imageUrl)
    {
        if (!entries.TryGetValue(
                pageUrl, out var imageUrls))
        {
            imageUrls = new HashSet<string>(
                StringComparer.Ordinal);

            entries.Add(
                pageUrl,
                imageUrls);
        }

        imageUrls.Add(imageUrl);
    }

    #endregion

    #region Формирование URL страницы

    private static string? GetPageUrl(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        path = path.Trim();

        if (!path.StartsWith('/') ||
            path.StartsWith("//") ||
            path.Contains('\\'))
        {
            return null;
        }

        if (!Uri.TryCreate(
                SiteUrl + path,
                UriKind.Absolute,
                out var uri))
        {
            return null;
        }

        if (!IsValidSiteUri(uri))
        {
            return null;
        }

        string decodedPath =
            Uri.UnescapeDataString(uri.AbsolutePath);

        string normalizedPath =
            decodedPath.TrimEnd('/');

        string[] segments = decodedPath.Split(
            '/',
            StringSplitOptions.RemoveEmptyEntries);

        // Исключаем административные страницы

        if (segments.Any(segment =>
            string.Equals(
                segment,
                "admin",
                StringComparison.OrdinalIgnoreCase)))
        {
            return null;
        }

        // Исключаем страницы ошибок

        if (normalizedPath.StartsWith(
                "/shevkunenko/error",
                StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        // Исключаем служебные страницы

        if (normalizedPath.ToLowerInvariant() is
            "/sitemap" or
            "/sitemap.xml" or
            "/sitemapimages" or
            "/sitemap-images.xml" or
            "/robots" or
            "/robots.txt" or
            "/browserconfig" or
            "/browserconfig.xml")
        {
            return null;
        }

        // Канонический адрес главной страницы

        if (string.IsNullOrEmpty(uri.Query) &&
            normalizedPath.ToLowerInvariant() is
                "" or
                "/index" or
                "/shevkunenko" or
                "/shevkunenko/index")
        {
            return SiteUrl + "/";
        }

        return uri.AbsoluteUri;
    }

    #endregion

    #region Формирование URL изображения

    private string? GetImageUrl(
        ImageFileModel image,
        string iconType = "webimageAI")
    {
        var key = (image.ImageFileModelId, iconType);
        if (!imageUrlCache.TryGetValue(key, out var result))
        {
            result = ResolveImageUrl(image, iconType);
            imageUrlCache.Add(key, result);
        }
        return result;
    }

    private string? ResolveImageUrl(ImageFileModel image, string iconType)
    {
        ViewImageViewModel model = new()
        {
            ImageItem = image,
            IconType = iconType
        };

        string? path = model.GetContentUrl();

        if (string.IsNullOrWhiteSpace(path) ||
            !path.StartsWith('/') ||
            path.StartsWith("//") ||
            path.Contains('\\'))
        {
            return null;
        }

        if (!Uri.TryCreate(
                SiteUrl + path,
                UriKind.Absolute,
                out var uri))
        {
            return null;
        }

        if (!IsValidSiteUri(uri) ||
            !string.IsNullOrEmpty(uri.Query))
        {
            return null;
        }

        return GetStaticImageUrl(uri);
    }

    private string? GetStaticImageUrl(Uri uri)
    {
        if (!IsValidSiteUri(uri)) return null;
        string key = uri.AbsoluteUri;
        if (!staticUrlCache.TryGetValue(key, out var result))
        {
            result = ResolveStaticImageUrl(uri);
            staticUrlCache.Add(key, result);
        }
        return result;
    }

    private string? ResolveStaticImageUrl(Uri uri)
    {
        string relativePath =
            Uri.UnescapeDataString(
                uri.AbsolutePath).TrimStart('/');

        // Исключаем служебные папки

        if (IsExcludedImagePath(relativePath))
        {
            return null;
        }

        // Проверяем расширение файла

        string extension =
            Path.GetExtension(relativePath)
                .ToLowerInvariant();

        if (extension is not
            (".webp" or
             ".png" or
             ".jpg" or
             ".jpeg" or
             ".gif" or
             ".avif" or
             ".svg" or
             ".bmp"))
        {
            return null;
        }

        // Проверяем физическое наличие файла

        var file = environment.WebRootFileProvider
            .GetFileInfo(relativePath);

        if (!file.Exists || file.IsDirectory)
        {
            return null;
        }

        return uri.AbsoluteUri;
    }

    #endregion

    #region Проверка принадлежности URL сайту

    private static bool IsValidSiteUri(Uri uri)
    {
        return string.Equals(
                   uri.Host,
                   SiteHost,
                   StringComparison.OrdinalIgnoreCase)
               && uri.Scheme == Uri.UriSchemeHttps
               && uri.IsDefaultPort
               && string.IsNullOrEmpty(uri.UserInfo)
               && string.IsNullOrEmpty(uri.Fragment);
    }

    #endregion

    #region Исключение служебных папок

    private static bool IsExcludedImagePath(
        string relativePath)
    {
        return relativePath.StartsWith(
                   "images/admin/",
                   StringComparison.OrdinalIgnoreCase)

               || relativePath.StartsWith(
                   "images/backgrounds/",
                   StringComparison.OrdinalIgnoreCase)

               || relativePath.StartsWith(
                   "images/browserconfig/",
                   StringComparison.OrdinalIgnoreCase)

               || relativePath.StartsWith(
                   "images/manifest/",
                   StringComparison.OrdinalIgnoreCase)

               || relativePath.StartsWith(
                   "images/pageicons/",
                   StringComparison.OrdinalIgnoreCase);
    }

    #endregion

    #region Исключение служебных изображений по GUID

    private static HashSet<Guid> GetExcludedImageIds() =>
    [
        Guid.Empty,

        DataConfig.NoImage,

        DataConfig.ImageForFilm,

        DataConfig.YoutubeImage,
        DataConfig.VkVideoImage,
        DataConfig.MailRuVideoImage,
        DataConfig.OkVideoImage,
        DataConfig.AsusVideoImage,
        DataConfig.YandexDiskImage,

        DataConfig.DownloadFilmImage,

        DataConfig.KinoTeatrImage,
        DataConfig.KinopoiskImage,
        DataConfig.ImdbImage,

        DataConfig.WordImage,
        DataConfig.TxtImage,
        DataConfig.Mp3Image,
        DataConfig.PdfImage,
        DataConfig.AudioImage,
        DataConfig.PrintImage
    ];

    #endregion

    #region Формирование XML-документа

    private static string BuildXml(
        Dictionary<string, HashSet<string>> entries)
    {
        XElement root = new(
            Ns + "urlset",
            new XAttribute(
                XNamespace.Xmlns + "image",
                ImgNs));

        foreach (var entry in entries.OrderBy(
                     e => e.Key,
                     StringComparer.Ordinal))
        {
            if (entry.Value.Count == 0)
            {
                continue;
            }

            XElement url = new(
                Ns + "url",
                new XElement(
                    Ns + "loc",
                    entry.Key));

            foreach (string imageUrl in entry.Value
                         .OrderBy(
                             u => u,
                             StringComparer.Ordinal)
                         .Take(MaxImagesPerUrl))
            {
                url.Add(
                    new XElement(
                        ImgNs + "image",
                        new XElement(
                            ImgNs + "loc",
                            imageUrl)));
            }

            root.Add(url);
        }

        XDocument document = new(
            new XDeclaration(
                "1.0",
                "UTF-8",
                null),
            root);

        return document.Declaration + "\n" +
               document.ToString(
                   SaveOptions.DisableFormatting);
    }

    #endregion

    #region Очистка кэша Image Sitemap

    public void InvalidateCache()
    {
        lock (CacheSync)
        {
            cacheGeneration++;
            cache.Remove(CacheKey);
        }
    }

    #endregion
}