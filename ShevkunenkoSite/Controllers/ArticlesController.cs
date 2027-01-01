using System.Text;
using ShevkunenkoSite.Models.DataModels;
using ShevkunenkoSite.Services.Infrastructure.Pdf;

namespace ShevkunenkoSite.Controllers;

public partial class ArticlesController(
    IBooksAndArticlesRepository articleContext,
    ITextInfoRepository textContext,
    IPageInfoRepository pageContext,
    IImageFileRepository imageFileContext,
    IWebHostEnvironment hostEnvironment) : Controller
{
    public IActionResult Index() => View();

    public async Task<IActionResult> Article(Guid? articleId, int? pageNumber, bool? scan)
    {
        if (articleId != null
            && await articleContext.BooksAndArticles.Where(article => article.BooksAndArticlesModelId == articleId).AnyAsync()
            && pageNumber != null
            && pageNumber > -1
            && pageNumber <= articleContext.BooksAndArticles.First(article => article.BooksAndArticlesModelId == articleId).NumberOfPages)
        {
            #region Если есть только скан

            if (!await textContext.Texts.Where(text => text.BooksAndArticlesModelId == articleId).AnyAsync() & scan == true)
            {
                ArticleViewModel scanForArticle = new()
                {
                    BookOrArticle = await articleContext.BooksAndArticles
                       .Include(logo => logo.LogoOfArticle)
                       .Include(scan => scan.ScanOfArticle)
                       .Include(movie => movie.VideoForBookOrArticle)
                       .FirstAsync(article => article.BooksAndArticlesModelId == articleId),

                    PageInfo = await pageContext.GetPageInfoByPathAsync(HttpContext),

                    HtmlText = null,

                    PageNumber = null,

                    Scan = true
                };

                return View("Article", scanForArticle);
            }

            #endregion

            #region Если для статьи или книги отсутствует текст

            var textForBookOrArticle = await textContext.Texts
                .FirstOrDefaultAsync(text => text.BooksAndArticlesModelId == articleId &&
                                            text.SequenceNumber == pageNumber,
                    HttpContext.RequestAborted);

            if (textForBookOrArticle == null)
            {
                return RedirectToAction(nameof(Index));
            }

            // Сначала HTML из БД, при отсутствии — существующий HTML-файл.
            var textWithMarkUp = await textForBookOrArticle
                .ReadHtmlTextAsync(hostEnvironment, HttpContext.RequestAborted);

            if (textWithMarkUp == null)
            {
                return RedirectToAction(nameof(Index));
            }

            #endregion

            #region Экземпляр  книги или статьи

            var bookOrArticleItem = await articleContext.BooksAndArticles
                        .Include(logo => logo.LogoOfArticle)
                        .Include(scan => scan.ScanOfArticle)
                        .Include(movie => movie.VideoForBookOrArticle)
                        .Include(film => film.FilmForBookOrArticle)
                        .FirstAsync(article => article.BooksAndArticlesModelId == articleId);

            #endregion

            #region Кадры слева и справа

            FramesAroundMainContentModel framesAroundMainContent = new();

            var imageItems = await imageFileContext.ImageFiles
                .AsNoTracking()
                .Where(img => img.SearchFilter != null &&
                    EF.Functions.Collate(
                        img.SearchFilter,
                        "Cyrillic_General_100_CI_AS")
                    .Contains(bookOrArticleItem.CaptionOfText))
                .ToArrayAsync();

            imageItems = [.. imageItems.Shuffle()];

            if (imageItems.Length > 1)
            {
                framesAroundMainContent.FramesOnTheLeft =
                    [.. imageItems.Take(imageItems.Length / 2)];

                framesAroundMainContent.FramesOnTheRight =
                    [.. imageItems.Skip(imageItems.Length / 2)];
            }

            #endregion

            #region ViewModel

            ArticleViewModel bookOrArticle = new()
            {
                BookOrArticle = bookOrArticleItem,

                PageInfo = await pageContext.GetPageInfoByPathAsync(HttpContext),

                HtmlText = textWithMarkUp,

                PageNumber = pageNumber,

                Scan = scan,

                FramesAroundMainContent = framesAroundMainContent
            };

            #endregion

            return View("Article", bookOrArticle);
        }
        else
        {
            return RedirectToAction(nameof(Index));
        }
    }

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
