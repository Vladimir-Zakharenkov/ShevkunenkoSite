namespace ShevkunenkoSite.Controllers;

[Authorize]
public class FolderController(SiteDbContext db, IFolderOpener opener) : Controller
{
    private readonly SiteDbContext _db = db;
    private readonly IFolderOpener _opener = opener;

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Open(string folderType, Guid entityId)
    {
        string baseFolderName;
        string? folderName;

        // baseFolderName должен совпадать с ключом в реестре FolderOpener.GetRoots():
        //   "texts", "icons" / "images/pageicons", "film" / "films", "audio"
        switch (folderType?.ToLowerInvariant())
        {
            case "text":
                var text = await _db.TextFile
                    .AsNoTracking()
                    .Where(t => t.TextInfoModelId == entityId)
                    .Select(t => new { t.FolderForText })
                    .FirstOrDefaultAsync(HttpContext.RequestAborted);

                if (text == null)
                    return NotFound(new { error = "TextInfoModel не найден" });

                baseFolderName = "texts";
                folderName = text.FolderForText;
                break;

            case "icon":
                var iconType = await _db.IconTypes
                    .AsNoTracking()
                    .FirstOrDefaultAsync(i => i.IconTypeModelId == entityId);

                if (iconType == null)
                    return NotFound(new { error = "IconTypeModel не найден" });

                // Ключ "icons" в FolderOpener резолвится в wwwroot/images/pageicons.
                // PathToIcon хранится относительно IconsFolder (напр. "webicon300/"),
                // поэтому убираем возможный дублирующий префикс "images/pageicons".
                baseFolderName = "icons";
                folderName = iconType.PathToIcon
                    .Trim('/', '\\')
                    .Replace('\\', '/')
                    .Replace("images/pageicons", "", StringComparison.OrdinalIgnoreCase)
                    .Trim('/');
                break;

            case "film":
                var film = await _db.Films                       // ← DbSet называется Films, не FilmFiles
                    .AsNoTracking()
                    .FirstOrDefaultAsync(f => f.FilmFileModelId == entityId);

                if (film == null)
                    return NotFound(new { error = "FilmFileModel не найден" });

                // Сценарий А: открываем папку, где лежит файл фильма.
                // FilmFileName может быть:
                //   "film.mp4"        → GetDirectoryName == ""  → открываем корень D:\site-video
                //   "sub/film.mp4"    → GetDirectoryName == "sub" → открываем D:\site-video\sub
                // "." — маркер «сам корень» для FolderOpener (он пропускает full == baseFolder).
                baseFolderName = "films";                       // ключ реестра → DataConfig.MovieFoldersPath

                var relativeDir = Path.GetDirectoryName(film.FilmFileName);
                folderName = string.IsNullOrEmpty(relativeDir) ? "." : relativeDir;
                break;

            default:
                return BadRequest(new { error = $"Неизвестный тип папки: {folderType}" });
        }

        var (ok, error) = _opener.OpenFolder(baseFolderName, folderName!);

        return ok
            ? Ok(new { opened = folderName })
            : BadRequest(new { error });
    }
}
