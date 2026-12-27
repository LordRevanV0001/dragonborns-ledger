using System.Text.Json;
using DragonbornsLedger.Core.Diagnostics;
using DragonbornsLedger.Core.IO;
using DragonbornsLedger.Core.Records;
using Microsoft.Data.Sqlite;

namespace DragonbornsLedger.Core.Storage;

public sealed record UserListEdit(
    string ListKey,
    string CustomName,
    string CustomDescription,
    string UpdatedUtc);

public sealed record UserDataExport(
    int Version,
    UserListEdit[] Edits,
    string[] Favorites);

public sealed record StorageBreakdown(
    long SessionImagesBytes,
    long ListIndexDbBytes,
    long LogFileBytes,
    long UserDataBytes,
    long TotalBytes);

public sealed class AppDatabase
{
    private readonly string _dataDir;
    private readonly string _userEditsDbPath;
    private readonly string _listIndexDbPath;
    private readonly object _editsLock = new();
    private readonly object _indexLock = new();

    public string DataDirectory => _dataDir;
    public string UserEditsDbPath => _userEditsDbPath;
    public string ListIndexDbPath => _listIndexDbPath;
    public string LogFilePath => Path.Combine(_dataDir, "app.log");

    public AppDatabase(string dataDirectory, IEnumerable<string>? protectedFolders = null)
    {
        if (protectedFolders is not null)
        {
            StoragePathGuard.EnsureSafeStorageDirectory(dataDirectory, protectedFolders);
        }

        _dataDir = Path.GetFullPath(dataDirectory);
        _userEditsDbPath = Path.Combine(_dataDir, "user-edits.db");
        _listIndexDbPath = Path.Combine(_dataDir, "list-index.db");

        Directory.CreateDirectory(_dataDir);

        DeleteLegacyCacheFiles();
        InitUserEditsSchema();
        InitListIndexSchema();
    }

