using DragonbornsLedger.Core.Diagnostics;
using DragonbornsLedger.Core.IO;
using DragonbornsLedger.Core.Sources;
using DragonbornsLedger.Core.Storage;

namespace DragonbornsLedger.Core.Tests;

public sealed class PortableDataFolderTests : IDisposable
{
    private readonly string _tempRoot;

    public PortableDataFolderTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "dl-portable-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempRoot, recursive: true); } catch { }
    }

    [Fact]
    public void ResolveStartupDataDirectory_UsesPortableDataFolderWhenWritable()
    {
        var exeDir = Path.Combine(_tempRoot, "MyTool");
        var localApp = Path.Combine(_tempRoot, "LocalApp");
        Directory.CreateDirectory(exeDir);

        var res = DataDirectoryResolver.ResolveStartupDataDirectory(exeDir, localApp);
        Assert.True(res.IsPortable);
        Assert.Null(res.FallbackReason);
        Assert.Equal(Path.GetFullPath(Path.Combine(exeDir, "data")), res.Path);
        Assert.True(Directory.Exists(res.Path));
    }

    [Fact]
    public void ResolveStartupDataDirectory_FallsBackToLocalAppDataWhenUnwritableOrProtected()
    {
        var exeDir = Path.Combine(_tempRoot, "ReadOnlyTool");
        var localApp = Path.Combine(_tempRoot, "LocalApp");
        Directory.CreateDirectory(exeDir);

        var unwritable = DataDirectoryResolver.ResolveStartupDataDirectory(exeDir, localApp, canWriteProbe: _ => false);
        Assert.False(unwritable.IsPortable);
        Assert.False(string.IsNullOrWhiteSpace(unwritable.FallbackReason));
        Assert.Equal(Path.GetFullPath(Path.Combine(localApp, "DragonbornsLedger")), unwritable.Path);

        var protectedRoot = Path.Combine(_tempRoot, "MO2", "mods");
        var insideMods = Path.Combine(protectedRoot, "MyMod");
        var protRes = DataDirectoryResolver.ResolveStartupDataDirectory(insideMods, localApp, [protectedRoot]);
        Assert.False(protRes.IsPortable);
        Assert.False(string.IsNullOrWhiteSpace(protRes.FallbackReason));
        Assert.Equal(Path.GetFullPath(Path.Combine(localApp, "DragonbornsLedger")), protRes.Path);
    }

    [Fact]
    public void Mo2Source_AllowsToolsSubfolderButProtectsModsOverwriteProfilesAndGame()
    {
        var mo2 = Path.Combine(_tempRoot, "MO2");
        var mods = Path.Combine(mo2, "mods");
        var overwrite = Path.Combine(mo2, "overwrite");
        var profiles = Path.Combine(mo2, "profiles");
        var defProfile = Path.Combine(profiles, "Default");
        var toolsData = Path.Combine(mo2, "tools", "DragonbornsLedger", "data");
        var game = Path.Combine(_tempRoot, "SkyrimSE");
        var gameData = Path.Combine(game, "Data");

        Directory.CreateDirectory(mods);
        Directory.CreateDirectory(overwrite);
        Directory.CreateDirectory(defProfile);
        Directory.CreateDirectory(toolsData);
        Directory.CreateDirectory(gameData);
        File.WriteAllText(Path.Combine(game, "SkyrimSE.exe"), "");
        File.WriteAllText(Path.Combine(mo2, "ModOrganizer.ini"), $"""
            [General]
            gamePath={game.Replace('\\', '/')}
            selected_profile=Default
            [Settings]
            mod_directory={mods.Replace('\\', '/')}
            overwrite_directory={overwrite.Replace('\\', '/')}
            profiles_directory={profiles.Replace('\\', '/')}
            """);

        var src = new Mo2Source(mo2, "Default");

        // MO2\tools\DragonbornsLedger\data MUST be allowed.
        StoragePathGuard.EnsureSafeStorageDirectory(toolsData, src.ProtectedFolders);
        Assert.False(StoragePathGuard.IsInsideProtectedFolder(toolsData, src.ProtectedFolders, out _));

        // mods, overwrite, profiles, and the whole game folder MUST be refused.
        Assert.Throws<InvalidOperationException>(() => StoragePathGuard.EnsureSafeStorageDirectory(Path.Combine(mods, "Tool", "data"), src.ProtectedFolders));
        Assert.Throws<InvalidOperationException>(() => StoragePathGuard.EnsureSafeStorageDirectory(Path.Combine(overwrite, "data"), src.ProtectedFolders));
        Assert.Throws<InvalidOperationException>(() => StoragePathGuard.EnsureSafeStorageDirectory(Path.Combine(profiles, "Default", "data"), src.ProtectedFolders));
        Assert.Throws<InvalidOperationException>(() => StoragePathGuard.EnsureSafeStorageDirectory(Path.Combine(game, "Tool", "data"), src.ProtectedFolders));
    }

    [Fact]
    public void MigrateToPortableIfNeeded_PrefersCurrentAppDataThenLegacyAndNeverOverwritesOrDeletes()
    {
        var localApp = Path.Combine(_tempRoot, "LocalApp");
        var currApp = Path.Combine(localApp, "DragonbornsLedger");
        var oldApp = Path.Combine(localApp, "LeveledListViewer");
        var portable = Path.Combine(_tempRoot, "Portable", "data");
        Directory.CreateDirectory(currApp);
        Directory.CreateDirectory(oldApp);

        var dbCurr = new AppDatabase(currApp);
        dbCurr.SaveUserEdit("00000001:Skyrim.esm", "FromCurrent", "");
        var dbOld = new AppDatabase(oldApp);
        dbOld.SaveUserEdit("00000001:Skyrim.esm", "FromLegacy", "");

        // 1) Prefers %LOCALAPPDATA%\DragonbornsLedger over %LOCALAPPDATA%\LeveledListViewer
        Assert.True(LegacyDataMigrator.MigrateToPortableIfNeeded(portable, localApp));
        var migrated = new AppDatabase(portable);
        Assert.Equal("FromCurrent", migrated.LoadAllUserEdits()["00000001:Skyrim.esm"].CustomName);

        // Old copies are never deleted or modified.
        Assert.True(File.Exists(Path.Combine(currApp, "user-edits.db")));
        Assert.True(File.Exists(Path.Combine(oldApp, "user-edits.db")));

        // 2) Existing data\user-edits.db is never overwritten.
        migrated.SaveUserEdit("00000001:Skyrim.esm", "KeepMe", "");
        Assert.False(LegacyDataMigrator.MigrateToPortableIfNeeded(portable, localApp));
        Assert.Equal("KeepMe", new AppDatabase(portable).LoadAllUserEdits()["00000001:Skyrim.esm"].CustomName);

        // 3) When %LOCALAPPDATA%\DragonbornsLedger does not exist, falls back to %LOCALAPPDATA%\LeveledListViewer.
        var localApp2 = Path.Combine(_tempRoot, "LocalApp2");
        var oldApp2 = Path.Combine(localApp2, "LeveledListViewer");
        var portable2 = Path.Combine(_tempRoot, "Portable2", "data");
        new AppDatabase(oldApp2).SaveUserEdit("00000002:Skyrim.esm", "OnlyLegacy", "");

        Assert.True(LegacyDataMigrator.MigrateToPortableIfNeeded(portable2, localApp2));
        Assert.Equal("OnlyLegacy", new AppDatabase(portable2).LoadAllUserEdits()["00000002:Skyrim.esm"].CustomName);
    }

    [Fact]
    public void AnonymizeText_HidesPortablePathsOnAnyDrive()
    {
        var input = @"Saving log to X:\CustomTools\DragonbornsLedger\data\app.log and Y:\Games\MO2\tools\DragonbornsLedger\data\user-edits.db";
        var anon = AppLogger.AnonymizeText(input);
        Assert.DoesNotContain(@"X:\CustomTools", anon, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(@"Y:\Games", anon, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("<PATH>", anon);
    }
}
