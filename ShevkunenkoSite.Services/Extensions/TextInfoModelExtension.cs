using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Hosting;
using ShevkunenkoSite.Models;

namespace ShevkunenkoSite.Services.Extensions;

public static class TextInfoModelExtension
{
    #region Чтение текста без разметки (БД -> TXT)

    public static Task<string?> ReadClearTextAsync(
        this TextInfoModel text,
        IWebHostEnvironment hostEnvironment,
        CancellationToken cancellationToken = default)
    {
        return ReadTextAsync(text.ClearText, text, text.TxtFileName,
            hostEnvironment, false, cancellationToken);
    }

    #endregion

    #region Чтение текста с разметкой (БД -> HTML)

    public static Task<string?> ReadHtmlTextAsync(
        this TextInfoModel text,
        IWebHostEnvironment hostEnvironment,
        CancellationToken cancellationToken = default,
        bool preferLegacyRoot = false)
    {
        return ReadTextAsync(text.HtmlText, text, text.HtmlFileName,
            hostEnvironment, preferLegacyRoot, cancellationToken);
    }

    #endregion

    #region Единый механизм чтения

    private static async Task<string?> ReadTextAsync(
        string? databaseText,
        TextInfoModel text,
        string? fileName,
        IWebHostEnvironment hostEnvironment,
        bool preferLegacyRoot,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        // Заполненное поле БД имеет приоритет. Файловая система не нужна.
        if (!string.IsNullOrEmpty(databaseText))
        {
            return databaseText;
        }

        var filePath = FindTextFile(text, fileName, hostEnvironment, preferLegacyRoot);

        if (filePath == null)
        {
            return null;
        }

        try
        {
            return await File.ReadAllTextAsync(filePath, cancellationToken);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Файл удалён или недоступен. Отмена запроса не перехватывается.
            return null;
        }
    }

    #endregion

    #region Поиск файла внутри каталога текстов

    private static string? FindTextFile(
        TextInfoModel text,
        string? fileName,
        IWebHostEnvironment hostEnvironment,
        bool preferLegacyRoot = false)
    {
        if (string.IsNullOrWhiteSpace(fileName) ||
            string.IsNullOrWhiteSpace(hostEnvironment.WebRootPath))
        {
            return null;
        }

        try
        {
            // Пути в БД могут содержать разделители Windows и Linux.
            static string NormalizeSeparators(string value) =>
                value.Replace('\\', Path.DirectorySeparatorChar)
                    .Replace('/', Path.DirectorySeparatorChar);

            var textsRoot = Path.GetFullPath(Path.Combine(
                hostEnvironment.WebRootPath,
                NormalizeSeparators(DataConfig.TextsFolderPath)
                    .TrimStart(Path.DirectorySeparatorChar)));

            var relativeName = NormalizeSeparators(fileName)
                .TrimStart(Path.DirectorySeparatorChar);

            var folder = NormalizeSeparators(text.FolderForText ?? string.Empty)
                .TrimStart(Path.DirectorySeparatorChar);

            if (string.IsNullOrEmpty(relativeName) || Path.IsPathRooted(relativeName))
            {
                return null;
            }

            string? FindInFolder(string relativeFolder)
            {
                if (Path.IsPathRooted(relativeFolder))
                {
                    return null;
                }

                var fullPath = Path.GetFullPath(Path.Combine(textsRoot, relativeFolder, relativeName));
                var relativePath = Path.GetRelativePath(textsRoot, fullPath);

                // Не допускаем выхода за пределы выделенного каталога текстов.
                if (Path.IsPathRooted(relativePath) ||
                    relativePath == "." ||
                    relativePath == ".." ||
                    relativePath.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                {
                    return null;
                }

                return File.Exists(fullPath) ? fullPath : null;
            }

            // Старый AllVideoController читал HTML относительно корня texts,
            // без FolderForText. Сохраняем приоритет этого пути для фильмов.
            if (preferLegacyRoot)
            {
                return FindInFolder(string.Empty) ?? FindInFolder(folder);
            }

            return FindInFolder(folder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
            or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    #endregion

    #region Поиск текста (БД -> TXT)

    // Сохраняем исходную синхронную сигнатуру для существующих вызовов.
    public static IEnumerable<TextInfoModel> TextSearch(
        this IEnumerable<TextInfoModel> textInfoModel,
        string? searchString,
        IWebHostEnvironment hostEnvironment)
    {
        string query = (searchString ?? string.Empty).Trim();

        foreach (var foundText in textInfoModel)
        {
            // Если совпадает описание, читать содержимое текста не требуется.
            if (query.Length == 0 ||
                foundText.TextDescription.Contains(query, StringComparison.OrdinalIgnoreCase))
            {
                yield return foundText;
                continue;
            }

            var clearString = foundText.ClearText;

            if (string.IsNullOrEmpty(clearString))
            {
                var filePath = FindTextFile(foundText, foundText.TxtFileName, hostEnvironment);

                if (filePath != null)
                {
                    try
                    {
                        clearString = File.ReadAllText(filePath);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        // Недоступный файл не прерывает поиск по остальным текстам.
                        clearString = null;
                    }
                }
            }

            if (clearString != null &&
                clearString.Contains(query, StringComparison.OrdinalIgnoreCase))
            {
                yield return foundText;
            }
        }
    }

    #endregion
}