    public static string GetDefaultDataDirectory()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(local, "DragonbornsLedger");
    }

    public void EnsureSafeForSource(IEnumerable<string> protectedFolders)
    {
        StoragePathGuard.EnsureSafeStorageDirectory(_dataDir, protectedFolders);
    }

    public void DeleteLegacyCacheFiles()
    {
        try
        {
            var oldImages = Path.Combine(_dataDir, "cache", "images");
            if (Directory.Exists(oldImages)) Directory.Delete(oldImages, recursive: true);

            var oldCache = Path.Combine(_dataDir, "cache");
            if (Directory.Exists(oldCache) && !Directory.EnumerateFileSystemEntries(oldCache).Any())
            {
                Directory.Delete(oldCache, recursive: false);
            }

            foreach (var f in Directory.EnumerateFiles(_dataDir, "render-cache.db*"))
            {
                File.Delete(f);
            }

            foreach (var f in Directory.EnumerateFiles(_dataDir, "queue-*.db*"))
            {
                File.Delete(f);
            }
        }
        catch
        {
            // Best-effort cleanup of legacy cache artifacts.
        }
    }

    // ---- User edits, favorites & settings (never cleared by Clear button) ----

    private void InitUserEditsSchema()
    {
        using var conn = Open(_userEditsDbPath);
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS list_edits (
                list_key TEXT PRIMARY KEY,
                custom_name TEXT NOT NULL,
                custom_description TEXT NOT NULL,
                updated_utc TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS list_favorites (
                list_key TEXT PRIMARY KEY,
                added_utc TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS app_settings (
                key TEXT PRIMARY KEY,
                value TEXT NOT NULL
            );
            """;
        cmd.ExecuteNonQuery();
    }

    public Dictionary<string, UserListEdit> LoadAllUserEdits()
    {
        lock (_editsLock)
        {
            var dict = new Dictionary<string, UserListEdit>(StringComparer.OrdinalIgnoreCase);
            using var conn = Open(_userEditsDbPath);
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT list_key, custom_name, custom_description, updated_utc FROM list_edits;";
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                var edit = new UserListEdit(
                    reader.GetString(0),
                    reader.GetString(1),
                    reader.GetString(2),
                    reader.GetString(3));
                dict[edit.ListKey] = edit;
            }
            return dict;
        }
    }

    public UserListEdit SaveUserEdit(string listKey, string customName, string customDescription)
    {
        var now = DateTime.UtcNow.ToString("O");
        var name = (customName ?? string.Empty).Trim();
        var desc = (customDescription ?? string.Empty).Trim();

        lock (_editsLock)
        {
            using var conn = Open(_userEditsDbPath);
            using var cmd = conn.CreateCommand();
            if (name.Length == 0 && desc.Length == 0)
            {
                cmd.CommandText = "DELETE FROM list_edits WHERE list_key = $k;";
                cmd.Parameters.AddWithValue("$k", listKey);
                cmd.ExecuteNonQuery();
                return new UserListEdit(listKey, string.Empty, string.Empty, now);
            }

            cmd.CommandText = """
                INSERT INTO list_edits (list_key, custom_name, custom_description, updated_utc)
                VALUES ($k, $n, $d, $u)
                ON CONFLICT(list_key) DO UPDATE SET
                    custom_name = excluded.custom_name,
                    custom_description = excluded.custom_description,
                    updated_utc = excluded.updated_utc;
                """;
            cmd.Parameters.AddWithValue("$k", listKey);
            cmd.Parameters.AddWithValue("$n", name);
            cmd.Parameters.AddWithValue("$d", desc);
            cmd.Parameters.AddWithValue("$u", now);
            cmd.ExecuteNonQuery();
        }

        return new UserListEdit(listKey, name, desc, now);
    }

    public HashSet<string> LoadAllFavorites()
    {
        lock (_editsLock)
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using var conn = Open(_userEditsDbPath);
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT list_key FROM list_favorites;";
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                set.Add(reader.GetString(0));
            }
            return set;
        }
    }

    public void SetFavorite(string listKey, bool isFavorite)
    {
        if (string.IsNullOrWhiteSpace(listKey)) return;
        lock (_editsLock)
        {
            using var conn = Open(_userEditsDbPath);
            using var cmd = conn.CreateCommand();
            if (isFavorite)
            {
                cmd.CommandText = """
                    INSERT INTO list_favorites (list_key, added_utc)
                    VALUES ($k, $u)
                    ON CONFLICT(list_key) DO NOTHING;
                    """;
                cmd.Parameters.AddWithValue("$k", listKey);
                cmd.Parameters.AddWithValue("$u", DateTime.UtcNow.ToString("O"));
            }
            else
            {
                cmd.CommandText = "DELETE FROM list_favorites WHERE list_key = $k;";
                cmd.Parameters.AddWithValue("$k", listKey);
            }
            cmd.ExecuteNonQuery();
        }
    }

    public string? GetSetting(string key)
    {
        lock (_editsLock)
        {
            using var conn = Open(_userEditsDbPath);
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT value FROM app_settings WHERE key = $k;";
            cmd.Parameters.AddWithValue("$k", key);
            return cmd.ExecuteScalar() as string;
        }
    }

    public void SetSetting(string key, string value)
    {
        lock (_editsLock)
        {
            using var conn = Open(_userEditsDbPath);
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO app_settings (key, value)
                VALUES ($k, $v)
                ON CONFLICT(key) DO UPDATE SET value = excluded.value;
                """;
            cmd.Parameters.AddWithValue("$k", key);
            cmd.Parameters.AddWithValue("$v", value ?? string.Empty);
            cmd.ExecuteNonQuery();
        }
    }

    public string ExportUserEditsJson()
    {
        var edits = LoadAllUserEdits().Values.OrderBy(e => e.ListKey, StringComparer.OrdinalIgnoreCase).ToArray();
        var favs = LoadAllFavorites().OrderBy(k => k, StringComparer.OrdinalIgnoreCase).ToArray();
        var bundle = new UserDataExport(2, edits, favs);
        return JsonSerializer.Serialize(bundle, new JsonSerializerOptions { WriteIndented = true });
    }

    public int ImportUserEditsJson(string json)
    {
        var count = 0;
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind == JsonValueKind.Array)
        {
            var edits = JsonSerializer.Deserialize<UserListEdit[]>(json) ?? Array.Empty<UserListEdit>();
            foreach (var e in edits)
            {
                if (string.IsNullOrWhiteSpace(e.ListKey)) continue;
                SaveUserEdit(e.ListKey, e.CustomName, e.CustomDescription);
                count++;
            }
            return count;
        }

        var bundle = JsonSerializer.Deserialize<UserDataExport>(json);
        if (bundle is null) return 0;

        foreach (var e in bundle.Edits ?? Array.Empty<UserListEdit>())
        {
            if (string.IsNullOrWhiteSpace(e.ListKey)) continue;
            SaveUserEdit(e.ListKey, e.CustomName, e.CustomDescription);
            count++;
        }

        foreach (var fk in bundle.Favorites ?? Array.Empty<string>())
        {
            if (string.IsNullOrWhiteSpace(fk)) continue;
            SetFavorite(fk, true);
            count++;
        }

        return count;
    }

    // ---- Small list metadata DB (no images ever stored here) ----

    private void InitListIndexSchema()
    {
        using var conn = Open(_listIndexDbPath);
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS list_summaries (
                source_id TEXT NOT NULL,
                form_key TEXT NOT NULL,
                editor_id TEXT NOT NULL,
                origin_plugin TEXT NOT NULL,
                winning_plugin TEXT NOT NULL,
                changed_by TEXT,
                default_name TEXT NOT NULL,
                default_desc TEXT NOT NULL,
                flags INTEGER NOT NULL,
                armor_count INTEGER NOT NULL,
                linked_count INTEGER NOT NULL,
                full_set_count INTEGER NOT NULL,
                PRIMARY KEY (source_id, form_key)
            );
            """;
        cmd.ExecuteNonQuery();
    }

    public void SaveListIndex(string sourceId, IReadOnlyList<LeveledListSummary> lists)
    {
        lock (_indexLock)
        {
            using var conn = Open(_listIndexDbPath);
            using var tx = conn.BeginTransaction();
            using (var del = conn.CreateCommand())
            {
                del.Transaction = tx;
                del.CommandText = "DELETE FROM list_summaries WHERE source_id = $s;";
                del.Parameters.AddWithValue("$s", sourceId);
                del.ExecuteNonQuery();
            }

            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO list_summaries
                    (source_id, form_key, editor_id, origin_plugin, winning_plugin, changed_by, default_name, default_desc, flags, armor_count, linked_count, full_set_count)
                VALUES ($s, $fk, $ed, $op, $wp, $cb, $dn, $dd, $fl, $ac, $lc, $fc);
                """;
            var pS = cmd.Parameters.Add("$s", SqliteType.Text);
            var pFk = cmd.Parameters.Add("$fk", SqliteType.Text);
            var pEd = cmd.Parameters.Add("$ed", SqliteType.Text);
            var pOp = cmd.Parameters.Add("$op", SqliteType.Text);
            var pWp = cmd.Parameters.Add("$wp", SqliteType.Text);
            var pCb = cmd.Parameters.Add("$cb", SqliteType.Text);
            var pDn = cmd.Parameters.Add("$dn", SqliteType.Text);
            var pDd = cmd.Parameters.Add("$dd", SqliteType.Text);
            var pFl = cmd.Parameters.Add("$fl", SqliteType.Integer);
            var pAc = cmd.Parameters.Add("$ac", SqliteType.Integer);
            var pLc = cmd.Parameters.Add("$lc", SqliteType.Integer);
            var pFc = cmd.Parameters.Add("$fc", SqliteType.Integer);

            pS.Value = sourceId;
            foreach (var l in lists)
            {
                var flags =
                    (l.IsBaseGameList ? 1 : 0) |
                    (l.IsUseAll ? 2 : 0) |
                    (l.IsFullSetList ? 4 : 0) |
                    (l.HasHeavy ? 8 : 0) |
                    (l.HasLight ? 16 : 0) |
                    (l.HasClothing ? 32 : 0) |
                    (l.HasShield ? 64 : 0) |
                    (l.HasJewelry ? 128 : 0) |
                    (l.HasEnchanted ? 256 : 0);

                pFk.Value = l.FormKeyString;
                pEd.Value = l.EditorId;
                pOp.Value = l.OriginPlugin;
                pWp.Value = l.WinningPlugin;
                pCb.Value = (object?)l.ChangedBy ?? DBNull.Value;
                pDn.Value = l.DefaultName;
                pDd.Value = l.DefaultDescription;
                pFl.Value = flags;
                pAc.Value = l.DirectAndNestedArmorCount;
                pLc.Value = l.LinkedListCount;
                pFc.Value = l.FullSetCount;
                cmd.ExecuteNonQuery();
            }

            tx.Commit();
        }
    }

    public StorageBreakdown GetStorageBreakdown(SessionImageStore? sessionStore)
    {
        var sessionBytes = sessionStore?.TotalBytes ?? 0L;
        var listDbBytes = SafeFileLength(_listIndexDbPath) + SafeFileLength(_listIndexDbPath + "-wal") + SafeFileLength(_listIndexDbPath + "-shm");
        var logBytes = SafeFileLength(LogFilePath);
        var userBytes = SafeFileLength(_userEditsDbPath) + SafeFileLength(_userEditsDbPath + "-wal") + SafeFileLength(_userEditsDbPath + "-shm");
        return new StorageBreakdown(sessionBytes, listDbBytes, logBytes, userBytes, sessionBytes + listDbBytes + logBytes + userBytes);
    }

    public void ClearTemporaryData(SessionImageStore? sessionStore, AppLogger? logger)
    {
        sessionStore?.ClearSessionImages(keepProtected: false);
        logger?.ClearLogFile();

        lock (_indexLock)
        {
            SqliteConnection.ClearAllPools();
            try
            {
                if (File.Exists(_listIndexDbPath)) File.Delete(_listIndexDbPath);
                if (File.Exists(_listIndexDbPath + "-wal")) File.Delete(_listIndexDbPath + "-wal");
                if (File.Exists(_listIndexDbPath + "-shm")) File.Delete(_listIndexDbPath + "-shm");
            }
            catch { }
            InitListIndexSchema();
        }
    }

    private static long SafeFileLength(string path)
    {
        try { return File.Exists(path) ? new FileInfo(path).Length : 0L; }
        catch { return 0L; }
    }

    private static SqliteConnection Open(string dbPath)
    {
        var conn = new SqliteConnection($"Data Source={dbPath};Pooling=True;");
        conn.Open();
        return conn;
    }
}
