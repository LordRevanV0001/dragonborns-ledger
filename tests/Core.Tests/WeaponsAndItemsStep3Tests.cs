using System.Text;
using DragonbornsLedger.Core.Diagnostics;
using DragonbornsLedger.Core.Records;
using DragonbornsLedger.Core.Sources;
using DragonbornsLedger.Core.Storage;
using DragonbornsLedger.Core.Vfs;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;

namespace DragonbornsLedger.Core.Tests;

public class WeaponsAndItemsStep3Tests
{
    [Fact]
    public void UnifiedCatalog_ClassifiesKeywordsMixedListsReverseLookupAndCsvColumns()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "llv_step3_tests_" + Guid.NewGuid().ToString("N"));
        var gameDir = Path.Combine(tempRoot, "game");
        var dataDir = Path.Combine(gameDir, "Data");
        var mo2Dir = Path.Combine(tempRoot, "mo2");
        var profDir = Path.Combine(mo2Dir, "profiles", "Default");
        var appData = Path.Combine(tempRoot, "appdata");
        Directory.CreateDirectory(dataDir);
        Directory.CreateDirectory(profDir);
        Directory.CreateDirectory(appData);

        try
        {
            var modKey = ModKey.FromNameAndExtension("Step3Test.esp");
            var mod = new SkyrimMod(modKey, SkyrimRelease.SkyrimSE);

            // Keywords
            var kwCirclet = mod.Keywords.AddNew("ClothingCirclet");
            var kwNecklace = mod.Keywords.AddNew("ClothingNecklace");
            var kwHelmet = mod.Keywords.AddNew("ArmorHelmet");

            // 1) Pure circlet (keyword ClothingCirclet + slot 42)
            var circlet = mod.Armors.AddNew("TestGoldCirclet");
            circlet.Name = "Gold Circlet";
            circlet.BodyTemplate = new BodyTemplate { ArmorType = ArmorType.Clothing, FirstPersonFlags = BipedObjectFlag.Circlet };
            circlet.Keywords = new Noggog.ExtendedList<IFormLinkGetter<IKeywordGetter>> { kwCirclet.ToLink() };

            // 2) Hat carrying ClothingCirclet keyword by modder mistake -> MUST classify as Clothing!
            var hat = mod.Armors.AddNew("TestBardHat");
            hat.Name = "Bard Wanderer Hat";
            hat.BodyTemplate = new BodyTemplate { ArmorType = ArmorType.Clothing, FirstPersonFlags = BipedObjectFlag.Circlet };
            hat.Keywords = new Noggog.ExtendedList<IFormLinkGetter<IKeywordGetter>> { kwCirclet.ToLink() };

            // 3) Cloak carrying ClothingNecklace keyword -> MUST classify as Clothing!
            var cloak = mod.Armors.AddNew("TestFurCloak");
            cloak.Name = "Traveler Cloak";
            cloak.BodyTemplate = new BodyTemplate { ArmorType = ArmorType.Clothing, FirstPersonFlags = BipedObjectFlag.Amulet };
            cloak.Keywords = new Noggog.ExtendedList<IFormLinkGetter<IKeywordGetter>> { kwNecklace.ToLink() };

            // 4) Heavy helmet with Circlet slot + ArmorHelmet keyword -> HeavyArmor!
            var helm = mod.Armors.AddNew("TestSteelHelm");
            helm.Name = "Steel Helmet";
            helm.BodyTemplate = new BodyTemplate { ArmorType = ArmorType.HeavyArmor, FirstPersonFlags = BipedObjectFlag.Head | BipedObjectFlag.Circlet };
            helm.Keywords = new Noggog.ExtendedList<IFormLinkGetter<IKeywordGetter>> { kwHelmet.ToLink() };
            helm.ArmorRating = 20;

            var cuirass = mod.Armors.AddNew("TestSteelCuirass");
            cuirass.Name = "Steel Cuirass";
            cuirass.BodyTemplate = new BodyTemplate { ArmorType = ArmorType.HeavyArmor, FirstPersonFlags = BipedObjectFlag.Body };
            cuirass.ArmorRating = 45;

            // Weapon & Ammo
            var sword = mod.Weapons.AddNew("TestIronSword");
            sword.Name = "Test Iron Sword";
            sword.Data = new WeaponData { AnimationType = WeaponAnimationType.OneHandSword, Speed = 1.0f, Reach = 1.0f, Stagger = 0.85f };
            sword.BasicStats = new WeaponBasicStats { Damage = 14, Weight = 9f, Value = 45 };
            sword.Critical = new CriticalData { Damage = 7 };

            var arrow = mod.Ammunitions.AddNew("TestIronArrow");
            arrow.Name = "Test Iron Arrow";
            arrow.Damage = 8;
            arrow.Weight = 0f;
            arrow.Value = 1;

            // Mixed UseAll list containing full armor pieces + weapon + ammo
            var mixed = mod.LeveledItems.AddNew("TestMixedUseAll");
            mixed.Flags = LeveledItem.Flag.UseAll;
            mixed.Entries = new Noggog.ExtendedList<LeveledItemEntry>
            {
                new() { Data = new LeveledItemEntryData { Level = 1, Count = 1, Reference = helm.ToLink() } },
                new() { Data = new LeveledItemEntryData { Level = 1, Count = 1, Reference = cuirass.ToLink() } },
                new() { Data = new LeveledItemEntryData { Level = 1, Count = 1, Reference = sword.ToLink() } },
                new() { Data = new LeveledItemEntryData { Level = 1, Count = 12, Reference = arrow.ToLink() } }
            };

            // Weapon-only list
            var weapOnly = mod.LeveledItems.AddNew("TestWeaponOnly");
            weapOnly.Entries = new Noggog.ExtendedList<LeveledItemEntry>
            {
                new() { Data = new LeveledItemEntryData { Level = 1, Count = 1, Reference = sword.ToLink() } }
            };

            mod.WriteToBinary(Path.Combine(dataDir, modKey.FileName));
            File.WriteAllText(Path.Combine(mo2Dir, "ModOrganizer.ini"), $"[General]\ngamePath={gameDir.Replace("\\", "/")}\nselected_profile=@ByteArray(Default)\n");
            File.WriteAllText(Path.Combine(profDir, "loadorder.txt"), $"{modKey.FileName}\n");
            File.WriteAllText(Path.Combine(profDir, "plugins.txt"), $"*{modKey.FileName}\n");

            var src = new Mo2Source(mo2Dir, "Default");
            var vfs = new VirtualFileIndex(src);
            var cat = new SkyrimRecordCatalog(vfs, appData);

            // 1) Keyword-first browse classification
            Assert.Equal(ItemBrowseCategory.Circlet, cat.ClassifyArmorBrowseCategory(circlet.FormKey));
            Assert.Equal(ItemBrowseCategory.Clothing, cat.ClassifyArmorBrowseCategory(hat.FormKey));
            Assert.Equal(ItemBrowseCategory.Clothing, cat.ClassifyArmorBrowseCategory(cloak.FormKey));
            Assert.Equal(ItemBrowseCategory.HeavyArmor, cat.ClassifyArmorBrowseCategory(helm.FormKey));

            // 2) Unified AllLists has both mixed and weapon-only lists
            Assert.Contains(cat.AllLists, l => l.EditorId == "TestMixedUseAll" && l.HasArmor && l.HasWeapon && l.HasAmmo);
            Assert.Contains(cat.AllLists, l => l.EditorId == "TestWeaponOnly" && !l.HasArmor && l.HasWeapon);

            // 3) Mixed UseAll detail keeps armor pieces AND shows weapon + ammo beside them
            var mixedSum = cat.FindListByEditorId("TestMixedUseAll")!;
            var detail = cat.BuildListDetail(mixedSum.FormKeyString)!;
            Assert.Contains(detail.Cards, c => c.Kind == CardKind.Weapon && c.Name == "Test Iron Sword" && Math.Abs(c.Damage - 14f) < 0.01f);
            Assert.Contains(detail.Cards, c => c.Kind == CardKind.Ammo && c.Name == "Test Iron Arrow" && c.MaxItemCount == 12);
            Assert.Contains(detail.Cards, c => c.Kind == CardKind.SinglePiece && c.Name == "Steel Cuirass");

            // 4) Reverse lookup finds both lists containing Test Iron Sword
            var containers = cat.GetContainingLists(sword.FormKey.ToString());
            Assert.Equal(2, containers.Count);
            Assert.Contains(containers, c => c.EditorId == "TestMixedUseAll");
            Assert.Contains(containers, c => c.EditorId == "TestWeaponOnly");

            // 5) CSV report includes weapon and ammo columns and rows
            var csvPath = Path.Combine(tempRoot, "mixed-report.csv");
            var rowCount = CsvReportExporter.ExportListsToCsv(csvPath, cat, [mixedSum], new Dictionary<string, UserListEdit>());
            Assert.True(rowCount >= 4);
            var csv = File.ReadAllText(csvPath, Encoding.UTF8);
            Assert.Contains("item type", csv);
            Assert.Contains("critical damage", csv);
            Assert.Contains("handedness", csv);
            Assert.Contains("ammo count", csv);
            Assert.Contains("Test Iron Sword", csv);
            Assert.Contains("Sword", csv);
            Assert.Contains("Test Iron Arrow", csv);
            Assert.Contains("12", csv);

            // 6) Single-item CSV export
            var itemsCsvPath = Path.Combine(tempRoot, "items-report.csv");
            var singleCount = CsvReportExporter.ExportSingleItemsToCsv(itemsCsvPath, cat.AllSingleItems, new Dictionary<string, UserListEdit>());
            Assert.Equal(cat.AllSingleItems.Count, singleCount);
            var itemsCsv = File.ReadAllText(itemsCsvPath, Encoding.UTF8);
            Assert.Contains("containing lists", itemsCsv);
            Assert.Contains("Gold Circlet", itemsCsv);
        }
        finally
        {
            try { Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }

    [Fact]
    public void UseAllFullSetList_PreservesNestedWeaponSublistAndCountsMiscAccurately()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "llv_useall_nested_" + Guid.NewGuid().ToString("N"));
        var gameDir = Path.Combine(tempRoot, "game");
        var dataDir = Path.Combine(gameDir, "Data");
        var mo2Dir = Path.Combine(tempRoot, "mo2");
        var profDir = Path.Combine(mo2Dir, "profiles", "Default");
        var appData = Path.Combine(tempRoot, "appdata");
        Directory.CreateDirectory(dataDir);
        Directory.CreateDirectory(profDir);
        Directory.CreateDirectory(appData);

        try
        {
            var modKey = ModKey.FromNameAndExtension("NestedMixedTest.esp");
            var mod = new SkyrimMod(modKey, SkyrimRelease.SkyrimSE);

            var helm = mod.Armors.AddNew("BossHelm");
            helm.Name = "Boss Helm";
            helm.BodyTemplate = new BodyTemplate { ArmorType = ArmorType.LightArmor, FirstPersonFlags = BipedObjectFlag.Head };
            helm.ArmorRating = 15;

            var robes = mod.Armors.AddNew("BossRobes");
            robes.Name = "Boss Robes";
            robes.BodyTemplate = new BodyTemplate { ArmorType = ArmorType.Clothing, FirstPersonFlags = BipedObjectFlag.Body };

            var bossSword = mod.Weapons.AddNew("BossSword");
            bossSword.Name = "Boss Sword";
            bossSword.Data = new WeaponData { AnimationType = WeaponAnimationType.OneHandSword, Speed = 1.0f, Reach = 1.0f, Stagger = 0.8f };
            bossSword.BasicStats = new WeaponBasicStats { Damage = 18, Weight = 10f, Value = 500 };

            var swordSublist = mod.LeveledItems.AddNew("BossSwordReward");
            swordSublist.Entries = new Noggog.ExtendedList<LeveledItemEntry>
            {
                new() { Data = new LeveledItemEntryData { Level = 1, Count = 1, Reference = bossSword.ToLink() } }
            };

            var trophy = mod.MiscItems.AddNew("BossTrophy");
            trophy.Name = "Boss Trophy";

            // UseAll full-set list with unique armor slots + nested weapon sublist + misc item
            var bossDrop = mod.LeveledItems.AddNew("BossDeathDrop");
            bossDrop.Flags = LeveledItem.Flag.UseAll;
            bossDrop.Entries = new Noggog.ExtendedList<LeveledItemEntry>
            {
                new() { Data = new LeveledItemEntryData { Level = 1, Count = 1, Reference = helm.ToLink() } },
                new() { Data = new LeveledItemEntryData { Level = 1, Count = 1, Reference = robes.ToLink() } },
                new() { Data = new LeveledItemEntryData { Level = 1, Count = 1, Reference = swordSublist.ToLink() } },
                new() { Data = new LeveledItemEntryData { Level = 1, Count = 1, Reference = trophy.ToLink() } }
            };

            mod.WriteToBinary(Path.Combine(dataDir, modKey.FileName));
            File.WriteAllText(Path.Combine(mo2Dir, "ModOrganizer.ini"), $"[General]\ngamePath={gameDir.Replace("\\", "/")}\nselected_profile=@ByteArray(Default)\n");
            File.WriteAllText(Path.Combine(profDir, "loadorder.txt"), $"{modKey.FileName}\n");
            File.WriteAllText(Path.Combine(profDir, "plugins.txt"), $"*{modKey.FileName}\n");

            var cat = new SkyrimRecordCatalog(new VirtualFileIndex(new Mo2Source(mo2Dir, "Default")), appData);
            var sum = cat.FindListByEditorId("BossDeathDrop")!;
            Assert.True(sum.IsFullSetList);
            Assert.True(sum.HasArmor && sum.HasWeapon);

            var detail = cat.BuildListDetail(sum.FormKeyString)!;
            Assert.Equal(2, detail.Cards.Count);
            Assert.Contains(detail.Cards, c => c.Name == "Boss Helm");
            Assert.Contains(detail.Cards, c => c.Name == "Boss Robes");
            Assert.Single(detail.LinkedLists);
            Assert.Equal("BossSwordReward", detail.LinkedLists[0].EditorId);
            Assert.Equal(1, detail.LinkedLists[0].WeaponCount);
            Assert.Equal(1, detail.HiddenNonArmorEntryCount);
            Assert.Contains("misc", detail.HiddenNonArmorNote ?? string.Empty, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            try { Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }

    [Fact]
    public void ClassifyArmorBrowseCategory_UsesWholeWordMatchingAndStructuralGuards()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "llv_wholeword_" + Guid.NewGuid().ToString("N"));
        var gameDir = Path.Combine(tempRoot, "game");
        var dataDir = Path.Combine(gameDir, "Data");
        var mo2Dir = Path.Combine(tempRoot, "mo2");
        var profDir = Path.Combine(mo2Dir, "profiles", "Default");
        var appData = Path.Combine(tempRoot, "appdata");
        Directory.CreateDirectory(dataDir);
        Directory.CreateDirectory(profDir);
        Directory.CreateDirectory(appData);

        try
        {
            var modKey = ModKey.FromNameAndExtension("WholeWordTest.esp");
            var mod = new SkyrimMod(modKey, SkyrimRelease.SkyrimSE);

            var kwCirclet = mod.Keywords.AddNew("ClothingCirclet");
            var kwNecklace = mod.Keywords.AddNew("ClothingNecklace");
            var kwRing = mod.Keywords.AddNew("ClothingRing");
            var kwHelmet = mod.Keywords.AddNew("ArmorHelmet");
            var kwCuirass = mod.Keywords.AddNew("ArmorCuirass");

            // "Chatelaine" contains substring "hat" -> must STAY Circlet!
            var chatelaine = mod.Armors.AddNew("TestChatelaine");
            chatelaine.Name = "Silver Chatelaine";
            chatelaine.BodyTemplate = new BodyTemplate { ArmorType = ArmorType.Clothing, FirstPersonFlags = BipedObjectFlag.Circlet };
            chatelaine.Keywords = new Noggog.ExtendedList<IFormLinkGetter<IKeywordGetter>> { kwCirclet.ToLink() };

            // "Captain's" contains substring "cap" -> must STAY Circlet / Ring / Necklace!
            var capCirclet = mod.Armors.AddNew("TestCaptainCirclet");
            capCirclet.Name = "Captain's Diadem";
            capCirclet.BodyTemplate = new BodyTemplate { ArmorType = ArmorType.Clothing, FirstPersonFlags = BipedObjectFlag.Circlet };
            capCirclet.Keywords = new Noggog.ExtendedList<IFormLinkGetter<IKeywordGetter>> { kwCirclet.ToLink() };

            var capRing = mod.Armors.AddNew("TestCaptainRing");
            capRing.Name = "Captain's Ring";
            capRing.BodyTemplate = new BodyTemplate { ArmorType = ArmorType.Clothing, FirstPersonFlags = BipedObjectFlag.Ring };
            capRing.Keywords = new Noggog.ExtendedList<IFormLinkGetter<IKeywordGetter>> { kwRing.ToLink() };

            // False positives from audit must NOT be jewelry
            var headBandage = mod.Armors.AddNew("TestHeadBandage");
            headBandage.Name = "Head Bandage";
            headBandage.BodyTemplate = new BodyTemplate { ArmorType = ArmorType.Clothing, FirstPersonFlags = BipedObjectFlag.Circlet };
            headBandage.Keywords = new Noggog.ExtendedList<IFormLinkGetter<IKeywordGetter>> { kwCirclet.ToLink() };

            var furCollar = mod.Armors.AddNew("TestBrownFurCollar");
            furCollar.Name = "Brown Fur Collar";
            furCollar.BodyTemplate = new BodyTemplate { ArmorType = ArmorType.Clothing, FirstPersonFlags = BipedObjectFlag.Amulet };
            furCollar.Keywords = new Noggog.ExtendedList<IFormLinkGetter<IKeywordGetter>> { kwNecklace.ToLink() };

            var maskOnAmulet = mod.Armors.AddNew("TestHunterMask");
            maskOnAmulet.Name = "Beast Hunter Mask";
            maskOnAmulet.BodyTemplate = new BodyTemplate { ArmorType = ArmorType.LightArmor, FirstPersonFlags = BipedObjectFlag.Amulet };
            maskOnAmulet.Keywords = new Noggog.ExtendedList<IFormLinkGetter<IKeywordGetter>> { kwHelmet.ToLink() };

            var robeWithAmulet = mod.Armors.AddNew("TestRobeAmulet");
            robeWithAmulet.Name = "Druidess Robe";
            robeWithAmulet.BodyTemplate = new BodyTemplate { ArmorType = ArmorType.Clothing, FirstPersonFlags = BipedObjectFlag.Body | BipedObjectFlag.Amulet };
            robeWithAmulet.Keywords = new Noggog.ExtendedList<IFormLinkGetter<IKeywordGetter>> { kwCuirass.ToLink() };

            // Genuine Ring occupying Body+Ring with ClothingRing keyword stays Ring
            var disrobeRing = mod.Armors.AddNew("TestDisrobeRing");
            disrobeRing.Name = "Ring of Disrobing";
            disrobeRing.BodyTemplate = new BodyTemplate { ArmorType = ArmorType.Clothing, FirstPersonFlags = BipedObjectFlag.Body | BipedObjectFlag.Ring };
            disrobeRing.Keywords = new Noggog.ExtendedList<IFormLinkGetter<IKeywordGetter>> { kwRing.ToLink() };

            mod.WriteToBinary(Path.Combine(dataDir, modKey.FileName));
            File.WriteAllText(Path.Combine(mo2Dir, "ModOrganizer.ini"), $"[General]\ngamePath={gameDir.Replace("\\", "/")}\nselected_profile=@ByteArray(Default)\n");
            File.WriteAllText(Path.Combine(profDir, "loadorder.txt"), $"{modKey.FileName}\n");
            File.WriteAllText(Path.Combine(profDir, "plugins.txt"), $"*{modKey.FileName}\n");

            var cat = new SkyrimRecordCatalog(new VirtualFileIndex(new Mo2Source(mo2Dir, "Default")), appData);

            Assert.Equal(ItemBrowseCategory.Circlet, cat.ClassifyArmorBrowseCategory(chatelaine.FormKey));
            Assert.Equal(ItemBrowseCategory.Circlet, cat.ClassifyArmorBrowseCategory(capCirclet.FormKey));
            Assert.Equal(ItemBrowseCategory.Ring, cat.ClassifyArmorBrowseCategory(capRing.FormKey));
            Assert.Equal(ItemBrowseCategory.Clothing, cat.ClassifyArmorBrowseCategory(headBandage.FormKey));
            Assert.Equal(ItemBrowseCategory.Clothing, cat.ClassifyArmorBrowseCategory(furCollar.FormKey));
            Assert.Equal(ItemBrowseCategory.LightArmor, cat.ClassifyArmorBrowseCategory(maskOnAmulet.FormKey));
            Assert.Equal(ItemBrowseCategory.Clothing, cat.ClassifyArmorBrowseCategory(robeWithAmulet.FormKey));
            Assert.Equal(ItemBrowseCategory.Ring, cat.ClassifyArmorBrowseCategory(disrobeRing.FormKey));
        }
        finally
        {
            try { Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }

    [Fact]
    public void BulkUserTextService_SupportsSingleItemCsvAndJsonRoundTrip()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "llv_singlebulk_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);
        try
        {
            var db = new AppDatabase(tempRoot);
            var svc = new BulkUserTextService(db);
            var lists = Array.Empty<LeveledListSummary>();
            var items = new[]
            {
                new SingleItemSummary(
                    "000ABC:Skyrim.esm", "TestRingEdid", "Gold Ring", "Skyrim.esm",
                    ItemBrowseCategory.Ring, "Ring", false, false, true, true, false, false,
                    0f, 0f, 0f, 0f, 0f, 0, 0.25f, 75, "", "Ring", "", 0,
                    Array.Empty<EnchantmentEffectView>(), 2)
            };

            var csv = string.Join("\r\n", [
                "plugin,FormID,editor ID,original name,alias,description",
                "Skyrim.esm,000ABC,TestRingEdid,Gold Ring,My Favorite Ring,Lucky wedding band."
            ]);
            var preview = svc.PreviewCsvImport(csv, lists, items);
            Assert.Equal(1, preview.ChangedRows);
            Assert.Equal(0, preview.UnknownRows);
            svc.ApplyCsvImport(preview);

            var saved = db.LoadAllUserEdits()["000ABC:Skyrim.esm"];
            Assert.Equal("My Favorite Ring", saved.CustomName);
            Assert.Equal("Lucky wedding band.", saved.CustomDescription);

            var jsonPath = svc.EnsureEditableJsonFile(lists, items);
            var updatedJson = File.ReadAllText(jsonPath, Encoding.UTF8)
                .Replace("My Favorite Ring", "Renamed Via JSON");
            File.WriteAllText(jsonPath, updatedJson, Encoding.UTF8);

            var reload = svc.ReloadEditableJson(lists, items);
            Assert.Equal(1, reload.ChangedCount);
            Assert.Equal("Renamed Via JSON", db.LoadAllUserEdits()["000ABC:Skyrim.esm"].CustomName);
        }
        finally
        {
            try { Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }

    [Fact]
    public void LinkedListPreviewsAndFemaleNotes_FollowWeaponShieldAndJewelryRules()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "llv_linkprev_" + Guid.NewGuid().ToString("N"));
        var gameDir = Path.Combine(tempRoot, "game");
        var dataDir = Path.Combine(gameDir, "Data");
        var mo2Dir = Path.Combine(tempRoot, "mo2");
        var profDir = Path.Combine(mo2Dir, "profiles", "Default");
        var appData = Path.Combine(tempRoot, "appdata");
        Directory.CreateDirectory(dataDir);
        Directory.CreateDirectory(profDir);
        Directory.CreateDirectory(appData);

        try
        {
            var modKey = ModKey.FromNameAndExtension("LinkPrevTest.esp");
            var mod = new SkyrimMod(modKey, SkyrimRelease.SkyrimSE);

            var kwRing = mod.Keywords.AddNew("ClothingRing");
            var kwNecklace = mod.Keywords.AddNew("ClothingNecklace");
            var kwCirclet = mod.Keywords.AddNew("ClothingCirclet");

            // Male-only models (no female WorldModel set)
            var ring = mod.Armors.AddNew("MaleOnlyRing");
            ring.Name = "Plain Ring";
            ring.BodyTemplate = new BodyTemplate { ArmorType = ArmorType.Clothing, FirstPersonFlags = BipedObjectFlag.Ring };
            ring.Keywords = new Noggog.ExtendedList<IFormLinkGetter<IKeywordGetter>> { kwRing.ToLink() };

            var neck = mod.Armors.AddNew("MaleOnlyNeck");
            neck.Name = "Plain Amulet";
            neck.BodyTemplate = new BodyTemplate { ArmorType = ArmorType.Clothing, FirstPersonFlags = BipedObjectFlag.Amulet };
            neck.Keywords = new Noggog.ExtendedList<IFormLinkGetter<IKeywordGetter>> { kwNecklace.ToLink() };

            var circ = mod.Armors.AddNew("MaleOnlyCirclet");
            circ.Name = "Plain Circlet";
            circ.BodyTemplate = new BodyTemplate { ArmorType = ArmorType.Clothing, FirstPersonFlags = BipedObjectFlag.Circlet };
            circ.Keywords = new Noggog.ExtendedList<IFormLinkGetter<IKeywordGetter>> { kwCirclet.ToLink() };

            var shield = mod.Armors.AddNew("MaleOnlyShield");
            shield.Name = "Round Shield";
            shield.BodyTemplate = new BodyTemplate { ArmorType = ArmorType.LightArmor, FirstPersonFlags = BipedObjectFlag.Shield };

            var arma = mod.ArmorAddons.AddNew("MaleOnlyBodyAA");
            arma.WorldModel = new Mutagen.Bethesda.Plugins.Records.GenderedItem<Model?>(
                new Model { File = @"meshes\test\malebody_1.nif" },
                null);
            var cuirass = mod.Armors.AddNew("MaleOnlyCuirass");
            cuirass.Name = "Iron Cuirass";
            cuirass.BodyTemplate = new BodyTemplate { ArmorType = ArmorType.HeavyArmor, FirstPersonFlags = BipedObjectFlag.Body };
            cuirass.Armature.Add(arma.ToLink());

            var swordWithModel = mod.Weapons.AddNew("PreviewSword");
            swordWithModel.Name = "Preview Sword";
            swordWithModel.Model = new Model { File = @"meshes\weapons\iron\ironsword.nif" };
            swordWithModel.Data = new WeaponData { AnimationType = WeaponAnimationType.OneHandSword, Speed = 1f, Reach = 1f, Stagger = 1f };
            swordWithModel.BasicStats = new WeaponBasicStats { Damage = 10, Weight = 5, Value = 20 };

            var swordNoModel = mod.Weapons.AddNew("EmptySword");
            swordNoModel.Name = "Modeless Sword";
            swordNoModel.Data = new WeaponData { AnimationType = WeaponAnimationType.OneHandSword, Speed = 1f, Reach = 1f, Stagger = 1f };
            swordNoModel.BasicStats = new WeaponBasicStats { Damage = 5, Weight = 1, Value = 1 };

            var weapSubWithModel = mod.LeveledItems.AddNew("WeapSubWithModel");
            weapSubWithModel.Entries = new Noggog.ExtendedList<LeveledItemEntry>
            {
                new() { Data = new LeveledItemEntryData { Level = 1, Count = 1, Reference = swordWithModel.ToLink() } }
            };

            var weapSubNoModel = mod.LeveledItems.AddNew("WeapSubNoModel");
            weapSubNoModel.Entries = new Noggog.ExtendedList<LeveledItemEntry>
            {
                new() { Data = new LeveledItemEntryData { Level = 1, Count = 1, Reference = swordNoModel.ToLink() } }
            };

            var mixedSub = mod.LeveledItems.AddNew("MixedSub");
            mixedSub.Entries = new Noggog.ExtendedList<LeveledItemEntry>
            {
                new() { Data = new LeveledItemEntryData { Level = 1, Count = 1, Reference = swordWithModel.ToLink() } },
                new() { Data = new LeveledItemEntryData { Level = 1, Count = 1, Reference = shield.ToLink() } }
            };

            var rootList = mod.LeveledItems.AddNew("RootMixedList");
            rootList.Entries = new Noggog.ExtendedList<LeveledItemEntry>
            {
                new() { Data = new LeveledItemEntryData { Level = 1, Count = 1, Reference = ring.ToLink() } },
                new() { Data = new LeveledItemEntryData { Level = 1, Count = 1, Reference = neck.ToLink() } },
                new() { Data = new LeveledItemEntryData { Level = 1, Count = 1, Reference = circ.ToLink() } },
                new() { Data = new LeveledItemEntryData { Level = 1, Count = 1, Reference = shield.ToLink() } },
                new() { Data = new LeveledItemEntryData { Level = 1, Count = 1, Reference = cuirass.ToLink() } },
                new() { Data = new LeveledItemEntryData { Level = 1, Count = 1, Reference = weapSubWithModel.ToLink() } },
                new() { Data = new LeveledItemEntryData { Level = 1, Count = 1, Reference = weapSubNoModel.ToLink() } },
                new() { Data = new LeveledItemEntryData { Level = 1, Count = 1, Reference = mixedSub.ToLink() } }
            };

            mod.WriteToBinary(Path.Combine(dataDir, modKey.FileName));
            File.WriteAllText(Path.Combine(mo2Dir, "ModOrganizer.ini"), $"[General]\ngamePath={gameDir.Replace("\\", "/")}\nselected_profile=@ByteArray(Default)\n");
            File.WriteAllText(Path.Combine(profDir, "loadorder.txt"), $"{modKey.FileName}\n");
            File.WriteAllText(Path.Combine(profDir, "plugins.txt"), $"*{modKey.FileName}\n");

            var cat = new SkyrimRecordCatalog(new VirtualFileIndex(new Mo2Source(mo2Dir, "Default")), appData);
            var sum = cat.FindListByEditorId("RootMixedList")!;
            var det = cat.BuildListDetail(sum.FormKeyString)!;

            // Point 4: no "No female model" on rings, necklaces, circlets, or shields; kept on body armor.
            Assert.Null(det.Cards.Single(c => c.Name == "Plain Ring").FemaleModelNote);
            Assert.Null(det.Cards.Single(c => c.Name == "Plain Amulet").FemaleModelNote);
            Assert.Null(det.Cards.Single(c => c.Name == "Plain Circlet").FemaleModelNote);
            Assert.Null(det.Cards.Single(c => c.Name == "Round Shield").FemaleModelNote);
            Assert.Equal("No female model", det.Cards.Single(c => c.Name == "Iron Cuirass").FemaleModelNote);

            // Point 1: weapon-only linked list gets first visible weapon preview; modeless sets PreviewIsWeapon=true; mixed gets first visible item.
            var lkWith = det.LinkedLists.Single(l => l.EditorId == "WeapSubWithModel");
            Assert.True(lkWith.PreviewIsWeapon);
            Assert.NotNull(lkWith.PreviewCardId);
            Assert.Contains(det.LinkedPreviewCards ?? Array.Empty<ArmorCardModel>(), p => p.CardId == lkWith.PreviewCardId && p.Kind == CardKind.Weapon);

            var lkEmpty = det.LinkedLists.Single(l => l.EditorId == "WeapSubNoModel");
            Assert.True(lkEmpty.PreviewIsWeapon);
            Assert.Null(lkEmpty.PreviewCardId);

            var lkMixed = det.LinkedLists.Single(l => l.EditorId == "MixedSub");
            Assert.NotNull(lkMixed.PreviewCardId);
            Assert.Contains(det.LinkedPreviewCards ?? Array.Empty<ArmorCardModel>(), p => p.CardId == lkMixed.PreviewCardId);
        }
        finally
        {
            try { Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }

    [Fact]
    public void JewelryCardsAndEnlargedView_UseContainWithoutChangingArmorOrWeaponCover()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "DragonbornsLedger.slnx")))
        {
            dir = dir.Parent;
        }
        Assert.NotNull(dir);

        var css = File.ReadAllText(Path.Combine(dir!.FullName, "src", "App", "web", "styles.css"));
        var js = File.ReadAllText(Path.Combine(dir.FullName, "src", "App", "web", "app.js"));

        // Armor/weapon cards stay object-fit: cover; jewelry uses object-fit: contain on the matching stage background.
        Assert.Contains(".card-media img {\n  width: 100%;\n  height: 100%;\n  object-fit: cover;", css.Replace("\r\n", "\n"));
        Assert.Contains(".card-media.is-jewelry img,\n.enlarged-frame.is-jewelry img {\n  object-fit: contain;\n}", css.Replace("\r\n", "\n"));
        Assert.Contains(".card-media.is-jewelry,\n.enlarged-frame.is-jewelry {\n  background: var(--bg-stage);\n}", css.Replace("\r\n", "\n"));

        // app.js marks jewelry on both leveled-list cards and the enlarged view frame.
        Assert.Contains("card-media ${isJewelry ? 'is-jewelry' : ''}", js);
        Assert.Contains("enlarged-frame ${isJewelry ? 'is-jewelry' : ''}", js);
    }
}
