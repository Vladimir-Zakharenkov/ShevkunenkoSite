namespace ShevkunenkoSite.Controllers;

public class FilmsController
    (
    IFilmFileRepository filmContext,
    IImageFileRepository imageContext
    )
    : Controller
{
    #region Список фильмов

    [HttpGet]
    public async Task<IActionResult> Index
       (
       string? searchString,
       int pageNumber = 1
       )
    {
        var allFilmsSite = await filmContext.FilmFiles.Where(film => film.FilmInMainList == true).ToListAsync();

        if (!string.IsNullOrEmpty(searchString))
        {
            allFilmsSite = [.. allFilmsSite.FilmSiteSearch(searchString).OrderBy(filmSite => filmSite.FilmDatePublished)];
        }

        ItemsListViewModel itemList = new()
        {
            AllFilmFiles = [.. allFilmsSite
                 .Skip((pageNumber - 1) * DataConfig.NumberOfItemsPerPage)
                 .Take(DataConfig.NumberOfItemsPerPage)],

            #region Свойства PagingInfoViewModel

            TotalItems = allFilmsSite.Count,

            ItemsPerPage = DataConfig.NumberOfItemsPerPage,

            CurrentPage = pageNumber,

            SearchString = searchString ?? string.Empty,

            #endregion
        };

        return View(itemList);
    }

    #endregion

    #region Фильм

    [HttpGet]
    public async Task<IActionResult> Film(string? filmCaption, string? host)
    {
        if (string.IsNullOrEmpty(filmCaption) || !await filmContext.FilmFiles.Where(film => film.FilmCaption == filmCaption).AnyAsync())
        {
            return RedirectToAction(nameof(Index));
        }
        else
        {
            #region Инициализация фильма

            FilmFileModel filmItem = await filmContext.FilmFiles
                .Include(img => img.FilmImage)
                .Include(img => img.FilmPoster)
                .Include(film => film.FullFilm)
                    .ThenInclude(image => image!.FilmImage)
                .AsNoTracking()
                .FirstAsync(film => film.FilmCaption == filmCaption);

            #endregion

            #region Определяем текущий видеохостинг

            if (host == "yt" && filmItem.FilmYouTube != null)
            {
                filmItem.CurrentVideoHost = filmItem.FilmYouTube;
            }
            else if (host == "vk" && filmItem.FilmVkVideo != null)
            {
                filmItem.CurrentVideoHost = filmItem.FilmVkVideo;
            }
            else if (host == "ok" && filmItem.FilmOkVideo != null)
            {
                filmItem.CurrentVideoHost = filmItem.FilmOkVideo;
            }
            else if (host == "ml" && filmItem.FilmMailRuVideo != null)
            {
                filmItem.CurrentVideoHost = filmItem.FilmMailRuVideo;
            }
            else
            {
                filmItem.CurrentVideoHost = filmItem.FilmContentUrl;
            }

            #endregion

            #region Работа с кадрами фильма

            #region Кадры фильма

            // Картинки с фильтром == название фильма + #film-album#
            var listOfPictures = from m in imageContext.ImageFiles
               .Where(p => p.SearchFilter != null &&
                           p.SearchFilter.Contains(filmItem.FilmCaption + "#film-album#"))
                                 select m;

            filmItem.ListOfPictures = [.. listOfPictures];

            #endregion

            #region Кадры другого фильма

            // Если задан GUID фильма для кадров
            if (filmItem.FilmForPictureId != null
                && await filmContext.FilmFiles
                    .Where(film => film.FilmFileModelId == filmItem.FilmForPictureId)
                    .AnyAsync())
            {
                #region Инициализация фильма для кадров

                filmItem.FilmForPictureAround = await filmContext.FilmFiles
                    .AsNoTracking()
                    .FirstAsync(film => film.FilmFileModelId == filmItem.FilmForPictureId);

                #endregion

                // Картинки с фильтром == название фильма + #film-album#
                if (await imageContext.ImageFiles
                    .Where(img => img.SearchFilter != null &&
                                  img.SearchFilter.Contains(filmItem.FilmForPictureAround.FilmCaption + "#film-album#"))
                    .AnyAsync())
                {
                    listOfPictures = from m in imageContext.ImageFiles
                       .Where(p => p.SearchFilter != null &&
                                   p.SearchFilter.Contains(filmItem.FilmForPictureAround.FilmCaption + "#film-album#"))
                                     select m;

                    filmItem.ListOfPictures = [.. listOfPictures];
                }
            }

            #endregion

            #region Кадры слева и справа

            if (listOfPictures.Any())
            {
                List<ImageFileModel> framesAroundFilm = [.. listOfPictures.AsEnumerable().Shuffle()];

                if (framesAroundFilm.Count > 1 && framesAroundFilm.Count < DataConfig.NumberOfPicturesAround * 2)
                {
                    filmItem.FramesOnTheLeft = [.. framesAroundFilm.Take(framesAroundFilm.Count / 2)];

                    filmItem.FramesOnTheRight = [.. framesAroundFilm.Skip(framesAroundFilm.Count / 2)];
                }
                else if (framesAroundFilm.Count >= DataConfig.NumberOfPicturesAround * 2)
                {
                    filmItem.FramesOnTheLeft = [.. framesAroundFilm.Take(DataConfig.NumberOfPicturesAround)];

                    filmItem.FramesOnTheRight = [.. framesAroundFilm.Skip(DataConfig.NumberOfPicturesAround).Take(DataConfig.NumberOfPicturesAround)];
                }
                else
                {
                    filmItem.FramesOnTheLeft = framesAroundFilm;

                    filmItem.FramesOnTheRight = framesAroundFilm;
                }
            }
            else
            {
                filmItem.FramesOnTheLeft = [];

                filmItem.FramesOnTheRight = [];
            }

            #endregion

            #endregion

            return View(filmItem);
        }
    }

    #endregion

    #region Альбом из кадров фильма

    /// <summary>
    /// Альбом из кадров фильма или отдельный кадр.
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> FilmPhotoAlbum(
        Guid? imageId,
        string? filmCaption,
        int pageNumber = 1,
        bool showAI = true)
    {
        if (string.IsNullOrWhiteSpace(filmCaption))
        {
            return RedirectToAction(nameof(Index));
        }

        const string albumMarker = "#film-album#";
        const string noteMarker = "#film-note#";

        // Не заменяем ключ URL отображаемым заголовком.
        string albumFilter = (filmCaption + albumMarker).ToLowerInvariant();
        int itemsPerPage = Math.Max(1, DataConfig.NumberOfItemsPerPage);

        // Одна выборка для альбома. Сохраняем исходный порядок и правила фильтра.
        // AllImageFiles остаётся полным списком для совместимости с базовой моделью.
        ImageFileModel[] allItems = await imageContext.ImageFiles
            .AsNoTracking()
            .Where(p => p.SearchFilter != null &&
                        p.SearchFilter.ToLower().Contains(albumFilter))
            .OrderBy(p => p.SortOfPicture)
            .ThenBy(p => p.ImageFileModelId)
            .ToArrayAsync();

        if (allItems.Length == 0)
        {
            return RedirectToAction(nameof(Film), new { filmCaption, host = "ok" });
        }

        var (displayCaption, displayNote) = ParseAlbumFilter(
            allItems[0].SearchFilter,
            filmCaption,
            albumMarker,
            noteMarker);

        int totalPages = (allItems.Length - 1) / itemsPerPage + 1;

        PhotoAlbumViewModel photoAlbumView = new()
        {
            FilmCaption = filmCaption,
            CaptionOfAlbum = displayCaption ?? filmCaption,
            NoteForCaptionOfAlbum = displayNote,
            ShowAI = showAI,
            AlbumOrPhoto = !imageId.HasValue,
            AllImageFiles = [.. allItems],
            TotalItems = allItems.Length,
            ItemsPerPage = itemsPerPage
        };

        if (imageId.HasValue)
        {
            // Страница определяется по GUID, а не по параметру pageNumber.
            // Это гарантирует, что выбранный кадр входит в ItemsOnPage.
            Guid requestedId = imageId.Value;
            int currentIndex = Array.FindIndex(
                allItems,
                item => item.ImageFileModelId == requestedId);

            if (currentIndex < 0)
            {
                return RedirectToAction(nameof(Film), new { filmCaption });
            }

            ImageFileModel currentImage = allItems[currentIndex];
            pageNumber = currentIndex / itemsPerPage + 1;

            photoAlbumView.CurrentImageId = currentImage.ImageFileModelId;

            // Переключатель относится к большому изображению.
            // AI-миниатюра сама по себе не означает наличие AI-версии кадра.
            photoAlbumView.CurrentImageHasAI =
                !string.IsNullOrWhiteSpace(currentImage.WebImageFileNameAI) ||
                !string.IsNullOrWhiteSpace(currentImage.WebImageHDFileNameAI);

            // Стрелки работают по всему альбому, включая границы страниц.
            // Сохраняем циклическое перелистывание.
            if (allItems.Length > 1)
            {
                int previousIndex = currentIndex == 0
                    ? allItems.Length - 1
                    : currentIndex - 1;

                int nextIndex = currentIndex == allItems.Length - 1
                    ? 0
                    : currentIndex + 1;

                photoAlbumView.PreviousImageId =
                    allItems[previousIndex].ImageFileModelId;
                photoAlbumView.PreviousImagePage =
                    previousIndex / itemsPerPage + 1;

                photoAlbumView.NextImageId =
                    allItems[nextIndex].ImageFileModelId;
                photoAlbumView.NextImagePage =
                    nextIndex / itemsPerPage + 1;
            }
        }
        else if (pageNumber < 1 || pageNumber > totalPages)
        {
            // Сохраняем прежнее поведение: неверный номер — первая страница.
            return RedirectToAction(nameof(FilmPhotoAlbum),
                new { filmCaption, pageNumber = 1, showAI });
        }

        photoAlbumView.CurrentPage = pageNumber;
        photoAlbumView.ItemsOnPage = [.. allItems
            .Skip((pageNumber - 1) * itemsPerPage)
            .Take(itemsPerPage)];

        return View(photoAlbumView);
    }

    #endregion

    #region Скачать файл

    public async Task<IActionResult> DownloadFilm(string? filmFileName)
    {
        if (string.IsNullOrEmpty(filmFileName))
        {
            return RedirectToAction(nameof(Index));
        }

        bool exists = await filmContext.FilmFiles.AnyAsync(film => film.FilmFileName == filmFileName);

        if (!exists)
        {
            return RedirectToAction(nameof(Index));
        }

        string filePath = Path.Combine(DataConfig.MovieFoldersPath, filmFileName);

        return PhysicalFile(filePath, "application/octet-stream", filmFileName);
    }

    #endregion

    #region Метод определения Заголовка и Подзаголовка альбома

    private static (string? Caption, string? Note) ParseAlbumFilter(
        string? searchFilter,
        string filmCaption,
        string album,
        string note)
    {
        if (string.IsNullOrWhiteSpace(searchFilter))
        {
            return (null, null);
        }

        string key = filmCaption + album;

        string[] filters = searchFilter.Split(',',
            StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);

        // Ищем именно фильтр текущего альбома, не изменяя регистр текста.
        string? filterForCaption = Array.Find(filters,
            filter => filter.Contains(key, StringComparison.OrdinalIgnoreCase));

        if (filterForCaption is null)
        {
            return (null, null);
        }

        int captionIndex = filterForCaption.IndexOf(
            key, StringComparison.OrdinalIgnoreCase);

        if (captionIndex < 0)
        {
            return (null, null);
        }

        string caption = filterForCaption[..captionIndex].Trim();

        if (string.IsNullOrWhiteSpace(caption))
        {
            caption = filmCaption;
        }

        int noteStart = captionIndex + key.Length;
        int noteIndex = filterForCaption.IndexOf(
            note, noteStart, StringComparison.OrdinalIgnoreCase);

        string? noteText = noteIndex > noteStart
            ? filterForCaption[noteStart..noteIndex].Trim()
            : null;

        return (caption, string.IsNullOrWhiteSpace(noteText) ? null : noteText);
    }

    #endregion
}
