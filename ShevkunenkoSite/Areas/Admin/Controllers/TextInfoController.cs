using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using ShevkunenkoSite.Services.Extensions;
using System.Text;
using System.IO;
using System.Threading;

namespace ShevkunenkoSite.Areas.Admin.Controllers;

[Area("Admin")]
[Authorize]
public class TextInfoController(
    ITextInfoRepository textContext,
    IBooksAndArticlesRepository bookContext,
    IMovieFileRepository movieContext,
    IAudioInfoRepository audioFIleContext,
    IWebHostEnvironment hostEnvironment,
    ILogger<TextInfoController> logger) : Controller
{
    private const string EditableFields =
        "TextDescription,ClearText,HtmlText,TxtFileFormFile,HtmlFileFormFile," +
        "FolderForText,NewTextFolder,BooksAndArticlesModelId,SequenceNumber,AudioInfoModelId";

    // Ограничение размера одного загружаемого текстового файла (16 МиБ).
    private const int MaxTextFileBytes = 16 * 1024 * 1024;
    private const long MaxRequestBytes = 40L * 1024 * 1024;

    // Административные операции записи сериализуются в пределах процесса IIS.
    private static readonly SemaphoreSlim TextSaveGate = new(1, 1);
    private static readonly UTF8Encoding BackupEncoding = new(encoderShouldEmitUTF8Identifier: true);
    private static readonly StringComparer FilePathComparer = OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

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
        await TextSaveGate.WaitAsync(RequestToken);
        try
        {
            return await AddTextCoreAsync(addText);
        }
        finally
        {
            TextSaveGate.Release();
        }
    }

    private async Task<IActionResult> AddTextCoreAsync(TextInfoModel addText)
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
            if (ModelState.IsValid && folder != null)
            {
                addText.TextInfoModelId = addText.TextInfoModelId == Guid.Empty
                    ? Guid.NewGuid() : addText.TextInfoModelId;

                if (await SaveWithBackupFilesAsync(addText, existing: null, folder))
                    return RedirectToAction(nameof(DetailsText), new { textId = addText.TextInfoModelId });
            }
        }

        PrepareForm(addText);
        return View(nameof(AddText), addText);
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
        await TextSaveGate.WaitAsync(RequestToken);
        try
        {
            return await EditTextCoreAsync(textInfoForEditing);
        }
        finally
        {
            TextSaveGate.Release();
        }
    }

    private async Task<IActionResult> EditTextCoreAsync(TextInfoModel textInfoForEditing)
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

            // Не разрешаем случайно уничтожить оба формата.
            // Если очищен один формат, его резервный файл станет пустым.
            if (!HasText(textInfoForEditing.ClearText) && !HasText(textInfoForEditing.HtmlText))
                ModelState.AddModelError(nameof(TextInfoModel.ClearText),
                    "Введите или загрузите хотя бы один вариант текста (TXT или HTML).");

            if (ModelState.IsValid && folder != null &&
                await SaveWithBackupFilesAsync(textInfoForEditing, existing, folder))
            {
                return RedirectToAction(nameof(DetailsText), new { textId = existing.TextInfoModelId });
            }
        }

        textInfoForEditing.TxtFileName = existing.TxtFileName;
        textInfoForEditing.TxtFileSize = existing.TxtFileSize;
        textInfoForEditing.HtmlFileName = existing.HtmlFileName;
        textInfoForEditing.HtmlFileSize = existing.HtmlFileSize;
        textInfoForEditing.BooksAndArticlesModel = existing.BooksAndArticlesModel;

        PrepareForm(textInfoForEditing);
        return View(nameof(EditText), textInfoForEditing);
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
                foreach (var path in System.IO.Directory.EnumerateDirectories(root, "*", new EnumerationOptions
                {
                    RecurseSubdirectories = true,
                    IgnoreInaccessible = true,
                    AttributesToSkip = FileAttributes.ReparsePoint
                }))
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
        if (Path.IsPathRooted(fragment)
            || fragment.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries)
                .Any(part => part is "." or ".." || part != part.TrimEnd(' ', '.')
                    || part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0))
            throw new ArgumentException("Требуется допустимый относительный путь.");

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
            CheckNoReparsePoints(CheckedPath(folder));
            return folder;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException or UnauthorizedAccessException)
        {
            ModelState.AddModelError(key, "Недопустимое имя каталога.");
            return null;
        }
    }

    // Имя из IFormFile не является путём на сервере (включая C:\fakepath).
    private static string? UploadedFileName(IFormFile? upload)
    {
        if (upload == null)
            return null;
        return upload.FileName.Replace('\\', '/').Split('/').Last();
    }

    private static string ValidateBackupName(string name, string extension)
    {
        // Старые записи могут хранить относительное имя с вложенными каталогами.
        string relative = name.Replace('\\', '/').TrimStart('/');
        string[] parts = relative.Split('/');

        if (!string.Equals(Path.GetExtension(relative), extension, StringComparison.OrdinalIgnoreCase)
            || parts.Any(part => string.IsNullOrWhiteSpace(part)
                || part is "." or ".."
                || part != part.TrimEnd(' ', '.')
                || part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
                || part.IndexOfAny(new[] { ':', '<', '>', '"', '|', '?', '*' }) >= 0))
        {
            throw new ArgumentException("Недопустимое имя резервного файла.");
        }

        return relative;
    }

    private static (string Txt, string Html) GetBackupNames(
        TextInfoModel model, TextInfoModel? existing)
    {
        // При редактировании сохраняем имена из БД. Для новых файлов
        // используем имя загруженного файла либо GUID записи.
        string? txt = existing != null && !string.IsNullOrWhiteSpace(existing.TxtFileName)
            ? existing.TxtFileName : UploadedFileName(model.TxtFileFormFile);
        string? html = existing != null && !string.IsNullOrWhiteSpace(existing.HtmlFileName)
            ? existing.HtmlFileName : UploadedFileName(model.HtmlFileFormFile);

        string key = model.TextInfoModelId.ToString("N");
        if (string.IsNullOrWhiteSpace(txt))
            txt = !string.IsNullOrWhiteSpace(html) ? Path.ChangeExtension(html, ".txt")! : key + ".txt";
        if (string.IsNullOrWhiteSpace(html))
            html = Path.ChangeExtension(txt, ".html")!;

        return (ValidateBackupName(txt, ".txt"), ValidateBackupName(html, ".html"));
    }

    private string GetBackupPath(string folder, string fileName, string extension)
        => CheckedPath(NormalizeFolder(folder) + ValidateBackupName(fileName, extension));

    // Проверяем вложенные каталоги и конечный файл: не пишем через символические
    // ссылки или NTFS junction, которые могут указывать за пределы texts.
    private void CheckNoReparsePoints(string fullPath)
    {
        string relative = Path.GetRelativePath(TextsRoot, fullPath);
        string current = TextsRoot;
        foreach (string part in relative.Split(Path.DirectorySeparatorChar,
                     StringSplitOptions.RemoveEmptyEntries))
        {
            if (part == ".")
                continue;
            current = Path.Combine(current, part);
            try
            {
                if ((System.IO.File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("Символические ссылки и точки повторной обработки запрещены.");
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
        }
    }

    private sealed class BackupWrite(string target, byte[] content, bool canReplace)
    {
        public string Target { get; } = target;
        public byte[] Content { get; } = content;
        public bool CanReplace { get; } = canReplace;
        public string Temporary { get; } = Path.Combine(Path.GetDirectoryName(target)!,
            ".text-" + Guid.NewGuid().ToString("N") + ".tmp");
        public string Previous { get; } = Path.Combine(Path.GetDirectoryName(target)!,
            ".text-" + Guid.NewGuid().ToString("N") + ".bak");
        public bool TemporaryCreated { get; set; }
        public bool Applied { get; set; }
        public bool HadPrevious { get; set; }
    }

    // Проверяем, что ни один целевой путь не используется другой записью TextFile.
    // Из БД читаются лишь имена и папки, без полей nvarchar(max).
    private async Task EnsureBackupPathsAreFreeAsync(
        Guid id, HashSet<string> targetPaths)
    {
        var references = await textContext.Texts.AsNoTracking()
            .Where(t => t.TextInfoModelId != id)
            .Select(t => new { t.TextInfoModelId, t.FolderForText, t.TxtFileName, t.HtmlFileName })
            .ToListAsync(RequestToken);

        var movieTextIds = (await movieContext.MovieFiles.AsNoTracking()
            .Where(movie => movie.TextInfoModelId != null)
            .Select(movie => movie.TextInfoModelId)
            .Distinct()
            .ToListAsync(RequestToken)).ToHashSet();

        foreach (var item in references)
        {
            void CheckReference(string folder, string? name, string extension)
            {
                if (string.IsNullOrWhiteSpace(name))
                    return;

                string referencePath;
                try { referencePath = GetBackupPath(folder, name, extension); }
                catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException)
                {
                    // Повреждённая старая ссылка не используется для записи.
                    return;
                }

                if (targetPaths.Contains(referencePath))
                    throw new IOException("Резервный файл уже связан с другой записью TextFile.");
            }

            CheckReference(item.FolderForText, item.TxtFileName, ".txt");
            CheckReference(item.FolderForText, item.HtmlFileName, ".html");

            // Совместимость со старым способом поиска HTML у фильмов.
            if (movieTextIds.Contains(item.TextInfoModelId))
                CheckReference(string.Empty, item.HtmlFileName, ".html");
        }
    }

    // GetBytes сам по себе не добавляет BOM. Формируем файл целиком:
    // UTF-8 BOM (EF BB BF), затем содержимое текста.
    private static byte[] EncodeBackupText(string? text)
    {
        string value = text ?? string.Empty;
        byte[] preamble = BackupEncoding.GetPreamble();
        byte[] bytes = new byte[preamble.Length + BackupEncoding.GetByteCount(value)];
        preamble.CopyTo(bytes, 0);
        BackupEncoding.GetBytes(value, 0, value.Length, bytes, preamble.Length);
        return bytes;
    }

    private async Task<bool> SaveWithBackupFilesAsync(
        TextInfoModel model, TextInfoModel? existing, string folder)
    {
        var writes = new List<BackupWrite>();
        var targetPaths = new HashSet<string>(FilePathComparer);
        var allowedReplacements = new HashSet<string>(FilePathComparer);

        // Восстановим метаданные объекта при ошибке БД. В текущем запросе
        // форма должна по-прежнему показывать существующие имена файлов.
        var saved = existing == null ? null : new TextInfoModel
        {
            TextDescription = existing.TextDescription,
            BooksAndArticlesModelId = existing.BooksAndArticlesModelId,
            SequenceNumber = existing.SequenceNumber,
            AudioInfoModelId = existing.AudioInfoModelId,
            FolderForText = existing.FolderForText,
            ClearText = existing.ClearText,
            HtmlText = existing.HtmlText,
            TxtFileName = existing.TxtFileName,
            HtmlFileName = existing.HtmlFileName,
            TxtFileSize = existing.TxtFileSize,
            HtmlFileSize = existing.HtmlFileSize
        };

        bool databaseSaved = false;

        try
        {
            var (txtName, htmlName) = GetBackupNames(model, existing);
            byte[] txtBytes = EncodeBackupText(model.ClearText);
            byte[] htmlBytes = EncodeBackupText(model.HtmlText);

            string txtPath = GetBackupPath(folder, txtName, ".txt");
            string htmlPath = GetBackupPath(folder, htmlName, ".html");

            // Разрешаем замену только собственного старого файла.
            // При смене каталога прежние файлы остаются на месте.
            if (existing != null)
            {
                if (!string.IsNullOrWhiteSpace(existing.TxtFileName))
                    allowedReplacements.Add(GetBackupPath(existing.FolderForText, existing.TxtFileName, ".txt"));
                if (!string.IsNullOrWhiteSpace(existing.HtmlFileName))
                    allowedReplacements.Add(GetBackupPath(existing.FolderForText, existing.HtmlFileName, ".html"));
            }

            // AllVideoController ранее читал HTML из корня texts. Если старый
            // корневой файл ещё существует, обновляем его тоже, чтобы fallback
            // не возвращал прежнюю версию HTML. Другие старые папки не изменяем.
            string? legacyRootPath = null;
            if (existing != null && !string.IsNullOrWhiteSpace(existing.HtmlFileName)
                && await movieContext.MovieFiles.AnyAsync(
                    movie => movie.TextInfoModelId == existing.TextInfoModelId, RequestToken))
            {
                string rootHtml = GetBackupPath(string.Empty, existing.HtmlFileName, ".html");
                if (System.IO.File.Exists(rootHtml))
                {
                    legacyRootPath = rootHtml;
                    allowedReplacements.Add(rootHtml);
                }
            }

            void AddWrite(string path, byte[] bytes)
            {
                if (!targetPaths.Add(path))
                    return; // Например, корневой legacy HTML совпадает с основным.
                CheckNoReparsePoints(path);
                bool canReplace = allowedReplacements.Contains(path);
                if (System.IO.File.Exists(path) && !canReplace)
                    throw new IOException("В выбранном каталоге уже существует одноимённый файл. Перезапись запрещена.");
                writes.Add(new BackupWrite(path, bytes, canReplace));
            }

            // Всегда создаём оба файла. Если одного формата нет,
            // соответствующий файл будет содержать только BOM (3 байта).
            AddWrite(txtPath, txtBytes);
            AddWrite(htmlPath, htmlBytes);

            if (legacyRootPath != null)
                AddWrite(legacyRootPath, htmlBytes);

            await EnsureBackupPathsAreFreeAsync(model.TextInfoModelId, targetPaths);

            // Создаём выбранный каталог и временные файлы в той же папке,
            // что и целевой файл. До этого момента оригиналы не трогаем.
            foreach (var write in writes)
            {
                CheckNoReparsePoints(write.Target);
                System.IO.Directory.CreateDirectory(Path.GetDirectoryName(write.Target)!);
                CheckNoReparsePoints(write.Target);

                await using var stream = new FileStream(write.Temporary, FileMode.CreateNew,
                    FileAccess.Write, FileShare.None, 64 * 1024, FileOptions.Asynchronous);
                write.TemporaryCreated = true;
                await stream.WriteAsync(write.Content.AsMemory(), RequestToken);
                await stream.FlushAsync(RequestToken);
            }

            // После начала замены файлов не прерываем сохранение из-за
            // закрытия вкладки: нужно закончить пару файлов и запись в БД.
            RequestToken.ThrowIfCancellationRequested();
            foreach (var write in writes)
            {
                CheckNoReparsePoints(write.Target);
                if (write.CanReplace && System.IO.File.Exists(write.Target))
                {
                    // File.Replace сохраняет предыдущую версию на случай
                    // ошибки второго файла или SaveChangesAsync.
                    System.IO.File.Replace(write.Temporary, write.Target, write.Previous,
                        ignoreMetadataErrors: true);
                    write.HadPrevious = true;
                }
                else
                {
                    System.IO.File.Move(write.Temporary, write.Target, overwrite: false);
                }

                write.Applied = true;
            }

            var destination = existing ?? model;
            destination.TextDescription = model.TextDescription;
            destination.BooksAndArticlesModelId = model.BooksAndArticlesModelId;
            destination.SequenceNumber = model.BooksAndArticlesModelId == null ? null : model.SequenceNumber;
            destination.AudioInfoModelId = model.AudioInfoModelId;
            destination.FolderForText = folder;
            destination.ClearText = model.ClearText;
            destination.HtmlText = model.HtmlText;
            destination.TxtFileName = txtName;
            destination.HtmlFileName = htmlName;
            destination.TxtFileSize = txtBytes.Length;
            destination.HtmlFileSize = htmlBytes.Length;

            if (existing == null)
                await textContext.AddNewTextAsync(destination);
            else
                await textContext.SaveChangesInTextAsync();

            databaseSaved = true;
            return true;
        }
        catch (OperationCanceledException) when (RequestToken.IsCancellationRequested)
        {
            throw;
        }
        catch (IOException ex)
        {
            logger.LogError(ex, "Не удалось записать резервные файлы текста {TextId}.", model.TextInfoModelId);
            ModelState.AddModelError(nameof(TextInfoModel.FolderForText),
                "Не удалось сохранить резервные файлы. Проверьте имена, наличие одноимённых файлов, права и свободное место.");
            return false;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Не удалось сохранить текст {TextId} в БД и файлах.", model.TextInfoModelId);
            ModelState.AddModelError(string.Empty,
                "Не удалось сохранить текст и его резервные файлы. Подробности записаны в журнал приложения.");
            return false;
        }
        finally
        {
            // SQL Server и файловая система не образуют общую транзакцию.
            // При обычной ошибке возвращаем прежние файлы или удаляем вновь
            // созданные; при ошибке отката сохраняем .bak для восстановления.
            if (!databaseSaved)
            {
                for (int i = writes.Count - 1; i >= 0; i--)
                {
                    var write = writes[i];
                    try
                    {
                        if (System.IO.File.Exists(write.Previous))
                            System.IO.File.Move(write.Previous, write.Target, overwrite: true);
                        else if (write.Applied && !write.HadPrevious)
                            System.IO.File.Delete(write.Target);
                        else if (write.Applied && write.HadPrevious)
                            throw new IOException("Предыдущая версия файла не найдена.");
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        logger.LogError(ex, "Ошибка восстановления резервного файла {FilePath} из {BackupPath}.",
                            write.Target, write.Previous);
                        ModelState.AddModelError(string.Empty,
                            "Не удалось откатить один из файлов. Проверьте журнал и сохранённые файлы .bak.");
                    }
                }

                if (existing != null && saved != null)
                {
                    existing.TextDescription = saved.TextDescription;
                    existing.BooksAndArticlesModelId = saved.BooksAndArticlesModelId;
                    existing.SequenceNumber = saved.SequenceNumber;
                    existing.AudioInfoModelId = saved.AudioInfoModelId;
                    existing.FolderForText = saved.FolderForText;
                    existing.ClearText = saved.ClearText;
                    existing.HtmlText = saved.HtmlText;
                    existing.TxtFileName = saved.TxtFileName;
                    existing.HtmlFileName = saved.HtmlFileName;
                    existing.TxtFileSize = saved.TxtFileSize;
                    existing.HtmlFileSize = saved.HtmlFileSize;
                }
            }

            foreach (var write in writes)
            {
                if (write.TemporaryCreated)
                    TryDeleteTemporaryFile(write.Temporary);
                if (databaseSaved)
                    TryDeleteTemporaryFile(write.Previous);
            }
        }
    }

    private void TryDeleteTemporaryFile(string path)
    {
        try { System.IO.File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Не удалось удалить временный файл {FilePath}.", path);
        }
    }

    #endregion
}
