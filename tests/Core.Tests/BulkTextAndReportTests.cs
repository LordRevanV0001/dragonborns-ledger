using System.Text;
using DragonbornsLedger.Core.Diagnostics;
using DragonbornsLedger.Core.Records;
using DragonbornsLedger.Core.Sources;
using DragonbornsLedger.Core.Storage;
using DragonbornsLedger.Core.Vfs;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;

namespace DragonbornsLedger.Tests;

public sealed class BulkTextAndReportTests : IDisposable
{
    private readonly string _tempRoot;

    public BulkTextAndReportTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "llv_bulk_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_tempRoot)) Directory.Delete(_tempRoot, recursive: true); } catch { }
    }

    [Fact]
    public void BulkUserTextService_CsvExportHasBom_PreviewCountsAndPreservesEmptyCellsAndBacksUp()
    {
        var dataDir = Path.Combine(_tempRoot, "data");
        var db = new AppDatabase(dataDir);
        var svc = new BulkUserTextService(db);

        var lists = new[]
        {
            new LeveledListSummary("000100:Skyrim.esm", "BanditBossList", "Skyrim.esm", "Skyrim.esm", null,
                "Bandit Boss List", "", true, false, false, 2, 0, ["Iron Cuirass"]),
            new LeveledListSummary("000200:Skyrim.esm", "GuardArmorList", "Skyrim.esm", "Skyrim.esm", null,
                "Guard Armor List", "", true, false, false, 1, 0, ["Guard Armor"])
        };

        db.SaveUserEdit("000100:Skyrim.esm", "Chief Armor", "Worn by bandit chiefs.");

        // 1) Export CSV and check UTF-8 BOM for Excel
        var csvPath = Path.Combine(_tempRoot, "texts.csv");
        svc.ExportCsv(csvPath, lists);
        var bytes = File.ReadAllBytes(csvPath);
        Assert.True(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF);

        // 2) Import CSV with:
        //    - row 1: empty alias (MUST preserve "Chief Armor"), new description ("Updated, with comma")
        //    - row 2: new alias ("Town Guard")
        //    - row 3: unknown list
        //    - row 4: broken row (no identifiers)
        var importCsv = string.Join("\r\n", [
            "plugin,FormID,editor ID,original name,alias,description",
            "Skyrim.esm,000100,BanditBossList,Bandit Boss List,,\"Updated, with comma\"",
            "Skyrim.esm,000200,GuardArmorList,Guard Armor List,Town Guard,",
            "Missing.esp,000999,NoSuchList,Missing,Nope,Nope",
            ",,,,,",
            "Skyrim.esm,bad"
        ]);

        var preview = svc.PreviewCsvImport(importCsv, lists);
        Assert.Equal(2, preview.ChangedRows);
        Assert.Equal(1, preview.UnknownRows);
        Assert.Equal(1, preview.BrokenRows);

        var backupPath = svc.ApplyCsvImport(preview);
        Assert.True(File.Exists(backupPath));

        var after = db.LoadAllUserEdits();
        Assert.Equal("Chief Armor", after["000100:Skyrim.esm"].CustomName);
        Assert.Equal("Updated, with comma", after["000100:Skyrim.esm"].CustomDescription);
        Assert.Equal("Town Guard", after["000200:Skyrim.esm"].CustomName);
    }

    [Fact]
    public void BulkUserTextService_EditableJsonRoundTripAndReload()
    {
        var dataDir = Path.Combine(_tempRoot, "json-data");
        var db = new AppDatabase(dataDir);
        var svc = new BulkUserTextService(db);

        var lists = new[]
        {
            new LeveledListSummary("000100:Skyrim.esm", "BanditList", "Skyrim.esm", "Skyrim.esm", null,
                "Bandit List", "", true, false, false, 1, 0, ["Iron Armor"])
        };

        var jsonPath = svc.EnsureEditableJsonFile(lists);
        Assert.True(File.Exists(jsonPath));

        var edited = File.ReadAllText(jsonPath, Encoding.UTF8)
            .Replace("\"alias\": \"\"", "\"alias\": \"Raider Gear\"")
            .Replace("\"description\": \"\"", "\"description\": \"Loot from raiders.\"");
        File.WriteAllText(jsonPath, edited, Encoding.UTF8);

        var res = svc.ReloadEditableJson(lists);
        Assert.Equal(1, res.LoadedCount);
        Assert.Equal(1, res.ChangedCount);
        Assert.True(File.Exists(res.BackupPath));

        var saved = db.LoadAllUserEdits()["000100:Skyrim.esm"];
        Assert.Equal("Raider Gear", saved.CustomName);
        Assert.Equal("Loot from raiders.", saved.CustomDescription);
    }

    [Fact]
    public void CsvReportExporter_WritesReadableRowsWithoutPersonalPathsAndSupportsCancel()
    {
        var gameDir = Path.Combine(_tempRoot, "Game");
        var dataDir = Path.Combine(gameDir, "Data");
        var appDir = Path.Combine(_tempRoot, "App");
        Directory.CreateDirectory(dataDir);
        Directory.CreateDirectory(appDir);
        File.WriteAllText(Path.Combine(gameDir, "SkyrimSE.exe"), "");

        var mod = new SkyrimMod(ModKey.FromNameAndExtension("Skyrim.esm"), SkyrimRelease.SkyrimSE);
        var cuirass = mod.Armors.AddNew("TestBody");
        cuirass.Name = "Iron Cuirass";
        cuirass.ArmorRating = 25f;
        cuirass.Weight = 30f;
        cuirass.Value = 125;
        cuirass.BodyTemplate = new BodyTemplate { ArmorType = ArmorType.HeavyArmor, FirstPersonFlags = BipedObjectFlag.Body };

        var list = mod.LeveledItems.AddNew("TestReportList");
        list.Entries = [new LeveledItemEntry { Data = new LeveledItemEntryData { Level = 1, Count = 1, Reference = cuirass.ToLink<IItemGetter>() } }];
        mod.WriteToBinary(Path.Combine(dataDir, "Skyrim.esm"));

        var cat = new SkyrimRecordCatalog(new VirtualFileIndex(new PlainSkyrimSource(gameDir)), appDir);
        var edits = new Dictionary<string, UserListEdit>(StringComparer.OrdinalIgnoreCase)
        {
            [list.FormKey.ToString()] = new(list.FormKey.ToString(), "My Iron List", "Custom desc", "2026-01-01T00:00:00Z")
        };

        var outCsv = Path.Combine(_tempRoot, "report.csv");
        var count = CsvReportExporter.ExportListsToCsv(outCsv, cat, cat.ArmorLists, edits);
        Assert.Equal(1, count);

        var rawBytes = File.ReadAllBytes(outCsv);
        Assert.True(rawBytes[0] == 0xEF && rawBytes[1] == 0xBB && rawBytes[2] == 0xBF);
        var text = Encoding.UTF8.GetString(rawBytes);
        Assert.Contains("list alias,list name,list editor id,plugin,item,item editor id,item type,chance,times listed,level range,slot,armor rating,damage,speed,reach,stagger,critical damage,handedness,weight,value,enchantment,enchantment charge,ammo count", text);
        Assert.Contains("My Iron List,TestReportList,TestReportList,Skyrim.esm,Iron Cuirass,TestBody,Armor,100%,1,All levels,Body,25,,,,,,,30,125,No,,", text);
        Assert.DoesNotContain("(linked list)", text);
        Assert.DoesNotContain(Environment.UserName, text, StringComparison.OrdinalIgnoreCase);

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.Throws<OperationCanceledException>(() =>
            CsvReportExporter.ExportListsToCsv(Path.Combine(_tempRoot, "cancel.csv"), cat, cat.ArmorLists, edits, cancellationToken: cts.Token));
    }

    [Fact]
    public void CsvReportExporter_ExpandsNestedPickOneFullSetsWithoutDuplicates()
    {
        var gameDir = Path.Combine(_tempRoot, "NestedReportGame");
        var dataDir = Path.Combine(gameDir, "Data");
        var appDir = Path.Combine(_tempRoot, "NestedReportApp");
        Directory.CreateDirectory(dataDir);
        Directory.CreateDirectory(appDir);
        File.WriteAllText(Path.Combine(gameDir, "SkyrimSE.exe"), "");

        var mod = new SkyrimMod(ModKey.FromNameAndExtension("Skyrim.esm"), SkyrimRelease.SkyrimSE);
        Armor AddPiece(string edid, string name, BipedObjectFlag slot)
        {
            var a = mod.Armors.AddNew(edid);
            a.Name = name;
            a.BodyTemplate = new BodyTemplate { ArmorType = ArmorType.HeavyArmor, FirstPersonFlags = slot };
            return a;
        }

        var dBody = AddPiece("DBody", "Dwarven Cuirass", BipedObjectFlag.Body);
        var dHelm = AddPiece("DHelm", "Dwarven Helmet", BipedObjectFlag.Head);
        var wBody = AddPiece("WBody", "Dwemer Cuirass", BipedObjectFlag.Body);
        var wHelm = AddPiece("WHelm", "Dwemer Helmet", BipedObjectFlag.Head);

        var set1 = mod.LeveledItems.AddNew("SetDwarven");
        set1.Flags = LeveledItem.Flag.UseAll;
        set1.Entries = [
            new LeveledItemEntry { Data = new LeveledItemEntryData { Level = 1, Count = 1, Reference = dBody.ToLink<IItemGetter>() } },
            new LeveledItemEntry { Data = new LeveledItemEntryData { Level = 1, Count = 1, Reference = dHelm.ToLink<IItemGetter>() } }
        ];

        var set2 = mod.LeveledItems.AddNew("SetDwemer");
        set2.Flags = LeveledItem.Flag.UseAll;
        set2.Entries = [
            new LeveledItemEntry { Data = new LeveledItemEntryData { Level = 1, Count = 1, Reference = wBody.ToLink<IItemGetter>() } },
            new LeveledItemEntry { Data = new LeveledItemEntryData { Level = 1, Count = 1, Reference = wHelm.ToLink<IItemGetter>() } }
        ];

        var parent = mod.LeveledItems.AddNew("BossDwarvenAll");
        parent.Entries = [
            new LeveledItemEntry { Data = new LeveledItemEntryData { Level = 1, Count = 1, Reference = set1.ToLink<IItemGetter>() } },
            new LeveledItemEntry { Data = new LeveledItemEntryData { Level = 1, Count = 1, Reference = set1.ToLink<IItemGetter>() } },
            new LeveledItemEntry { Data = new LeveledItemEntryData { Level = 1, Count = 1, Reference = set2.ToLink<IItemGetter>() } }
        ];

        mod.WriteToBinary(Path.Combine(dataDir, "Skyrim.esm"));
        var cat = new SkyrimRecordCatalog(new VirtualFileIndex(new PlainSkyrimSource(gameDir)), appDir);
        var parentSummary = cat.FindListByEditorId("BossDwarvenAll")!;
        var outCsv = Path.Combine(_tempRoot, "nested-report.csv");
        var written = CsvReportExporter.ExportListsToCsv(outCsv, cat, [parentSummary], new Dictionary<string, UserListEdit>());

        var text = Encoding.UTF8.GetString(File.ReadAllBytes(outCsv));
        Assert.Equal(4, written);
        Assert.DoesNotContain("(linked list)", text);
        Assert.Contains(",Dwarven Cuirass,DBody,Armor,67%,", text);
        Assert.Contains(",Dwarven Helmet,DHelm,Armor,67%,", text);
        Assert.Contains(",Dwemer Cuirass,WBody,Armor,33%,", text);
        Assert.Contains(",Dwemer Helmet,WHelm,Armor,33%,", text);
    }
}
