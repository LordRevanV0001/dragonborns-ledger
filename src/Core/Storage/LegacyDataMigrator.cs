namespace DragonbornsLedger.Core.Storage;

/// <summary>
/// One-time non-destructive copy of user settings, aliases, descriptions, and favorites
/// from the legacy LeveledListViewer data folder into the DragonbornsLedger data folder.
/// Never deletes or modifies anything in the legacy folder.
/// </summary>
public static class LegacyDataMigrator
{
    public const string LegacyFolderName = "LeveledListViewer";

    private static readonly string[] FilesToCopy =
    [
        "user-edits.db",
        "user-edits.db-wal",
        "user-edits.db-shm",
        "user-texts.json"
    ];

    public static string GetLegacyDataDirectory()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(local, LegacyFolderName);
    }

    public static string GetPreviousAppDataDirectory(string? localAppDataOverride = null)
    {
        var local = !string.IsNullOrWhiteSpace(localAppDataOverride)
            ? localAppDataOverride
            : Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(local, "DragonbornsLedger");
    }

    /// <summary>
    /// On first start, copies existing user data into the portable data folder:
    /// prefers %LOCALAPPDATA%\DragonbornsLedger, else falls back to %LOCALAPPDATA%\LeveledListViewer.
    /// Never overwrites an existing target DB and never deletes or modifies old copies.
    /// </summary>
    public static bool MigrateToPortableIfNeeded(string targetDataDir, string? localAppDataOverride = null)
    {
        if (string.IsNullOrWhiteSpace(targetDataDir))
            return false;

        var newDb = Path.Combine(Path.GetFullPath(targetDataDir), "user-edits.db");
        if (File.Exists(newDb))
            return false;

        var prevCurrent = GetPreviousAppDataDirectory(localAppDataOverride);
        if (MigrateIfNeeded(targetDataDir, prevCurrent))
            return true;

        var local = !string.IsNullOrWhiteSpace(localAppDataOverride)
            ? localAppDataOverride
            : Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var prevLegacy = Path.Combine(local, LegacyFolderName);
        return MigrateIfNeeded(targetDataDir, prevLegacy);
    }

    public static bool MigrateIfNeeded(string newDataDir, string oldDataDir)
    {
        if (string.IsNullOrWhiteSpace(newDataDir) || string.IsNullOrWhiteSpace(oldDataDir))
            return false;

        var fullNew = Path.GetFullPath(newDataDir);
        var fullOld = Path.GetFullPath(oldDataDir);
        if (string.Equals(fullNew, fullOld, StringComparison.OrdinalIgnoreCase))
            return false;

        if (!Directory.Exists(fullOld))
            return false;

        var newDb = Path.Combine(fullNew, "user-edits.db");
        if (File.Exists(newDb))
            return false;

        var hasLegacyData = File.Exists(Path.Combine(fullOld, "user-edits.db")) ||
                            File.Exists(Path.Combine(fullOld, "user-texts.json"));
        if (!hasLegacyData)
            return false;

        Directory.CreateDirectory(fullNew);
        var copiedAny = false;
        foreach (var fileName in FilesToCopy)
        {
            var src = Path.Combine(fullOld, fileName);
            var dst = Path.Combine(fullNew, fileName);
            if (File.Exists(src) && !File.Exists(dst))
            {
                File.Copy(src, dst, overwrite: false);
                copiedAny = true;
            }
        }
        return copiedAny;
    }
}
