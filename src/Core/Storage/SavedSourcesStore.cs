using System.Text.Json;
using DragonbornsLedger.Core.Sources;

namespace DragonbornsLedger.Core.Storage;

public sealed record SavedSourceEntry(SourceKind Kind, string FolderPath);

/// <summary>
/// Persists user-added game/MO2 folders and last-selected source ID across restarts in user-edits.db.
/// </summary>
public static class SavedSourcesStore
{
    public const string SavedFoldersSettingKey = "savedSourceFolders";
    public const string LastSourceIdSettingKey = "lastSourceId";

    public static IReadOnlyList<SavedSourceEntry> LoadSavedSourceFolders(AppDatabase db)
    {
        var raw = db.GetSetting(SavedFoldersSettingKey);
        if (string.IsNullOrWhiteSpace(raw)) return Array.Empty<SavedSourceEntry>();
        try
        {
            var list = JsonSerializer.Deserialize<List<SavedSourceEntry>>(raw);
            return list?
                .Where(e => !string.IsNullOrWhiteSpace(e.FolderPath))
                .ToArray() ?? Array.Empty<SavedSourceEntry>();
        }
        catch
        {
            return Array.Empty<SavedSourceEntry>();
        }
    }

    public static void AddSavedSourceFolder(AppDatabase db, SourceKind kind, string folderPath)
    {
        if (string.IsNullOrWhiteSpace(folderPath)) return;
        var full = Path.GetFullPath(folderPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        var current = LoadSavedSourceFolders(db).ToList();
        var exists = current.Any(e =>
            e.Kind == kind &&
            string.Equals(
                Path.GetFullPath(e.FolderPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)),
                full,
                StringComparison.OrdinalIgnoreCase));
        if (exists) return;

        current.Add(new SavedSourceEntry(kind, full));
        db.SetSetting(SavedFoldersSettingKey, JsonSerializer.Serialize(current));
    }

    public static string? GetLastSourceId(AppDatabase db)
    {
        var v = db.GetSetting(LastSourceIdSettingKey);
        return string.IsNullOrWhiteSpace(v) ? null : v;
    }

    public static void SetLastSourceId(AppDatabase db, string sourceId)
    {
        if (!string.IsNullOrWhiteSpace(sourceId))
        {
            db.SetSetting(LastSourceIdSettingKey, sourceId);
        }
    }
}
