using DragonbornsLedger.Core.Diagnostics;
using DragonbornsLedger.Core.Storage;

namespace DragonbornsLedger.Tests;

public sealed class SessionImageStoreTests : IDisposable
{
    private readonly string _tempRoot;

    public SessionImageStoreTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "llv_sess_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_tempRoot)) Directory.Delete(_tempRoot, recursive: true); } catch { }
    }

    [Fact]
    public void SessionImageStore_EvictsOldestUnprotectedAndProtectsOnScreen()
    {
        using var store = new SessionImageStore(_tempRoot, maxBytes: 50_000);
        var payload = new byte[20_000];
        Random.Shared.NextBytes(payload);

        // Protect keyA (on screen)
        store.SetProtectedKeys(["keyA"]);
        store.StoreViews("keyA", new Dictionary<string, byte[]> { ["front"] = payload });
        store.StoreViews("keyB", new Dictionary<string, byte[]> { ["front"] = payload });
        // Now total = 40 KB (under 50 KB)
        Assert.True(store.HasView("keyA", "front"));
        Assert.True(store.HasView("keyB", "front"));

        // Adding keyC pushes total to 60 KB -> must evict keyB (oldest unprotected), NEVER keyA!
        store.StoreViews("keyC", new Dictionary<string, byte[]> { ["front"] = payload });
        Assert.True(store.HasView("keyA", "front"));
        Assert.False(store.HasView("keyB", "front"));
        Assert.True(store.HasView("keyC", "front"));
        Assert.True(store.TotalBytes <= 50_000);
        Assert.Equal(1, store.EvictedCount);
    }

    [Fact]
    public void SessionImageStore_CleansDeadSiblingAndPreservesLiveInstanceAndDeletesOnDispose()
    {
        var root = Path.Combine(_tempRoot, "session-images");
        var deadDir = Path.Combine(root, "pid-dead-111");
        var liveDir = Path.Combine(root, "pid-live-222");
        Directory.CreateDirectory(deadDir);
        Directory.CreateDirectory(liveDir);
        File.WriteAllText(Path.Combine(deadDir, "session.lock"), "");
        File.WriteAllBytes(Path.Combine(deadDir, "stale.jpg"), [1, 2, 3]);
        using var liveLock = new FileStream(Path.Combine(liveDir, "session.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        File.WriteAllBytes(Path.Combine(liveDir, "alive.jpg"), [4, 5, 6]);

        string ownDir;
        using (var store = new SessionImageStore(_tempRoot))
        {
            ownDir = store.SessionDirectory;
            Assert.False(Directory.Exists(deadDir));
            Assert.True(Directory.Exists(liveDir));
            Assert.True(File.Exists(Path.Combine(liveDir, "alive.jpg")));
            store.StoreViews("item1", new Dictionary<string, byte[]> { ["front"] = [9, 8, 7] });
            Assert.True(Directory.Exists(ownDir));
        }

        // Clean close must delete its own session folder completely.
        Assert.False(Directory.Exists(ownDir));
        Assert.True(Directory.Exists(liveDir));
    }

    [Fact]
    public void AppDatabase_ClearTemporaryPreservesFavoritesAndCustomText_AndLogCapsAt5Mb()
    {
        var db = new AppDatabase(_tempRoot);
        var logger = new AppLogger();
        logger.AttachLogFile(db.LogFilePath, maxBytes: 4096);
        logger.Info("Should not write while troubleshooting log is off");
        Assert.False(File.Exists(db.LogFilePath));
        logger.FileLoggingEnabled = true;

        db.SaveUserEdit("000123:Skyrim.esm", "My Name", "My Description");
        db.SetFavorite("000123:Skyrim.esm", true);
        db.SetSetting("playerLevel", "25");

        using var store = new SessionImageStore(_tempRoot);
        store.StoreViews("abc", new Dictionary<string, byte[]> { ["front"] = new byte[10_000] });

        for (var i = 0; i < 200; i++)
        {
            logger.Info("Log line payload for size cap check 0123456789ABCDEF");
        }
        Assert.True(new FileInfo(db.LogFilePath).Length <= 4096);

        var exported = db.ExportUserEditsJson();
        db.ClearTemporaryData(store, logger);

        Assert.Equal(0, store.FileCount);
        Assert.Contains("000123:Skyrim.esm", db.LoadAllFavorites());
        Assert.Equal("My Name", db.LoadAllUserEdits()["000123:Skyrim.esm"].CustomName);
        Assert.Equal("25", db.GetSetting("playerLevel"));

        // Re-import into fresh DB
        var temp2 = Path.Combine(_tempRoot, "fresh");
        var db2 = new AppDatabase(temp2);
        Assert.Equal(2, db2.ImportUserEditsJson(exported));
        Assert.Contains("000123:Skyrim.esm", db2.LoadAllFavorites());
        Assert.Equal("My Description", db2.LoadAllUserEdits()["000123:Skyrim.esm"].CustomDescription);
    }

    [Fact]
    public void EditText_SurvivesRestartFullRebuildExportAndImport()
    {
        var dataDir = Path.Combine(_tempRoot, "persist");
        const string listKey = "000816:Skyrim.esm";

        // 1) Initial session: edit text, add favorite, build list-index.db
        var db1 = new AppDatabase(dataDir);
        db1.SaveUserEdit(listKey, "Boss Heavy Armor", "Worn by bandit camp leaders.");
        db1.SetFavorite(listKey, true);
        db1.SaveListIndex("plain:test", [new DragonbornsLedger.Core.Records.LeveledListSummary(
            listKey, "TestBossArmor", "Skyrim.esm", "Skyrim.esm", null,
            "Test Boss Armor", "", true, false, false, 1, 0, ["Iron Armor"])]);

        // 2) Simulated restart: fresh AppDatabase instance reads persisted state
        var db2 = new AppDatabase(dataDir);
        Assert.Equal("Boss Heavy Armor", db2.LoadAllUserEdits()[listKey].CustomName);
        Assert.Equal("Worn by bandit camp leaders.", db2.LoadAllUserEdits()[listKey].CustomDescription);
        Assert.Contains(listKey, db2.LoadAllFavorites());

        // 3) Full rebuild: delete list-index.db and clear temporary data
        using (var store = new SessionImageStore(dataDir))
        {
            db2.ClearTemporaryData(store, new AppLogger());
        }
        var db3 = new AppDatabase(dataDir);
        Assert.Equal("Boss Heavy Armor", db3.LoadAllUserEdits()[listKey].CustomName);
        Assert.Equal("Worn by bandit camp leaders.", db3.LoadAllUserEdits()[listKey].CustomDescription);
        Assert.Contains(listKey, db3.LoadAllFavorites());

        // 4) Export -> wipe user-edits.db -> Import into fresh DB
        var exportedJson = db3.ExportUserEditsJson();
        var freshDir = Path.Combine(_tempRoot, "persist-import");
        var dbFresh = new AppDatabase(freshDir);
        Assert.Empty(dbFresh.LoadAllUserEdits());
        Assert.Empty(dbFresh.LoadAllFavorites());

        var importedCount = dbFresh.ImportUserEditsJson(exportedJson);
        Assert.True(importedCount >= 2);
        Assert.Equal("Boss Heavy Armor", dbFresh.LoadAllUserEdits()[listKey].CustomName);
        Assert.Equal("Worn by bandit camp leaders.", dbFresh.LoadAllUserEdits()[listKey].CustomDescription);
        Assert.Contains(listKey, dbFresh.LoadAllFavorites());
    }

    [Fact]
    public void LegacyDataMigrator_CopiesSettingsEditsAndFavoritesWithoutDeletingOldFolderOrOverwriting()
    {
        var oldDir = Path.Combine(_tempRoot, "LeveledListViewer");
        var newDir = Path.Combine(_tempRoot, "DragonbornsLedger");
        const string listKey = "012345:Skyrim.esm";

        // Populate legacy folder with settings, alias, description, favorite, and user-texts.json
        var oldDb = new AppDatabase(oldDir);
        oldDb.SetSetting("firstStartCompleted", "true");
        oldDb.SetSetting("troubleshootingLogEnabled", "true");
        oldDb.SaveUserEdit(listKey, "Legacy Alias", "Legacy description.");
        oldDb.SetFavorite(listKey, true);
        var legacyJson = Path.Combine(oldDir, "user-texts.json");
        File.WriteAllText(legacyJson, "{\"version\":1,\"entries\":[]}");

        // First migration copies files and leaves the old folder completely intact
        Assert.True(LegacyDataMigrator.MigrateIfNeeded(newDir, oldDir));
        Assert.True(Directory.Exists(oldDir));
        Assert.True(File.Exists(Path.Combine(oldDir, "user-edits.db")));
        Assert.True(File.Exists(legacyJson));

        var newDb = new AppDatabase(newDir);
        Assert.Equal("true", newDb.GetSetting("firstStartCompleted"));
        Assert.Equal("true", newDb.GetSetting("troubleshootingLogEnabled"));
        Assert.Equal("Legacy Alias", newDb.LoadAllUserEdits()[listKey].CustomName);
        Assert.Equal("Legacy description.", newDb.LoadAllUserEdits()[listKey].CustomDescription);
        Assert.Contains(listKey, newDb.LoadAllFavorites());
        Assert.True(File.Exists(Path.Combine(newDir, "user-texts.json")));

        // Subsequent changes in new folder are never overwritten on later starts
        newDb.SaveUserEdit(listKey, "New Name", "New description.");
        Assert.False(LegacyDataMigrator.MigrateIfNeeded(newDir, oldDir));
        var newDb2 = new AppDatabase(newDir);
        Assert.Equal("New Name", newDb2.LoadAllUserEdits()[listKey].CustomName);
        Assert.Equal("Legacy Alias", oldDb.LoadAllUserEdits()[listKey].CustomName);
    }
}
