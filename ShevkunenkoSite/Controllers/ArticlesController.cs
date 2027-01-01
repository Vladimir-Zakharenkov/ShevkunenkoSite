using System.Text;
using ShevkunenkoSite.Models.DataModels;
using ShevkunenkoSite.Services.Infrastructure.Pdf;

namespace ShevkunenkoSite.Controllers;

public partial class ArticlesController(
    IBooksAndArticlesRepository articleContext,
    ITextInfoRepository textContext,
    IPageInfoRepository pageContext,
    IImageFileRepository imageFileContext,
    IFilmFileRepository filmContext,
    IWebHostEnvironment hostEnvironment) : Controller
{
    public IActionResult Index() => View();

    #region Страница статьи

    public async Task<IActionResult> Article(Guid? articleId, int? pageNumber, bool? scan)
    {
        if (articleId is not Guid id || id == Guid.Empty ||
            pageNumber is not int number || number < 0)
        {
            return RedirectToAction(nameof(Index));
        }

        CancellationToken cancellationToken = HttpContext.RequestAborted;

        #region Экземпляр книги или статьи

        // Загружаем запись один раз, вместе со связанным фильмом.
        // Синхронный First() и дополнительный AnyAsync() не требуются.
        var bookOrArticleItem = await articleContext.BooksAndArticles
            .AsNoTracking()
            .Include(article => article.LogoOfArticle)
            .Include(article => article.ScanOfArticle)
            .Include(article => article.VideoForBookOrArticle)
            .Include(article => article.FilmForBookOrArticle)
            .FirstOrDefaultAsync(article => article.BooksAndArticlesModelId == id,
                cancellationToken);

        if (bookOrArticleItem == null ||
            bookOrArticleItem.NumberOfPages is not int lastPage ||
            number > lastPage)
        {
            return RedirectToAction(nameof(Index));
        }

        #endregion

        #region Текст страницы

        var textForBookOrArticle = await textContext.Texts
            .AsNoTracking()
            .FirstOrDefaultAsync(text => text.BooksAndArticlesModelId == id &&
                                        text.SequenceNumber == number,
                cancellationToken);

        if (textForBookOrArticle == null)
        {
            // Если у статьи вообще нет текстовых страниц, можно
            // открыть скан. Сохраняем прежние условия этого режима.
            if (scan == true &&
                !await textContext.Texts
                    .AsNoTracking()
                    .AnyAsync(text => text.BooksAndArticlesModelId == id,
                        cancellationToken))
            {
                var scanFrames = await GetFramesAroundArticleAsync(
                    bookOrArticleItem,
                    includeArticleImages: false,
                    cancellationToken: cancellationToken);

                ArticleViewModel scanForArticle = new()
                {
                    BookOrArticle = bookOrArticleItem,
                    PageInfo = await pageContext.GetPageInfoByPathAsync(HttpContext),
                    HtmlText = null,
                    PageNumber = null,
                    Scan = true,
                    FramesAroundMainContent = scanFrames
                };

                return View("Article", scanForArticle);
            }

            return RedirectToAction(nameof(Index));
        }

        // Сначала HTML из БД, при отсутствии — резервный HTML-файл.
        string? textWithMarkUp = await textForBookOrArticle
            .ReadHtmlTextAsync(hostEnvironment, cancellationToken);

        if (textWithMarkUp == null)
        {
            return RedirectToAction(nameof(Index));
        }

        #endregion

        #region Кадры слева и справа

        FramesAroundMainContentModel framesAroundMainContent =
            await GetFramesAroundArticleAsync(
                bookOrArticleItem,
                includeArticleImages: true,
                cancellationToken: cancellationToken);

        #endregion

        #region ViewModel

        ArticleViewModel bookOrArticle = new()
        {
            BookOrArticle = bookOrArticleItem,
            PageInfo = await pageContext.GetPageInfoByPathAsync(HttpContext),
            HtmlText = textWithMarkUp,
            PageNumber = number,
            Scan = scan,
            FramesAroundMainContent = framesAroundMainContent
        };

        #endregion

        return View("Article", bookOrArticle);
    }

    #endregion

    #region Кадры слева и справа от статьи

    private const string SearchCollation = "Cyrillic_General_100_CI_AS";
    private const string FilmAlbumMarker = "#film-album#";

    private async Task<FramesAroundMainContentModel> GetFramesAroundArticleAsync(
        BooksAndArticlesModel bookOrArticle,
        bool includeArticleImages,
        CancellationToken cancellationToken)
    {
        FramesAroundMainContentModel frames = new()
        {
            FramesOnTheLeft = [],
            FramesOnTheRight = []
        };

        // Не устанавливаем название альбома до получения его кадров.
        // При отсутствии кадров или показе обычных иллюстраций
        // Article.cshtml должен выполнить ветку else.
        ViewData["FilmFramesAlbumCaption"] = null;

        #region Кадры киноальбома

        if (bookOrArticle.FilmForBookOrArticle is { } film)
        {
            string? albumCaption = film.FilmCaption;
            ImageFileModel[] imageItems = [];

            // FilmForPictureId может указывать на другой фильм,
            // из альбома которого используются кадры на странице Film.
            if (film.FilmForPictureId is Guid pictureFilmId &&
                pictureFilmId != Guid.Empty &&
                pictureFilmId != film.FilmFileModelId)
            {
                string? pictureFilmCaption = await filmContext.FilmFiles
                    .AsNoTracking()
                    .Where(item => item.FilmFileModelId == pictureFilmId)
                    .Select(item => item.FilmCaption)
                    .FirstOrDefaultAsync(cancellationToken);

                if (!string.IsNullOrWhiteSpace(pictureFilmCaption))
                {
                    imageItems = await GetFilmAlbumFramesAsync(
                        pictureFilmCaption, cancellationToken);

                    // Название для URL обязано совпадать с тем
                    // альбомом, из которого фактически выбраны кадры.
                    if (imageItems.Length > 0)
                    {
                        albumCaption = pictureFilmCaption;
                    }
                }
            }

            // Если дополнительный альбом не найден или пуст,
            // берём собственный альбом связанного фильма.
            if (imageItems.Length == 0 &&
                !string.IsNullOrWhiteSpace(albumCaption))
            {
                imageItems = await GetFilmAlbumFramesAsync(
                    albumCaption, cancellationToken);
            }

            if (imageItems.Length > 0 &&
                !string.IsNullOrWhiteSpace(albumCaption))
            {
                ViewData["FilmFramesAlbumCaption"] = albumCaption;

                imageItems = [.. imageItems.Shuffle()];

                // Как в FilmsController.Film: учитываем ограничение
                // количества кадров на каждой стороне.
                int maxPerSide = Math.Max(1, DataConfig.NumberOfPicturesAround);

                if (imageItems.Length == 1)
                {
                    // Один существующий кадр показываем с обеих сторон,
                    // как и на обычной странице фильма.
                    frames.FramesOnTheLeft = [.. imageItems];
                    frames.FramesOnTheRight = [.. imageItems];
                }
                else
                {
                    int leftCount = Math.Min(
                        maxPerSide, imageItems.Length / 2);

                    frames.FramesOnTheLeft =
                        [.. imageItems.Take(leftCount)];

                    frames.FramesOnTheRight =
                        [.. imageItems.Skip(leftCount).Take(maxPerSide)];
                }

                return frames;
            }
        }

        #endregion

        #region Обычные иллюстрации статьи

        // Если фильм отсутствует либо в обоих киноальбомах нет кадров,
        // сохраняем прежний поиск иллюстраций по названию статьи.
        // ViewData["FilmFramesAlbumCaption"] по-прежнему равно null.
        if (!includeArticleImages ||
            string.IsNullOrWhiteSpace(bookOrArticle.CaptionOfText))
        {
            return frames;
        }

        string articleCaption = bookOrArticle.CaptionOfText;

        var articleImages = await imageFileContext.ImageFiles
            .AsNoTracking()
            .Where(img => img.SearchFilter != null &&
                EF.Functions.Collate(img.SearchFilter, SearchCollation)
                    .Contains(articleCaption))
            .ToArrayAsync(cancellationToken);

        articleImages = [.. articleImages.Shuffle()];

        if (articleImages.Length > 1)
        {
            int leftCount = articleImages.Length / 2;

            frames.FramesOnTheLeft =
                [.. articleImages.Take(leftCount)];

            frames.FramesOnTheRight =
                [.. articleImages.Skip(leftCount)];
        }

        return frames;

        #endregion
    }

    private async Task<ImageFileModel[]> GetFilmAlbumFramesAsync(
        string filmCaption,
        CancellationToken cancellationToken)
    {
        // Точно такой же ключ и способ поиска, как в существующем
        // FilmsController.FilmPhotoAlbum. Это важно: GUID каждого кадра
        // должен действительно присутствовать в целевом киноальбоме.
        string albumFilter = (filmCaption + FilmAlbumMarker).ToLowerInvariant();

        // CA1862 неприменимо к этому SQL-запросу. Вариант Contains
        // с StringComparison не переводится стандартным EF Core
        // SQL Server. Сохраняем одинаковую фильтрацию с FilmPhotoAlbum.
#pragma warning disable CA1862
        return await imageFileContext.ImageFiles
            .AsNoTracking()
            .Where(img => img.SearchFilter != null &&
                img.SearchFilter.ToLower().Contains(albumFilter))
            .ToArrayAsync(cancellationToken);
#pragma warning restore CA1862
    }

    #endregion

    #region Скачать всю статью в TXT или PDF

    [HttpGet]
    public async Task<IActionResult> DownloadArticleTxt(Guid? articleId)
    {
        var (export, error) = await LoadArticleExportAsync(articleId);

        if (error != null)
        {
            return error;
        }

        var data = export!;

        // Сохраняем прежний формат TXT: заголовок и автор один раз,
        // затем содержимое всех страниц в их исходном порядке.
        var result = new StringBuilder();
        result.Append(data.Title).Append("\r\n");

        if (!string.IsNullOrWhiteSpace(data.Author))
        {
            result.Append(data.Author).Append("\r\n");
        }

        foreach (string pageBody in data.PageBodies)
        {
            result.Append("\r\n")
                  .Append(pageBody)
                  .Append("\r\n");
        }

        // UTF-8 с BOM и CRLF.
        Encoding encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: true);
        byte[] content = encoding.GetBytes(result.ToString());
        byte[] preamble = encoding.GetPreamble();
        byte[] bytes = new byte[preamble.Length + content.Length];

        preamble.CopyTo(bytes, 0);
        content.CopyTo(bytes, preamble.Length);

        return File(bytes, "text/plain; charset=utf-8", data.FileName + ".txt");
    }

    [HttpGet]
    public async Task<IActionResult> DownloadArticlePdf(Guid? articleId)
    {
        var (export, error) = await LoadArticleExportAsync(articleId, includeHtml: true);

        if (error != null)
        {
            return error;
        }

        var data = export!;
        CancellationToken cancellationToken = HttpContext.RequestAborted;

        // PDF использует HTML, чтобы сохранить настоящие ссылки.
        // Если HTML отсутствует, используется текст TXT.
        byte[] bytes = ArticlePdfBuilder.Create(
            data.Title,
            data.Author,
            data.PdfPages,
            cancellationToken);

        cancellationToken.ThrowIfCancellationRequested();

        return File(bytes, "application/pdf", data.FileName + ".pdf");
    }

    private sealed record ArticleExport(
        string Title,
        string Author,
        IReadOnlyList<string> PageBodies,
        IReadOnlyList<ArticlePdfPage> PdfPages,
        string FileName);

    // Общий загрузчик для TXT и PDF.
    private async Task<(ArticleExport? Export, IActionResult? Error)>
        LoadArticleExportAsync(Guid? articleId, bool includeHtml = false)
    {
        if (articleId is not Guid id || id == Guid.Empty)
        {
            return (null, BadRequest("Не указан идентификатор статьи."));
        }

        CancellationToken cancellationToken = HttpContext.RequestAborted;

        // Получаем только метаданные статьи, без связанных изображений и видео.
        var article = await articleContext.BooksAndArticles
            .AsNoTracking()
            .Where(item => item.BooksAndArticlesModelId == id)
            .Select(item => new
            {
                item.TypeOfText,
                item.CaptionOfText,
                item.AuthorOfText,
                item.NumberOfPages
            })
            .FirstOrDefaultAsync(cancellationToken);

        if (article == null ||
            !string.Equals(article.TypeOfText, "article", StringComparison.OrdinalIgnoreCase))
        {
            return (null, NotFound("Статья не найдена."));
        }

        // TXT не требует HTML. Для PDF дополнительно получаем HTML,
        // чтобы восстановить расположение и адреса ссылок.
        // Навигационные свойства и изображения не загружаются.
        var pages = await textContext.Texts
            .AsNoTracking()
            .Where(text => text.BooksAndArticlesModelId == id &&
                           text.SequenceNumber.HasValue &&
                           text.SequenceNumber.Value >= 0)
            .OrderBy(text => text.SequenceNumber)
            .ThenBy(text => text.TextInfoModelId)
            .Select(text => new TextInfoModel
            {
                TextInfoModelId = text.TextInfoModelId,
                SequenceNumber = text.SequenceNumber,
                ClearText = text.ClearText,
                TxtFileName = text.TxtFileName,
                HtmlText = includeHtml ? text.HtmlText : null,
                HtmlFileName = includeHtml ? text.HtmlFileName : string.Empty,
                FolderForText = text.FolderForText
            })
            .ToListAsync(cancellationToken);

        if (pages.Count == 0)
        {
            return (null, NotFound("У этой статьи нет текстовых страниц для скачивания."));
        }

        // Учитываем существующую в проекте нумерацию: первая страница
        // может иметь номер 0, 1 или другой фактический номер.
        // Дубликаты и разрывы не позволяют считать файл полным.
        int previousNumber = pages[0].SequenceNumber.GetValueOrDefault();

        foreach (var page in pages.Skip(1))
        {
            int currentNumber = page.SequenceNumber.GetValueOrDefault();

            if (currentNumber == previousNumber)
            {
                return (null, Conflict($"В базе несколько записей страницы {currentNumber}. " +
                                "Исправьте нумерацию текста статьи."));
            }

            if (currentNumber != previousNumber + 1)
            {
                return (null, Conflict($"Отсутствует страница {previousNumber + 1}. " +
                                "Полный файл статьи не сформирован."));
            }

            previousNumber = currentNumber;
        }

        if (article.NumberOfPages is int lastPage && lastPage != previousNumber)
        {
            return (null, Conflict("Нумерация страниц статьи не соответствует указанному количеству страниц. " +
                            "Полный файл статьи не сформирован."));
        }

        string sourceTitle = NormalizeArticleHeading(article.CaptionOfText);
        string title = sourceTitle.Length > 0 ? sourceTitle : "Статья";
        string author = NormalizeArticleHeading(article.AuthorOfText);

        var pageBodies = new List<string>(pages.Count);
        var pdfPages = new List<ArticlePdfPage>(includeHtml ? pages.Count : 0);

        // PDF распространяется отдельно от сайта: ссылки должны вести
        // на основной публичный домен, а не на localhost или Host запроса.
        var publicSite = new Uri("https://shevkunenko.ru/");

        foreach (var page in pages)
        {
            cancellationToken.ThrowIfCancellationRequested();

            // БД -> резервный TXT, как и в остальных разделах сайта.
            string? clearText = await page.ReadClearTextAsync(
                hostEnvironment, cancellationToken);

            if (string.IsNullOrWhiteSpace(clearText?.TrimStart('\uFEFF')))
            {
                return (null, Conflict($"Текстовая версия страницы {page.SequenceNumber} отсутствует. " +
                                "Добавьте TXT в базе данных или резервном файле."));
            }

            // Удаляем только совпадающий заголовок в начале страницы.
            // Совпадения внутри основного текста не изменяются.
            string pageBody = RemoveRepeatedArticleHeading(clearText!, sourceTitle, author);

            if (pageBody.Length > 0)
            {
                pageBodies.Add(pageBody);
            }

            if (includeHtml)
            {
                string? html = await page.ReadHtmlTextAsync(
                    hostEnvironment, cancellationToken);

                // Формируем адрес именно исходной страницы статьи,
                // чтобы правильно разрешать /path, ../path, ?query и #anchor.
                string pagePath = Url.Action(nameof(Article), "Articles", new
                {
                    articleId = id,
                    pageNumber = page.SequenceNumber,
                    scan = false
                }) ?? $"/Articles/Article?articleId={id:D}&pageNumber={page.SequenceNumber}&scan=false";

                Uri pageUrl = new(publicSite, pagePath);

                pdfPages.Add(new ArticlePdfPage(pageBody, html, pageUrl));
            }
        }

        return (new ArticleExport(
            title,
            author,
            pageBodies,
            pdfPages,
            CreateArticleFileName(title, id)), null);
    }

    private static string NormalizeArticleHeading(string? value)
    {
        return string.Join(" ",
            (value ?? string.Empty)
                .Trim()
                .TrimStart('\uFEFF')
                .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }

    private static string RemoveRepeatedArticleHeading(
        string text, string title, string author)
    {
        string[] lines = text
            .TrimStart('\uFEFF')
            .Replace("\r\n", "\n")
            .Replace('\r', '\n')
            .Split('\n');

        int start = 0;
        int end = lines.Length;

        while (start < end && string.IsNullOrWhiteSpace(lines[start]))
        {
            start++;
        }

        while (end > start && string.IsNullOrWhiteSpace(lines[end - 1]))
        {
            end--;
        }

        int SkipEmptyLines(int index)
        {
            while (index < end && string.IsNullOrWhiteSpace(lines[index]))
            {
                index++;
            }

            return index;
        }

        // Заголовок в TXT иногда разбит на несколько строк.
        // Сравниваем только первые последовательные непустые строки
        // с полным названием, без учёта регистра и различий пробелов.
        bool TryMatch(int index, string heading, out int nextIndex)
        {
            nextIndex = index;

            if (string.IsNullOrWhiteSpace(heading))
            {
                return false;
            }

            var accumulated = new StringBuilder();

            for (int i = index; i < end; i++)
            {
                string line = NormalizeArticleHeading(lines[i]);

                if (line.Length == 0)
                {
                    break;
                }

                if (accumulated.Length > 0)
                {
                    accumulated.Append(' ');
                }

                accumulated.Append(line);
                string candidate = accumulated.ToString();

                if (string.Equals(candidate, heading, StringComparison.OrdinalIgnoreCase))
                {
                    nextIndex = SkipEmptyLines(i + 1);
                    return true;
                }

                // Не захватываем первый абзац, если он не является
                // точным продолжением заголовка.
                if (!heading.StartsWith(candidate + " ", StringComparison.OrdinalIgnoreCase))
                {
                    break;
                }
            }

            return false;
        }

        // Вариант 1: название, затем автор (если он есть).
        if (TryMatch(start, title, out int afterTitle))
        {
            start = afterTitle;

            if (TryMatch(start, author, out int afterAuthor))
            {
                start = afterAuthor;
            }
        }
        // Вариант 2: автор, затем название.
        else if (TryMatch(start, author, out int afterLeadingAuthor) &&
                 TryMatch(afterLeadingAuthor, title, out int afterAuthorAndTitle))
        {
            start = afterAuthorAndTitle;
        }

        // Сохраняем переносы строк и абзацы оригинального TXT.
        return string.Join("\r\n", lines, start, end - start);
    }

    private static string CreateArticleFileName(string title, Guid articleId)
    {
        // Явно учитываем запрещённые в Windows символы,
        // независимо от операционной системы веб-сервера.
        const string invalidChars = "<>:\"/\\|?*";

        string name = new string([.. title.Select(ch =>
            char.IsControl(ch) || invalidChars.Contains(ch) ? '_' : ch)])
            .Trim(' ', '.');

        if (name.Length > 120)
        {
            name = name[..120];

            if (name.Length > 0 && char.IsHighSurrogate(name[^1]))
            {
                name = name[..^1];
            }

            name = name.TrimEnd(' ', '.');
        }

        if (string.IsNullOrWhiteSpace(name))
        {
            name = articleId.ToString("N");
        }

        // Имена устройств Windows недопустимы даже с расширением.
        string deviceName = name.Split('.', 2)[0]
            .TrimEnd()
            .ToUpperInvariant();

        if (deviceName is "CON" or "PRN" or "AUX" or "NUL" ||
            (deviceName.Length == 4 &&
             (deviceName.StartsWith("COM", StringComparison.Ordinal) ||
              deviceName.StartsWith("LPT", StringComparison.Ordinal)) &&
             "123456789¹²³".Contains(deviceName[3])))
        {
            name = "_" + name;
        }

        return name;
    }

    #endregion
}
