using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;
using ShevkunenkoSite.Services.Extensions;
using System.Text;

namespace ShevkunenkoSite.Areas.Admin.Controllers;

[Area("Admin")]
[Authorize]
public class TextInfoController(
    ITextInfoRepository textContext,
    IBooksAndArticlesRepository bookContext,
    IMovieFileRepository movieContext,
    IAudioInfoRepository audioFIleContext,
    IWebHostEnvironment hostEnvironment) : Controller
{
    private const string EditableFields =
        "TextDescription,ClearText,HtmlText,TxtFileFormFile,HtmlFileFormFile," +
        "FolderForText,NewTextFolder,BooksAndArticlesModelId,SequenceNumber,AudioInfoModelId";

    // Ограничение размера одного загружаемого текстового файла (16 МиБ).
    private const int MaxTextFileBytes = 16 * 1024 * 1024;
    private const long MaxRequestBytes = 40L * 1024 * 1024;

    private CancellationToken RequestToken => HttpContext.RequestAborted;

    private string TextsRoot => Path.GetFullPath(Path.Combine(
        hostEnvironment.WebRootPath,
        NormalizeSeparators(DataConfig.TextsFolderPath).TrimStart(Path.DirectorySeparatorChar)));

    #region Список текстов

    public async Task<IActionResult> Index(string? searchString, int pageNumber = 1)
    {
        pageNumber = Math.Max(1, pageNumber);
        int pageSize = DataConfig.NumberOfItemsPerPage;
        int totalItems;
        TextInfoModel[] texts;

        var query = textContext.Texts.AsNoTracking();

        if (string.IsNullOrWhiteSpace(searchString))
        {
            // Не загружаем nvarchar(max) для обычного списка.
            totalItems = await query.CountAsync(RequestToken);
            texts = await query
                .OrderBy(t => t.TextDescription)
                .ThenBy(t => t.TextInfoModelId)
                .Skip((pageNumber - 1) * pageSize)
                .Take(pageSize)
                .Select(t => new TextInfoModel
                {
                    TextInfoModelId = t.TextInfoModelId,
                    TextDescription = t.TextDescription,
                    TxtFileName = t.TxtFileName,
                    HtmlFileName = t.HtmlFileName
                })
                .ToArrayAsync(RequestToken);
        }
        else
        {
            // Поиск использует ClearText; HTML для поиска не нужен.
            var candidates = await query
                .Select(t => new TextInfoModel
                {
                    TextInfoModelId = t.TextInfoModelId,
                    TextDescription = t.TextDescription,
                    FolderForText = t.FolderForText,
                    TxtFileName = t.TxtFileName,
                    HtmlFileName = t.HtmlFileName,
                    ClearText = t.ClearText
                })
                .ToListAsync(RequestToken);

            var matches = candidates.TextSearch(searchString, hostEnvironment)
                .OrderBy(t => t.TextDescription)
                .ThenBy(t => t.TextInfoModelId)
                .ToArray();

            totalItems = matches.Length;
            texts = matches.Skip((pageNumber - 1) * pageSize).Take(pageSize).ToArray();
        }

        return View(new ItemsListViewModel
        {
            AllTextFiles = texts,
            TotalItems = totalItems,
            ItemsPerPage = pageSize,
            CurrentPage = pageNumber,
            SearchString = searchString ?? string.Empty
        });
    }

    #endregion

    #region Информация о тексте

    public async Task<IActionResult> DetailsText(Guid? textId)
    {
        var text = await FindForDisplayAsync(textId);
        if (text == null)
            return RedirectToAction(nameof(Index));

        await LoadEffectiveTextAsync(text);
        return View(text);
    }

    #endregion

    #region Добавить текст

    [HttpGet]
    public IActionResult AddText()
    {
        var text = new TextInfoModel();
        PrepareForm(text);
        return View(text);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [RequestSizeLimit(MaxRequestBytes)]
    [RequestFormLimits(MultipartBodyLengthLimit = MaxRequestBytes, ValueLengthLimit = MaxTextFileBytes)]
    public async Task<IActionResult> AddText([Bind(EditableFields)] TextInfoModel addText)
    {
        if (ModelState.IsValid)
        {
            await ImportUploadsAsync(addText);

            // Сохраняем специальное правило из прежнего AddText.
            if (addText.HtmlFileFormFile?.FileName.Contains(
                    "sledstvie-prodoljaetsya-", StringComparison.OrdinalIgnoreCase) == true)
            {
                addText.TextDescription = "Николай Модестов «Следствие продолжается» страница "
                    + addText.SequenceNumber + ".";
                addText.BooksAndArticlesModelId = new Guid("2e08e370-6c55-4aa8-1bb3-08de5b313618");
                addText.FolderForText = "sledstvie-prodoljaetsya";
            }

            await ValidateMetadataAsync(addText, existing: null);
            if (!HasText(addText.ClearText) && !HasText(addText.HtmlText))
                ModelState.AddModelError(nameof(TextInfoModel.ClearText),
                    "Введите или загрузите хотя бы один вариант текста (TXT или HTML).");

            var folder = ResolveRequestedFolder(addText);
            if (ModelState.IsValid && folder != null && EnsureNewFolder(addText, folder))
            {
                addText.TextInfoModelId = addText.TextInfoModelId == Guid.Empty
                    ? Guid.NewGuid() : addText.TextInfoModelId;
                addText.FolderForText = folder;
                // Импорт в БД: не записываем имя импортированного файла как путь к
                // несуществующему файлу. Новые тексты могут не иметь файлов.
                addText.TxtFileName = string.Empty;
                addText.HtmlFileName = string.Empty;
                addText.TxtFileSize = 0;
                addText.HtmlFileSize = 0;
                await textContext.AddNewTextAsync(addText);
                return RedirectToAction(nameof(DetailsText), new { textId = addText.TextInfoModelId });
            }
        }

        PrepareForm(addText);
        return View(addText);
    }

    #endregion

    #region Изменить текст

    [HttpGet]
    public async Task<IActionResult> EditText(Guid? textId)
    {
        var text = await FindForDisplayAsync(textId);
        if (text == null)
            return RedirectToAction(nameof(Index));

        await LoadEffectiveTextAsync(text);
        PrepareForm(text);
        return View(text);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [RequestSizeLimit(MaxRequestBytes)]
    [RequestFormLimits(MultipartBodyLengthLimit = MaxRequestBytes, ValueLengthLimit = MaxTextFileBytes)]
    public async Task<IActionResult> EditText(
        [Bind("TextInfoModelId," + EditableFields)] TextInfoModel textInfoForEditing)
    {
        var existing = await textContext.Texts
            .Include(t => t.BooksAndArticlesModel)
            .FirstOrDefaultAsync(t => t.TextInfoModelId == textInfoForEditing.TextInfoModelId, RequestToken);

        if (existing == null)
            return RedirectToAction(nameof(Index));

        if (ModelState.IsValid)
        {
            await ImportUploadsAsync(textInfoForEditing);
            await ValidateMetadataAsync(textInfoForEditing, existing);
            var folder = ResolveRequestedFolder(textInfoForEditing);

            // Пустое поле БД снова включает чтение старого файла.
            if (!HasText(textInfoForEditing.ClearText) && !HasText(textInfoForEditing.HtmlText))
            {
                var legacy = new TextInfoModel
                {
                    TextInfoModelId = existing.TextInfoModelId,
                    FolderForText = existing.FolderForText,
                    TxtFileName = existing.TxtFileName,
                    HtmlFileName = existing.HtmlFileName
                };
                bool legacyMoviePath = !string.IsNullOrEmpty(existing.HtmlFileName)
                    && await movieContext.MovieFiles.AnyAsync(m => m.TextInfoModelId == existing.TextInfoModelId, RequestToken);
                if (!HasText(await legacy.ReadClearTextAsync(hostEnvironment, RequestToken))
                    && !HasText(await legacy.ReadHtmlTextAsync(hostEnvironment, RequestToken, preferLegacyRoot: legacyMoviePath)))
                {
                    ModelState.AddModelError(nameof(TextInfoModel.ClearText),
                        "Введите или загрузите хотя бы один текст. Резервных файлов нет.");
                }
            }

            // Обычное сохранение не меняет старые файлы. При явно выбранном новом
            // каталоге копируем существующие резервные файлы, не перемещая их.
            if (ModelState.IsValid && folder != null &&
                EnsureNewFolder(textInfoForEditing, folder) &&
                CopyLegacyFilesToFolder(existing, folder))
            {
                existing.TextDescription = textInfoForEditing.TextDescription;
                existing.BooksAndArticlesModelId = textInfoForEditing.BooksAndArticlesModelId;
                existing.SequenceNumber = textInfoForEditing.BooksAndArticlesModelId == null
                    ? null : textInfoForEditing.SequenceNumber;
                existing.AudioInfoModelId = textInfoForEditing.AudioInfoModelId;
                existing.FolderForText = folder;

                existing.ClearText = textInfoForEditing.ClearText;
                existing.HtmlText = textInfoForEditing.HtmlText;

                // Имена и размеры резервных файлов берём из БД, не из формы.
                await textContext.SaveChangesInTextAsync();
                return RedirectToAction(nameof(DetailsText), new { textId = existing.TextInfoModelId });
            }
        }

        textInfoForEditing.TxtFileName = existing.TxtFileName;
        textInfoForEditing.TxtFileSize = existing.TxtFileSize;
        textInfoForEditing.HtmlFileName = existing.HtmlFileName;
        textInfoForEditing.HtmlFileSize = existing.HtmlFileSize;
        textInfoForEditing.BooksAndArticlesModel = existing.BooksAndArticlesModel;

        PrepareForm(textInfoForEditing);
        return View(textInfoForEditing);
    }

    #endregion

    #region Удалить текст

    [HttpGet]
    public async Task<IActionResult> DeleteText(Guid? textId)
    {
        var text = await FindForDisplayAsync(textId);
        if (text == null)
            return RedirectToAction(nameof(Index));

        await LoadEffectiveTextAsync(text);
        return View(text);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> DeleteText([Bind("TextInfoModelId")] TextInfoModel? deleteText)
    {
        if (deleteText == null || deleteText.TextInfoModelId == Guid.Empty)
            return RedirectToAction(nameof(Index));

        var text = await FindForDisplayAsync(deleteText.TextInfoModelId);
        if (text == null)
            return RedirectToAction(nameof(Index));

        if (await movieContext.MovieFiles.AnyAsync(
                m => m.TextInfoModelId == text.TextInfoModelId, RequestToken) ||
            text.PageInfoModel != null)
        {
            text.RefInMovies = "Удаление невозможно: текст используется фильмом или страницей сайта.";
            await LoadEffectiveTextAsync(text);
            return View(text);
        }

        try
        {
            // В переходный период удаляется только запись БД, файлы остаются.
            await textContext.DeleteTextAsync(text.TextInfoModelId);
        }
        catch (DbUpdateException)
        {
            text.RefInMovies = "Удалить запись не удалось. Проверьте связанные записи базы данных.";
            await LoadEffectiveTextAsync(text);
            return View(text);
        }

        return RedirectToAction(nameof(Index));
    }

    #endregion

    #region Чтение и подготовка формы

    private async Task<TextInfoModel?> FindForDisplayAsync(Guid? id)
    {
        if (!id.HasValue)
            return null;

        return await textContext.Texts
            .AsNoTracking()
            .Include(t => t.BooksAndArticlesModel)
            .Include(t => t.AudioInfoModel)
            .Include(t => t.PageInfoModel)
            .FirstOrDefaultAsync(t => t.TextInfoModelId == id.Value, RequestToken);
    }

    private async Task LoadEffectiveTextAsync(TextInfoModel text)
    {
        bool clearFromDb = HasText(text.ClearText);
        bool htmlFromDb = HasText(text.HtmlText);

        text.ClearText = await text.ReadClearTextAsync(hostEnvironment, RequestToken);
        bool legacyMoviePath = !htmlFromDb && !string.IsNullOrEmpty(text.HtmlFileName)
            && await movieContext.MovieFiles.AnyAsync(m => m.TextInfoModelId == text.TextInfoModelId, RequestToken);
        text.HtmlText = await text.ReadHtmlTextAsync(hostEnvironment, RequestToken, preferLegacyRoot: legacyMoviePath);

        ViewData["ClearTextSource"] = clearFromDb ? "База данных" :
            text.ClearText != null ? "TXT-файл" : "Нет текста";
        ViewData["HtmlTextSource"] = htmlFromDb ? "База данных" :
            text.HtmlText != null ? "HTML-файл" : "Нет текста";
    }

    private void PrepareForm(TextInfoModel text)
    {
        var folders = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        var root = TextsRoot;
        if (System.IO.Directory.Exists(root))
        {
            try
            {
                foreach (var path in System.IO.Directory.EnumerateDirectories(root, "*", SearchOption.AllDirectories))
                    folders.Add(Path.GetRelativePath(root, path).Replace('\\', '/'));
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        string selected = NormalizeFolder(text.FolderForText).TrimEnd('/');
        if (selected.Length != 0)
            folders.Add(selected);

        ViewData["TextFileFolders"] = new SelectList(folders, selected);
        ViewData["BooksAndArticles"] = new SelectList(
            bookContext.BooksAndArticles.OrderBy(b => b.CaptionOfText)
                .Select(b => new { b.BooksAndArticlesModelId, b.CaptionOfText }),
            "BooksAndArticlesModelId", "CaptionOfText", text.BooksAndArticlesModelId);
        ViewData["AudioFiles"] = new SelectList(
            audioFIleContext.AudioFiles.OrderBy(a => a.CaptionOfTextInAudioFile)
                .Select(a => new { a.AudioInfoModelId, a.CaptionOfTextInAudioFile }),
            "AudioInfoModelId", "CaptionOfTextInAudioFile", text.AudioInfoModelId);

        text.FolderForText = selected.Length == 0 ? "texts" : selected;
    }

    private static bool HasText(string? value) => !string.IsNullOrEmpty(value);

    private async Task ImportUploadsAsync(TextInfoModel model)
    {
        if (model.TxtFileFormFile != null)
        {
            var uploaded = await ReadUploadAsync(model.TxtFileFormFile, ".txt",
                nameof(TextInfoModel.TxtFileFormFile));
            if (uploaded != null)
            {
                model.ClearText = uploaded;
                // Tag Helpers иначе повторно покажут прежнее значение POST.
                ModelState.Remove(nameof(TextInfoModel.ClearText));
            }
        }

        if (model.HtmlFileFormFile != null)
        {
            var uploaded = await ReadUploadAsync(model.HtmlFileFormFile, ".html",
                nameof(TextInfoModel.HtmlFileFormFile));
            if (uploaded != null)
            {
                model.HtmlText = uploaded;
                ModelState.Remove(nameof(TextInfoModel.HtmlText));
            }
        }

        if (!HasText(model.ClearText))
            model.ClearText = null;
        if (!HasText(model.HtmlText))
            model.HtmlText = null;
    }

    private async Task<string?> ReadUploadAsync(IFormFile file, string extension, string key)
    {
        if (!string.Equals(Path.GetExtension(file.FileName), extension, StringComparison.OrdinalIgnoreCase))
        {
            ModelState.AddModelError(key, $"Выберите файл формата {extension}.");
            return null;
        }
        if (file.Length == 0 || file.Length > MaxTextFileBytes)
        {
            ModelState.AddModelError(key, "Файл пуст или превышает 16 МиБ.");
            return null;
        }

        try
        {
            using var reader = new StreamReader(file.OpenReadStream(), Encoding.UTF8,
                detectEncodingFromByteOrderMarks: true);
            return await reader.ReadToEndAsync(RequestToken);
        }
        catch (IOException)
        {
            ModelState.AddModelError(key, "Не удалось прочитать загруженный файл.");
            return null;
        }
    }

    private async Task ValidateMetadataAsync(TextInfoModel model, TextInfoModel? existing)
    {
        model.TextDescription = (model.TextDescription ?? string.Empty).Trim();
        var id = existing?.TextInfoModelId ?? Guid.Empty;

        if (string.IsNullOrWhiteSpace(model.TextDescription))
            ModelState.AddModelError(nameof(TextInfoModel.TextDescription), "Укажите описание текста.");
        else if (await textContext.Texts.AnyAsync(t => t.TextInfoModelId != id &&
                     t.TextDescription == model.TextDescription, RequestToken))
            ModelState.AddModelError(nameof(TextInfoModel.TextDescription), "Такое описание уже существует.");

        if (model.BooksAndArticlesModelId.HasValue)
        {
            var book = await bookContext.BooksAndArticles
                .AsNoTracking()
                .FirstOrDefaultAsync(b => b.BooksAndArticlesModelId == model.BooksAndArticlesModelId, RequestToken);

            if (book == null)
                ModelState.AddModelError(nameof(TextInfoModel.BooksAndArticlesModelId), "Книга или статья не найдена.");
            else if (model.SequenceNumber.HasValue)
            {
                if (book.NumberOfPages.HasValue && model.SequenceNumber.Value > book.NumberOfPages.Value)
                    ModelState.AddModelError(nameof(TextInfoModel.SequenceNumber),
                        $"У книги (статьи) всего {book.NumberOfPages} страниц.");
                else if (await textContext.Texts.AnyAsync(t => t.TextInfoModelId != id &&
                    t.BooksAndArticlesModelId == model.BooksAndArticlesModelId &&
                    t.SequenceNumber == model.SequenceNumber, RequestToken))
                    ModelState.AddModelError(nameof(TextInfoModel.SequenceNumber),
                        "Для выбранной книги (статьи) такая страница уже существует.");
            }
            else if (existing?.SequenceNumber != null)
                ModelState.AddModelError(nameof(TextInfoModel.SequenceNumber), "Укажите номер страницы.");
        }

        if (model.AudioInfoModelId.HasValue &&
            !await audioFIleContext.AudioFiles.AnyAsync(a => a.AudioInfoModelId == model.AudioInfoModelId, RequestToken))
            ModelState.AddModelError(nameof(TextInfoModel.AudioInfoModelId), "Аудиофайл не найден.");
    }

    #endregion

    #region Безопасная работа с резервными папками

    private static string NormalizeSeparators(string value) =>
        value.Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar);

    private static string NormalizeFolder(string? value)
    {
        string folder = (value ?? string.Empty).Trim().Replace('\\', '/').Trim('/');
        return folder.Length == 0 || folder.Equals("texts", StringComparison.OrdinalIgnoreCase)
            ? string.Empty : folder + "/";
    }

    private string CheckedPath(string relativePath)
    {
        string fragment = NormalizeSeparators(relativePath);
        if (Path.IsPathRooted(fragment))
            throw new ArgumentException("Требуется относительный путь.");

        string root = TextsRoot;
        string fullPath = Path.GetFullPath(Path.Combine(root, fragment));
        string relative = Path.GetRelativePath(root, fullPath);
        if (Path.IsPathRooted(relative) || relative == ".." ||
            relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            throw new ArgumentException("Путь выходит за пределы каталога текстов.");
        return fullPath;
    }

    private string? ResolveRequestedFolder(TextInfoModel model)
    {
        string key = string.IsNullOrWhiteSpace(model.NewTextFolder)
            ? nameof(TextInfoModel.FolderForText) : nameof(TextInfoModel.NewTextFolder);
        try
        {
            string folder = NormalizeFolder(key == nameof(TextInfoModel.NewTextFolder)
                ? model.NewTextFolder : model.FolderForText);
            _ = CheckedPath(folder);
            return folder;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException)
        {
            ModelState.AddModelError(key, "Недопустимое имя каталога.");
            return null;
        }
    }

    private bool EnsureNewFolder(TextInfoModel model, string folder)
    {
        if (string.IsNullOrWhiteSpace(model.NewTextFolder))
            return true;

        try
        {
            System.IO.Directory.CreateDirectory(CheckedPath(folder));
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            ModelState.AddModelError(nameof(TextInfoModel.NewTextFolder), "Не удалось создать каталог.");
            return false;
        }
    }

    private bool CopyLegacyFilesToFolder(TextInfoModel existing, string newFolder)
    {
        string oldFolder = NormalizeFolder(existing.FolderForText);
        if (oldFolder.Equals(newFolder, StringComparison.OrdinalIgnoreCase))
            return true;

        var created = new List<string>();
        try
        {
            var copies = new List<(string Source, string Target)>();
            foreach (var name in new[] { existing.TxtFileName, existing.HtmlFileName })
            {
                if (string.IsNullOrWhiteSpace(name))
                    continue;

                var fileName = name.Replace('\\', '/').TrimStart('/');
                var source = CheckedPath(oldFolder + fileName);
                var target = CheckedPath(newFolder + fileName);

                if (!System.IO.File.Exists(source) || source.Equals(target, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (System.IO.File.Exists(target))
                {
                    ModelState.AddModelError(nameof(TextInfoModel.FolderForText),
                        "В выбранной папке уже есть одноимённый файл. Перезапись запрещена.");
                    return false;
                }
                copies.Add((source, target));
            }

            foreach (var (source, target) in copies)
            {
                System.IO.Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                // CreateNew исключает перезапись даже при одновременном запросе.
                using var input = System.IO.File.OpenRead(source);
                using var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                created.Add(target);
                input.CopyTo(output);
            }

            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            foreach (var path in created)
            {
                try { System.IO.File.Delete(path); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            ModelState.AddModelError(nameof(TextInfoModel.FolderForText),
                "Не удалось скопировать резервные файлы в новую папку. Исходные файлы сохранены.");
            return false;
        }
    }

    #endregion
}
