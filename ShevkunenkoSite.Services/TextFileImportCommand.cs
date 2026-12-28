using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ShevkunenkoSite.Models;
using ShevkunenkoSite.Models.DataModels;

namespace ShevkunenkoSite.Services;

/// <summary>
/// Одноразовая консольная команда: перенос существующих файлов в TextFile.
/// Не запускает веб-сервер, не меняет файлы и другие поля БД.
/// </summary>
public static class TextFileImportCommand
{
    private const int MaxFileBytes = 16 * 1024 * 1024;
    private static readonly StringComparison PathComparison =
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    // Аргументы передаются через --text-import=preview или --text-import=apply.
    public static bool IsRequested(string[] args) =>
        args.Any(a => a.Equals("--text-import", StringComparison.OrdinalIgnoreCase)
            || a.StartsWith("--text-import=", StringComparison.OrdinalIgnoreCase)
            || a.StartsWith("--text-import-", StringComparison.OrdinalIgnoreCase));

    public static async Task<int> RunAsync(WebApplication app, string[] args)
    {
        using var cancellation = new CancellationTokenSource();
        ConsoleCancelEventHandler cancelHandler = (_, e) =>
        {
            e.Cancel = true;
            cancellation.Cancel();
        };
        Console.CancelKeyPress += cancelHandler;

        try
        {
            var options = ParseOptions(args);
            var token = cancellation.Token;

            if (string.IsNullOrWhiteSpace(app.Environment.WebRootPath))
                throw new InvalidOperationException("Не определён WebRootPath.");

            // Тот же корень, что в TextInfoModelExtension этапа 2.
            string root = Path.GetFullPath(Path.Combine(
                app.Environment.WebRootPath,
                NormalizeFragment(DataConfig.TextsFolderPath)));

            string rootRelative = Path.GetRelativePath(app.Environment.WebRootPath, root);
            if (Path.IsPathRooted(rootRelative) || rootRelative is "." or ".." ||
                rootRelative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                throw new InvalidOperationException("Проверьте DataConfig.TextsFolderPath: требуется отдельный подкаталог wwwroot.");

            if (!Directory.Exists(root))
                throw new DirectoryNotFoundException("Каталог текстов не найден: " + root);

            if ((File.GetAttributes(root) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidOperationException("Корень текстов является ссылкой/junction. Проверьте путь перед импортом.");

            await using var scope = app.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<SiteDbContext>();
            await db.Database.OpenConnectionAsync(token);
            var connection = db.Database.GetDbConnection();

            // Идентификатор фактического сервера и БД. Пароли не выводятся.
            string target = connection.DataSource + "|" + connection.Database;

            Console.WriteLine("=== Перенос текстов: TextFile ===");
            Console.WriteLine("Режим: " + (options.Apply ? "ЗАПИСЬ В БД" : "ПРОВЕРКА (без записи в БД)"));
            Console.WriteLine("Окружение: " + app.Environment.EnvironmentName);
            Console.WriteLine("SQL Server: " + connection.DataSource);
            Console.WriteLine("База данных: " + connection.Database);
            Console.WriteLine("Каталог текстов: " + root);
            Console.WriteLine("Подтверждение целевой БД: " + target);
            Console.WriteLine("Лимит записей с кандидатами: " + (options.Limit?.ToString(CultureInfo.InvariantCulture) ?? "без ограничения"));

            if (options.Apply && !string.Equals(options.Confirm, target, StringComparison.OrdinalIgnoreCase))
            {
                Console.Error.WriteLine("Запись запрещена. Укажите точное значение из строки «Подтверждение целевой БД»: --text-import-confirm=<значение>.");
                return 2;
            }

            // Никаких nvarchar(max) в выборке: SQL возвращает только признаки
            // заполненности. DATALENGTH отличает пустое поле от строки с пробелами.
            // Наличие ссылки из MovieFile определяет специальный путь HTML этапа 2.
            var rows = await db.TextFile.AsNoTracking()
                .OrderBy(t => t.TextInfoModelId)
                .Select(t => new ImportRow(
                    t.TextInfoModelId,
                    t.FolderForText,
                    t.TxtFileName,
                    t.HtmlFileName,
                    t.TxtFileSize,
                    t.HtmlFileSize,
                    t.ClearText == null || EF.Functions.DataLength(t.ClearText) == 0,
                    t.HtmlText == null || EF.Functions.DataLength(t.HtmlText) == 0,
                    db.MovieFile.Any(m => m.TextInfoModelId == t.TextInfoModelId)))
                .ToListAsync(token);

            Console.WriteLine($"Всего записей TextFile: {rows.Count}");
            Console.WriteLine($"Уже заполнено TXT: {rows.Count(r => !r.ClearEmpty)}");
            Console.WriteLine($"Уже заполнено HTML: {rows.Count(r => !r.HtmlEmpty)}");

            // Отчёты хранятся вне wwwroot в текущем проекте.
            string reportsFolder = Path.Combine(app.Environment.ContentRootPath, "text-import-reports");
            Directory.CreateDirectory(reportsFolder);
            string reportPath = Path.Combine(reportsFolder,
                $"text-import-{(options.Apply ? "apply" : "preview")}-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.csv");

            await using var report = new StreamWriter(reportPath, false, new UTF8Encoding(true))
            {
                AutoFlush = true
            };

            report.WriteLine("TextInfoId;Field;Status;Folder;FileName;SourcePath;MetadataBytes;FileBytes;Characters;Encoding;Note");
            Console.WriteLine("Отчёт: " + reportPath);

            var counters = new Dictionary<string, int>(StringComparer.Ordinal);
            int processedRecords = 0;
            int candidateRecords = 0;

            async Task ProcessFieldAsync(ImportRow row, bool html)
            {
                string field = html ? "HtmlText" : "ClearText";
                string? fileName = html ? row.HtmlFile : row.TxtFile;
                int metadataSize = html ? row.HtmlSize : row.TxtSize;
                bool empty = html ? row.HtmlEmpty : row.ClearEmpty;
                FileReadResult result;

                if (!empty)
                {
                    result = new FileReadResult("AlreadyInDb", Note: "Поле заполнено; не проверяем и не изменяем.");
                }
                else if (string.IsNullOrWhiteSpace(fileName))
                {
                    result = new FileReadResult("NoFileName", Note: "В БД не указано имя файла.");
                }
                else
                {
                    result = await ReadForFieldAsync(root, row.Folder, fileName,
                        html && row.IsMovieText, token);

                    if (result.Status == "Ready")
                    {
                        string note = result.Note;
                        if (metadataSize > 0 && metadataSize != result.Bytes)
                            note = CombineNotes(note, "Размер файла отличается от сохранённого в метаданных.");

                        if (!options.Apply)
                        {
                            result = result with { Status = "WouldImport", Note = note };
                        }
                        else
                        {
                            // Защита от параллельного редактирования: условие проверяется
                            // SQL Server в самом UPDATE. Изменяется строго одно поле.
                            int affected = await UpdateEmptyFieldAsync(db, row, html, result.Text!, token);

                            result = result with
                            {
                                Status = affected == 1 ? "Imported" : "ChangedInDatabase",
                                Note = affected == 1 ? note : CombineNotes(note,
                                    "Запись или метаданные изменились после проверки; поле не перезаписано.")
                            };
                        }
                    }
                }

                counters[result.Status] = counters.GetValueOrDefault(result.Status) + 1;

                report.WriteLine(string.Join(";", new[]
                {
                    Csv(row.Id.ToString()),
                    Csv(field),
                    Csv(result.Status),
                    Csv(row.Folder),
                    Csv(fileName),
                    Csv(result.Path),
                    Csv(metadataSize.ToString(CultureInfo.InvariantCulture)),
                    Csv(result.Bytes?.ToString(CultureInfo.InvariantCulture)),
                    Csv((result.Text?.Length)?.ToString(CultureInfo.InvariantCulture)),
                    Csv(result.Encoding),
                    Csv(result.Note)
                }));
            }

            foreach (var row in rows)
            {
                token.ThrowIfCancellationRequested();

                bool candidate =
                    (row.ClearEmpty && !string.IsNullOrWhiteSpace(row.TxtFile)) ||
                    (row.HtmlEmpty && !string.IsNullOrWhiteSpace(row.HtmlFile));

                if (candidate && options.Limit.HasValue && candidateRecords >= options.Limit.Value)
                {
                    // Остальные кандидаты не обрабатываем в пробном запуске.
                    continue;
                }

                if (candidate)
                    candidateRecords++;

                await ProcessFieldAsync(row, false);
                await ProcessFieldAsync(row, true);
                processedRecords++;

                if (processedRecords % 100 == 0)
                    Console.WriteLine($"Проверено записей: {processedRecords}, кандидатов: {candidateRecords}");
            }

            Console.WriteLine();
            Console.WriteLine($"Обработано записей: {processedRecords} из {rows.Count}");
            Console.WriteLine($"Записей-кандидатов обработано: {candidateRecords}");
            foreach (var item in counters.OrderBy(p => p.Key))
                Console.WriteLine($"{item.Key}: {item.Value}");
            Console.WriteLine("Отчёт: " + reportPath);
            Console.WriteLine(options.Apply ? "Импорт завершён. Исходные файлы не изменены."
                : "Проверка завершена. База данных не изменена.");

            return 0;
        }
        catch (OperationCanceledException)
        {
            Console.Error.WriteLine("Операция остановлена. Уже выполненные обновления сохранены; частичный отчёт оставлен.");
            return 130;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("Команда остановлена: " + ex.GetType().Name + ": " + ex.Message);
            Console.Error.WriteLine("Если запись уже началась, предыдущие успешные UPDATE сохранены. Повторный запуск заполненные поля пропустит.");
            return 1;
        }
        finally
        {
            Console.CancelKeyPress -= cancelHandler;
        }
    }

    private static async Task<int> UpdateEmptyFieldAsync(
        SiteDbContext db, ImportRow row, bool html, string text, CancellationToken token)
    {
        var query = db.TextFile.Where(t =>
            t.TextInfoModelId == row.Id && t.FolderForText == row.Folder);

        if (html)
        {
            return await query
                .Where(t => t.HtmlFileName == row.HtmlFile &&
                    t.HtmlFileSize == row.HtmlSize &&
                    (t.HtmlText == null || EF.Functions.DataLength(t.HtmlText) == 0) &&
                    db.MovieFile.Any(m => m.TextInfoModelId == t.TextInfoModelId) == row.IsMovieText)
                .ExecuteUpdateAsync(setters => setters.SetProperty(t => t.HtmlText, text), token);
        }

        return await query
            .Where(t => t.TxtFileName == row.TxtFile &&
                t.TxtFileSize == row.TxtSize &&
                (t.ClearText == null || EF.Functions.DataLength(t.ClearText) == 0))
            .ExecuteUpdateAsync(setters => setters.SetProperty(t => t.ClearText, text), token);
    }

    private static async Task<FileReadResult> ReadForFieldAsync(
        string root, string? folder, string fileName, bool preferLegacyRoot, CancellationToken token)
    {
        // Для TXT, книг и статей используется FolderForText + FileName.
        var normal = await ReadCandidateAsync(root, folder, fileName, token);
        if (!preferLegacyRoot)
            return normal;

        // Для MovieFile старый AllVideoController сначала искал HTML в корне texts.
        var legacy = await ReadCandidateAsync(root, string.Empty, fileName, token);
        if (string.Equals(normal.Path, legacy.Path, PathComparison))
            return legacy;

        if (legacy.Status == "MissingFile")
            return normal;

        // Не заменяем несовпадающие версии одним значением в БД.
        if (legacy.Status == "Ready" && normal.Status == "Ready")
        {
            if (!string.Equals(legacy.Text, normal.Text, StringComparison.Ordinal))
                return new FileReadResult("Ambiguous", legacy.Path, legacy.Bytes, legacy.Encoding,
                    Note: "HTML фильма существует и в корне, и в папке; содержимое различается. Второй путь: " + normal.Path);

            return legacy with { Note = "HTML найден в обоих местах; содержимое совпадает." };
        }

        if (legacy.Status == "Ready" && normal.Status == "MissingFile")
            return legacy with { Note = "HTML фильма прочитан из корня каталога текстов." };

        if (legacy.Status == "Ready")
            return new FileReadResult("Ambiguous", legacy.Path, legacy.Bytes, legacy.Encoding,
                Note: "HTML в корне найден, но второй путь требует проверки: " + normal.Status + "; " + normal.Path);

        // Если корневая версия существует, но недоступна/нечитаема,
        // действующий механизм чтения тоже не подменяет её другой версией.
        return legacy;
    }

    private static async Task<FileReadResult> ReadCandidateAsync(
        string root, string? folder, string name, CancellationToken token)
    {
        string relative = string.Empty;
        try
        {
            string path = CheckedFilePath(root, folder, name);
            relative = Path.GetRelativePath(root, path);

            // Не переходим через ссылки, junction и другие reparse points.
            string current = root;
            foreach (string part in relative.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
            {
                current = Path.Combine(current, part);
                if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                    return new FileReadResult("ForbiddenPath", relative, Note: "Путь содержит ссылку или junction.");
            }

            if ((File.GetAttributes(path) & FileAttributes.Directory) != 0)
                return new FileReadResult("ForbiddenPath", relative, Note: "Указан каталог, а не файл.");

            await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
                FileShare.Read, 64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
            long bytes = stream.Length;
            if (bytes > MaxFileBytes)
                return new FileReadResult("TooLarge", relative, bytes, Note: "Размер превышает 16 МиБ.");

            byte[] buffer = new byte[(int)bytes];
            await stream.ReadExactlyAsync(buffer.AsMemory(), token);
            if (stream.ReadByte() != -1)
                return new FileReadResult("ReadError", relative, bytes, Note: "Размер файла изменился во время чтения.");

            // UTF-8 без BOM; UTF-8/UTF-16/UTF-32 с BOM.
            // Строгая декодировка: не записываем повреждённый текст с символами замены.
            var (encoding, offset) = DetectEncoding(buffer);
            string content = encoding.GetString(buffer, offset, buffer.Length - offset);
            if (content.IndexOf('\0') >= 0)
                return new FileReadResult("InvalidEncoding", relative, bytes, encoding.WebName,
                    Note: "Нулевой символ: возможна неподдерживаемая кодировка или не текстовый файл.");

            if (string.IsNullOrWhiteSpace(content))
                return new FileReadResult("EmptyFile", relative, bytes, encoding.WebName,
                    Note: "Файл пустой или содержит только пробелы; запись не нужна.");

            return new FileReadResult("Ready", relative, bytes, encoding.WebName, content);
        }
        catch (FileNotFoundException)
        {
            return new FileReadResult("MissingFile", relative, Note: "Файл не найден.");
        }
        catch (DirectoryNotFoundException)
        {
            return new FileReadResult("MissingFile", relative, Note: "Каталог не найден.");
        }
        catch (DecoderFallbackException)
        {
            return new FileReadResult("InvalidEncoding", relative, Note: "Не удалось строго декодировать файл; проверьте исходную кодировку.");
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException)
        {
            return new FileReadResult("ForbiddenPath", relative, Note: "Недопустимый путь: " + ex.GetType().Name);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return new FileReadResult("ReadError", relative, Note: "Ошибка чтения: " + ex.GetType().Name);
        }
    }

    private static (Encoding Encoding, int Offset) DetectEncoding(byte[] bytes)
    {
        // UTF-32 проверяется до UTF-16 из-за общих первых байтов BOM.
        if (bytes.AsSpan().StartsWith(new byte[] { 0xFF, 0xFE, 0x00, 0x00 }))
            return (new UTF32Encoding(false, true, true), 4);
        if (bytes.AsSpan().StartsWith(new byte[] { 0x00, 0x00, 0xFE, 0xFF }))
            return (new UTF32Encoding(true, true, true), 4);
        if (bytes.AsSpan().StartsWith(new byte[] { 0xEF, 0xBB, 0xBF }))
            return (new UTF8Encoding(false, true), 3);
        if (bytes.AsSpan().StartsWith(new byte[] { 0xFF, 0xFE }))
            return (new UnicodeEncoding(false, true, true), 2);
        if (bytes.AsSpan().StartsWith(new byte[] { 0xFE, 0xFF }))
            return (new UnicodeEncoding(true, true, true), 2);
        return (new UTF8Encoding(false, true), 0);
    }

    private static string CheckedFilePath(string root, string? folder, string name)
    {
        string directory = NormalizeFragment(folder ?? string.Empty);
        string fileName = NormalizeFragment(name);
        if (fileName.Length == 0)
            throw new ArgumentException("Требуется имя файла.");

        string full = Path.GetFullPath(Path.Combine(root, directory, fileName));
        string relative = Path.GetRelativePath(root, full);
        if (Path.IsPathRooted(relative) || relative is "." or ".." ||
            relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            throw new ArgumentException("Путь выходит за пределы каталога текстов.");

        return full;
    }

    private static string NormalizeFragment(string value)
    {
        string normalized = NormalizeSeparators(value);
        string separator = Path.DirectorySeparatorChar.ToString();
        // Старые строки БД могут начинаться с одного разделителя,
        // но UNC, диски, ADS и переходы вверх не разрешены.
        if (normalized.StartsWith(separator + separator, StringComparison.Ordinal) ||
            normalized.Contains(':'))
            throw new ArgumentException("Абсолютные или специальные пути недопустимы.");

        normalized = normalized.TrimStart(Path.DirectorySeparatorChar);
        if (Path.IsPathRooted(normalized))
            throw new ArgumentException("Недопустимый относительный путь.");

        foreach (string part in normalized.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            if (part == "." || part == ".." || part.EndsWith(' ') || part.EndsWith('.') ||
                part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                throw new ArgumentException("Недопустимый сегмент пути.");

            if (OperatingSystem.IsWindows())
            {
                string baseName = part.Split('.')[0].TrimEnd().ToUpperInvariant();
                if (baseName is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$" ||
                    (baseName.Length == 4 &&
                     (baseName.StartsWith("COM", StringComparison.Ordinal) ||
                      baseName.StartsWith("LPT", StringComparison.Ordinal)) &&
                     "123456789¹²³".Contains(baseName[3])))
                    throw new ArgumentException("Специальное имя устройства Windows.");
            }
        }

        return normalized;
    }

    private static string NormalizeSeparators(string value) =>
        value.Replace('\\', Path.DirectorySeparatorChar)
            .Replace('/', Path.DirectorySeparatorChar);

    private static ImportOptions ParseOptions(string[] args)
    {
        string? mode = null;
        string? confirm = null;
        int? limit = null;

        foreach (string arg in args)
        {
            if (!arg.StartsWith("--text-import", StringComparison.OrdinalIgnoreCase))
                continue;

            if (arg.StartsWith("--text-import=", StringComparison.OrdinalIgnoreCase) && mode == null)
                mode = arg["--text-import=".Length..].ToLowerInvariant();
            else if (arg.StartsWith("--text-import-limit=", StringComparison.OrdinalIgnoreCase) && limit == null &&
                int.TryParse(arg["--text-import-limit=".Length..], NumberStyles.None, CultureInfo.InvariantCulture, out int n) && n > 0)
                limit = n;
            else if (arg.StartsWith("--text-import-confirm=", StringComparison.OrdinalIgnoreCase) && confirm == null)
                confirm = arg["--text-import-confirm=".Length..];
            else
                throw new ArgumentException("Некорректный или повторяющийся параметр импорта. Используйте --text-import=preview или --text-import=apply.");
        }

        if (mode is not ("preview" or "apply"))
            throw new ArgumentException("Укажите --text-import=preview или --text-import=apply.");

        return new ImportOptions(mode == "apply", limit, confirm);
    }

    private static string CombineNotes(string first, string second) =>
        string.IsNullOrEmpty(first) ? second : first + " " + second;

    // Текстовые ячейки CSV экранируются; также исключаем формулы Excel.
    private static string Csv(string? value)
    {
        value ??= string.Empty;
        string trimmed = value.TrimStart();
        if (trimmed.Length > 0 && "=+-@".Contains(trimmed[0]))
            value = "'" + value;
        return "\"" + value.Replace("\"", "\"\"") + "\"";
    }

    private sealed record ImportOptions(bool Apply, int? Limit, string? Confirm);
    private sealed record ImportRow(Guid Id, string? Folder, string? TxtFile, string? HtmlFile,
        int TxtSize, int HtmlSize, bool ClearEmpty, bool HtmlEmpty, bool IsMovieText);
    private sealed record FileReadResult(string Status, string Path = "", long? Bytes = null,
        string Encoding = "", string? Text = null, string Note = "");
}
