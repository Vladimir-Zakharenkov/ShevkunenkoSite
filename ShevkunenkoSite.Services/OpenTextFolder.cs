// Ignore Spelling: env

using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Logging;
using ShevkunenkoSite.Models;
using System.Diagnostics;

namespace ShevkunenkoSite.Services;

public interface IFolderOpener
{
    // baseFolderName — ключ из реестра корней (например, "texts", "icons", "film", "audio")
    (bool Ok, string? Error) OpenFolder(string baseFolderName, string folderName);
}

public class FolderOpener(IWebHostEnvironment env, ILogger<FolderOpener> logger) : IFolderOpener
{
    private readonly IWebHostEnvironment _env = env;
    private readonly ILogger<FolderOpener> _logger = logger;

    /// <summary>
    /// Реестр разрешённых корней: ключ → абсолютный путь.
    /// Ключи должны совпадать с теми, что передаёт FolderController.
    /// </summary>
    private Dictionary<string, string> GetRoots()
    {
        var webRoot = _env.WebRootPath
            ?? Path.Combine(_env.ContentRootPath, "wwwroot");

        return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            // wwwroot-папки
            ["texts"] = Path.Combine(webRoot, "texts"),
            ["icons"] = Path.Combine(webRoot, "images", "pageicons"),
            ["images/pageicons"] = Path.Combine(webRoot, "images", "pageicons"),

            // Папки вне wwwroot — берём из DataConfig
            ["film"] = DataConfig.MovieFoldersPath,
            ["films"] = DataConfig.MovieFoldersPath,
            ["audio"] = DataConfig.AudioFoldersPath,
        };
    }

    public (bool Ok, string? Error) OpenFolder(string baseFolderName, string folderName)
    {
        if (string.IsNullOrWhiteSpace(baseFolderName))
            return (false, "Базовая папка не указана");

        if (string.IsNullOrWhiteSpace(folderName))
            return (false, "Имя папки не указано");

        if (!OperatingSystem.IsWindows())
            return (false, "Открытие проводника поддерживается только в Windows");

        // 1. Резолвим корень по ключу (whitelist)
        if (!GetRoots().TryGetValue(baseFolderName, out var baseFolder))
        {
            _logger.LogWarning("Неизвестный ключ базовой папки: {Key}", baseFolderName);
            return (false, $"Неизвестная базовая папка: {baseFolderName}");
        }

        baseFolder = Path.GetFullPath(baseFolder);

        // 2. Собираем полный путь и проверяем, что он внутри корня
        string full;
        try
        {
            full = Path.GetFullPath(Path.Combine(baseFolder, folderName));
        }
        catch (Exception ex)
        {
            return (false, $"Некорректное имя папки: {ex.Message}");
        }

        var baseWithSep = baseFolder.EndsWith(Path.DirectorySeparatorChar)
            ? baseFolder
            : baseFolder + Path.DirectorySeparatorChar;

        // Защита от выхода за пределы базовой папки (path traversal)
        if (!full.StartsWith(baseWithSep, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(full, baseFolder, StringComparison.OrdinalIgnoreCase))
        {
            _logger.LogWarning("Попытка выйти за пределы {Key} ({Base}): {Name}",
                baseFolderName, baseFolder, folderName);

            return (false, "Недопустимый путь");
        }

        if (!Directory.Exists(full))
            return (false, $"Папка не найдена: {full}");

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = $"\"{full}\"",
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Не удалось открыть папку {Path}", full);
            return (false, $"Ошибка запуска: {ex.Message}");
        }

        _logger.LogInformation("Открыта папка: {Path}", full);

        return (true, null);
    }
}