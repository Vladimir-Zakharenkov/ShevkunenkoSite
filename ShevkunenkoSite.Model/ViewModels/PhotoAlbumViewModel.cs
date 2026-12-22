namespace ShevkunenkoSite.Models.ViewModels;

public class PhotoAlbumViewModel : ItemsListViewModel
{
    #region Заголовок альбома

    /// <summary>
    /// Заголовок альбома
    /// </summary>
    public string CaptionOfAlbum { get; set; } = string.Empty;

    #endregion

    #region Исходный ключ альбома для формирования URL
    /// <summary>
    /// Исходный ключ альбома для формирования URL
    /// </summary>
    public string FilmCaption { get; set; } = string.Empty;

    #endregion

    #region Примечание для заголовка альбома

    /// <summary>
    /// Примечание под заголовком альбома
    /// </summary>
    public string? NoteForCaptionOfAlbum { get; set; }

    #endregion

    #region Список объектов

    /// <summary>
    /// Список картинок на странице
    /// </summary>
    public ImageFileModel[] ItemsOnPage { get; set; } = [];

    #endregion

    #region Id (Guid) текущей картинки

    /// <summary>
    /// Id (Guid) текущей картинки 
    /// </summary>
    public Guid? CurrentImageId { get; set; }

    #endregion

    #region Страница альбома (true) или страница картинки (false)

    /// <summary>
    /// true - страница альбома, 
    /// false — страница картинки
    /// </summary>
    public bool AlbumOrPhoto { get; set; }

    #endregion

    #region Показывать AI-версии картинок

    /// <summary>
    /// Показывать AI-версии картинок (webimageAI, webhdAI, webicon300AI, ...).
    /// false — обычные webimage, webicon300, ...
    /// </summary>
    public bool ShowAI { get; set; } = true;

    #endregion

    #region Есть ли у текущей картинки AI-варианты

    /// <summary>
    /// Для FilmPhotoAlbum: у текущего кадра есть большое AI-изображение
    /// (обычное или HD). Используется для переключателя AI/Оригинал.
    /// Остальные потребители модели могут устанавливать свойство самостоятельно.
    /// </summary>
    public bool CurrentImageHasAI { get; set; } = false;

    #endregion

    #region Навигация по кадрам фильма

    /// <summary>
    /// GUID предыдущего кадра во всём альбоме; null, если кадр один.
    /// </summary>
    public Guid? PreviousImageId { get; set; }

    /// <summary>
    /// Номер страницы, на которой находится предыдущий кадр.
    /// </summary>
    public int PreviousImagePage { get; set; }

    /// <summary>
    /// GUID следующего кадра во всём альбоме; null, если кадр один.
    /// </summary>
    public Guid? NextImageId { get; set; }

    /// <summary>
    /// Номер страницы, на которой находится следующий кадр.
    /// </summary>
    public int NextImagePage { get; set; }

    #endregion
}
