namespace DragonbornsLedger.Core.Storage;

/// <summary>
/// Resolves and persists the initial directory for export/import/report file dialogs,
/// keeping it separate from the game/MO2 folder Browse dialog.
/// </summary>
public static class ExportFolderHelper
{
    public const string SettingKey = "lastExportDirectory";

    public static string GetExportInitialDirectory(AppDatabase db, string? documentsFallback = null)
    {
        var saved = db.GetSetting(SettingKey);
        if (!string.IsNullOrWhiteSpace(saved) && Directory.Exists(saved))
        {
            return saved;
        }

        var fallback = !string.IsNullOrWhiteSpace(documentsFallback)
            ? documentsFallback
            : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        return !string.IsNullOrWhiteSpace(fallback) && Directory.Exists(fallback)
            ? fallback
            : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    }

    public static void RememberExportDirectory(AppDatabase db, string chosenFilePath)
    {
        if (string.IsNullOrWhiteSpace(chosenFilePath)) return;
        var dir = Path.GetDirectoryName(chosenFilePath);
        if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir))
        {
            db.SetSetting(SettingKey, dir);
        }
    }
}
