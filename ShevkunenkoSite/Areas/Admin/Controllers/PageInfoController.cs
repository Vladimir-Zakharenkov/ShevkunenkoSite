using Microsoft.AspNetCore.Mvc.Rendering;

namespace ShevkunenkoSite.Areas.Admin.Controllers;

// Имена методов не начинать со слова Page
[Area("Admin")]
[Authorize]
public class PageInfoController(
    IPageInfoRepository pageInfoContext,
    IMovieFileRepository movieContext,
    IFilmFileRepository filmContext,
    IIconTypeRepository iconTypeContext,
    IImageFileRepository imageContext,
    IBackgroundFotoRepository backgroundContext,
    IBooksAndArticlesRepository bookAndArticleContext,
    IAudioInfoRepository audioFileContext,
    ITextInfoRepository textFileContext,
    IWebHostEnvironment hostEnvironment
    ) : Controller
{
    private readonly string rootPath = hostEnvironment.WebRootPath;

    private static Guid[] ParsePageReferenceIds(string? references)
    {
        if (string.IsNullOrEmpty(references))
        {
            return [];
        }

        return [.. references.Split(',', StringSplitOptions.RemoveEmptyEntries)
            .Select(value => Guid.TryParse(value, out Guid id) ? (Guid?)id : null)
            .Where(id => id.HasValue)
            .Select(id => id!.Value)
            .Distinct()];
    }

    #region Список страниц сайта

    public async Task<ViewResult> Index(
        string? searchString,
        int pageNumber = 1,
        bool pageCard = false,
        CancellationToken cancellationToken = default)
    {
        int pageSize = Math.Max(
            1, DataConfig.NumberOfItemsPerPage);

        string search = searchString?.Trim() ?? string.Empty;

        // Запрос без отслеживания изменений
        var query = pageInfoContext.PagesInfoNoTracking
            .AsNoTracking()
            .PageSearchQuery(search);

        // Количество записей после фильтрации
        int totalItems = await query.CountAsync(cancellationToken);

        // Количество страниц
        int totalPages = Math.Max(
            1,
            (int)Math.Ceiling((double)totalItems / pageSize));

        // Корректируем номер страницы
        pageNumber = Math.Clamp(pageNumber, 1, totalPages);

        // Сортировка и постраничная выборка в SQL Server
        var sortedQuery = query
            .OrderBy(pageInfo => pageInfo.SortOfPage)
            .ThenBy(pageInfo => pageInfo.PageInfoModelId)
            .Skip((pageNumber - 1) * pageSize)
            .Take(pageSize);

        PageInfoModel[] pages;

        if (pageCard)
        {
            pages = await sortedQuery
                .Include(pageInfo => pageInfo.ImageFileModel)
                .ToArrayAsync(cancellationToken);
        }
        else
        {
            pages = await sortedQuery
                .ToArrayAsync(cancellationToken);
        }

        ItemsListViewModel model = new()
        {
            AllSitePages = pages,
            TotalItems = totalItems,
            ItemsPerPage = pageSize,
            CurrentPage = pageNumber,
            SearchString = search,
            PageCard = pageCard
        };

        return View(
            pageCard ? "PageCardList" : "Index",
            model);
    }

    #endregion

    #region Информация о странице сайта

    public async Task<IActionResult> DetailsPage(Guid? pageId)
    {
        if (pageId.HasValue)
        {
            #region Инициализация экземпляра страницы

            var pageItem = await pageInfoContext.PagesInfoBaseNoTracking
                .Include(image => image.ImageFileModel)
                .Include(text => text.TextInfo)
                .Include(movie => movie.MovieFile)
                .Include(film => film.FilmFileModel).ThenInclude(filmImage => filmImage != null ? filmImage.FilmImage : null)
                .Include(film => film.FilmFileModel).ThenInclude(filmPoster => filmPoster != null ? filmPoster.FilmPoster : null)
                .Include(iconType => iconType.IconType).ThenInclude(icon => icon.IconList)
                .Include(page => page.ImagePageHeading)
                .FirstOrDefaultAsync(p => p.PageInfoModelId == pageId);

            if (pageItem is null)
            {
                return RedirectToAction(nameof(Index));
            }

            #endregion

            #region Текстовый файл для страницы

            List<string> textReadWarnings = [];

            if (pageItem.TextInfo != null)
            {
                var textItem = pageItem.TextInfo;

                async Task<string> ReadPageTextAsync(string? fileName, string fileType)
                {
                    if (string.IsNullOrWhiteSpace(fileName))
                    {
                        textReadWarnings.Add($"Не задано имя файла {fileType}.");
                        return string.Empty;
                    }

                    try
                    {
                        // В БД могут встречаться разделители путей Windows и Linux.
                        static string NormalizeSeparators(string value) =>
                            value.Replace('\\', Path.DirectorySeparatorChar)
                                .Replace('/', Path.DirectorySeparatorChar);

                        var textsRoot = Path.GetFullPath(Path.Combine(
                            rootPath,
                            NormalizeSeparators(DataConfig.TextsFolderPath).TrimStart(Path.DirectorySeparatorChar)));
                        var folder = NormalizeSeparators(textItem.FolderForText ?? string.Empty)
                            .TrimStart(Path.DirectorySeparatorChar);
                        var filePath = Path.GetFullPath(Path.Combine(textsRoot, folder, NormalizeSeparators(fileName)));

                        var relativePath = Path.GetRelativePath(textsRoot, filePath);
                        if (Path.IsPathRooted(relativePath) ||
                            relativePath == ".." ||
                            relativePath.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) ||
                            relativePath.StartsWith(".." + Path.AltDirectorySeparatorChar, StringComparison.Ordinal))
                        {
                            textReadWarnings.Add($"Путь к файлу {fileType} выходит за пределы папки текстов.");
                            return string.Empty;
                        }

                        if (!System.IO.File.Exists(filePath))
                        {
                            textReadWarnings.Add($"Файл {fileType} отсутствует или недоступен на диске.");
                            return string.Empty;
                        }

                        return await System.IO.File.ReadAllTextAsync(filePath, HttpContext.RequestAborted);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
                    {
                        textReadWarnings.Add($"Не удалось прочитать файл {fileType}.");
                        return string.Empty;
                    }
                }

                pageItem.ClearText = textItem.ClearText
                                        ?? await ReadPageTextAsync(textItem.TxtFileName, "TXT");

                pageItem.HtmlText = textItem.HtmlText
                                        ?? await ReadPageTextAsync(textItem.HtmlFileName, "HTML");
            }

            ViewData["TextReadWarnings"] = textReadWarnings;

            #endregion

            #region Обратные ссылки на текущую страницу по GUID (1 и 2)

            // Один SQL-запрос вместо двух; обе коллекции остаются независимыми.
            string currentPageGuid = pageItem.PageInfoModelId.ToString().ToLowerInvariant();

#pragma warning disable CA1862
            PageInfoModel[] referringPages = await pageInfoContext.PagesInfoNoTracking
                .Where(p => (p.RefPages != null && p.RefPages.ToLower().Contains(currentPageGuid))
                         || (p.RefPages2 != null && p.RefPages2.ToLower().Contains(currentPageGuid)))
                .ToArrayAsync();
#pragma warning restore CA1862

            pageItem.LinksFromPagesByGuid = [.. referringPages
                .Where(p => ParsePageReferenceIds(p.RefPages).Contains(pageItem.PageInfoModelId))
                .DistinctBy(p => p.PageInfoModelId)
                .OrderBy(p => p.SortOfPage)];

            pageItem.LinksFromPagesByGuid2 = [.. referringPages
                .Where(p => ParsePageReferenceIds(p.RefPages2).Contains(pageItem.PageInfoModelId))
                .DistinctBy(p => p.PageInfoModelId)
                .OrderBy(p => p.SortOfPage)];

            #endregion

            #region Ссылки на текущую страницу по фильтру PageFilter

            pageItem.DictionaryOfOutPages = [];

            if (!string.IsNullOrEmpty(pageItem.PageFilter))
            {
                string[] pageFilters = [.. pageItem.PageFilter
                    .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Distinct(StringComparer.OrdinalIgnoreCase)];

                if (pageFilters.Length > 0)
                {
                    List<PageInfoModel> matchingPages = await FilterPagesByAnyValue(
                            pageInfoContext.PagesInfoNoTracking,
                            nameof(PageInfoModel.PageFilterOut),
                            pageFilters)
                        .ToListAsync();

                    foreach (string filter in pageFilters)
                    {
                        List<PageInfoModel> pages = matchingPages
                            .Where(p => p.PageFilterOut != null &&
                                p.PageFilterOut.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                                    .Contains(filter, StringComparer.OrdinalIgnoreCase))
                            .Distinct()
                            .OrderBy(p => p.SortOfPage)
                            .ToList();

                        if (pages.Count > 0)
                        {
                            pageItem.DictionaryOfOutPages[filter] = pages;
                        }
                    }
                }
            }

            #endregion

            #region Ссылки на страницы сайта по GUID1 и GUID2

            // Сохраняем две независимые коллекции, но получаем страницы одним SQL-запросом.
            Guid[] refPageIds1 = ParsePageReferenceIds(pageItem.RefPages);
            Guid[] refPageIds2 = ParsePageReferenceIds(pageItem.RefPages2);
            Guid[] allRefPageIds = [.. refPageIds1.Concat(refPageIds2).Distinct()];

            pageItem.LinksToPagesByGuid = [];
            pageItem.LinksToPagesByGuid2 = [];

            if (allRefPageIds.Length > 0)
            {
                var linkedPages = await pageInfoContext.PagesInfoNoTracking
                    .Where(p => allRefPageIds.Contains(p.PageInfoModelId))
                    .ToListAsync();

                var linkedPagesById = linkedPages.ToDictionary(p => p.PageInfoModelId);

                pageItem.LinksToPagesByGuid = [.. refPageIds1
                    .Where(linkedPagesById.ContainsKey)
                    .Select(id => linkedPagesById[id])
                    .Distinct()
                    .OrderBy(p => p.PageCardText)];

                pageItem.LinksToPagesByGuid2 = [.. refPageIds2
                    .Where(linkedPagesById.ContainsKey)
                    .Select(id => linkedPagesById[id])
                    .Distinct()
                    .OrderBy(p => p.PageCardText)];
            }

            #endregion

            #region Ссылки на страницы сайта по фильтрам (PageFilterOut)

            pageItem.DictionaryOfLinksByPageFilterOut = [];

            if (!string.IsNullOrEmpty(pageItem.PageFilterOut))
            {
                string[] pageFiltersOut = [.. pageItem.PageFilterOut
                    .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Distinct(StringComparer.OrdinalIgnoreCase)];

                if (pageFiltersOut.Length > 0)
                {
                    List<PageInfoModel> matchingPages = await FilterPagesByAnyValue(
                            pageInfoContext.PagesInfoNoTracking,
                            nameof(PageInfoModel.PageFilter),
                            pageFiltersOut)
                        .ToListAsync();

                    foreach (string filter in pageFiltersOut)
                    {
                        List<PageInfoModel> pages = matchingPages
                            .Where(p => p.PageFilter != null &&
                                p.PageFilter.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                                    .Contains(filter, StringComparer.OrdinalIgnoreCase))
                            .Distinct()
                            .OrderBy(p => p.SortOfPage)
                            .ToList();

                        if (pages.Count > 0)
                        {
                            pageItem.DictionaryOfLinksByPageFilterOut[filter] = pages;
                        }
                    }
                }
            }

            #endregion

            #region Словарь списков фильмов (films) по текстовому фильтрам

            if (!string.IsNullOrEmpty(pageItem.VideoFilterOut) && pageItem.VideoLinks == true)
            {
                string[] videoFilterOut = pageItem.VideoFilterOut.Split(
                    ',',
                    StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray();

                foreach (string filter in videoFilterOut)
                {
                    var listOfFilm = await filmContext.FilmFiles
                        .Where(film => film.SearchFilterForFilm != null
                                    && film.SearchFilterForFilm.Contains(filter))
                        .ToListAsync();

                    var exactFilms = listOfFilm
                        .Where(film => film.SearchFilterForFilm != null &&
                            film.SearchFilterForFilm.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                                .Contains(filter, StringComparer.OrdinalIgnoreCase))
                        .DistinctBy(film => film.FilmFileModelId)
                        .OrderBy(film => film.FilmDatePublished)
                        .ToList();
                    if (exactFilms.Count > 0)
                    {
                        pageItem.DictionaryOfFilms[filter] = [.. exactFilms];
                    }
                }
            }

            #endregion

            #region  Ссылки на видео (movie) сайта по текстовому фильтру (VideoFilterOut)

            pageItem.DictionaryOfLinksByVideoFilterOut = [];

            if (!string.IsNullOrEmpty(pageItem.VideoFilterOut))
            {
                string[] videoFilterOut = pageItem.VideoFilterOut.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

                if (videoFilterOut.Length > 0)
                {
                    for (int i = 0; i < videoFilterOut.Length; i++)
                    {
                        if (await movieContext.MovieFiles.Where(p => p.SearchFilter != null && p.SearchFilter.Contains(videoFilterOut[i] + ',') && p.MovieInMainList == true).AnyAsync())
                        {
                            VideoLinksViewModel videoLinksViewModel = new()
                            {
                                HeadTitleForVideoLinks = videoFilterOut[i],
                                IsImage = false,
                                IconType = "webicon300AI",
                                SearchFilter = videoFilterOut[i],
                                MovieInMainList = true,
                                IsPartsMoreOne = true
                            };

                            pageItem.DictionaryOfLinksByVideoFilterOut[videoFilterOut[i].Trim()] = videoLinksViewModel;
                        }
                    }
                }
            }

            #endregion

            #region Группы картинок по фильтрам (PhotoFilterOut)

            pageItem.DictionaryOfLinksByFotoFilterOut = [];

            if (!string.IsNullOrWhiteSpace(pageItem.PhotoFilterOut))
            {
                string[] pictureFiltersOut = pageItem.PhotoFilterOut.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

                if (pictureFiltersOut.Length > 0)
                {
                    for (int i = 0; i < pictureFiltersOut.Length; i++)
                    {
                        if (await imageContext.ImageFiles.Where(img => img.SearchFilter != null && img.SearchFilter.Contains(pictureFiltersOut[i].Trim())).AnyAsync())
                        {
                            pageItem.DictionaryOfLinksByFotoFilterOut[pictureFiltersOut[i].Trim()] = new();

                            // TODO Сформировать ImageListViewModel для передачи в DetailsPage
                        }
                    }
                }
            }

            #endregion

            #region Кадры слева и справа от текста

            // Одна функция распределения кадров; один кадр по-прежнему показывается с обеих сторон.
            void SetFrames(ImageFileModel[] images)
            {
                var shuffled = images.Length > 1 ? images.Shuffle().ToArray() : images;
                pageItem.FramesAroundMainContent = new FramesAroundMainContentModel
                {
                    FramesOnTheLeft = shuffled.Length > 1
                        ? [.. shuffled.Take(shuffled.Length / 2)]
                        : [.. shuffled],
                    FramesOnTheRight = shuffled.Length > 1
                        ? [.. shuffled.Skip(shuffled.Length / 2)]
                        : [.. shuffled]
                };
            }

            var audioForPage = pageItem.AudioInfoId == null
                ? null
                : await audioFileContext.AudioFiles
                    .AsNoTracking()
                    .Include(aBook => aBook.AudioBookModel)
                    .FirstOrDefaultAsync(audio => audio.AudioInfoModelId == pageItem.AudioInfoId);

            if (audioForPage != null)
            {
                var albumCaption = audioForPage.AudioBookModel?.BookForAudioBook?.CaptionOfText;

                if (!string.IsNullOrWhiteSpace(albumCaption))
                {
                    var albumFilter = albumCaption.Replace(' ', '-') + "#album#";
                    var listOfPictures = await imageContext.ImageFiles
                        .AsNoTracking()
                        .Where(img => img.SearchFilter != null && img.SearchFilter.Contains(albumFilter))
                        .ToArrayAsync();

                    SetFrames(listOfPictures);
                }
                else
                {
                    SetFrames([]);
                }
            }

            if (string.Equals(pageItem.OgType, "book", StringComparison.OrdinalIgnoreCase))
            {
                var query = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(pageItem.RoutData ?? string.Empty);

                // Сохраняем прежний приоритет: bookcaption может заменить кадры, найденные по bookid.
                string? bookFilter = null;

                if (query.TryGetValue("bookid", out var bookIdValues) &&
                    Guid.TryParse(bookIdValues.LastOrDefault(), out var bookGuid))
                {
                    var bookForPage = await bookAndArticleContext.BooksAndArticles
                        .AsNoTracking()
                        .FirstOrDefaultAsync(book => book.BooksAndArticlesModelId == bookGuid);

                    bookFilter = bookForPage?.CaptionOfText;
                }

                if (query.TryGetValue("bookcaption", out var captionValues) &&
                    !string.IsNullOrWhiteSpace(captionValues.LastOrDefault()))
                {
                    bookFilter = captionValues.LastOrDefault();
                }

                if (!string.IsNullOrWhiteSpace(bookFilter))
                {
                    var normalizedFilter = bookFilter.ToLowerInvariant();

                    var imageItems = await imageContext.ImageFiles
                        .AsNoTracking()
                        .Where(img => img.SearchFilter != null &&
                                      img.SearchFilter.ToLower().Contains(normalizedFilter))
                        .ToArrayAsync();

                    SetFrames(imageItems);
                }
            }

            #endregion

            return View(pageItem);
        }
        else
        {
            return RedirectToAction(nameof(Index));
        }
    }

    #endregion

    #region Добавить страницу

    [HttpGet]
    public ViewResult AddPage()
    {
        PageInfoModel newPage = new();

        #region ViewData

        // Список фильмов
        ViewData["FilmFiles"] = new SelectList(filmContext.FilmFiles.OrderBy(filmFile => filmFile.FilmCaption), "FilmFileModelId", "FilmCaption");

        // Список картинок сайта
        ViewData["ImageFIles"] = new SelectList(imageContext.ImageFiles.OrderBy(orderImage => orderImage.ImageCaption), "ImageFileModelId", "ImageCaption");

        // Список картинок для фона (фотопленка)
        ViewData["BackgroundImages"] = new SelectList(backgroundContext.BackgroundFiles.OrderBy(orderBackgroundImage => orderBackgroundImage.WebLeftBackground), "BackgroundFileModelId", "WebLeftBackground");

        // Список текстовых файлов
        ViewData["Texts"] = new SelectList(textFileContext.Texts.OrderBy(orderText => orderText.TxtFileName), "TextInfoModelId", "TxtFileName");

        // Список аудиофайлов
        ViewData["AudioFiles"] = new SelectList(audioFileContext.AudioFiles.OrderBy(audioFile => audioFile.CaptionOfTextInAudioFile), "AudioInfoModelId", "CaptionOfTextInAudioFile");

        // Список типов иконок
        ViewData["IconTypes"] = new SelectList(iconTypeContext.IconTypes, "IconTypeModelId", "PathToIcon");

        #endregion

        return View(newPage);
    }

    [HttpPost]
    [DisableRequestSizeLimit]
    [RequestSizeLimit(5_268_435_456)]
    [RequestFormLimits(MultipartBodyLengthLimit = 5268435456)]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> AddPage(
       [Bind(
                "PageInfoModelId," +
                "IconTypeModelId," +
                "PageAsRazorPage," +
                "FilmFileModelId," +
                "FilmFileFormFile," +
                "ImageFileModelId," +
                "ImageFileFormFile," +
                "BackgroundFileModelId," +
                "BackgroundFormFile," +
                "AudioInfoId," +
                "AudioInfoFormFile," +
                "TextInfoId," +
                "TextFileFormFile," +
                "PageCardText," +
                "SortOfPage," +
                "PageArea," +
                "Controller," +
                "Action," +
                "RoutData," +
                "PageLoc," +
                "PagePathNickName," +
                "PagePathNickName2," +
                "PagePathNickName3," +
                "PagePathNickName4," +
                "PagePathNickName5," +
                "PagePathNickName6," +
                "PageTitle," +
                "PageDescription," +
                "PageKeyWords," +
                "OgType," +
                "Manifest," +
                "PageLastmod," +
                "Changefreq," +
                "Priority," +
                "PageHeading," +
                "ImagePageHeadingFormFile," +
                "ImagePageHeadingId," +
                "PageFilter," +
                "TextOfPage," +
                "PageFilterOut," +
                "PageLinksByFilters," +
                "VideoFilterOut," +
                "VideoLinks," +
                "RefPages," +
                "PageLinks," +
                "RefPages2," +
                "PageLinks2," +
                "PhotoLinks," +
                "PhotoFilterOut"
        )]
        PageInfoDTOModel addPage)
    {
        if (ModelState.IsValid)
        {
            #region Инициализация экземпляра страницы

            PageInfoModel newPage = new();

            #endregion

            #region Добавить видео для страницы

            if (addPage.FilmFileFormFile != null)
            {
                if (await filmContext.FilmFiles.Where(filmFile => filmFile.FilmFileName == addPage.FilmFileFormFile.FileName).AnyAsync())
                {
                    var addFilm = await filmContext.FilmFiles.FirstAsync(filmFile => filmFile.FilmFileName == addPage.FilmFileFormFile.FileName);

                    newPage.FilmFileModelId = addFilm.FilmFileModelId;
                }
                else
                {
                    ModelState.AddModelError("FilmFileFormFile", $"Файла «{addPage.FilmFileFormFile.FileName}» нет в базе данных");

                    #region ViewData

                    // Список фильмов
                    ViewData["FilmFiles"] = new SelectList(filmContext.FilmFiles.OrderBy(filmFile => filmFile.FilmCaption), "FilmFileModelId", "FilmCaption");

                    // Список картинок сайта
                    ViewData["ImageFIles"] = new SelectList(imageContext.ImageFiles.OrderBy(orderImage => orderImage.ImageCaption), "ImageFileModelId", "ImageCaption");

                    // Список картинок для фона (фотопленка)
                    ViewData["BackgroundImages"] = new SelectList(backgroundContext.BackgroundFiles.OrderBy(orderBackgroundImage => orderBackgroundImage.WebLeftBackground), "BackgroundFileModelId", "WebLeftBackground");

                    // Список текстовых файлов
                    ViewData["Texts"] = new SelectList(textFileContext.Texts.OrderBy(orderText => orderText.TxtFileName), "TextInfoModelId", "TxtFileName");

                    // Список аудиофайлов
                    ViewData["AudioFiles"] = new SelectList(audioFileContext.AudioFiles.OrderBy(audioFile => audioFile.CaptionOfTextInAudioFile), "AudioInfoModelId", "CaptionOfTextInAudioFile");

                    // Список типов иконок
                    ViewData["IconTypes"] = new SelectList(iconTypeContext.IconTypes, "IconTypeModelId", "PathToIcon");

                    #endregion

                    return View(newPage);
                }
            }
            else if (addPage.FilmFileFormFile == null & addPage.FilmFileModelId != Guid.Empty)
            {
                newPage.FilmFileModelId = addPage.FilmFileModelId;
            }
            else
            {
                newPage.FilmFileModelId = null;
            }

            #endregion

            #region Title-Description-KeyWords

            if (addPage.TextFileFormFile != null)
            {
                if (addPage.TextFileFormFile.FileName.Contains("sledstvie-prodoljaetsya-", StringComparison.InvariantCultureIgnoreCase))
                {
                    newPage.PageTitle = "Николай Модестов «Следствие продолжается» страница " + (addPage.SortOfPage - 1).ToString();

                    newPage.PageDescription = newPage.PageTitle + ".";

                    newPage.PageKeyWords = "Следствие продолжается, Николай Модестов, криминал, 90-е годы,";
                }
            }
            else
            {
                // Исключаем дублирование заголовков страниц
                if (await pageInfoContext.PagesInfoNoTracking.Where(page => page.PageTitle == addPage.PageTitle.Trim()).AnyAsync())
                {
                    ModelState.AddModelError("PageTitle", $"Заголовок страницы «{addPage.PageTitle}» уже существует.");

                    #region ViewData

                    // Список картинок сайта
                    ViewData["ImageFIles"] = new SelectList(imageContext.ImageFiles.OrderBy(orderImage => orderImage.ImageCaption), "ImageFileModelId", "ImageCaption");

                    // Список картинок для фона (фотопленка)
                    ViewData["BackgroundImages"] = new SelectList(backgroundContext.BackgroundFiles.OrderBy(orderBackgroundImage => orderBackgroundImage.WebLeftBackground), "BackgroundFileModelId", "WebLeftBackground");

                    // Список текстовых файлов
                    ViewData["Texts"] = new SelectList(textFileContext.Texts.OrderBy(orderText => orderText.TxtFileName), "TextInfoModelId", "TxtFileName");

                    // Список аудиофайлов
                    ViewData["AudioFiles"] = new SelectList(audioFileContext.AudioFiles.OrderBy(audioFile => audioFile.CaptionOfTextInAudioFile), "AudioInfoModelId", "CaptionOfTextInAudioFile");

                    // Список типов иконок
                    ViewData["IconTypes"] = new SelectList(iconTypeContext.IconTypes, "IconTypeModelId", "PathToIcon");

                    #endregion

                    return View(newPage);
                }

                newPage.PageTitle = addPage.PageTitle.Trim();
                newPage.PageDescription = addPage.PageDescription.Trim();
                newPage.PageKeyWords = addPage.PageKeyWords.Trim();
            }

            #endregion

            #region OgType

            if (addPage.FilmFileModelId != null)
            {
                newPage.OgType = "movie";
            }
            else
            {
                newPage.OgType = addPage.OgType.Trim();
            }

            if (addPage.TextFileFormFile != null && addPage.TextFileFormFile.FileName.Contains("sledstvie-prodoljaetsya-", StringComparison.InvariantCultureIgnoreCase))
            {
                newPage.OgType = "book";
            }

            #endregion

            #region Иконка страницы

            newPage.IconTypeModelId = addPage.IconTypeModelId;

            if (addPage.TextFileFormFile != null && addPage.TextFileFormFile.FileName.Contains("sledstvie-prodoljaetsya-", StringComparison.InvariantCultureIgnoreCase))
            {
                newPage.IconTypeModelId = new("56502785-C13D-4AFA-8E47-08DE7D26AC08");
            }

            #endregion

            #region MVC или RazorPage

            newPage.PageAsRazorPage = addPage.PageAsRazorPage;

            #endregion

            #region Индекс сортировки страницы

            newPage.SortOfPage = addPage.SortOfPage;

            #endregion

            #region Текст карточки страницы

            if (addPage.TextFileFormFile != null)
            {
                if (addPage.TextFileFormFile.FileName.Contains("sledstvie-prodoljaetsya-", StringComparison.InvariantCultureIgnoreCase))
                {
                    newPage.PageCardText = "СТРАНИЦА " + (newPage.SortOfPage - 1).ToString();
                }
            }
            else
            {
                newPage.PageCardText = addPage.PageCardText.Trim().ToUpper();
            }

            #endregion

            #region Добавить ссылку на текстовый файл

            if (addPage.TextInfoId != Guid.Empty & addPage.TextFileFormFile == null)
            {
                newPage.TextInfoId = addPage.TextInfoId;
            }
            else if (addPage.TextInfoId == Guid.Empty & addPage.TextFileFormFile == null)
            {
                newPage.TextInfoId = null;
            }
            else
            {
                if (addPage.TextFileFormFile != null)
                {
                    if (!(addPage.TextFileFormFile.FileName.EndsWith(".html") || addPage.TextFileFormFile.FileName.EndsWith(".txt")))
                    {
                        ModelState.AddModelError("TextFileFormFile", $"Выбран некорректный файл «{addPage.TextFileFormFile.FileName}»");

                        #region ViewData

                        // Список фильмов
                        ViewData["FilmFiles"] = new SelectList(filmContext.FilmFiles.OrderBy(filmFile => filmFile.FilmCaption), "FilmFileModelId", "FilmCaption");

                        // Список картинок сайта
                        ViewData["ImageFIles"] = new SelectList(imageContext.ImageFiles.OrderBy(orderImage => orderImage.ImageCaption), "ImageFileModelId", "ImageCaption");

                        // Список картинок для фона (фотопленка)
                        ViewData["BackgroundImages"] = new SelectList(backgroundContext.BackgroundFiles.OrderBy(orderBackgroundImage => orderBackgroundImage.WebLeftBackground), "BackgroundFileModelId", "WebLeftBackground");

                        // Список текстовых файлов
                        ViewData["Texts"] = new SelectList(textFileContext.Texts.OrderBy(orderText => orderText.TxtFileName), "TextInfoModelId", "TxtFileName");

                        // Список аудиофайлов
                        ViewData["AudioFiles"] = new SelectList(audioFileContext.AudioFiles.OrderBy(audioFile => audioFile.CaptionOfTextInAudioFile), "AudioInfoModelId", "CaptionOfTextInAudioFile");

                        // Список типов иконок
                        ViewData["IconTypes"] = new SelectList(iconTypeContext.IconTypes, "IconTypeModelId", "PathToIcon");

                        #endregion

                        return View(newPage);
                    }

                    if (await textFileContext.Texts.Where(textFile => textFile.HtmlFileName == addPage.TextFileFormFile.FileName
                                                                        || textFile.TxtFileName == addPage.TextFileFormFile.FileName).AnyAsync())
                    {
                        var newTextFile = await textFileContext.Texts.FirstAsync(textFile => textFile.HtmlFileName == addPage.TextFileFormFile.FileName
                                                                                                        || textFile.TxtFileName == addPage.TextFileFormFile.FileName);

                        newPage.TextInfoId = newTextFile.TextInfoModelId;
                    }
                    else
                    {
                        ModelState.AddModelError("TextFileFormFile", $"Добавьте текстовый файл «{addPage.TextFileFormFile.FileName}» в базу данных");

                        #region ViewData

                        // Список фильмов
                        ViewData["FilmFiles"] = new SelectList(filmContext.FilmFiles.OrderBy(filmFile => filmFile.FilmCaption), "FilmFileModelId", "FilmCaption");

                        // Список картинок сайта
                        ViewData["ImageFIles"] = new SelectList(imageContext.ImageFiles.OrderBy(orderImage => orderImage.ImageCaption), "ImageFileModelId", "ImageCaption");

                        // Список картинок для фона (фотопленка)
                        ViewData["BackgroundImages"] = new SelectList(backgroundContext.BackgroundFiles.OrderBy(orderBackgroundImage => orderBackgroundImage.WebLeftBackground), "BackgroundFileModelId", "WebLeftBackground");

                        // Список текстовых файлов
                        ViewData["Texts"] = new SelectList(textFileContext.Texts.OrderBy(orderText => orderText.TxtFileName), "TextInfoModelId", "TxtFileName");

                        // Список аудиофайлов
                        ViewData["AudioFiles"] = new SelectList(audioFileContext.AudioFiles.OrderBy(audioFile => audioFile.CaptionOfTextInAudioFile), "AudioInfoModelId", "CaptionOfTextInAudioFile");

                        // Список типов иконок
                        ViewData["IconTypes"] = new SelectList(iconTypeContext.IconTypes, "IconTypeModelId", "PathToIcon");

                        #endregion

                        return View(newPage);
                    }
                }
                else
                {
                    newPage.TextInfoId = null;
                }
            }

            #endregion

            #region Добавить картинку для страницы

            if (addPage.TextFileFormFile != null)
            {
                if (addPage.TextFileFormFile.FileName.Contains("sledstvie-prodoljaetsya-", StringComparison.InvariantCultureIgnoreCase))
                {
                    newPage.ImageFileModelId = new("c131c3fa-5d0b-4424-7e33-08de5b2ee0af");
                }
            }
            else if (addPage.ImageFileModelId != Guid.Empty)
            {
                newPage.ImageFileModelId = addPage.ImageFileModelId;
            }
            else
            {
                if (addPage.ImageFileFormFile != null)
                {
                    var imageGuid = await imageContext.GetImageGuidByFileNameAsync(addPage.ImageFileFormFile.FileName);

                    if (imageGuid != Guid.Empty)
                    {

                        newPage.ImageFileModelId = imageGuid;
                    }
                    else
                    {
                        ModelState.AddModelError("ImageFileFormFile", $"Добавьте картинку «{addPage.ImageFileFormFile.FileName}» в базу данных");

                        #region ViewData

                        // Список картинок сайта
                        ViewData["ImageFIles"] = new SelectList(imageContext.ImageFiles.OrderBy(orderImage => orderImage.ImageCaption), "ImageFileModelId", "ImageCaption");

                        // Список картинок для фона (фотопленка)
                        ViewData["BackgroundImages"] = new SelectList(backgroundContext.BackgroundFiles.OrderBy(orderBackgroundImage => orderBackgroundImage.WebLeftBackground), "BackgroundFileModelId", "WebLeftBackground");

                        // Список текстовых файлов
                        ViewData["Texts"] = new SelectList(textFileContext.Texts.OrderBy(orderText => orderText.TxtFileName), "TextInfoModelId", "TxtFileName");

                        // Список аудиофайлов
                        ViewData["AudioFiles"] = new SelectList(audioFileContext.AudioFiles.OrderBy(audioFile => audioFile.CaptionOfTextInAudioFile), "AudioInfoModelId", "CaptionOfTextInAudioFile");

                        // Список типов иконок
                        ViewData["IconTypes"] = new SelectList(iconTypeContext.IconTypes, "IconTypeModelId", "PathToIcon");

                        #endregion

                        return View(newPage);
                    }
                }
                else
                {
                    ModelState.AddModelError("ImageFileFormFile", $"Выберите файл картинки");

                    #region ViewData

                    // Список фильмов
                    ViewData["FilmFiles"] = new SelectList(filmContext.FilmFiles.OrderBy(filmFile => filmFile.FilmCaption), "FilmFileModelId", "FilmCaption");

                    // Список картинок сайта
                    ViewData["ImageFIles"] = new SelectList(imageContext.ImageFiles.OrderBy(orderImage => orderImage.ImageCaption), "ImageFileModelId", "ImageCaption");

                    // Список картинок для фона (фотопленка)
                    ViewData["BackgroundImages"] = new SelectList(backgroundContext.BackgroundFiles.OrderBy(orderBackgroundImage => orderBackgroundImage.WebLeftBackground), "BackgroundFileModelId", "WebLeftBackground");

                    // Список текстовых файлов
                    ViewData["Texts"] = new SelectList(textFileContext.Texts.OrderBy(orderText => orderText.TxtFileName), "TextInfoModelId", "TxtFileName");

                    // Список аудиофайлов
                    ViewData["AudioFiles"] = new SelectList(audioFileContext.AudioFiles.OrderBy(audioFile => audioFile.CaptionOfTextInAudioFile), "AudioInfoModelId", "CaptionOfTextInAudioFile");

                    // Список типов иконок
                    ViewData["IconTypes"] = new SelectList(iconTypeContext.IconTypes, "IconTypeModelId", "PathToIcon");

                    #endregion

                    return View(newPage);
                }
            }

            #endregion

            #region Добавить фон для страницы

            if (addPage.TextFileFormFile != null)
            {
                if (addPage.TextFileFormFile.FileName.Contains("sledstvie-prodoljaetsya-", StringComparison.InvariantCultureIgnoreCase))
                {
                    newPage.BackgroundFileModelId = new("9DCC0265-DF8B-4678-A66B-7006EA116E5A");
                }
            }
            else if (addPage.BackgroundFileModelId != Guid.Empty)
            {
                newPage.BackgroundFileModelId = addPage.BackgroundFileModelId;
            }
            else
            {
                if (addPage.BackgroundFormFile != null)
                {
                    if (!(addPage.BackgroundFormFile.FileName.EndsWith(".webp") || addPage.BackgroundFormFile.FileName.EndsWith(".png")))
                    {
                        ModelState.AddModelError("BackgroundFormFile", $"Выбран некорректный файл «{addPage.BackgroundFormFile.FileName}»");

                        #region ViewData

                        // Список картинок сайта
                        ViewData["ImageFIles"] = new SelectList(imageContext.ImageFiles.OrderBy(orderImage => orderImage.ImageCaption), "ImageFileModelId", "ImageCaption");

                        // Список картинок для фона (фотопленка)
                        ViewData["BackgroundImages"] = new SelectList(backgroundContext.BackgroundFiles.OrderBy(orderBackgroundImage => orderBackgroundImage.WebLeftBackground), "BackgroundFileModelId", "WebLeftBackground");

                        // Список текстовых файлов
                        ViewData["Texts"] = new SelectList(textFileContext.Texts.OrderBy(orderText => orderText.TxtFileName), "TextInfoModelId", "TxtFileName");

                        // Список аудиофайлов
                        ViewData["AudioFiles"] = new SelectList(audioFileContext.AudioFiles.OrderBy(audioFile => audioFile.CaptionOfTextInAudioFile), "AudioInfoModelId", "CaptionOfTextInAudioFile");

                        // Список типов иконок
                        ViewData["IconTypes"] = new SelectList(iconTypeContext.IconTypes, "IconTypeModelId", "PathToIcon");

                        #endregion

                        return View(newPage);
                    }

                    if (await backgroundContext.BackgroundFiles.Where(bk => bk.WebLeftBackground == addPage.BackgroundFormFile.FileName).AnyAsync())
                    {
                        var newBackground = await backgroundContext.BackgroundFiles.FirstAsync(bk => bk.WebLeftBackground == addPage.BackgroundFormFile.FileName);

                        newPage.BackgroundFileModelId = newBackground.BackgroundFileModelId;
                    }
                    else if (await backgroundContext.BackgroundFiles.Where(bk => bk.WebRightBackground == addPage.BackgroundFormFile.FileName).AnyAsync())
                    {
                        var newBackground = await backgroundContext.BackgroundFiles.FirstAsync(bk => bk.WebRightBackground == addPage.BackgroundFormFile.FileName);

                        newPage.BackgroundFileModelId = newBackground.BackgroundFileModelId;
                    }
                    else if (await backgroundContext.BackgroundFiles.Where(bk => bk.LeftBackground == addPage.BackgroundFormFile.FileName).AnyAsync())
                    {
                        var newBackground = await backgroundContext.BackgroundFiles.FirstAsync(bk => bk.LeftBackground == addPage.BackgroundFormFile.FileName);

                        newPage.BackgroundFileModelId = newBackground.BackgroundFileModelId;
                    }
                    else if (await backgroundContext.BackgroundFiles.Where(bk => bk.RightBackground == addPage.BackgroundFormFile.FileName).AnyAsync())
                    {
                        var newBackground = await backgroundContext.BackgroundFiles.FirstAsync(bk => bk.RightBackground == addPage.BackgroundFormFile.FileName);

                        newPage.BackgroundFileModelId = newBackground.BackgroundFileModelId;
                    }
                    else
                    {
                        ModelState.AddModelError("BackgroundFormFile", $"Добавьте фон «{addPage.BackgroundFormFile.FileName}» в базу данных");

                        #region ViewData

                        // Список картинок сайта
                        ViewData["ImageFIles"] = new SelectList(imageContext.ImageFiles.OrderBy(orderImage => orderImage.ImageCaption), "ImageFileModelId", "ImageCaption");

                        // Список картинок для фона (фотопленка)
                        ViewData["BackgroundImages"] = new SelectList(backgroundContext.BackgroundFiles.OrderBy(orderBackgroundImage => orderBackgroundImage.WebLeftBackground), "BackgroundFileModelId", "WebLeftBackground");

                        // Список текстовых файлов
                        ViewData["Texts"] = new SelectList(textFileContext.Texts.OrderBy(orderText => orderText.TxtFileName), "TextInfoModelId", "TxtFileName");

                        // Список аудиофайлов
                        ViewData["AudioFiles"] = new SelectList(audioFileContext.AudioFiles.OrderBy(audioFile => audioFile.CaptionOfTextInAudioFile), "AudioInfoModelId", "CaptionOfTextInAudioFile");

                        // Список типов иконок
                        ViewData["IconTypes"] = new SelectList(iconTypeContext.IconTypes, "IconTypeModelId", "PathToIcon");

                        #endregion

                        return View(newPage);
                    }
                }
                else
                {
                    ModelState.AddModelError("BackgroundFormFile", "Выберите файл фона");

                    ModelState.AddModelError("BackgroundFileModelId", "Выберите фон");

                    #region ViewData

                    // Список картинок сайта
                    ViewData["ImageFIles"] = new SelectList(imageContext.ImageFiles.OrderBy(orderImage => orderImage.ImageCaption), "ImageFileModelId", "ImageCaption");

                    // Список картинок для фона (фотопленка)
                    ViewData["BackgroundImages"] = new SelectList(backgroundContext.BackgroundFiles.OrderBy(orderBackgroundImage => orderBackgroundImage.WebLeftBackground), "BackgroundFileModelId", "WebLeftBackground");

                    // Список текстовых файлов
                    ViewData["Texts"] = new SelectList(textFileContext.Texts.OrderBy(orderText => orderText.TxtFileName), "TextInfoModelId", "TxtFileName");

                    // Список аудиофайлов
                    ViewData["AudioFiles"] = new SelectList(audioFileContext.AudioFiles.OrderBy(audioFile => audioFile.CaptionOfTextInAudioFile), "AudioInfoModelId", "CaptionOfTextInAudioFile");

                    // Список типов иконок
                    ViewData["IconTypes"] = new SelectList(iconTypeContext.IconTypes, "IconTypeModelId", "PathToIcon");

                    #endregion

                    return View(newPage);
                }
            }

            #endregion

            #region Добавить аудиофайл

            if (addPage.AudioInfoId != Guid.Empty)
            {
                newPage.AudioInfoId = addPage.AudioInfoId;
            }
            else
            {
                if (addPage.AudioInfoFormFile != null)
                {
                    if (!addPage.AudioInfoFormFile.FileName.EndsWith(".mp3"))
                    {
                        ModelState.AddModelError("AudioInfoFormFile", $"Выбран некорректный файл «{addPage.AudioInfoFormFile.FileName}»");

                        #region ViewData

                        // Список картинок сайта
                        ViewData["ImageFIles"] = new SelectList(imageContext.ImageFiles.OrderBy(orderImage => orderImage.ImageCaption), "ImageFileModelId", "ImageCaption");

                        // Список картинок для фона (фотопленка)
                        ViewData["BackgroundImages"] = new SelectList(backgroundContext.BackgroundFiles.OrderBy(orderBackgroundImage => orderBackgroundImage.WebLeftBackground), "BackgroundFileModelId", "WebLeftBackground");

                        // Список текстовых файлов
                        ViewData["Texts"] = new SelectList(textFileContext.Texts.OrderBy(orderText => orderText.TxtFileName), "TextInfoModelId", "TxtFileName");

                        // Список аудиофайлов
                        ViewData["AudioFiles"] = new SelectList(audioFileContext.AudioFiles.OrderBy(audioFile => audioFile.CaptionOfTextInAudioFile), "AudioInfoModelId", "CaptionOfTextInAudioFile");

                        // Список типов иконок
                        ViewData["IconTypes"] = new SelectList(iconTypeContext.IconTypes, "IconTypeModelId", "PathToIcon");

                        #endregion

                        return View(newPage);
                    }

                    if (await audioFileContext.AudioFiles.Where(audioFile => audioFile.AudioFileName == addPage.AudioInfoFormFile.FileName).AnyAsync())
                    {
                        var newAudioFile = await audioFileContext.AudioFiles.FirstAsync(audioFile => audioFile.AudioFileName == addPage.AudioInfoFormFile.FileName);

                        newPage.AudioInfoId = newAudioFile.AudioInfoModelId;
                    }
                    else
                    {
                        ModelState.AddModelError("AudioInfoFormFile", $"Добавьте аудиофайл «{addPage.AudioInfoFormFile.FileName}» в базу данных");

                        #region ViewData

                        // Список картинок сайта
                        ViewData["ImageFIles"] = new SelectList(imageContext.ImageFiles.OrderBy(orderImage => orderImage.ImageCaption), "ImageFileModelId", "ImageCaption");

                        // Список картинок для фона (фотопленка)
                        ViewData["BackgroundImages"] = new SelectList(backgroundContext.BackgroundFiles.OrderBy(orderBackgroundImage => orderBackgroundImage.WebLeftBackground), "BackgroundFileModelId", "WebLeftBackground");

                        // Список текстовых файлов
                        ViewData["Texts"] = new SelectList(textFileContext.Texts.OrderBy(orderText => orderText.TxtFileName), "TextInfoModelId", "TxtFileName");

                        // Список аудиофайлов
                        ViewData["AudioFiles"] = new SelectList(audioFileContext.AudioFiles.OrderBy(audioFile => audioFile.CaptionOfTextInAudioFile), "AudioInfoModelId", "CaptionOfTextInAudioFile");

                        // Список типов иконок
                        ViewData["IconTypes"] = new SelectList(iconTypeContext.IconTypes, "IconTypeModelId", "PathToIcon");

                        #endregion

                        return View(newPage);
                    }
                }
                else
                {
                    newPage.AudioInfoId = null;
                }
            }

            #endregion

            #region Адрес

            #region Область

            if (string.IsNullOrEmpty(addPage.PageArea.Trim()) || addPage.PageArea == "Root")
            {
                newPage.PageArea = string.Empty;
            }
            else
            {
                newPage.PageArea = "/" + addPage.PageArea.Trim().Trim('/').ToLower();
            }

            #endregion

            #region Контроллер

            if (addPage.PageAsRazorPage)
            {
                newPage.Controller = string.Empty;
            }
            else
            {
                if (addPage.TextFileFormFile != null && addPage.TextFileFormFile.FileName.Contains("sledstvie-prodoljaetsya-", StringComparison.InvariantCultureIgnoreCase))
                {
                    newPage.Controller = "/books";
                }
                else
                {
                    newPage.Controller = "/" + addPage.Controller.Trim().Trim('/').ToLower();
                }
            }

            #endregion

            #region Действие

            if (addPage.PageAsRazorPage)
            {
                newPage.Action = string.Empty;
            }
            else
            {
                if (addPage.TextFileFormFile != null && addPage.TextFileFormFile.FileName.Contains("sledstvie-prodoljaetsya-", StringComparison.InvariantCultureIgnoreCase))
                {
                    newPage.Action = "/book";
                }
                else
                {
                    newPage.Action = "/" + addPage.Action.Trim().Trim('/').ToLower();
                }
            }

            #endregion

            #region Адрес без Области (для RazorPage)

            if (addPage.PageAsRazorPage)
            {
                if (string.IsNullOrWhiteSpace(addPage.PageLoc) || string.IsNullOrEmpty(addPage.PageLoc))
                {
                    ModelState.AddModelError("PageItem.PageLoc", "Введите адрес страницы без области");

                    #region ViewData

                    // Список фильмов
                    ViewData["FilmFiles"] = new SelectList(filmContext.FilmFiles.OrderBy(filmFile => filmFile.FilmCaption), "FilmFileModelId", "FilmCaption");

                    // Список картинок сайта
                    ViewData["ImageFIles"] = new SelectList(imageContext.ImageFiles.OrderBy(orderImage => orderImage.ImageCaption), "ImageFileModelId", "ImageCaption");

                    // Список картинок для фона (фотопленка)
                    ViewData["BackgroundImages"] = new SelectList(backgroundContext.BackgroundFiles.OrderBy(orderBackgroundImage => orderBackgroundImage.WebLeftBackground), "BackgroundFileModelId", "WebLeftBackground");

                    // Список текстовых файлов
                    ViewData["Texts"] = new SelectList(textFileContext.Texts.OrderBy(orderText => orderText.TxtFileName), "TextInfoModelId", "TxtFileName");

                    // Список аудиофайлов
                    ViewData["AudioFiles"] = new SelectList(audioFileContext.AudioFiles.OrderBy(audioFile => audioFile.CaptionOfTextInAudioFile), "AudioInfoModelId", "CaptionOfTextInAudioFile");

                    // Список типов иконок
                    ViewData["IconTypes"] = new SelectList(iconTypeContext.IconTypes, "IconTypeModelId", "PathToIcon");

                    #endregion

                    return View(newPage);
                }
                else if (addPage.PageLoc == "/")
                {
                    newPage.PageLoc = "/";
                }
                else
                {
                    newPage.PageLoc = "/" + addPage.PageLoc.Trim().Trim('/').TrimStart('?').ToLower();
                }
            }
            else
            {
                newPage.PageLoc = "/" + addPage.Action.Trim().ToLower();
            }

            if (addPage.TextFileFormFile != null && addPage.TextFileFormFile.FileName.Contains("sledstvie-prodoljaetsya-", StringComparison.InvariantCultureIgnoreCase))
            {
                newPage.PageLoc = "/book";
            }

            #endregion

            #region Данные (RoutData)

            if (addPage.TextFileFormFile != null && addPage.TextFileFormFile.FileName.Contains("sledstvie-prodoljaetsya-", StringComparison.InvariantCultureIgnoreCase))
            {
                newPage.RoutData = "?bookcaption=следствие-продолжается&pagenumber=" + (addPage.SortOfPage - 1).ToString();
            }
            else if (string.IsNullOrWhiteSpace(addPage.RoutData) || string.IsNullOrEmpty(addPage.RoutData))
            {
                newPage.RoutData = string.Empty;
            }
            else
            {
                newPage.RoutData = "?" + addPage.RoutData.Trim().Trim('/').TrimStart('?').ToLower();
            }

            #endregion

            #region Псевдоним страницы (1)

            if (addPage.TextFileFormFile != null && addPage.TextFileFormFile.FileName.Contains("sledstvie-prodoljaetsya-", StringComparison.InvariantCultureIgnoreCase))
            {
                newPage.PagePathNickName = "/%D0%BA%D0%BD%D0%B8%D0%B3%D0%B0/%D1%81%D0%BB%D0%B5%D0%B4%D1%81%D1%82%D0%B2%D0%B8%D0%B5-%D0%BF%D1%80%D0%BE%D0%B4%D0%BE%D0%BB%D0%B6%D0%B0%D0%B5%D1%82%D1%81%D1%8F/%D1%81%D1%82%D1%80%D0%B0%D0%BD%D0%B8%D1%86%D0%B0-" + (addPage.SortOfPage - 1).ToString();
            }
            else if (string.IsNullOrWhiteSpace(addPage.PagePathNickName) || string.IsNullOrEmpty(addPage.PagePathNickName))
            {
                newPage.PagePathNickName = string.Empty;
            }
            else if (addPage.PagePathNickName == "/")
            {
                newPage.PagePathNickName = "/";
            }
            else
            {
                newPage.PagePathNickName = "/" + addPage.PagePathNickName.Trim().Trim('/').ToLower();
            }

            #endregion

            #region Псевдоним страницы (2)

            if (string.IsNullOrWhiteSpace(addPage.PagePathNickName2) || string.IsNullOrEmpty(addPage.PagePathNickName2))
            {
                newPage.PagePathNickName2 = string.Empty;
            }
            else if (addPage.PagePathNickName2 == "/")
            {
                newPage.PagePathNickName2 = "/";
            }
            else
            {
                newPage.PagePathNickName2 = "/" + addPage.PagePathNickName2.Trim().Trim('/').ToLower();
            }

            #endregion

            #region Псевдоним страницы (3)

            if (string.IsNullOrWhiteSpace(addPage.PagePathNickName3) || string.IsNullOrEmpty(addPage.PagePathNickName3))
            {
                newPage.PagePathNickName3 = string.Empty;
            }
            else if (addPage.PagePathNickName3 == "/")
            {
                newPage.PagePathNickName3 = "/";
            }
            else
            {
                newPage.PagePathNickName3 = "/" + addPage.PagePathNickName3.Trim().Trim('/').ToLower();
            }

            #endregion

            #region Псевдоним страницы (4)

            if (string.IsNullOrWhiteSpace(addPage.PagePathNickName4) || string.IsNullOrEmpty(addPage.PagePathNickName4))
            {
                newPage.PagePathNickName4 = string.Empty;
            }
            else if (addPage.PagePathNickName4 == "/")
            {
                newPage.PagePathNickName4 = "/";
            }
            else
            {
                newPage.PagePathNickName4 = "/" + addPage.PagePathNickName4.Trim().Trim('/').ToLower();
            }

            #endregion

            #region Псевдоним страницы (5)

            if (string.IsNullOrWhiteSpace(addPage.PagePathNickName5) || string.IsNullOrEmpty(addPage.PagePathNickName5))
            {
                newPage.PagePathNickName5 = string.Empty;
            }
            else if (addPage.PagePathNickName5 == "/")
            {
                newPage.PagePathNickName5 = "/";
            }
            else
            {
                newPage.PagePathNickName5 = "/" + addPage.PagePathNickName5.Trim().Trim('/').ToLower();
            }

            #endregion

            #region Псевдоним страницы (6)

            if (string.IsNullOrWhiteSpace(addPage.PagePathNickName6) || string.IsNullOrEmpty(addPage.PagePathNickName6))
            {
                newPage.PagePathNickName6 = string.Empty;
            }
            else if (addPage.PagePathNickName6 == "/")
            {
                newPage.PagePathNickName6 = "/";
            }
            else
            {
                newPage.PagePathNickName6 = "/" + addPage.PagePathNickName6.Trim().Trim('/').ToLower();
            }

            #endregion

            #region Проверка существующих страниц

            string checkPageFullPathWithData = string.Empty;

            if (addPage.PageAsRazorPage)
            {
                checkPageFullPathWithData = newPage.PageArea + newPage.PageLoc + newPage.RoutData;

                if (await pageInfoContext.PagesInfoNoTracking.Where(p => p.PageFullPathWithData == checkPageFullPathWithData).AnyAsync())
                {
                    ModelState.AddModelError("pageItem.PageLoc", $"Страница «{addPage.PageArea + addPage.PageLoc + addPage.RoutData}» уже существует");

                    #region ViewData

                    // Список фильмов
                    ViewData["FilmFiles"] = new SelectList(filmContext.FilmFiles.OrderBy(filmFile => filmFile.FilmCaption), "FilmFileModelId", "FilmCaption");

                    // Список картинок сайта
                    ViewData["ImageFIles"] = new SelectList(imageContext.ImageFiles.OrderBy(orderImage => orderImage.ImageCaption), "ImageFileModelId", "ImageCaption");

                    // Список картинок для фона (фотопленка)
                    ViewData["BackgroundImages"] = new SelectList(backgroundContext.BackgroundFiles.OrderBy(orderBackgroundImage => orderBackgroundImage.WebLeftBackground), "BackgroundFileModelId", "WebLeftBackground");

                    // Список текстовых файлов
                    ViewData["Texts"] = new SelectList(textFileContext.Texts.OrderBy(orderText => orderText.TxtFileName), "TextInfoModelId", "TxtFileName");

                    // Список аудиофайлов
                    ViewData["AudioFiles"] = new SelectList(audioFileContext.AudioFiles.OrderBy(audioFile => audioFile.CaptionOfTextInAudioFile), "AudioInfoModelId", "CaptionOfTextInAudioFile");

                    // Список типов иконок
                    ViewData["IconTypes"] = new SelectList(iconTypeContext.IconTypes, "IconTypeModelId", "PathToIcon");

                    #endregion

                    return View(newPage);
                }
            }
            else
            {
                checkPageFullPathWithData = addPage.PageArea + addPage.Controller + addPage.Action + addPage.RoutData;

                if (await pageInfoContext.PagesInfoNoTracking.Where(p => p.PageFullPathWithData == checkPageFullPathWithData).AnyAsync())
                {
                    ModelState.AddModelError("addPage.PageLoc", $"Страница «{addPage.PageArea + addPage.Controller + addPage.Action + addPage.RoutData}» уже существует");

                    #region ViewData

                    // Список фильмов
                    ViewData["FilmFiles"] = new SelectList(filmContext.FilmFiles.OrderBy(filmFile => filmFile.FilmCaption), "FilmFileModelId", "FilmCaption");

                    // Список картинок сайта
                    ViewData["ImageFIles"] = new SelectList(imageContext.ImageFiles.OrderBy(orderImage => orderImage.ImageCaption), "ImageFileModelId", "ImageCaption");

                    // Список картинок для фона (фотопленка)
                    ViewData["BackgroundImages"] = new SelectList(backgroundContext.BackgroundFiles.OrderBy(orderBackgroundImage => orderBackgroundImage.WebLeftBackground), "BackgroundFileModelId", "WebLeftBackground");

                    // Список текстовых файлов
                    ViewData["Texts"] = new SelectList(textFileContext.Texts.OrderBy(orderText => orderText.TxtFileName), "TextInfoModelId", "TxtFileName");

                    // Список аудиофайлов
                    ViewData["AudioFiles"] = new SelectList(audioFileContext.AudioFiles.OrderBy(audioFile => audioFile.CaptionOfTextInAudioFile), "AudioInfoModelId", "CaptionOfTextInAudioFile");

                    // Список типов иконок
                    ViewData["IconTypes"] = new SelectList(iconTypeContext.IconTypes, "IconTypeModelId", "PathToIcon");

                    #endregion

                    return View(newPage);
                }
            }

            if (!string.IsNullOrEmpty(addPage.PagePathNickName) && await pageInfoContext.PagesInfoNoTracking.Where(p => p.PagePathNickName == addPage.PagePathNickName).AnyAsync())
            {
                ModelState.AddModelError("newPage.PagePathNickName", $"Страница с псевдонимом «{addPage.PagePathNickName}» уже существует");

                #region ViewData

                // Список фильмов
                ViewData["FilmFiles"] = new SelectList(filmContext.FilmFiles.OrderBy(filmFile => filmFile.FilmCaption), "FilmFileModelId", "FilmCaption");

                // Список картинок сайта
                ViewData["ImageFIles"] = new SelectList(imageContext.ImageFiles.OrderBy(orderImage => orderImage.ImageCaption), "ImageFileModelId", "ImageCaption");

                // Список картинок для фона (фотопленка)
                ViewData["BackgroundImages"] = new SelectList(backgroundContext.BackgroundFiles.OrderBy(orderBackgroundImage => orderBackgroundImage.WebLeftBackground), "BackgroundFileModelId", "WebLeftBackground");

                // Список текстовых файлов
                ViewData["Texts"] = new SelectList(textFileContext.Texts.OrderBy(orderText => orderText.TxtFileName), "TextInfoModelId", "TxtFileName");

                // Список аудиофайлов
                ViewData["AudioFiles"] = new SelectList(audioFileContext.AudioFiles.OrderBy(audioFile => audioFile.CaptionOfTextInAudioFile), "AudioInfoModelId", "CaptionOfTextInAudioFile");

                // Список типов иконок
                ViewData["IconTypes"] = new SelectList(iconTypeContext.IconTypes, "IconTypeModelId", "PathToIcon");

                #endregion

                return View(newPage);
            }

            if (!string.IsNullOrEmpty(addPage.PagePathNickName2) && await pageInfoContext.PagesInfoNoTracking.Where(p => p.PagePathNickName2 == addPage.PagePathNickName2).AnyAsync())
            {
                ModelState.AddModelError("newPage.PagePathNickName2", $"Страница с псевдонимом «{addPage.PagePathNickName2}» уже существует");

                #region ViewData

                // Список фильмов
                ViewData["FilmFiles"] = new SelectList(filmContext.FilmFiles.OrderBy(filmFile => filmFile.FilmCaption), "FilmFileModelId", "FilmCaption");

                // Список картинок сайта
                ViewData["ImageFIles"] = new SelectList(imageContext.ImageFiles.OrderBy(orderImage => orderImage.ImageCaption), "ImageFileModelId", "ImageCaption");

                // Список картинок для фона (фотопленка)
                ViewData["BackgroundImages"] = new SelectList(backgroundContext.BackgroundFiles.OrderBy(orderBackgroundImage => orderBackgroundImage.WebLeftBackground), "BackgroundFileModelId", "WebLeftBackground");

                // Список текстовых файлов
                ViewData["Texts"] = new SelectList(textFileContext.Texts.OrderBy(orderText => orderText.TxtFileName), "TextInfoModelId", "TxtFileName");

                // Список аудиофайлов
                ViewData["AudioFiles"] = new SelectList(audioFileContext.AudioFiles.OrderBy(audioFile => audioFile.CaptionOfTextInAudioFile), "AudioInfoModelId", "CaptionOfTextInAudioFile");

                // Список типов иконок
                ViewData["IconTypes"] = new SelectList(iconTypeContext.IconTypes, "IconTypeModelId", "PathToIcon");

                #endregion

                return View(newPage);
            }

            if (!string.IsNullOrEmpty(addPage.PagePathNickName3) && await pageInfoContext.PagesInfoNoTracking.Where(p => p.PagePathNickName3 == addPage.PagePathNickName3).AnyAsync())
            {
                ModelState.AddModelError("newPage.PagePathNickName3", $"Страница с псевдонимом «{addPage.PagePathNickName3}» уже существует");

                #region ViewData

                // Список фильмов
                ViewData["FilmFiles"] = new SelectList(filmContext.FilmFiles.OrderBy(filmFile => filmFile.FilmCaption), "FilmFileModelId", "FilmCaption");

                // Список картинок сайта
                ViewData["ImageFIles"] = new SelectList(imageContext.ImageFiles.OrderBy(orderImage => orderImage.ImageCaption), "ImageFileModelId", "ImageCaption");

                // Список картинок для фона (фотопленка)
                ViewData["BackgroundImages"] = new SelectList(backgroundContext.BackgroundFiles.OrderBy(orderBackgroundImage => orderBackgroundImage.WebLeftBackground), "BackgroundFileModelId", "WebLeftBackground");

                // Список текстовых файлов
                ViewData["Texts"] = new SelectList(textFileContext.Texts.OrderBy(orderText => orderText.TxtFileName), "TextInfoModelId", "TxtFileName");

                // Список аудиофайлов
                ViewData["AudioFiles"] = new SelectList(audioFileContext.AudioFiles.OrderBy(audioFile => audioFile.CaptionOfTextInAudioFile), "AudioInfoModelId", "CaptionOfTextInAudioFile");

                // Список типов иконок
                ViewData["IconTypes"] = new SelectList(iconTypeContext.IconTypes, "IconTypeModelId", "PathToIcon");

                #endregion

                return View(newPage);
            }

            if (!string.IsNullOrEmpty(addPage.PagePathNickName4) && await pageInfoContext.PagesInfoNoTracking.Where(p => p.PagePathNickName4 == addPage.PagePathNickName4).AnyAsync())
            {
                ModelState.AddModelError("newPage.PagePathNickName4", $"Страница с псевдонимом «{addPage.PagePathNickName4}» уже существует");

                #region ViewData

                // Список фильмов
                ViewData["FilmFiles"] = new SelectList(filmContext.FilmFiles.OrderBy(filmFile => filmFile.FilmCaption), "FilmFileModelId", "FilmCaption");

                // Список картинок сайта
                ViewData["ImageFIles"] = new SelectList(imageContext.ImageFiles.OrderBy(orderImage => orderImage.ImageCaption), "ImageFileModelId", "ImageCaption");

                // Список картинок для фона (фотопленка)
                ViewData["BackgroundImages"] = new SelectList(backgroundContext.BackgroundFiles.OrderBy(orderBackgroundImage => orderBackgroundImage.WebLeftBackground), "BackgroundFileModelId", "WebLeftBackground");

                // Список текстовых файлов
                ViewData["Texts"] = new SelectList(textFileContext.Texts.OrderBy(orderText => orderText.TxtFileName), "TextInfoModelId", "TxtFileName");

                // Список аудиофайлов
                ViewData["AudioFiles"] = new SelectList(audioFileContext.AudioFiles.OrderBy(audioFile => audioFile.CaptionOfTextInAudioFile), "AudioInfoModelId", "CaptionOfTextInAudioFile");

                // Список типов иконок
                ViewData["IconTypes"] = new SelectList(iconTypeContext.IconTypes, "IconTypeModelId", "PathToIcon");

                #endregion

                return View(newPage);
            }

            #endregion

            #endregion

            #region Данные для Sitemap

            newPage.PageLastmod = DateTime.Now;

            newPage.Changefreq = addPage.Changefreq.Trim();

            newPage.Priority = addPage.Priority.Trim();

            #endregion

            #region Содержание страницы (заголовок, картинка, текст)

            #region Оформление заголовка страницы

            newPage.PageHeading = addPage.PageHeading.Trim();

            #endregion

            #region Добавить картинку для  заголовка страницы

            if (addPage.ImagePageHeadingId != Guid.Empty & addPage.ImagePageHeadingFormFile == null)
            {
                newPage.ImagePageHeadingId = addPage.ImagePageHeadingId;
            }
            else
            {
                if (addPage.ImagePageHeadingFormFile != null)
                {
                    var imageGuid = await imageContext.GetImageGuidByFileNameAsync(addPage.ImagePageHeadingFormFile.FileName);

                    if (imageGuid != Guid.Empty)
                    {

                        newPage.ImagePageHeadingId = imageGuid;
                    }
                    else
                    {
                        ModelState.AddModelError("ImagePageHeadingFormFile", $"Добавьте картинку «{addPage.ImagePageHeadingFormFile.FileName}» в базу данных");

                        #region ViewData

                        // Список фильмов
                        ViewData["FilmFiles"] = new SelectList(filmContext.FilmFiles.OrderBy(filmFile => filmFile.FilmCaption), "FilmFileModelId", "FilmCaption");

                        // Список картинок сайта
                        ViewData["ImageFIles"] = new SelectList(imageContext.ImageFiles.OrderBy(orderImage => orderImage.ImageCaption), "ImageFileModelId", "ImageCaption");

                        // Список картинок для фона (фотопленка)
                        ViewData["BackgroundImages"] = new SelectList(backgroundContext.BackgroundFiles.OrderBy(orderBackgroundImage => orderBackgroundImage.WebLeftBackground), "BackgroundFileModelId", "WebLeftBackground");

                        // Список текстовых файлов
                        ViewData["Texts"] = new SelectList(textFileContext.Texts.OrderBy(orderText => orderText.TxtFileName), "TextInfoModelId", "TxtFileName");

                        // Список аудиофайлов
                        ViewData["AudioFiles"] = new SelectList(audioFileContext.AudioFiles.OrderBy(audioFile => audioFile.CaptionOfTextInAudioFile), "AudioInfoModelId", "CaptionOfTextInAudioFile");

                        // Список типов иконок
                        ViewData["IconTypes"] = new SelectList(iconTypeContext.IconTypes, "IconTypeModelId", "PathToIcon");

                        #endregion

                        return View(newPage);
                    }
                }
                else
                {
                    newPage.ImagePageHeadingId = null;
                }
            }

            #endregion

            #region Текст страницы

            newPage.TextOfPage = addPage.TextOfPage;

            #endregion

            #endregion

            #region Фильтр поиска текущей страницы

            newPage.PageFilter = addPage.PageFilter.Trim();

            #endregion

            #region Поиск связанных страниц

            newPage.PageLinksByFilters = addPage.PageLinksByFilters;

            if (addPage.PageFilterOut != null)
            {
                newPage.PageFilterOut = addPage.PageFilterOut.Trim();
            }
            else
            {
                newPage.PageFilterOut = null;
            }

            if (addPage.TextFileFormFile != null && addPage.TextFileFormFile.FileName.Contains("sledstvie-prodoljaetsya-", StringComparison.InvariantCultureIgnoreCase))
            {
                newPage.PageFilterOut = "Книги Николая Модестова, Книги о Сергее Шевкуненко,";

                newPage.PageLinksByFilters = true;
            }

            #endregion

            #region Поиск связанных видео

            newPage.VideoLinks = addPage.VideoLinks;

            if (addPage.VideoFilterOut != null)
            {
                newPage.VideoFilterOut = addPage.VideoFilterOut.Trim();
            }
            else
            {
                newPage.VideoFilterOut = null;
            }

            #endregion

            #region Поиск связанных страниц по GUID(1)

            newPage.PageLinks = addPage.PageLinks;

            if (addPage.RefPages != null)
            {
                newPage.RefPages = addPage.RefPages.Trim();
            }
            else
            {
                newPage.RefPages = null;
            }

            #endregion

            #region Поиск связанных страниц по GUID(2)

            newPage.PageLinks2 = addPage.PageLinks2;

            if (addPage.RefPages2 != null)
            {
                newPage.RefPages2 = addPage.RefPages2.Trim();
            }
            else
            {
                newPage.RefPages2 = null;
            }

            #endregion

            #region Альбом связанных картинок

            newPage.PhotoLinks = addPage.PhotoLinks;

            if (addPage.PhotoFilterOut != null)
            {
                newPage.PhotoFilterOut = addPage.PhotoFilterOut.Trim();
            }
            else
            {
                newPage.PhotoFilterOut = null;
            }

            #endregion

            #region Сохранить в базе данных

            await pageInfoContext.AddNewPageAsync(newPage);

            #endregion

            #region Открытие страницы DetailsPage

            PageInfoModel infoPage = await pageInfoContext.PagesInfoNoTracking.FirstAsync(p => p.PageTitle == newPage.PageTitle);

            return RedirectToAction("DetailsPage", new { pageId = infoPage.PageInfoModelId, Area = "Admin" });

            #endregion
        }
        else
        {
            #region ViewData

            // Список фильмов
            ViewData["FilmFiles"] = new SelectList(filmContext.FilmFiles.OrderBy(filmFile => filmFile.FilmCaption), "FilmFileModelId", "FilmCaption");

            // Список картинок сайта
            ViewData["ImageFIles"] = new SelectList(imageContext.ImageFiles.OrderBy(orderImage => orderImage.ImageCaption), "ImageFileModelId", "ImageCaption");

            // Список картинок для фона (фотопленка)
            ViewData["BackgroundImages"] = new SelectList(backgroundContext.BackgroundFiles.OrderBy(orderBackgroundImage => orderBackgroundImage.WebLeftBackground), "BackgroundFileModelId", "WebLeftBackground");

            // Список текстовых файлов
            ViewData["Texts"] = new SelectList(textFileContext.Texts.OrderBy(orderText => orderText.TxtFileName), "TextInfoModelId", "TxtFileName");

            // Список аудиофайлов
            ViewData["AudioFiles"] = new SelectList(audioFileContext.AudioFiles.OrderBy(audioFile => audioFile.CaptionOfTextInAudioFile), "AudioInfoModelId", "CaptionOfTextInAudioFile");

            // Список типов иконок
            ViewData["IconTypes"] = new SelectList(iconTypeContext.IconTypes, "IconTypeModelId", "PathToIcon");

            #endregion

            return RedirectToAction("AddPage", "PageInfo", new { Area = "Admin" });
        }
    }

    #endregion

    #region Изменить страницу в базе данных

    [HttpGet]
    public async Task<IActionResult> EditPage(Guid? pageId)
    {
        PageInfoModel editPage = new();

        if (pageId.HasValue
            && await pageInfoContext.PagesInfoNoTracking
                .Where(page => page.PageInfoModelId == pageId)
                .AnyAsync())
        {
            #region Инициализация экземпляра страницы

            editPage = await pageInfoContext.PagesInfo
                .Include(image => image.ImageFileModel)
                .Include(text => text.TextInfo).ThenInclude(book => book != null ? book.BooksAndArticlesModel : null)
                .Include(background => background.BackgroundFileModel)
                .Include(audioFile => audioFile.AudioInfo)
                .Include(film => film.FilmFileModel).ThenInclude(filmImage => filmImage != null ? filmImage.FilmImage : null)
                .Include(film => film.FilmFileModel).ThenInclude(filmImage => filmImage != null ? filmImage.FilmPoster : null)
                .Include(movie => movie.MovieFile).ThenInclude(movieImage => movieImage != null ? movieImage.ImageFileModel : null)
                .Include(movie => movie.MovieFile).ThenInclude(moviePoster => moviePoster != null ? moviePoster.MoviePoster : null)
                .Include(iconType => iconType.IconType).ThenInclude(icon => icon.IconList)
                .FirstAsync(page => page.PageInfoModelId == pageId);

            #endregion

            #region Ссылки на текущую страницу по GUID (1)

            List<PageInfoModel> linksFromPagesByGuid = [];

#pragma warning disable CA1862
            linksFromPagesByGuid
                .AddRange(await pageInfoContext.PagesInfo
                    .Where(p => p.RefPages != null && p.RefPages.ToLower().Contains(editPage.PageInfoModelId.ToString().ToLower()))
                    .ToArrayAsync());
#pragma warning restore CA1862

            _ = linksFromPagesByGuid.Distinct().OrderBy(p => p.SortOfPage);

            #endregion

            #region Ссылки на текущую страницу по GUID (2)

            List<PageInfoModel> linksFromPagesByGuid2 = [];

#pragma warning disable CA1862
            linksFromPagesByGuid2
                .AddRange(await pageInfoContext.PagesInfo
                    .Where(p => p.RefPages2 != null && p.RefPages2.ToLower().Contains(editPage.PageInfoModelId.ToString().ToLower()))
                .ToArrayAsync());
#pragma warning restore CA1862

            _ = linksFromPagesByGuid2.Distinct().OrderBy(p => p.SortOfPage);

            #endregion

            #region Ссылки на текущую страницу по фильтру PageFilter

            string[] pageFilters = editPage.PageFilter.Split(',', StringSplitOptions.RemoveEmptyEntries);

            Dictionary<string, List<PageInfoModel>> dictionaryOfOutPages = [];

            if (pageFilters.Length > 0)
            {
                for (int i = 0; i < pageFilters.Length; i++)
                {
                    if (await pageInfoContext.PagesInfoNoTracking.Where(p => p.PageFilter.Contains(pageFilters[i] + ',')).AnyAsync())
                    {
                        var listOfFilterOut = await pageInfoContext.PagesInfoNoTracking.Where(p => p.PageFilterOut != null && p.PageFilterOut.Contains(pageFilters[i] + ',')).ToListAsync();

                        _ = listOfFilterOut.Distinct().OrderBy(p => p.SortOfPage);

                        dictionaryOfOutPages[pageFilters[i]] = listOfFilterOut;

                        editPage.DictionaryOfOutPages = dictionaryOfOutPages;
                    }
                }
            }

            #endregion

            #region Ссылки на страницы сайта по фильтрам (PageFilterOut)

            Dictionary<string, List<PageInfoModel>> dictionaryOfLinksByPageFilterOut = [];

            if (editPage.PageFilterOut != null && editPage.PageFilterOut != string.Empty)
            {
                string[] pageFiltersOut = editPage.PageFilterOut.Split(',', StringSplitOptions.RemoveEmptyEntries);

                if (pageFiltersOut.Length > 0)
                {
                    for (int i = 0; i < pageFiltersOut.Length; i++)
                    {
                        if (await pageInfoContext.PagesInfoNoTracking.Where(p => p.PageFilter.Contains(pageFiltersOut[i].Trim())).AnyAsync())
                        {
                            var pages = await pageInfoContext.PagesInfoNoTracking.Where(p => p.PageFilter.Contains(pageFiltersOut[i].Trim())).ToListAsync();

                            _ = pages.OrderBy(p => p.SortOfPage);

                            dictionaryOfLinksByPageFilterOut[pageFiltersOut[i].Trim()] = pages;

                            editPage.DictionaryOfLinksByPageFilterOut = dictionaryOfLinksByPageFilterOut;
                        }
                    }
                }
            }

            #endregion

            #region Ссылки на страницы сайта по GUID1

            List<PageInfoModel> linksToPagesByGuid = [];

            if (editPage.RefPages != null && editPage.RefPages != string.Empty)
            {
                string[] pageIdOut = editPage.RefPages.Split(',', StringSplitOptions.RemoveEmptyEntries);

                if (pageIdOut.Length > 0)
                {
                    foreach (string refPageId in pageIdOut)
                    {
                        if (Guid.TryParse(refPageId, out Guid pageGuid))
                        {
                            if (await pageInfoContext.PagesInfoNoTracking.Where(p => p.PageInfoModelId == pageGuid).AnyAsync())
                            {
                                linksToPagesByGuid.Add(await pageInfoContext.PagesInfoNoTracking.FirstAsync(p => p.PageInfoModelId == pageGuid));

                                _ = linksToPagesByGuid.Distinct().OrderBy(p => p.PageCardText);

                                editPage.LinksToPagesByGuid = linksToPagesByGuid;
                            }
                        }
                    }
                }
            }

            #endregion

            #region Ссылки на страницы сайта по GUID2

            List<PageInfoModel> linksToPagesByGuid2 = [];

            if (editPage.RefPages2 != null && editPage.RefPages2 != string.Empty)
            {
                string[] pageIdOut2 = editPage.RefPages2.Split(',', StringSplitOptions.RemoveEmptyEntries);

                if (pageIdOut2.Length > 0)
                {
                    foreach (string refPageId2 in pageIdOut2)
                    {
                        if (Guid.TryParse(refPageId2, out Guid pageGuid2))
                        {
                            if (await pageInfoContext.PagesInfoNoTracking.Where(p => p.PageInfoModelId == pageGuid2).AnyAsync())
                            {
                                linksToPagesByGuid2.Add(await pageInfoContext.PagesInfoNoTracking.FirstAsync(p => p.PageInfoModelId == pageGuid2));

                                _ = linksToPagesByGuid2.Distinct().OrderBy(p => p.PageCardText);

                                editPage.LinksToPagesByGuid2 = linksToPagesByGuid2;
                            }
                        }
                    }
                }
            }

            #endregion

            #region  Ссылки на видео сайта по текстовому фильтру (VideoFilterOut)

            Dictionary<string, VideoLinksViewModel> dictionaryOfLinksByVideoFilterOut = [];

            if (editPage.VideoFilterOut != null && editPage.VideoFilterOut != string.Empty)
            {
                string[] videoFilterOut = editPage.VideoFilterOut.Split(',', StringSplitOptions.RemoveEmptyEntries);

                if (videoFilterOut.Length > 0)
                {
                    for (int i = 0; i < videoFilterOut.Length; i++)
                    {
                        if (await movieContext.MovieFiles.Where(p => p.SearchFilter.Contains(videoFilterOut[i])).AnyAsync())
                        {
                            var movies = await movieContext.MovieFiles.Where(p => p.SearchFilter.Contains(videoFilterOut[i]) & p.MovieInMainList == true).ToListAsync();

                            movies.Sort((movies1, movies2) => movies1.MovieDatePublished.CompareTo(movies2.MovieDatePublished));

                            VideoLinksViewModel videoLinksViewModel = new()
                            {
                                HeadTitleForVideoLinks = videoFilterOut[i],
                                IsImage = false,
                                IconType = "webicon300",
                                SearchFilter = videoFilterOut[i],
                                MovieInMainList = true,
                                IsPartsMoreOne = true
                            };

                            dictionaryOfLinksByVideoFilterOut[videoFilterOut[i]] = videoLinksViewModel;

                            editPage.DictionaryOfLinksByVideoFilterOut = dictionaryOfLinksByVideoFilterOut;
                        }
                    }
                }
            }

            #endregion

            #region Группы картинок по фильтрам (PhotoFilterOut)

            Dictionary<string, ImageListViewModel> dictionaryOfLinksByFotoFilterOut = [];

            if (editPage.PhotoFilterOut != null && editPage.PhotoFilterOut != string.Empty)
            {
                string[] pictureFiltersOut = editPage.PhotoFilterOut.Split(',', StringSplitOptions.RemoveEmptyEntries);

                if (pictureFiltersOut.Length > 0)
                {
                    for (int i = 0; i < pictureFiltersOut.Length; i++)
                    {
                        if (await imageContext.ImageFiles.Where(img => img.SearchFilter != null && img.SearchFilter.Contains(pictureFiltersOut[i])).AnyAsync())
                        {
                            var pictures = await imageContext.ImageFiles.Where(img => img.SearchFilter != null && img.SearchFilter.Contains(pictureFiltersOut[i])).ToListAsync();

                            _ = pictures.OrderBy(p => p.ImageCaption);

                            dictionaryOfLinksByFotoFilterOut[pictureFiltersOut[i]] = new();

                            // TODO Сформировать ImageListViewModel для передачи в EditPage
                        }
                    }
                }
            }

            #endregion

            #region Кадры слева и справа от текста

            if (editPage.AudioInfoId != null && await audioFileContext.AudioFiles.Where(audio => audio.AudioInfoModelId == editPage.AudioInfoId).AnyAsync())
            {
                var audioForPage = await audioFileContext.AudioFiles
                    .Include(aBook => aBook.AudioBookModel)
                    .FirstAsync(audio => audio.AudioInfoModelId == editPage.AudioInfoId);

                if (audioForPage.AudioBookModel != null
                        && audioForPage.AudioBookModel.BookForAudioBook != null
                        && await imageContext.ImageFiles
                                       .Where(img => img.SearchFilter != null && img.SearchFilter.Contains(audioForPage.AudioBookModel.BookForAudioBook.CaptionOfText.Replace(' ', '-') + "#album#"))
                                       .AnyAsync())
                {
                    var listOfPictures = await imageContext.ImageFiles
                       .Where(p => p.SearchFilter != null && p.SearchFilter.Contains(audioForPage.AudioBookModel.BookForAudioBook.CaptionOfText.Replace(' ', '-') + "#album#"))
                       .ToArrayAsync(); ;

                    listOfPictures = [.. listOfPictures.Shuffle()];

                    if (listOfPictures.Length > 1)
                    {
                        editPage.FramesAroundMainContent = new FramesAroundMainContentModel
                        {
                            FramesOnTheLeft = [.. listOfPictures.Take(listOfPictures.Length / 2)],
                            FramesOnTheRight = [.. listOfPictures.Skip(listOfPictures.Length / 2)]
                        };
                    }
                    else
                    {
                        editPage.FramesAroundMainContent = new FramesAroundMainContentModel
                        {
                            FramesOnTheLeft = [.. listOfPictures],
                            FramesOnTheRight = [.. listOfPictures]
                        };
                    }
                }
                else
                {
                    editPage.FramesAroundMainContent = new FramesAroundMainContentModel
                    {
                        FramesOnTheLeft = [],
                        FramesOnTheRight = []
                    };
                }
            }

            if (editPage.OgType == "book")
            {
                if (editPage.RoutData.Contains("bookid", StringComparison.CurrentCultureIgnoreCase))
                {
                    string[] routData = editPage.RoutData[1..].Split('&');

                    var dictionaryOfRoutdata = routData.Select(part => part.Split('=')).ToDictionary(split => split[0], split => split[1]);

                    if (Guid.TryParse(dictionaryOfRoutdata["bookid"], out var bookGuid))
                    {
                        if (await bookAndArticleContext.BooksAndArticles.Where(book => book.BooksAndArticlesModelId == bookGuid).AnyAsync())
                        {
                            var bookForPage = await bookAndArticleContext.BooksAndArticles.FirstAsync(book => book.BooksAndArticlesModelId == bookGuid);

#pragma warning disable CA1862
                            var imageItems = await imageContext.ImageFiles
                                                            .Where(img => img.SearchFilter != null && img.SearchFilter.ToLower().Contains(bookForPage.CaptionOfText.ToLower()))
                                                            .ToArrayAsync();
#pragma warning restore CA1862

                            imageItems = [.. imageItems.Shuffle()];

                            if (imageItems.Length > 1)
                            {
                                editPage.FramesAroundMainContent = new FramesAroundMainContentModel
                                {
                                    FramesOnTheLeft = [.. imageItems.Take(imageItems.Length / 2)],
                                    FramesOnTheRight = [.. imageItems.Skip(imageItems.Length / 2)]
                                };
                            }
                            else
                            {
                                editPage.FramesAroundMainContent = new FramesAroundMainContentModel
                                {
                                    FramesOnTheLeft = [.. imageItems],
                                    FramesOnTheRight = [.. imageItems]
                                };
                            }
                        }
                    }
                }

                if (editPage.RoutData.Contains("bookcaption", StringComparison.CurrentCultureIgnoreCase))
                {
                    string[] routData = editPage.RoutData[1..].Split('&');

                    var dictionaryOfRoutdata = routData.Select(part => part.Split('=')).ToDictionary(split => split[0], split => split[1]);

#pragma warning disable CA1862
                    var imageItems = await imageContext.ImageFiles
                                .Where(img => img.SearchFilter != null && img.SearchFilter.ToLower().Contains(dictionaryOfRoutdata["bookcaption"].ToLower()))
                                .ToArrayAsync();
#pragma warning restore CA1862

                    imageItems = [.. imageItems.Shuffle()];

                    if (imageItems.Length > 1)
                    {
                        editPage.FramesAroundMainContent = new FramesAroundMainContentModel
                        {
                            FramesOnTheLeft = [.. imageItems.Take(imageItems.Length / 2)],
                            FramesOnTheRight = [.. imageItems.Skip(imageItems.Length / 2)]
                        };
                    }
                    else
                    {
                        editPage.FramesAroundMainContent = new FramesAroundMainContentModel
                        {
                            FramesOnTheLeft = [.. imageItems],
                            FramesOnTheRight = [.. imageItems]
                        };
                    }
                }
            }

            #endregion

            #region ViewData

            // Список фильмов
            ViewData["FilmFiles"] = new SelectList(filmContext.FilmFiles.OrderBy(filmFile => filmFile.FilmCaption), "FilmFileModelId", "FilmCaption");

            // Список картинок сайта
            ViewData["ImageFIles"] = new SelectList(imageContext.ImageFiles.OrderBy(orderImage => orderImage.ImageCaption), "ImageFileModelId", "ImageCaption");

            // Список картинок для фона (фотопленка)
            ViewData["BackgroundImages"] = new SelectList(backgroundContext.BackgroundFiles.OrderBy(orderBackgroundImage => orderBackgroundImage.WebLeftBackground), "BackgroundFileModelId", "WebLeftBackground");

            // Список текстовых файлов
            ViewData["Texts"] = new SelectList(textFileContext.Texts.OrderBy(orderText => orderText.TxtFileName), "TextInfoModelId", "TxtFileName");

            // Список аудиофайлов
            ViewData["AudioFiles"] = new SelectList(audioFileContext.AudioFiles.OrderBy(audioFile => audioFile.CaptionOfTextInAudioFile), "AudioInfoModelId", "CaptionOfTextInAudioFile");

            // Список типов иконок
            ViewData["IconTypes"] = new SelectList(iconTypeContext.IconTypes, "IconTypeModelId", "PathToIcon");

            #endregion

            return View(editPage);
        }
        else
        {
            return RedirectToAction(nameof(Index));
        }
    }

    [HttpPost]
    [DisableRequestSizeLimit]
    [RequestSizeLimit(5_268_435_456)]
    [RequestFormLimits(MultipartBodyLengthLimit = 5268435456)]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> EditPage(
        [Bind(
                "PageInfoModelId," +
                "IconTypeModelId," +
                "PageAsRazorPage," +
                "FilmFileModelId," +
                "FilmFileFormFile," +
                "ImageFileModelId," +
                "ImageFileFormFile," +
                "BackgroundFileModelId," +
                "BackgroundFormFile," +
                "AudioInfoId," +
                "AudioInfoFormFile," +
                "TextInfoId," +
                "TextFileFormFile," +
                "PageCardText," +
                "SortOfPage," +
                "PageArea," +
                "Controller," +
                "Action," +
                "RoutData," +
                "PageLoc," +
                "PagePathNickName," +
                "PagePathNickName2," +
                "PagePathNickName3," +
                "PagePathNickName4," +
                "PagePathNickName5," +
                "PagePathNickName6," +
                "PageTitle," +
                "PageDescription," +
                "PageKeyWords," +
                "OgType," +
                "Manifest," +
                "PageLastmod," +
                "Changefreq," +
                "Priority," +
                "PageHeading," +
                "ImagePageHeadingFormFile," +
                "ImagePageHeadingId," +
                "PageFilter," +
                "TextOfPage," +
                "PageFilterOut," +
                "PageLinksByFilters," +
                "VideoFilterOut," +
                "VideoLinks," +
                "RefPages," +
                "PageLinks," +
                "RefPages2," +
                "PageLinks2," +
                "PhotoLinks," +
                "PhotoFilterOut"
        )]
        PageInfoDTOModel editPage)
    {
        if (ModelState.IsValid)
        {
            #region Инициализация экземпляра страницы

            var pageUpdate = await pageInfoContext.PagesInfo
                .Include(image => image.ImageFileModel)
                .Include(text => text.TextInfo).ThenInclude(book => book != null ? book.BooksAndArticlesModel : null)
                .Include(background => background.BackgroundFileModel)
                .Include(audioFile => audioFile.AudioInfo)
                .Include(movie => movie.MovieFile).ThenInclude(movieImage => movieImage != null ? movieImage.ImageFileModel : null)
                .Include(movie => movie.MovieFile).ThenInclude(moviePoster => moviePoster != null ? moviePoster.MoviePoster : null)
                .Include(iconType => iconType.IconType).ThenInclude(icon => icon.IconList)
                .FirstAsync(page => page.PageInfoModelId == editPage.PageInfoModelId);

            #endregion

            #region Title-Description-KeyWords

            pageUpdate.PageTitle = editPage.PageTitle.Trim();
            pageUpdate.PageDescription = editPage.PageDescription.Trim();
            pageUpdate.PageKeyWords = editPage.PageKeyWords.Trim();

            #endregion

            #region OgType

            if (editPage.FilmFileModelId != null)
            {
                pageUpdate.OgType = "movie";
            }
            else
            {
                pageUpdate.OgType = editPage.OgType.Trim();
            }

            #endregion

            #region Иконка страницы

            pageUpdate.IconTypeModelId = editPage.IconTypeModelId;

            #endregion

            #region MVC или RazorPage

            pageUpdate.PageAsRazorPage = editPage.PageAsRazorPage;

            #endregion

            #region Текст карточки страницы

            pageUpdate.PageCardText = editPage.PageCardText.Trim().ToUpper();

            #endregion

            #region Изменить адрес страницы

            #region Area

            if (string.IsNullOrEmpty(editPage.PageArea.Trim()) || editPage.PageArea == "Root")
            {
                pageUpdate.PageArea = string.Empty;
            }
            else
            {
                pageUpdate.PageArea = "/" + editPage.PageArea.Trim().Trim('/').ToLower();
            }

            #endregion

            #region Controller

            if (string.IsNullOrWhiteSpace(editPage.Controller) || string.IsNullOrEmpty(editPage.Controller) || editPage.PageAsRazorPage)
            {
                pageUpdate.Controller = string.Empty;
            }
            else
            {
                pageUpdate.Controller = "/" + editPage.Controller.Trim().Trim('/').ToLower();
            }

            #endregion

            #region Action

            if (string.IsNullOrWhiteSpace(editPage.Action) || string.IsNullOrEmpty(editPage.Action) || editPage.PageAsRazorPage)
            {
                pageUpdate.Action = string.Empty;
            }
            else
            {
                pageUpdate.Action = "/" + editPage.Action.Trim().Trim('/').ToLower();
            }

            #endregion

            #region QueryString

            if (string.IsNullOrWhiteSpace(editPage.RoutData) || string.IsNullOrEmpty(editPage.RoutData))
            {
                pageUpdate.RoutData = string.Empty;
            }
            else
            {
                pageUpdate.RoutData = "?" + editPage.RoutData.Trim().Trim('/').TrimStart('?').ToLower();
            }

            #endregion

            #region Адрес (для RazorPage) или Действие (для MVC)

            if (editPage.PageAsRazorPage)
            {
                if (string.IsNullOrWhiteSpace(editPage.PageLoc) || string.IsNullOrEmpty(editPage.PageLoc))
                {
                    ModelState.AddModelError("PageItem.PageLoc", "Введите адрес страницы без области");

                    #region ViewData

                    // Список картинок сайта
                    ViewData["ImageFIles"] = new SelectList(imageContext.ImageFiles.OrderBy(orderImage => orderImage.ImageCaption), "ImageFileModelId", "ImageCaption");

                    // Список картинок для фона (фотопленка)
                    ViewData["BackgroundImages"] = new SelectList(backgroundContext.BackgroundFiles.OrderBy(orderBackgroundImage => orderBackgroundImage.WebLeftBackground), "BackgroundFileModelId", "WebLeftBackground");

                    // Список текстовых файлов
                    ViewData["Texts"] = new SelectList(textFileContext.Texts.OrderBy(orderText => orderText.TxtFileName), "TextInfoModelId", "TxtFileName");

                    // Список аудиофайлов
                    ViewData["AudioFiles"] = new SelectList(audioFileContext.AudioFiles.OrderBy(audioFile => audioFile.CaptionOfTextInAudioFile), "AudioInfoModelId", "CaptionOfTextInAudioFile");

                    // Список типов иконок
                    ViewData["IconTypes"] = new SelectList(iconTypeContext.IconTypes, "IconTypeModelId", "PathToIcon");

                    #endregion

                    return View(pageUpdate);
                }
                else if (editPage.PageLoc == "/")
                {
                    pageUpdate.PageLoc = "/";
                }
                else
                {
                    pageUpdate.PageLoc = "/" + editPage.PageLoc.Trim().Trim('/').TrimStart('?').ToLower();
                }
            }
            else
            {
                pageUpdate.PageLoc = editPage.Action;
            }

            #endregion

            #region Псевдоним адреса (1)

            if (string.IsNullOrWhiteSpace(editPage.PagePathNickName) || string.IsNullOrEmpty(editPage.PagePathNickName))
            {
                pageUpdate.PagePathNickName = string.Empty;
            }
            else if (editPage.PagePathNickName == "/")
            {
                pageUpdate.PagePathNickName = "/";
            }
            else
            {
                pageUpdate.PagePathNickName = "/" + editPage.PagePathNickName.Trim().Trim('/').ToLower();
            }

            #endregion

            #region Псевдоним адреса (2)

            if (string.IsNullOrWhiteSpace(editPage.PagePathNickName2) || string.IsNullOrEmpty(editPage.PagePathNickName2))
            {
                pageUpdate.PagePathNickName2 = string.Empty;
            }
            else if (editPage.PagePathNickName2 == "/")
            {
                pageUpdate.PagePathNickName2 = "/";
            }
            else
            {
                pageUpdate.PagePathNickName2 = "/" + editPage.PagePathNickName2.Trim().Trim('/').ToLower();
            }

            #endregion

            #region Псевдоним адреса (3)

            if (string.IsNullOrWhiteSpace(editPage.PagePathNickName3) || string.IsNullOrEmpty(editPage.PagePathNickName3))
            {
                pageUpdate.PagePathNickName3 = string.Empty;
            }
            else if (editPage.PagePathNickName3 == "/")
            {
                pageUpdate.PagePathNickName3 = "/";
            }
            else
            {
                pageUpdate.PagePathNickName3 = "/" + editPage.PagePathNickName3.Trim().Trim('/').ToLower();
            }

            #endregion

            #region Псевдоним адреса (4)

            if (string.IsNullOrWhiteSpace(editPage.PagePathNickName4) || string.IsNullOrEmpty(editPage.PagePathNickName4))
            {
                pageUpdate.PagePathNickName4 = string.Empty;
            }
            else if (editPage.PagePathNickName4 == "/")
            {
                pageUpdate.PagePathNickName4 = "/";
            }
            else
            {
                pageUpdate.PagePathNickName4 = "/" + editPage.PagePathNickName4.Trim().Trim('/').ToLower();
            }

            #endregion

            #region Псевдоним адреса (5)

            if (string.IsNullOrWhiteSpace(editPage.PagePathNickName5) || string.IsNullOrEmpty(editPage.PagePathNickName5))
            {
                pageUpdate.PagePathNickName5 = string.Empty;
            }
            else if (editPage.PagePathNickName5 == "/")
            {
                pageUpdate.PagePathNickName5 = "/";
            }
            else
            {
                pageUpdate.PagePathNickName5 = "/" + editPage.PagePathNickName5.Trim().Trim('/').ToLower();
            }

            #endregion

            #region Псевдоним адреса (6)

            if (string.IsNullOrWhiteSpace(editPage.PagePathNickName6) || string.IsNullOrEmpty(editPage.PagePathNickName6))
            {
                pageUpdate.PagePathNickName6 = string.Empty;
            }
            else if (editPage.PagePathNickName6 == "/")
            {
                pageUpdate.PagePathNickName6 = "/";
            }
            else
            {
                pageUpdate.PagePathNickName6 = "/" + editPage.PagePathNickName6.Trim().Trim('/').ToLower();
            }

            #endregion

            #endregion

            #region Изменить видео для страницы

            if (editPage.FilmFileFormFile != null)
            {
                if (await filmContext.FilmFiles.Where(filmFile => filmFile.FilmFileName == editPage.FilmFileFormFile.FileName).AnyAsync())
                {
                    var changeFilm = await filmContext.FilmFiles.FirstAsync(filmFile => filmFile.FilmFileName == editPage.FilmFileFormFile.FileName);

                    pageUpdate.FilmFileModelId = changeFilm.FilmFileModelId;
                }
                else
                {
                    ModelState.AddModelError("FilmFileFormFile", $"Фильма «{editPage.FilmFileFormFile.FileName}» нет в базе данных");

                    #region ViewData

                    // Список фильмов
                    ViewData["FilmFiles"] = new SelectList(filmContext.FilmFiles.OrderBy(filmFile => filmFile.FilmCaption), "FilmFileModelId", "FilmCaption");

                    // Список картинок сайта
                    ViewData["ImageFIles"] = new SelectList(imageContext.ImageFiles.OrderBy(orderImage => orderImage.ImageCaption), "ImageFileModelId", "ImageCaption");

                    // Список картинок для фона (фотопленка)
                    ViewData["BackgroundImages"] = new SelectList(backgroundContext.BackgroundFiles.OrderBy(orderBackgroundImage => orderBackgroundImage.WebLeftBackground), "BackgroundFileModelId", "WebLeftBackground");

                    // Список текстовых файлов
                    ViewData["Texts"] = new SelectList(textFileContext.Texts.OrderBy(orderText => orderText.TxtFileName), "TextInfoModelId", "TxtFileName");

                    // Список аудиофайлов
                    ViewData["AudioFiles"] = new SelectList(audioFileContext.AudioFiles.OrderBy(audioFile => audioFile.CaptionOfTextInAudioFile), "AudioInfoModelId", "CaptionOfTextInAudioFile");

                    // Список типов иконок
                    ViewData["IconTypes"] = new SelectList(iconTypeContext.IconTypes, "IconTypeModelId", "PathToIcon");

                    #endregion

                    return View(pageUpdate);
                }
            }
            else if (editPage.FilmFileFormFile == null & editPage.FilmFileModelId != Guid.Empty)
            {
                pageUpdate.FilmFileModelId = editPage.FilmFileModelId;
            }
            else
            {
                pageUpdate.FilmFileModelId = null;
            }

            #endregion

            #region Изменить индекс сортировки

            pageUpdate.SortOfPage = editPage.SortOfPage;

            #endregion

            #region Изменить фильтры поиска текущей страницы

            pageUpdate.PageFilter = editPage.PageFilter.Trim();

            #endregion

            #region Изменить данные для Sitemap

            pageUpdate.PageLastmod = DateTime.Now;
            pageUpdate.Changefreq = editPage.Changefreq.Trim();
            pageUpdate.Priority = editPage.Priority.Trim();

            #endregion

            #region Изменить группы связанных ссылок

            #region Поиск связанных страниц по фильтрам

            pageUpdate.PageLinksByFilters = editPage.PageLinksByFilters;

            if (!string.IsNullOrEmpty(editPage.PageFilterOut))
            {
                pageUpdate.PageFilterOut = editPage.PageFilterOut.Trim();
            }
            else
            {
                editPage.PageFilterOut = null;
            }

            #endregion

            #region Поиск связанных страниц по GUID (1)

            pageUpdate.PageLinks = editPage.PageLinks;

            if (editPage.RefPages != null)
            {
                pageUpdate.RefPages = editPage.RefPages.Trim().ToLower();
            }
            else
            {
                editPage.RefPages = null;
            }

            #endregion

            #region Поиск связанных страниц по GUID (2)

            pageUpdate.PageLinks2 = editPage.PageLinks2;

            if (editPage.RefPages2 != null)
            {
                pageUpdate.RefPages2 = editPage.RefPages2.Trim().ToLower();
            }
            else
            {
                editPage.RefPages2 = null;
            }

            #endregion

            #region Поиск связанных видео

            pageUpdate.VideoLinks = editPage.VideoLinks;

            if (editPage.VideoFilterOut != null)
            {
                pageUpdate.VideoFilterOut = editPage.VideoFilterOut.Trim();
            }
            else
            {
                editPage.VideoFilterOut = null;
            }

            #endregion

            #region Альбом картинок

            pageUpdate.PhotoLinks = editPage.PhotoLinks;

            if (editPage.PhotoFilterOut != null)
            {
                pageUpdate.PhotoFilterOut = editPage.PhotoFilterOut.Trim();
            }
            else
            {
                editPage.PhotoFilterOut = null;
            }

            #endregion

            #endregion

            #region Изменить картинку для страницы

            if (editPage.ImageFileModelId != Guid.Empty & editPage.ImageFileFormFile == null)
            {
                pageUpdate.ImageFileModelId = editPage.ImageFileModelId;
            }
            else
            {
                if (editPage.ImageFileFormFile != null)
                {
                    var imageGuid = await imageContext.GetImageGuidByFileNameAsync(editPage.ImageFileFormFile.FileName);

                    if (imageGuid != Guid.Empty)
                    {

                        pageUpdate.ImageFileModelId = imageGuid;
                    }
                    else
                    {
                        ModelState.AddModelError("ImageFileFormFile", $"Добавьте картинку «{editPage.ImageFileFormFile.FileName}» в базу данных");

                        #region ViewData

                        // Список фильмов
                        ViewData["FilmFiles"] = new SelectList(filmContext.FilmFiles.OrderBy(filmFile => filmFile.FilmCaption), "FilmFileModelId", "FilmCaption");

                        // Список картинок сайта
                        ViewData["ImageFIles"] = new SelectList(imageContext.ImageFiles.OrderBy(orderImage => orderImage.ImageCaption), "ImageFileModelId", "ImageCaption");

                        // Список картинок для фона (фотопленка)
                        ViewData["BackgroundImages"] = new SelectList(backgroundContext.BackgroundFiles.OrderBy(orderBackgroundImage => orderBackgroundImage.WebLeftBackground), "BackgroundFileModelId", "WebLeftBackground");

                        // Список текстовых файлов
                        ViewData["Texts"] = new SelectList(textFileContext.Texts.OrderBy(orderText => orderText.TxtFileName), "TextInfoModelId", "TxtFileName");

                        // Список аудиофайлов
                        ViewData["AudioFiles"] = new SelectList(audioFileContext.AudioFiles.OrderBy(audioFile => audioFile.CaptionOfTextInAudioFile), "AudioInfoModelId", "CaptionOfTextInAudioFile");

                        // Список типов иконок
                        ViewData["IconTypes"] = new SelectList(iconTypeContext.IconTypes, "IconTypeModelId", "PathToIcon");

                        #endregion

                        return View(pageUpdate);
                    }
                }
                else
                {
                    pageUpdate.ImageFileModelId = editPage.ImageFileModelId;
                }
            }

            #endregion

            #region Изменить ссылку на текстовый файл

            if (editPage.TextInfoId != Guid.Empty & editPage.TextFileFormFile == null)
            {
                pageUpdate.TextInfoId = editPage.TextInfoId;
            }
            else if (editPage.TextInfoId == Guid.Empty & editPage.TextFileFormFile == null)
            {
                pageUpdate.TextInfoId = null;
            }
            else
            {
                if (editPage.TextFileFormFile != null)
                {
                    if (!(editPage.TextFileFormFile.FileName.EndsWith(".html") || editPage.TextFileFormFile.FileName.EndsWith(".txt")))
                    {
                        ModelState.AddModelError("TextFileFormFile", $"Выбран некорректный файл «{editPage.TextFileFormFile.FileName}»");

                        #region ViewData

                        // Список фильмов
                        ViewData["FilmFiles"] = new SelectList(filmContext.FilmFiles.OrderBy(filmFile => filmFile.FilmCaption), "FilmFileModelId", "FilmCaption");

                        // Список картинок сайта
                        ViewData["ImageFIles"] = new SelectList(imageContext.ImageFiles.OrderBy(orderImage => orderImage.ImageCaption), "ImageFileModelId", "ImageCaption");

                        // Список картинок для фона (фотопленка)
                        ViewData["BackgroundImages"] = new SelectList(backgroundContext.BackgroundFiles.OrderBy(orderBackgroundImage => orderBackgroundImage.WebLeftBackground), "BackgroundFileModelId", "WebLeftBackground");

                        // Список текстовых файлов
                        ViewData["Texts"] = new SelectList(textFileContext.Texts.OrderBy(orderText => orderText.TxtFileName), "TextInfoModelId", "TxtFileName");

                        // Список аудиофайлов
                        ViewData["AudioFiles"] = new SelectList(audioFileContext.AudioFiles.OrderBy(audioFile => audioFile.CaptionOfTextInAudioFile), "AudioInfoModelId", "CaptionOfTextInAudioFile");

                        // Список типов иконок
                        ViewData["IconTypes"] = new SelectList(iconTypeContext.IconTypes, "IconTypeModelId", "PathToIcon");

                        #endregion

                        return View(pageUpdate);
                    }

                    if (await textFileContext.Texts.Where(textFile => textFile.HtmlFileName == editPage.TextFileFormFile.FileName
                                                                        || textFile.TxtFileName == editPage.TextFileFormFile.FileName).AnyAsync())
                    {
                        var newTextFile = await textFileContext.Texts.FirstAsync(textFile => textFile.HtmlFileName == editPage.TextFileFormFile.FileName
                                                                                                        || textFile.TxtFileName == editPage.TextFileFormFile.FileName);

                        pageUpdate.TextInfoId = newTextFile.TextInfoModelId;
                    }
                    else
                    {
                        ModelState.AddModelError("TextFileFormFile", $"Добавьте текстовый файл «{editPage.TextFileFormFile.FileName}» в базу данных");

                        #region ViewData

                        // Список картинок сайта
                        ViewData["ImageFIles"] = new SelectList(imageContext.ImageFiles.OrderBy(orderImage => orderImage.ImageCaption), "ImageFileModelId", "ImageCaption");

                        // Список картинок для фона (фотопленка)
                        ViewData["BackgroundImages"] = new SelectList(backgroundContext.BackgroundFiles.OrderBy(orderBackgroundImage => orderBackgroundImage.WebLeftBackground), "BackgroundFileModelId", "WebLeftBackground");

                        // Список текстовых файлов
                        ViewData["Texts"] = new SelectList(textFileContext.Texts.OrderBy(orderText => orderText.TxtFileName), "TextInfoModelId", "TxtFileName");

                        // Список аудиофайлов
                        ViewData["AudioFiles"] = new SelectList(audioFileContext.AudioFiles.OrderBy(audioFile => audioFile.CaptionOfTextInAudioFile), "AudioInfoModelId", "CaptionOfTextInAudioFile");

                        // Список типов иконок
                        ViewData["IconTypes"] = new SelectList(iconTypeContext.IconTypes, "IconTypeModelId", "PathToIcon");

                        #endregion

                        return View(pageUpdate);
                    }
                }
                else
                {
                    pageUpdate.TextInfoId = editPage.TextInfoId;
                }
            }

            #endregion

            #region Изменить фон для страницы

            if (editPage.BackgroundFileModelId != Guid.Empty & editPage.BackgroundFormFile == null)
            {
                pageUpdate.BackgroundFileModelId = editPage.BackgroundFileModelId;
            }
            else
            {
                if (editPage.BackgroundFormFile != null)
                {
                    if (!(editPage.BackgroundFormFile.FileName.EndsWith(".webp") | editPage.BackgroundFormFile.FileName.EndsWith(".png")))
                    {
                        ModelState.AddModelError("BackgroundFormFile", $"Выбран некорректный файл «{editPage.BackgroundFormFile.FileName}»");

                        #region ViewData

                        // Список фильмов
                        ViewData["FilmFiles"] = new SelectList(filmContext.FilmFiles.OrderBy(filmFile => filmFile.FilmCaption), "FilmFileModelId", "FilmCaption");

                        // Список картинок сайта
                        ViewData["ImageFIles"] = new SelectList(imageContext.ImageFiles.OrderBy(orderImage => orderImage.ImageCaption), "ImageFileModelId", "ImageCaption");

                        // Список картинок для фона (фотопленка)
                        ViewData["BackgroundImages"] = new SelectList(backgroundContext.BackgroundFiles.OrderBy(orderBackgroundImage => orderBackgroundImage.WebLeftBackground), "BackgroundFileModelId", "WebLeftBackground");

                        // Список текстовых файлов
                        ViewData["Texts"] = new SelectList(textFileContext.Texts.OrderBy(orderText => orderText.TxtFileName), "TextInfoModelId", "TxtFileName");

                        // Список аудиофайлов
                        ViewData["AudioFiles"] = new SelectList(audioFileContext.AudioFiles.OrderBy(audioFile => audioFile.CaptionOfTextInAudioFile), "AudioInfoModelId", "CaptionOfTextInAudioFile");

                        // Список типов иконок
                        ViewData["IconTypes"] = new SelectList(iconTypeContext.IconTypes, "IconTypeModelId", "PathToIcon");

                        #endregion

                        return View(pageUpdate);
                    }

                    if (await backgroundContext.BackgroundFiles.Where(bk => bk.WebLeftBackground == editPage.BackgroundFormFile.FileName).AnyAsync())
                    {
                        var newBackground = await backgroundContext.BackgroundFiles.FirstAsync(bk => bk.WebLeftBackground == editPage.BackgroundFormFile.FileName);

                        pageUpdate.BackgroundFileModelId = newBackground.BackgroundFileModelId;
                    }
                    else if (await backgroundContext.BackgroundFiles.Where(bk => bk.WebRightBackground == editPage.BackgroundFormFile.FileName).AnyAsync())
                    {
                        var newBackground = await backgroundContext.BackgroundFiles.FirstAsync(bk => bk.WebRightBackground == editPage.BackgroundFormFile.FileName);

                        pageUpdate.BackgroundFileModelId = newBackground.BackgroundFileModelId;
                    }
                    else if (await backgroundContext.BackgroundFiles.Where(bk => bk.LeftBackground == editPage.BackgroundFormFile.FileName).AnyAsync())
                    {
                        var newBackground = await backgroundContext.BackgroundFiles.FirstAsync(bk => bk.LeftBackground == editPage.BackgroundFormFile.FileName);

                        pageUpdate.BackgroundFileModelId = newBackground.BackgroundFileModelId;
                    }
                    else if (await backgroundContext.BackgroundFiles.Where(bk => bk.RightBackground == editPage.BackgroundFormFile.FileName).AnyAsync())
                    {
                        var newBackground = await backgroundContext.BackgroundFiles.FirstAsync(bk => bk.RightBackground == editPage.BackgroundFormFile.FileName);

                        pageUpdate.BackgroundFileModelId = newBackground.BackgroundFileModelId;
                    }
                    else
                    {
                        ModelState.AddModelError("BackgroundFormFile", $"Добавьте фон «{editPage.BackgroundFormFile.FileName}» в базу данных");

                        #region ViewData

                        // Список фильмов
                        ViewData["FilmFiles"] = new SelectList(filmContext.FilmFiles.OrderBy(filmFile => filmFile.FilmCaption), "FilmFileModelId", "FilmCaption");

                        // Список картинок сайта
                        ViewData["ImageFIles"] = new SelectList(imageContext.ImageFiles.OrderBy(orderImage => orderImage.ImageCaption), "ImageFileModelId", "ImageCaption");

                        // Список картинок для фона (фотопленка)
                        ViewData["BackgroundImages"] = new SelectList(backgroundContext.BackgroundFiles.OrderBy(orderBackgroundImage => orderBackgroundImage.WebLeftBackground), "BackgroundFileModelId", "WebLeftBackground");

                        // Список текстовых файлов
                        ViewData["Texts"] = new SelectList(textFileContext.Texts.OrderBy(orderText => orderText.TxtFileName), "TextInfoModelId", "TxtFileName");

                        // Список аудиофайлов
                        ViewData["AudioFiles"] = new SelectList(audioFileContext.AudioFiles.OrderBy(audioFile => audioFile.CaptionOfTextInAudioFile), "AudioInfoModelId", "CaptionOfTextInAudioFile");

                        // Список типов иконок
                        ViewData["IconTypes"] = new SelectList(iconTypeContext.IconTypes, "IconTypeModelId", "PathToIcon");

                        #endregion

                        return View(pageUpdate);
                    }
                }
                else
                {
                    pageUpdate.BackgroundFileModelId = editPage.BackgroundFileModelId;
                }
            }

            #endregion

            #region Изменить аудиофайл

            if (editPage.AudioInfoId != Guid.Empty & editPage.AudioInfoFormFile == null)
            {
                pageUpdate.AudioInfoId = editPage.AudioInfoId;
            }
            else if (editPage.AudioInfoId == Guid.Empty & editPage.AudioInfoFormFile == null)
            {
                pageUpdate.AudioInfoId = null;
            }
            else
            {
                if (editPage.AudioInfoFormFile != null)
                {
                    if (!editPage.AudioInfoFormFile.FileName.EndsWith(".mp3"))
                    {
                        ModelState.AddModelError("AudioInfoFormFile", $"Выбран некорректный файл «{editPage.AudioInfoFormFile.FileName}»");

                        #region ViewData

                        // Список фильмов
                        ViewData["FilmFiles"] = new SelectList(filmContext.FilmFiles.OrderBy(filmFile => filmFile.FilmCaption), "FilmFileModelId", "FilmCaption");

                        // Список картинок сайта
                        ViewData["ImageFIles"] = new SelectList(imageContext.ImageFiles.OrderBy(orderImage => orderImage.ImageCaption), "ImageFileModelId", "ImageCaption");

                        // Список картинок для фона (фотопленка)
                        ViewData["BackgroundImages"] = new SelectList(backgroundContext.BackgroundFiles.OrderBy(orderBackgroundImage => orderBackgroundImage.WebLeftBackground), "BackgroundFileModelId", "WebLeftBackground");

                        // Список текстовых файлов
                        ViewData["Texts"] = new SelectList(textFileContext.Texts.OrderBy(orderText => orderText.TxtFileName), "TextInfoModelId", "TxtFileName");

                        // Список аудиофайлов
                        ViewData["AudioFiles"] = new SelectList(audioFileContext.AudioFiles.OrderBy(audioFile => audioFile.CaptionOfTextInAudioFile), "AudioInfoModelId", "CaptionOfTextInAudioFile");

                        // Список типов иконок
                        ViewData["IconTypes"] = new SelectList(iconTypeContext.IconTypes, "IconTypeModelId", "PathToIcon");

                        #endregion

                        return View(pageUpdate);
                    }

                    if (await audioFileContext.AudioFiles.Where(audioFile => audioFile.AudioFileName == editPage.AudioInfoFormFile.FileName).AnyAsync())
                    {
                        var newAudioFile = await audioFileContext.AudioFiles.FirstAsync(audioFile => audioFile.AudioFileName == editPage.AudioInfoFormFile.FileName);

                        pageUpdate.AudioInfoId = newAudioFile.AudioInfoModelId;
                    }
                    else
                    {
                        ModelState.AddModelError("AudioInfoFormFile", $"Добавьте аудиофайл «{editPage.AudioInfoFormFile.FileName}» в базу данных");

                        #region ViewData

                        // Список фильмов
                        ViewData["FilmFiles"] = new SelectList(filmContext.FilmFiles.OrderBy(filmFile => filmFile.FilmCaption), "FilmFileModelId", "FilmCaption");

                        // Список картинок сайта
                        ViewData["ImageFIles"] = new SelectList(imageContext.ImageFiles.OrderBy(orderImage => orderImage.ImageCaption), "ImageFileModelId", "ImageCaption");

                        // Список картинок для фона (фотопленка)
                        ViewData["BackgroundImages"] = new SelectList(backgroundContext.BackgroundFiles.OrderBy(orderBackgroundImage => orderBackgroundImage.WebLeftBackground), "BackgroundFileModelId", "WebLeftBackground");

                        // Список текстовых файлов
                        ViewData["Texts"] = new SelectList(textFileContext.Texts.OrderBy(orderText => orderText.TxtFileName), "TextInfoModelId", "TxtFileName");

                        // Список аудиофайлов
                        ViewData["AudioFiles"] = new SelectList(audioFileContext.AudioFiles.OrderBy(audioFile => audioFile.CaptionOfTextInAudioFile), "AudioInfoModelId", "CaptionOfTextInAudioFile");

                        // Список типов иконок
                        ViewData["IconTypes"] = new SelectList(iconTypeContext.IconTypes, "IconTypeModelId", "PathToIcon");

                        #endregion

                        return View(pageUpdate);
                    }
                }
                else
                {
                    pageUpdate.AudioInfoId = editPage.AudioInfoId;
                }
            }

            #endregion

            #region Содержание страницы

            #region Изменить оформление заголовка страницы

            pageUpdate.PageHeading = editPage.PageHeading.Trim();

            #endregion

            #region Изменить картинку для  заголовка страницы

            if (editPage.ImagePageHeadingId != Guid.Empty & editPage.ImagePageHeadingFormFile == null)
            {
                pageUpdate.ImagePageHeadingId = editPage.ImagePageHeadingId;
            }
            else if (editPage.ImagePageHeadingFormFile != null)
            {
                var imageGuid = await imageContext.GetImageGuidByFileNameAsync(editPage.ImagePageHeadingFormFile.FileName);

                if (imageGuid != Guid.Empty)
                {

                    pageUpdate.ImagePageHeadingId = imageGuid;
                }
                else
                {
                    ModelState.AddModelError("ImagePageHeadingFormFile", $"Добавьте картинку «{editPage.ImagePageHeadingFormFile.FileName}» в базу данных");

                    #region ViewData

                    // Список фильмов
                    ViewData["FilmFiles"] = new SelectList(filmContext.FilmFiles.OrderBy(filmFile => filmFile.FilmCaption), "FilmFileModelId", "FilmCaption");

                    // Список картинок сайта
                    ViewData["ImageFIles"] = new SelectList(imageContext.ImageFiles.OrderBy(orderImage => orderImage.ImageCaption), "ImageFileModelId", "ImageCaption");

                    // Список картинок для фона (фотопленка)
                    ViewData["BackgroundImages"] = new SelectList(backgroundContext.BackgroundFiles.OrderBy(orderBackgroundImage => orderBackgroundImage.WebLeftBackground), "BackgroundFileModelId", "WebLeftBackground");

                    // Список текстовых файлов
                    ViewData["Texts"] = new SelectList(textFileContext.Texts.OrderBy(orderText => orderText.TxtFileName), "TextInfoModelId", "TxtFileName");

                    // Список аудиофайлов
                    ViewData["AudioFiles"] = new SelectList(audioFileContext.AudioFiles.OrderBy(audioFile => audioFile.CaptionOfTextInAudioFile), "AudioInfoModelId", "CaptionOfTextInAudioFile");

                    // Список типов иконок
                    ViewData["IconTypes"] = new SelectList(iconTypeContext.IconTypes, "IconTypeModelId", "PathToIcon");

                    #endregion

                    return View(pageUpdate);
                }
            }
            else
            {
                pageUpdate.ImagePageHeadingId = null;
            }

            #endregion

            #region Изменить текст страницы

            pageUpdate.TextOfPage = editPage.TextOfPage.Trim();

            #endregion

            #endregion

            #region Сохранить изменения

            await pageInfoContext.SaveChangesInPageAsync();

            #endregion

            #region Переадресация на страницу информации о странице

            return RedirectToAction("DetailsPage", "PageInfo", new { pageId = pageUpdate.PageInfoModelId, Area = "Admin" });

            #endregion
        }
        else
        {
            return RedirectToAction("EditPage", "PageInfo", new { pageId = editPage.PageInfoModelId, Area = "Admin" });
        }
    }

    #endregion

    #region Удалить страницу из базы данных

    [HttpGet]
    public async Task<IActionResult> DeletePage(Guid? pageId)
    {
        if (pageId.HasValue)
        {
            if (await pageInfoContext.PagesInfoNoTracking.Where(page => page.PageInfoModelId == pageId).AnyAsync())
            {
                PageInfoModel deletePage = await pageInfoContext.PagesInfo
                    .Include(icon => icon.IconType)
                    .FirstAsync(page => page.PageInfoModelId == pageId);

                return View(deletePage);
            }
            else
            {
                return RedirectToAction(nameof(Index));
            }
        }
        else
        {
            return RedirectToAction(nameof(Index));
        }
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> DeletePage
        ([Bind(
                "PageInfoModelId," +
                "PageAsRazorPage," +
                "PageArea," +
                "Controller," +
                "Action," +
                "RoutData," +
                "PageFullPath," +
                "PagePathNickName," +
                "PagePathNickNameWithData," +
                "PagePathNickName2," +
                "PagePathNickName3," +
                "PagePathNickName4," +
                "PageLoc," +
                "PageTitle," +
                "PageDescription," +
                "PageKeyWords," +
                "PageLastmod," +
                "Changefreq," +
                "Priority," +
                "OgType," +
                "BackgroundFileModelId," +
                "ImageFileModelId," +
                "PageCardText," +
                "TextInfoId," +
                " AudioInfoId," +
                "PageHeading," +
                "ImagePageHeadingId," +
                "TextOfPage," +
                "PageFilter," +
                "SortOfPage," +
                "PageLinksByFilters," +
                "PageFilterOut," +
                "PhotoLinks," +
                "PhotoFilterOut," +
                "VideoLinks," +
                "VideoFilterOut," +
                "PageLinks," +
                "RefPages," +
                "PageLinks2," +
                "RefPages2," +
                "FilmFileModelId," +
                "IconTypeModelId"
        )]
        PageInfoDTOModel deletePage)
    {
        // Проверяем наличие ссылок на страницу в MovieInfoModel
        if (await movieContext.MovieFiles.Where(movie => movie.PageInfoModelId == deletePage.PageInfoModelId).AnyAsync())
        {
            MovieFileModel refMovie = await movieContext.MovieFiles.FirstAsync(movie => movie.PageInfoModelId == deletePage.PageInfoModelId);

            ModelState.AddModelError("PageTitle", $"На страницу ссылается фильм «{refMovie.MovieCaption}».");

            return View(await pageInfoContext.PagesInfoNoTracking.Include(icon => icon.IconType).FirstAsync(page => page.PageInfoModelId == deletePage.PageInfoModelId));
        }

        if (deletePage != null)
        {
            await pageInfoContext.DeletePageAsync(deletePage.PageInfoModelId);

            return RedirectToAction(nameof(Index));
        }
        else
        {
            return RedirectToAction(nameof(Index));
        }
    }

    #endregion

    // Объединяет поиск по нескольким фильтрам в один SQL-запрос.
    // EF Core транслирует выражение в OR с LIKE/CHARINDEX для SQL Server.
    private static IQueryable<PageInfoModel> FilterPagesByAnyValue(
        IQueryable<PageInfoModel> source,
        string propertyName,
        IReadOnlyList<string> filters)
    {
        var parameter = System.Linq.Expressions.Expression.Parameter(typeof(PageInfoModel), "page");
        var property = System.Linq.Expressions.Expression.Property(parameter, propertyName);
        var containsMethod = typeof(string).GetMethod(nameof(string.Contains), [typeof(string)])!;
        var lowerMethod = typeof(string).GetMethod(nameof(string.ToLower), Type.EmptyTypes)!;
        System.Linq.Expressions.Expression? predicate = null;

        foreach (string filter in filters)
        {
            var nonNull = System.Linq.Expressions.Expression.NotEqual(
                property, System.Linq.Expressions.Expression.Constant(null, typeof(string)));
            var contains = System.Linq.Expressions.Expression.Call(
                System.Linq.Expressions.Expression.Call(property, lowerMethod),
                containsMethod,
                System.Linq.Expressions.Expression.Constant(filter.ToLowerInvariant()));
            var clause = System.Linq.Expressions.Expression.AndAlso(nonNull, contains);
            predicate = predicate is null
                ? clause
                : System.Linq.Expressions.Expression.OrElse(predicate, clause);
        }

        if (predicate is null)
        {
            return source.Where(_ => false);
        }

        var lambda = System.Linq.Expressions.Expression.Lambda<Func<PageInfoModel, bool>>(
            predicate, parameter);
        return source.Where(lambda);
    }
}
