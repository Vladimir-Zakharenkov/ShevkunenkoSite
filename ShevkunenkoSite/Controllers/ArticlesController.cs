namespace ShevkunenkoSite.Controllers;

public class ArticlesController(
    IBooksAndArticlesRepository articleContext,
    ITextInfoRepository textContext,
    IPageInfoRepository pageContext,
    IImageFileRepository imageFileContext,
    IFilmFileRepository filmContext,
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
                       .Include(film => film.FilmForBookOrArticle)
                       .FirstAsync(article => article.BooksAndArticlesModelId == articleId),

                    PageInfo = await pageContext.GetPageInfoByPathAsync(HttpContext),

                    HtmlText = null,

                    PageNumber = null,

                    Scan = true
                };

                // Для статей, у которых есть только скан, также показываем
                // кадры связанного фильма, если связь и альбом существуют.
                scanForArticle.FramesAroundMainContent = await GetFramesAroundArticleAsync(
                    scanForArticle.BookOrArticle,
                    includeArticleImages: false);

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

            FramesAroundMainContentModel framesAroundMainContent =
                await GetFramesAroundArticleAsync(bookOrArticleItem);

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

    #region Кадры слева и справа от статьи

    private async Task<FramesAroundMainContentModel> GetFramesAroundArticleAsync(
        BooksAndArticlesModel bookOrArticle,
        bool includeArticleImages = true)
    {
        CancellationToken cancellationToken = HttpContext.RequestAborted;

        FramesAroundMainContentModel frames = new()
        {
            FramesOnTheLeft = [],
            FramesOnTheRight = []
        };

        // Название альбома используется для ссылок из Article.cshtml.
        // Оно должно соответствовать именно тем кадрам, которые мы выбрали.
        ViewData["FilmFramesAlbumCaption"] = null;

        if (bookOrArticle.FilmForBookOrArticle is { } film)
        {
            #region Кадры связанного фильма

            string albumCaption = film.FilmCaption;

            ImageFileModel[] imageItems = [];

            // На странице Film.cshtml кадры могут принадлежать другому фильму.
            // Используем его альбом только тогда, когда в нём действительно есть кадры.
            if (film.FilmForPictureId is Guid pictureFilmId
                && pictureFilmId != Guid.Empty
                && pictureFilmId != film.FilmFileModelId)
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

                    if (imageItems.Length > 0)
                    {
                        albumCaption = pictureFilmCaption;
                    }
                }
            }

            // Если другой альбом не задан или пуст, берём собственные кадры фильма.
            if (imageItems.Length == 0 && !string.IsNullOrWhiteSpace(albumCaption))
            {
                imageItems = await GetFilmAlbumFramesAsync(
                    albumCaption, cancellationToken);
            }

            if (imageItems.Length == 0)
            {
                return frames;
            }

            ViewData["FilmFramesAlbumCaption"] = albumCaption;

            imageItems = [.. imageItems.Shuffle()];

            int maxPerSide = Math.Max(1, DataConfig.NumberOfPicturesAround);

            // Распределение кадров аналогично методу FilmsController.Film.
            if (imageItems.Length == 1)
            {
                // Если кадр всего один, показываем его с обеих сторон.
                frames.FramesOnTheLeft = [.. imageItems];
                frames.FramesOnTheRight = [.. imageItems];
            }
            else
            {
                int leftCount = Math.Min(maxPerSide, imageItems.Length / 2);

                frames.FramesOnTheLeft = [.. imageItems.Take(leftCount)];
                frames.FramesOnTheRight = [.. imageItems.Skip(leftCount).Take(maxPerSide)];
            }

            #endregion
        }
        else if (includeArticleImages && !string.IsNullOrWhiteSpace(bookOrArticle.CaptionOfText))
        {
            #region Картинки обычной статьи (прежнее поведение)

            string articleCaption = bookOrArticle.CaptionOfText.ToLower();

            var imageItems = await imageFileContext.ImageFiles
                .AsNoTracking()
                .Where(img => img.SearchFilter != null &&
                              img.SearchFilter.ToLower().Contains(articleCaption))
                .ToArrayAsync(cancellationToken);

            imageItems = [.. imageItems.Shuffle()];

            if (imageItems.Length > 1)
            {
                frames.FramesOnTheLeft = [.. imageItems.Take(imageItems.Length / 2)];
                frames.FramesOnTheRight = [.. imageItems.Skip(imageItems.Length / 2)];
            }

            #endregion
        }

        return frames;
    }

    private async Task<ImageFileModel[]> GetFilmAlbumFramesAsync(
        string filmCaption,
        CancellationToken cancellationToken)
    {
        // Тот же фильтр, что и в FilmsController.FilmPhotoAlbum:
        // каждый показанный GUID будет принадлежать альбому, на который ведёт ссылка.
        string albumFilter = (filmCaption + "#film-album#").ToLowerInvariant();

        return await imageFileContext.ImageFiles
            .AsNoTracking()
            .Where(img => img.SearchFilter != null &&
                          img.SearchFilter.ToLower().Contains(albumFilter))
            .ToArrayAsync(cancellationToken);
    }

    #endregion
}
