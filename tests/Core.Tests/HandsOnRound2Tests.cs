using System.Numerics;
using DragonbornsLedger.Core.Diagnostics;
using DragonbornsLedger.Core.Records;
using DragonbornsLedger.Core.Sources;
using DragonbornsLedger.Core.Storage;
using DragonbornsLedger.Core.Vfs;
using DragonbornsLedger.Render;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;

namespace DragonbornsLedger.Core.Tests;

public sealed class HandsOnRound2Tests : IDisposable
{
    private readonly string _tempRoot;

    public HandsOnRound2Tests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "dl-r2-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempRoot, recursive: true); } catch { }
    }

    [Fact]
    public void LinkedListDropChance_CombinesChildChanceNoneAndDeepNestingAndUnknownGlobal()
    {
        var gameDir = Path.Combine(_tempRoot, "NestedChanceGame");
        var dataDir = Path.Combine(gameDir, "Data");
        var appDir = Path.Combine(_tempRoot, "NestedChanceApp");
        Directory.CreateDirectory(dataDir);
        Directory.CreateDirectory(appDir);
        File.WriteAllText(Path.Combine(gameDir, "SkyrimSE.exe"), "");

        var mod = new SkyrimMod(ModKey.FromNameAndExtension("Skyrim.esm"), SkyrimRelease.SkyrimSE);

        var amulet = mod.Armors.AddNew("TestAmulet");
        amulet.Name = "Imperial Symbol";
        amulet.BodyTemplate = new BodyTemplate { ArmorType = ArmorType.Clothing, FirstPersonFlags = BipedObjectFlag.Amulet };

        var cuirass = mod.Armors.AddNew("TestCuirass");
        cuirass.Name = "Imperial Cuirass";
        cuirass.BodyTemplate = new BodyTemplate { ArmorType = ArmorType.HeavyArmor, FirstPersonFlags = BipedObjectFlag.Body };

        // 1) Child with 90% ChanceNone -> 10% drop chance (like LItemImperialSymbol10)
        var child10 = mod.LeveledItems.AddNew("ChildChance10");
        child10.ChanceNone = new Noggog.Percent(0.90);
        child10.Entries = [new LeveledItemEntry { Data = new LeveledItemEntryData { Level = 1, Count = 1, Reference = amulet.ToLink<IItemGetter>() } }];

        // 2) Deep 3-level nesting: parent (UseAll) -> mid (ChanceNone=50) -> leaf (ChanceNone=60) => 50% * 40% = 20%
        var leaf40 = mod.LeveledItems.AddNew("Leaf40");
        leaf40.ChanceNone = new Noggog.Percent(0.60);
        leaf40.Entries = [new LeveledItemEntry { Data = new LeveledItemEntryData { Level = 1, Count = 1, Reference = amulet.ToLink<IItemGetter>() } }];

        var mid50 = mod.LeveledItems.AddNew("Mid50");
        mid50.ChanceNone = new Noggog.Percent(0.50);
        mid50.Entries = [new LeveledItemEntry { Data = new LeveledItemEntryData { Level = 1, Count = 1, Reference = leaf40.ToLink<IItemGetter>() } }];

        // 3) Child with unresolved global ChanceNone -> unknown (null, never Always)
        var missingGlob = new FormKey(ModKey.FromNameAndExtension("Skyrim.esm"), 0x00FFF111);
        var childUnknown = mod.LeveledItems.AddNew("ChildUnknown");
        childUnknown.ChanceNone = new Noggog.Percent(0.0);
        childUnknown.Global.SetTo(missingGlob);
        childUnknown.Entries = [new LeveledItemEntry { Data = new LeveledItemEntryData { Level = 1, Count = 1, Reference = amulet.ToLink<IItemGetter>() } }];

        // Parent UseAll list containing all three + a direct gendered cuirass
        var parent = mod.LeveledItems.AddNew("ParentUseAll");
        parent.Flags = LeveledItem.Flag.UseAll;
        parent.Entries =
        [
            new LeveledItemEntry { Data = new LeveledItemEntryData { Level = 1, Count = 1, Reference = cuirass.ToLink<IItemGetter>() } },
            new LeveledItemEntry { Data = new LeveledItemEntryData { Level = 1, Count = 1, Reference = child10.ToLink<IItemGetter>() } },
            new LeveledItemEntry { Data = new LeveledItemEntryData { Level = 1, Count = 1, Reference = mid50.ToLink<IItemGetter>() } },
            new LeveledItemEntry { Data = new LeveledItemEntryData { Level = 1, Count = 1, Reference = childUnknown.ToLink<IItemGetter>() } }
        ];

        mod.WriteToBinary(Path.Combine(dataDir, "Skyrim.esm"));

        var cat = new SkyrimRecordCatalog(new VirtualFileIndex(new PlainSkyrimSource(gameDir)), appDir);
        var det = cat.BuildListDetail(parent.FormKey.ToString());
        Assert.NotNull(det);

        var lk10 = Assert.Single(det!.LinkedLists, l => l.EditorId == "ChildChance10");
        Assert.NotNull(lk10.DropChancePercent);
        Assert.InRange(lk10.DropChancePercent!.Value, 9.9, 10.1);
        Assert.False(lk10.HasGenderedArmor);

        var lkDeep = Assert.Single(det.LinkedLists, l => l.EditorId == "Mid50");
        Assert.NotNull(lkDeep.DropChancePercent);
        Assert.InRange(lkDeep.DropChancePercent!.Value, 19.9, 20.1);
        Assert.False(lkDeep.HasGenderedArmor);

        var lkUnk = Assert.Single(det.LinkedLists, l => l.EditorId == "ChildUnknown");
        Assert.Null(lkUnk.DropChancePercent);
        Assert.Null(lkUnk.TotalDropChancePercent);
    }

    [Fact]
    public void ComputeFramingVertexMask_ExcludesTinyStrayFarAwayPieceAndKeepsBootsPairAndNearbyClasp()
    {
        static void AddCube(List<Vector3> pos, List<int> tris, Vector3 center, float half)
        {
            var b = pos.Count;
            pos.Add(center + new Vector3(-half, -half, -half));
            pos.Add(center + new Vector3(half, -half, -half));
            pos.Add(center + new Vector3(half, half, -half));
            pos.Add(center + new Vector3(-half, half, -half));
            pos.Add(center + new Vector3(-half, -half, half));
            pos.Add(center + new Vector3(half, -half, half));
            pos.Add(center + new Vector3(half, half, half));
            pos.Add(center + new Vector3(-half, half, half));
            int[] cubeTris = [0, 1, 2, 0, 2, 3, 4, 5, 6, 4, 6, 7, 0, 1, 5, 0, 5, 4, 2, 3, 7, 2, 7, 6];
            foreach (var idx in cubeTris) tris.Add(b + idx);
        }

        // 1) Amulet (~16x16x16, diag ~27.7) + tiny stray ring (diag ~2.0) 52 units away -> exclude stray
        var p1 = new List<Vector3>();
        var t1 = new List<int>();
        AddCube(p1, t1, new Vector3(0, 0, 107), 8f);
        AddCube(p1, t1, new Vector3(31, 8, 65), 1f);
        var m1 = SoftwareArmorRenderer.ComputeFramingVertexMask(p1, t1);
        Assert.All(m1.Take(8), Assert.True);
        Assert.All(m1.Skip(8), Assert.False);

        // 2) Pair of boots separated by 25 units (equal size) -> keep BOTH boots
        var p2 = new List<Vector3>();
        var t2 = new List<int>();
        AddCube(p2, t2, new Vector3(-12.5f, 0, 10), 6f);
        AddCube(p2, t2, new Vector3(12.5f, 0, 10), 6f);
        var m2 = SoftwareArmorRenderer.ComputeFramingVertexMask(p2, t2);
        Assert.All(m2, Assert.True);

        // 3) Small clasp right next to pendant (dist < maxDiag) -> keep clasp
        var p3 = new List<Vector3>();
        var t3 = new List<int>();
        AddCube(p3, t3, new Vector3(0, 0, 107), 8f);
        AddCube(p3, t3, new Vector3(0, 0, 118), 1f);
        var m3 = SoftwareArmorRenderer.ComputeFramingVertexMask(p3, t3);
        Assert.All(m3, Assert.True);
    }

    [Fact]
    public void ExportFolderHelper_DefaultsToDocumentsRemembersLastExportAndIgnoresDeletedFolders()
    {
        var dbDir = Path.Combine(_tempRoot, "DbExport");
        var docsDir = Path.Combine(_tempRoot, "FakeDocs");
        var savedDir = Path.Combine(_tempRoot, "MyExports");
        Directory.CreateDirectory(docsDir);
        Directory.CreateDirectory(savedDir);

        var db = new AppDatabase(dbDir);
        Assert.Equal(docsDir, ExportFolderHelper.GetExportInitialDirectory(db, docsDir));

        ExportFolderHelper.RememberExportDirectory(db, Path.Combine(savedDir, "report.csv"));
        Assert.Equal(savedDir, ExportFolderHelper.GetExportInitialDirectory(db, docsDir));

        // Simulate a browsed source folder being stored independently (never alters lastExportDirectory)
        var mo2Dir = Path.Combine(_tempRoot, "MyMO2");
        Directory.CreateDirectory(mo2Dir);
        SavedSourcesStore.AddSavedSourceFolder(db, SourceKind.Mo2, mo2Dir);
        Assert.Equal(savedDir, ExportFolderHelper.GetExportInitialDirectory(db, docsDir));

        // Deleted saved directory falls back cleanly to Documents
        Directory.Delete(savedDir);
        Assert.Equal(docsDir, ExportFolderHelper.GetExportInitialDirectory(db, docsDir));
    }

    [Fact]
    public void SavedSourcesStore_PersistsAcrossRestartAndMigratesFromLegacyFolder()
    {
        var oldDir = Path.Combine(_tempRoot, "OldAppData");
        var newDir = Path.Combine(_tempRoot, "NewAppData");
        var mo2Dir = Path.Combine(_tempRoot, "ClankerMO2");
        var plainDir = Path.Combine(_tempRoot, "PlainSSE");
        Directory.CreateDirectory(mo2Dir);
        Directory.CreateDirectory(plainDir);

        // Store browsed sources in legacy DB, verify reload & deduplication
        var oldDb = new AppDatabase(oldDir);
        SavedSourcesStore.AddSavedSourceFolder(oldDb, SourceKind.Mo2, mo2Dir);
        SavedSourcesStore.AddSavedSourceFolder(oldDb, SourceKind.Mo2, mo2Dir + Path.DirectorySeparatorChar);
        SavedSourcesStore.AddSavedSourceFolder(oldDb, SourceKind.PlainSkyrim, plainDir);
        SavedSourcesStore.SetLastSourceId(oldDb, "mo2:test:default");

        // Reopen same DB -> sources persist
        var reloadedOld = new AppDatabase(oldDir);
        var loaded = SavedSourcesStore.LoadSavedSourceFolders(reloadedOld);
        Assert.Equal(2, loaded.Count);
        Assert.Equal("mo2:test:default", SavedSourcesStore.GetLastSourceId(reloadedOld));

        // Migrate legacy folder -> new app folder receives saved sources and lastSourceId
        Assert.True(LegacyDataMigrator.MigrateIfNeeded(newDir, oldDir));
        var newDb = new AppDatabase(newDir);
        var migrated = SavedSourcesStore.LoadSavedSourceFolders(newDb);
        Assert.Equal(2, migrated.Count);
        Assert.Contains(migrated, s => s.Kind == SourceKind.Mo2 && s.FolderPath.Equals(Path.GetFullPath(mo2Dir), StringComparison.OrdinalIgnoreCase));
        Assert.Contains(migrated, s => s.Kind == SourceKind.PlainSkyrim && s.FolderPath.Equals(Path.GetFullPath(plainDir), StringComparison.OrdinalIgnoreCase));
        Assert.Equal("mo2:test:default", SavedSourcesStore.GetLastSourceId(newDb));
    }

    [Fact]
    public void CsvReportExporter_IncludesListAndItemEditorIdColumns()
    {
        var gameDir = Path.Combine(_tempRoot, "CsvEdidGame");
        var dataDir = Path.Combine(gameDir, "Data");
        var appDir = Path.Combine(_tempRoot, "CsvEdidApp");
        Directory.CreateDirectory(dataDir);
        Directory.CreateDirectory(appDir);
        File.WriteAllText(Path.Combine(gameDir, "SkyrimSE.exe"), "");

        var mod = new SkyrimMod(ModKey.FromNameAndExtension("Skyrim.esm"), SkyrimRelease.SkyrimSE);
        var ring = mod.Armors.AddNew("TestGoldRingEdid");
        ring.Name = "Gold Ring";
        ring.BodyTemplate = new BodyTemplate { ArmorType = ArmorType.Clothing, FirstPersonFlags = BipedObjectFlag.Ring };

        var lvli = mod.LeveledItems.AddNew("TestRingListEdid");
        lvli.Entries = [new LeveledItemEntry { Data = new LeveledItemEntryData { Level = 1, Count = 1, Reference = ring.ToLink<IItemGetter>() } }];
        mod.WriteToBinary(Path.Combine(dataDir, "Skyrim.esm"));

        var cat = new SkyrimRecordCatalog(new VirtualFileIndex(new PlainSkyrimSource(gameDir)), appDir);
        var csvPath = Path.Combine(_tempRoot, "edid-report.csv");
        CsvReportExporter.ExportListsToCsv(csvPath, cat, cat.AllLists, new Dictionary<string, UserListEdit>());
        var csv = File.ReadAllText(csvPath);
        Assert.Contains("list editor id", csv);
        Assert.Contains("item editor id", csv);
        Assert.Contains("TestRingListEdid", csv);
        Assert.Contains("TestGoldRingEdid", csv);
    }
}
