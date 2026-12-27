using DragonbornsLedger.Core.Records;
using DragonbornsLedger.Core.Sources;
using DragonbornsLedger.Core.Vfs;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;

namespace DragonbornsLedger.Tests;

public sealed class RecordCatalogTests : IDisposable
{
    private readonly string _tempRoot;

    public RecordCatalogTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "llv_rec_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_tempRoot)) Directory.Delete(_tempRoot, recursive: true); } catch { }
    }

    [Fact]
    public void EnchantmentFormatter_ProducesPlainWordingAndSubstitutesFallbackNumbers()
    {
        var health = EnchantmentFormatter.FormatEffect("Fortify Health", "Increases Health by <mag> points.", ActorValue.Health, 40f, 0, 0, MagicEffectArchetype.TypeEnum.ValueModifier);
        Assert.Equal("+40 health", health.Description);

        var fire = EnchantmentFormatter.FormatEffect("Resist Fire", "Increases Fire Resistance by <mag>%.", ActorValue.ResistFire, 25f, 0, 0, MagicEffectArchetype.TypeEnum.ValueModifier);
        Assert.Equal("25% less fire damage", fire.Description);

        var wb = EnchantmentFormatter.FormatEffect("Waterbreathing", "Can breathe underwater.", ActorValue.WaterBreathing, 0f, 0, 0, MagicEffectArchetype.TypeEnum.ValueModifier);
        Assert.Equal("Breathe underwater", wb.Description);

        var custom = EnchantmentFormatter.FormatEffect("Custom Boon", "Restores <mag> energy for <dur> seconds in <area> ft.", ActorValue.None, 12.5f, 30, 10, MagicEffectArchetype.TypeEnum.Script);
        Assert.Equal("Restores 12.5 energy for 30 seconds in 10 ft.", custom.Description);
    }

    [Fact]
    public void RecordCatalog_HandlesLoopsFullSetsSameSlotShieldsEnchantedMergeAndMultiLevel()
    {
        var gameDir = Path.Combine(_tempRoot, "Game");
        var dataDir = Path.Combine(gameDir, "Data");
        var appDir = Path.Combine(_tempRoot, "AppData");
        Directory.CreateDirectory(dataDir);
        Directory.CreateDirectory(appDir);
        File.WriteAllText(Path.Combine(gameDir, "SkyrimSE.exe"), "");

        var modKey = ModKey.FromNameAndExtension("Skyrim.esm");
        var mod = new SkyrimMod(modKey, SkyrimRelease.SkyrimSE);

        // Magic effect + Enchantment
        var mgef = mod.MagicEffects.AddNew("MgefFortifyHealth");
        mgef.Name = "Fortify Health";
        mgef.Archetype = new MagicEffectArchetype { ActorValue = ActorValue.Health, Type = MagicEffectArchetype.TypeEnum.ValueModifier };

        var ench = mod.ObjectEffects.AddNew("EnchHealth20");
        ench.Name = "Health";
        ench.Effects.Add(new Effect
        {
            BaseEffect = mgef.ToNullableLink(),
            Data = new EffectData { Magnitude = 20f, Duration = 0, Area = 0 }
        });

        // Base + enchanted armor variants + second unenchanted armor + same-slot conflict + shield
        var cuirass = mod.Armors.AddNew("TestCuirass");
        cuirass.Name = "Iron Cuirass";
        cuirass.BodyTemplate = new BodyTemplate { ArmorType = ArmorType.HeavyArmor, FirstPersonFlags = BipedObjectFlag.Body };

        var cuirassEnch = mod.Armors.AddNew("TestCuirassEnch");
        cuirassEnch.Name = "Iron Cuirass of Health";
        cuirassEnch.TemplateArmor.SetTo(cuirass.FormKey);
        cuirassEnch.ObjectEffect.SetTo(ench.FormKey);
        cuirassEnch.BodyTemplate = new BodyTemplate { ArmorType = ArmorType.HeavyArmor, FirstPersonFlags = BipedObjectFlag.Body };

        var cuirassAlt = mod.Armors.AddNew("TestCuirassAlt");
        cuirassAlt.Name = "Steel Cuirass";
        cuirassAlt.BodyTemplate = new BodyTemplate { ArmorType = ArmorType.HeavyArmor, FirstPersonFlags = BipedObjectFlag.Body };

        var boots = mod.Armors.AddNew("TestBoots");
        boots.Name = "Iron Boots";
        boots.BodyTemplate = new BodyTemplate { ArmorType = ArmorType.HeavyArmor, FirstPersonFlags = BipedObjectFlag.Feet };

        var shield = mod.Armors.AddNew("TestShield");
        shield.Name = "Iron Shield";
        shield.BodyTemplate = new BodyTemplate { ArmorType = ArmorType.HeavyArmor, FirstPersonFlags = BipedObjectFlag.Shield };

        // Part sublist (should pick unenchanted cuirass over enchanted one)
        var partSub = mod.LeveledItems.AddNew("SubCuirassPick");
        partSub.Entries =
        [
            new LeveledItemEntry { Data = new LeveledItemEntryData { Level = 1, Count = 1, Reference = cuirassEnch.ToLink<IItemGetter>() } },
            new LeveledItemEntry { Data = new LeveledItemEntryData { Level = 2, Count = 1, Reference = cuirass.ToLink<IItemGetter>() } }
        ];

        // True full set UseAll list: pick-one cuirass variant sublist + boots + shield (no competing worn slot)
        var setList = mod.LeveledItems.AddNew("FullSetIron");
        setList.Flags = LeveledItem.Flag.UseAll;
        setList.Entries =
        [
            new LeveledItemEntry { Data = new LeveledItemEntryData { Level = 1, Count = 1, Reference = partSub.ToLink<IItemGetter>() } },
            new LeveledItemEntry { Data = new LeveledItemEntryData { Level = 1, Count = 1, Reference = boots.ToLink<IItemGetter>() } },
            new LeveledItemEntry { Data = new LeveledItemEntryData { Level = 1, Count = 1, Reference = shield.ToLink<IItemGetter>() } }
        ];

        // A2: UseAll list with two competing Body pieces must NOT be classified as a full set
        var merchantUseAll = mod.LeveledItems.AddNew("MerchantStockUseAll");
        merchantUseAll.Flags = LeveledItem.Flag.UseAll;
        merchantUseAll.Entries =
        [
            new LeveledItemEntry { Data = new LeveledItemEntryData { Level = 1, Count = 1, Reference = cuirass.ToLink<IItemGetter>() } },
            new LeveledItemEntry { Data = new LeveledItemEntryData { Level = 1, Count = 1, Reference = cuirassAlt.ToLink<IItemGetter>() } },
            new LeveledItemEntry { Data = new LeveledItemEntryData { Level = 1, Count = 1, Reference = boots.ToLink<IItemGetter>() } }
        ];

        // Pick-one list containing multi-level duplicate, enchanted variant, unenchanted variant, and a nested full set
        var mixedList = mod.LeveledItems.AddNew("MixedArmorList");
        mixedList.Entries =
        [
            new LeveledItemEntry { Data = new LeveledItemEntryData { Level = 1, Count = 1, Reference = cuirass.ToLink<IItemGetter>() } },
            new LeveledItemEntry { Data = new LeveledItemEntryData { Level = 6, Count = 2, Reference = cuirass.ToLink<IItemGetter>() } },
            new LeveledItemEntry { Data = new LeveledItemEntryData { Level = 5, Count = 1, Reference = cuirassEnch.ToLink<IItemGetter>() } },
            new LeveledItemEntry { Data = new LeveledItemEntryData { Level = 3, Count = 1, Reference = cuirassAlt.ToLink<IItemGetter>() } },
            new LeveledItemEntry { Data = new LeveledItemEntryData { Level = 4, Count = 1, Reference = setList.ToLink<IItemGetter>() } }
        ];

        // Self-referencing loop list
        var loopA = mod.LeveledItems.AddNew("LoopA");
        var loopB = mod.LeveledItems.AddNew("LoopB");
        loopA.Entries = [new LeveledItemEntry { Data = new LeveledItemEntryData { Level = 1, Count = 1, Reference = loopB.ToLink<IItemGetter>() } }];
        loopB.Entries =
        [
            new LeveledItemEntry { Data = new LeveledItemEntryData { Level = 1, Count = 1, Reference = loopA.ToLink<IItemGetter>() } },
            new LeveledItemEntry { Data = new LeveledItemEntryData { Level = 1, Count = 1, Reference = boots.ToLink<IItemGetter>() } }
        ];

        mod.WriteToBinary(Path.Combine(dataDir, "Skyrim.esm"));

        var source = new PlainSkyrimSource(gameDir);
        var vfs = new VirtualFileIndex(source);
        var catalog = new SkyrimRecordCatalog(vfs, appDir);

        // Loop must terminate and still discover Boots.
        Assert.Contains(catalog.ArmorLists, l => l.EditorId == "LoopA");

        // Full set (A2 strict + A3 label): opening setList directly shows its 3 individual pieces (no self-nested card).
        var setDetail = catalog.BuildListDetail(setList.FormKey.ToString(), playerLevel: 10);
        Assert.NotNull(setDetail);
        Assert.True(setDetail!.Summary.IsFullSetList);
        Assert.Empty(setDetail.LinkedLists);
        Assert.Null(setDetail.PicksMultipleTimesNote);
        Assert.Equal(3, setDetail.Cards.Count);
        Assert.All(setDetail.Cards, c => Assert.Equal(CardKind.SinglePiece, c.Kind));
        Assert.Contains(setDetail.Cards, c => c.Name == "Iron Cuirass" && c.SlotSummary == "Body");
        Assert.Contains(setDetail.Cards, c => c.IsShield);

        // When viewed inside a parent pick-one list (mixedList), the full-set card tracks missing Head+Hands and splits out the shield.
        var mixedSetCheck = catalog.BuildListDetail(mixedList.FormKey.ToString(), playerLevel: 10)!;
        var setCard = Assert.Single(mixedSetCheck.Cards, c => c.Kind == CardKind.FullSet);
        Assert.Contains(setCard.SetPieces, p => p.SlotLabel == "Body" && p.Name == "Iron Cuirass" && !p.IsEnchanted);
        Assert.Contains("Head", setCard.MissingBodyFallbackSlots);
        Assert.Contains("Hands", setCard.MissingBodyFallbackSlots);
        Assert.Equal("No helmet, no gloves", setCard.MissingSlotsLabel);

        // A2: Merchant UseAll with competing cuirasses must NOT be a full set and must show pieces separately.
        var merchDetail = catalog.BuildListDetail(merchantUseAll.FormKey.ToString(), playerLevel: 10);
        Assert.NotNull(merchDetail);
        Assert.False(merchDetail!.Summary.IsFullSetList);
        Assert.DoesNotContain(merchDetail.Cards, c => c.Kind == CardKind.FullSet);
        Assert.Equal(3, merchDetail.Cards.Count);

        // Mixed list: full-set card shown, Iron Cuirass merges enchanted variant + multi-level (Lv 1 & Lv 6), Steel Cuirass stays separate.
        var mixedDetail = catalog.BuildListDetail(mixedList.FormKey.ToString(), playerLevel: 10);
        Assert.NotNull(mixedDetail);
        Assert.Contains(mixedDetail!.Cards, c => c.Kind == CardKind.FullSet);
        var ironCard = Assert.Single(mixedDetail.Cards, c => c.Kind == CardKind.SinglePiece && c.Name == "Iron Cuirass");
        Assert.Equal(1, ironCard.LowestLevel);
        Assert.Equal(3, ironCard.Occurrences.Count); // Lv 1 (base), Lv 5 (ench), Lv 6 (base x2)
        Assert.Equal(3, ironCard.EntryCount);
        Assert.Equal(2, ironCard.MaxItemCount);
        Assert.Single(ironCard.EnchantedVariants);
        Assert.Equal("+20 health", ironCard.EnchantedVariants[0].Effects[0].Description);
        Assert.Contains(mixedDetail.Cards, c => c.Kind == CardKind.SinglePiece && c.Name == "Steel Cuirass");

        // Independent binary reader must match Mutagen LVLI entries exactly.
        var binLvlis = IndependentLvliBinaryReader.ReadPluginLvlis(Path.Combine(dataDir, "Skyrim.esm"), "Skyrim.esm");
        Assert.True(catalog.TryGetRawLvli(setList.FormKey, out var mutSet));
        var binSet = binLvlis[setList.FormKey];
        Assert.Equal(mutSet.Entries.Count, binSet.Entries.Count);
        Assert.Equal((byte)mutSet.Flags, binSet.Flags);
    }

    [Fact]
    public void DropChanceAndModDefaultDescription_HandleAllLvliFlagsAndGlobals()
    {
        var gameDir = Path.Combine(_tempRoot, "ChanceGame");
        var dataDir = Path.Combine(gameDir, "Data");
        var appDir = Path.Combine(_tempRoot, "ChanceApp");
        Directory.CreateDirectory(dataDir);
        Directory.CreateDirectory(appDir);
        File.WriteAllText(Path.Combine(gameDir, "SkyrimSE.exe"), "");

        var modKey = ModKey.FromNameAndExtension("SampleMod.esp");
        var mod = new SkyrimMod(modKey, SkyrimRelease.SkyrimSE);

        var glob25 = mod.Globals.AddNewFloat("TestChanceNone25");
        glob25.Data = 25f;

        var helmet = mod.Armors.AddNew("TestHelm");
        helmet.Name = "Helm";
        helmet.BodyTemplate = new BodyTemplate { ArmorType = ArmorType.HeavyArmor, FirstPersonFlags = BipedObjectFlag.Head };

        var cuirass = mod.Armors.AddNew("TestBody");
        cuirass.Name = "Cuirass";
        cuirass.BodyTemplate = new BodyTemplate { ArmorType = ArmorType.HeavyArmor, FirstPersonFlags = BipedObjectFlag.Body };

        var boots = mod.Armors.AddNew("TestBoots");
        boots.Name = "Boots";
        boots.BodyTemplate = new BodyTemplate { ArmorType = ArmorType.HeavyArmor, FirstPersonFlags = BipedObjectFlag.Feet };

        // 1) Duplicate entries + CalculateFromAllLevels ON + static ChanceNone 20%
        var calcAll = mod.LeveledItems.AddNew("CalcAllList");
        calcAll.Flags = LeveledItem.Flag.CalculateFromAllLevelsLessThanOrEqualPlayer;
        calcAll.ChanceNone = new Noggog.Percent(0.20);
        calcAll.Entries =
        [
            new LeveledItemEntry { Data = new LeveledItemEntryData { Level = 1, Count = 1, Reference = helmet.ToLink<IItemGetter>() } },
            new LeveledItemEntry { Data = new LeveledItemEntryData { Level = 1, Count = 1, Reference = helmet.ToLink<IItemGetter>() } },
            new LeveledItemEntry { Data = new LeveledItemEntryData { Level = 5, Count = 3, Reference = cuirass.ToLink<IItemGetter>() } },
            new LeveledItemEntry { Data = new LeveledItemEntryData { Level = 20, Count = 1, Reference = boots.ToLink<IItemGetter>() } }
        ];

        // 2) CalculateFromAllLevels OFF: at player Lv 5, only Lv 5 entries drop!
        var highestOnly = mod.LeveledItems.AddNew("HighestOnlyList");
        highestOnly.Flags = 0;
        highestOnly.Entries =
        [
            new LeveledItemEntry { Data = new LeveledItemEntryData { Level = 1, Count = 1, Reference = helmet.ToLink<IItemGetter>() } },
            new LeveledItemEntry { Data = new LeveledItemEntryData { Level = 5, Count = 1, Reference = cuirass.ToLink<IItemGetter>() } },
            new LeveledItemEntry { Data = new LeveledItemEntryData { Level = 5, Count = 1, Reference = cuirass.ToLink<IItemGetter>() } },
            new LeveledItemEntry { Data = new LeveledItemEntryData { Level = 5, Count = 1, Reference = boots.ToLink<IItemGetter>() } }
        ];

        // 3) UseAll with Global ChanceNone (25%)
        var useAllGlob = mod.LeveledItems.AddNew("UseAllGlobList");
        useAllGlob.Flags = LeveledItem.Flag.UseAll;
        useAllGlob.Global.SetTo(glob25.FormKey);
        useAllGlob.Entries =
        [
            new LeveledItemEntry { Data = new LeveledItemEntryData { Level = 1, Count = 1, Reference = cuirass.ToLink<IItemGetter>() } },
            new LeveledItemEntry { Data = new LeveledItemEntryData { Level = 1, Count = 1, Reference = cuirass.ToLink<IItemGetter>() } } // competing -> not a full set
        ];

        // 4) Nested list: parent picks 1 of 2 (50% each), child uses global ChanceNone 25% (75% drop) -> total 37.5%
        var child = mod.LeveledItems.AddNew("ChildSubSet");
        child.Flags = LeveledItem.Flag.UseAll;
        child.Global.SetTo(glob25.FormKey);
        child.Entries =
        [
            new LeveledItemEntry { Data = new LeveledItemEntryData { Level = 1, Count = 1, Reference = cuirass.ToLink<IItemGetter>() } },
            new LeveledItemEntry { Data = new LeveledItemEntryData { Level = 1, Count = 1, Reference = boots.ToLink<IItemGetter>() } }
        ];
        var parent = mod.LeveledItems.AddNew("ParentPickList");
        parent.Entries =
        [
            new LeveledItemEntry { Data = new LeveledItemEntryData { Level = 1, Count = 1, Reference = child.ToLink<IItemGetter>() } },
            new LeveledItemEntry { Data = new LeveledItemEntryData { Level = 1, Count = 1, Reference = helmet.ToLink<IItemGetter>() } }
        ];

        mod.WriteToBinary(Path.Combine(dataDir, "SampleMod.esp"));
        var mo2Dir = Path.Combine(_tempRoot, "ChanceMo2");
        var profDir = Path.Combine(mo2Dir, "profiles", "Default");
        Directory.CreateDirectory(profDir);
        File.WriteAllText(Path.Combine(mo2Dir, "ModOrganizer.ini"), $"""
            [General]
            gamePath={gameDir.Replace("\\", "/")}
            selected_profile=@ByteArray(Default)
            """);
        File.WriteAllText(Path.Combine(profDir, "plugins.txt"), "*SampleMod.esp\n");
        File.WriteAllText(Path.Combine(profDir, "loadorder.txt"), "SampleMod.esp\n");

        var source = new Mo2Source(mo2Dir, "Default");
        var vfs = new VirtualFileIndex(source);
        var catalog = new SkyrimRecordCatalog(vfs, appDir);

        // Default descriptions must be empty so users fill in their own text.
        var calcSum = catalog.FindListByEditorId("CalcAllList");
        Assert.NotNull(calcSum);
        Assert.Equal(string.Empty, calcSum!.DefaultDescription);

        // CalcAll at Lv 5: pool = 3 eligible (2x Helm, 1x Cuirass), base drop = 80%
        var dCalc = catalog.BuildListDetail(calcSum.FormKeyString, playerLevel: 5)!;
        var helmCard = Assert.Single(dCalc.Cards, c => c.Name == "Helm");
        var cuirassCard = Assert.Single(dCalc.Cards, c => c.Name == "Cuirass");
        var bootsCard = Assert.Single(dCalc.Cards, c => c.Name == "Boots");
        Assert.Equal(2, helmCard.EntryCount);
        Assert.Equal(53.33, helmCard.DropChancePercent!.Value, 2);
        Assert.Equal(3, cuirassCard.MaxItemCount);
        Assert.Equal(26.67, cuirassCard.DropChancePercent!.Value, 2);
        Assert.Equal(0.0, bootsCard.DropChancePercent!.Value, 2);

        // HighestOnly at Lv 5: only Lv 5 rows eligible (2x Cuirass, 1x Boots = 3 total)
        var dHigh = catalog.BuildListDetail(catalog.FindListByEditorId("HighestOnlyList")!.FormKeyString, playerLevel: 5)!;
        Assert.Equal(0.0, Assert.Single(dHigh.Cards, c => c.Name == "Helm").DropChancePercent!.Value, 2);
        Assert.Equal(66.67, Assert.Single(dHigh.Cards, c => c.Name == "Cuirass").DropChancePercent!.Value, 2);
        Assert.Equal(33.33, Assert.Single(dHigh.Cards, c => c.Name == "Boots").DropChancePercent!.Value, 2);

        // UseAll with Global ChanceNone = 25% -> 75% drop
        var dGlob = catalog.BuildListDetail(catalog.FindListByEditorId("UseAllGlobList")!.FormKeyString, playerLevel: 1)!;
        Assert.True(dGlob.ChanceNoneFromGlobal);
        Assert.Equal(25.0, dGlob.ChanceNonePercent!.Value, 2);
        Assert.Equal(75.0, dGlob.Cards[0].DropChancePercent!.Value, 2);

        // Nested chance: parent = 50%, total = 50% * 75% = 37.5%
        var dParent = catalog.BuildListDetail(catalog.FindListByEditorId("ParentPickList")!.FormKeyString, playerLevel: 1)!;
        var nestedSet = Assert.Single(dParent.Cards, c => c.Kind == CardKind.FullSet);
        Assert.Equal(50.0, nestedSet.DropChancePercent!.Value, 2);
        Assert.Equal(37.5, nestedSet.TotalDropChancePercent!.Value, 2);
    }

    [Theory]
    [InlineData("0CCE_MerchantItemList", "0CCE Merchant Item List")]
    [InlineData("ClothesFarm3DNPC", "Clothes Farm 3DNPC")]
    [InlineData("3DMCue2DeathItemWolf", "3DM Cue2 Death Item Wolf")]
    [InlineData("CR_B2_BanditBoss_Sets", "CR B2 Bandit Boss Sets")]
    [InlineData("LItemIronArmor", "Iron Armor")]
    public void HumanizeEditorId_KeepsModPrefixesTogether(string editorId, string expected)
    {
        Assert.Equal(expected, SkyrimRecordCatalog.HumanizeEditorId(editorId, "fallback"));
    }

    [Fact]
    public void LeveledListDefaults_UseRawEditorIdAndEmptyDescription()
    {
        var gameDir = Path.Combine(_tempRoot, "RawDefaultsGame");
        var dataDir = Path.Combine(gameDir, "Data");
        var appDir = Path.Combine(_tempRoot, "RawDefaultsApp");
        Directory.CreateDirectory(dataDir);
        Directory.CreateDirectory(appDir);
        File.WriteAllText(Path.Combine(gameDir, "SkyrimSE.exe"), "");

        var modKey = ModKey.FromNameAndExtension("Skyrim.esm");
        var mod = new SkyrimMod(modKey, SkyrimRelease.SkyrimSE);

        var armor = mod.Armors.AddNew("TestArmor");
        armor.Name = "Iron Cuirass";
        armor.BodyTemplate = new BodyTemplate
        {
            ArmorType = ArmorType.HeavyArmor,
            FirstPersonFlags = BipedObjectFlag.Body
        };

        var lvli = mod.LeveledItems.AddNew("LItemBanditBoss_Sets");
        lvli.Entries = new Noggog.ExtendedList<LeveledItemEntry>
        {
            new()
            {
                Data = new LeveledItemEntryData { Level = 1, Count = 1, Reference = armor.ToLink<IItemGetter>() }
            }
        };

        mod.WriteToBinary(Path.Combine(dataDir, "Skyrim.esm"));
        File.WriteAllLines(Path.Combine(gameDir, "plugins.txt"), ["*Skyrim.esm"]);

        var vfs = new VirtualFileIndex(new PlainSkyrimSource(gameDir));
        var catalog = new SkyrimRecordCatalog(vfs, appDir);
        var summary = catalog.FindListByEditorId("LItemBanditBoss_Sets");

        Assert.NotNull(summary);
        Assert.Equal("LItemBanditBoss_Sets", summary!.DefaultName);
        Assert.Equal(string.Empty, summary.DefaultDescription);
    }

    [Fact]
    public void FullSetPieceEnchantmentChance_ComputesPerPieceAtLeastOneAndOtherArmorCount()
    {
        var gameDir = Path.Combine(_tempRoot, "EnchSetGame");
        var dataDir = Path.Combine(gameDir, "Data");
        var appDir = Path.Combine(_tempRoot, "EnchSetApp");
        Directory.CreateDirectory(dataDir);
        Directory.CreateDirectory(appDir);
        File.WriteAllText(Path.Combine(gameDir, "SkyrimSE.exe"), "");

        var modKey = ModKey.FromNameAndExtension("Skyrim.esm");
        var mod = new SkyrimMod(modKey, SkyrimRelease.SkyrimSE);

        var mgef = mod.MagicEffects.AddNew("MgefHP");
        mgef.Name = "Fortify Health";
        mgef.Archetype = new MagicEffectArchetype { ActorValue = ActorValue.Health, Type = MagicEffectArchetype.TypeEnum.ValueModifier };

        var ench = mod.ObjectEffects.AddNew("EnchHP");
        ench.Name = "Health";
        ench.Effects.Add(new Effect { BaseEffect = mgef.ToNullableLink(), Data = new EffectData { Magnitude = 30f } });

        Armor MakePiece(string edid, string name, BipedObjectFlag slot)
        {
            var a = mod.Armors.AddNew(edid);
            a.Name = name;
            a.BodyTemplate = new BodyTemplate { ArmorType = ArmorType.HeavyArmor, FirstPersonFlags = slot };
            return a;
        }

        var hPlain = MakePiece("H_P", "Steel Plate Helmet", BipedObjectFlag.Head);
        var hEnch = MakePiece("H_E", "Steel Plate Helmet of Health", BipedObjectFlag.Head); hEnch.TemplateArmor.SetTo(hPlain.FormKey); hEnch.ObjectEffect.SetTo(ench.FormKey);
        var bPlain = MakePiece("B_P", "Steel Plate Cuirass", BipedObjectFlag.Body);
        var bEnch = MakePiece("B_E", "Steel Plate Cuirass of Health", BipedObjectFlag.Body); bEnch.TemplateArmor.SetTo(bPlain.FormKey); bEnch.ObjectEffect.SetTo(ench.FormKey);
        var gPlain = MakePiece("G_P", "Steel Plate Gauntlets", BipedObjectFlag.Hands);
        var gEnch = MakePiece("G_E", "Steel Plate Gauntlets of Health", BipedObjectFlag.Hands); gEnch.TemplateArmor.SetTo(gPlain.FormKey); gEnch.ObjectEffect.SetTo(ench.FormKey);
        var fPlain = MakePiece("F_P", "Steel Plate Boots", BipedObjectFlag.Feet);
        var fEnch = MakePiece("F_E", "Steel Plate Boots of Health", BipedObjectFlag.Feet); fEnch.TemplateArmor.SetTo(fPlain.FormKey); fEnch.ObjectEffect.SetTo(ench.FormKey);

        LeveledItem MakePartList(string edid, Armor plain, Armor enchanted)
        {
            var subEnch = mod.LeveledItems.AddNew(edid + "_Ench");
            subEnch.Entries = [new LeveledItemEntry { Data = new LeveledItemEntryData { Level = 1, Count = 1, Reference = enchanted.ToLink<IItemGetter>() } }];
            var list = mod.LeveledItems.AddNew(edid);
            var entries = new Noggog.ExtendedList<LeveledItemEntry>();
            for (var i = 0; i < 19; i++)
                entries.Add(new LeveledItemEntry { Data = new LeveledItemEntryData { Level = 1, Count = 1, Reference = plain.ToLink<IItemGetter>() } });
            entries.Add(new LeveledItemEntry { Data = new LeveledItemEntryData { Level = 1, Count = 1, Reference = subEnch.ToLink<IItemGetter>() } });
            list.Entries = entries;
            return list;
        }

        var set = mod.LeveledItems.AddNew("TestSteelPlateSet");
        set.Flags = LeveledItem.Flag.UseAll;
        set.Entries =
        [
            new LeveledItemEntry { Data = new LeveledItemEntryData { Level = 1, Count = 1, Reference = MakePartList("P_H", hPlain, hEnch).ToLink<IItemGetter>() } },
            new LeveledItemEntry { Data = new LeveledItemEntryData { Level = 1, Count = 1, Reference = MakePartList("P_B", bPlain, bEnch).ToLink<IItemGetter>() } },
            new LeveledItemEntry { Data = new LeveledItemEntryData { Level = 1, Count = 1, Reference = MakePartList("P_G", gPlain, gEnch).ToLink<IItemGetter>() } },
            new LeveledItemEntry { Data = new LeveledItemEntryData { Level = 1, Count = 1, Reference = MakePartList("P_F", fPlain, fEnch).ToLink<IItemGetter>() } }
        ];

        var parent = mod.LeveledItems.AddNew("TestBossSets");
        parent.Entries = [new LeveledItemEntry { Data = new LeveledItemEntryData { Level = 1, Count = 1, Reference = set.ToLink<IItemGetter>() } }];

        mod.WriteToBinary(Path.Combine(dataDir, "Skyrim.esm"));
        var catalog = new SkyrimRecordCatalog(new VirtualFileIndex(new PlainSkyrimSource(gameDir)), appDir);
        var det = catalog.BuildListDetail(parent.FormKey.ToString(), playerLevel: 10)!;
        var card = Assert.Single(det.Cards, c => c.Kind == CardKind.FullSet);

        Assert.Equal(18.5, card.AnyPieceEnchantedChancePercent!.Value, 1);
        Assert.Equal("5% per piece (18.5% at least one)", card.SetEnchantedSummary);
        Assert.All(card.SetPieces, p =>
        {
            Assert.Equal(95.0, p.PlainChancePercent!.Value, 1);
            Assert.Equal(5.0, p.EnchantedChancePercent!.Value, 1);
            Assert.Contains("95% plain, 5% enchanted", p.ChanceBreakdownText);
            Assert.NotNull(p.EnchantedVariants);
            Assert.Single(p.EnchantedVariants!);
        });
    }

    [Fact]
    public void DropChance_RespectsLevelDifferenceMaxAndLevelRanges()
    {
        var gameDir = Path.Combine(_tempRoot, "DiffMaxGame");
        var dataDir = Path.Combine(gameDir, "Data");
        var appDir = Path.Combine(_tempRoot, "DiffMaxApp");
        Directory.CreateDirectory(dataDir);
        Directory.CreateDirectory(appDir);
        File.WriteAllText(Path.Combine(gameDir, "SkyrimSE.exe"), "");

        var modKey = ModKey.FromNameAndExtension("Skyrim.esm");
        var mod = new SkyrimMod(modKey, SkyrimRelease.SkyrimSE);

        var gmst = new GameSettingInt(mod.GetNextFormKey(), SkyrimRelease.SkyrimSE)
        {
            EditorID = "iLevItemLevelDifferenceMax",
            Data = 8
        };
        mod.GameSettings.Add(gmst);

        var lowHelm = mod.Armors.AddNew("LowHelm");
        lowHelm.Name = "Iron Helmet";
        lowHelm.BodyTemplate = new BodyTemplate { ArmorType = ArmorType.HeavyArmor, FirstPersonFlags = BipedObjectFlag.Head };

        var midHelm = mod.Armors.AddNew("MidHelm");
        midHelm.Name = "Steel Helmet";
        midHelm.BodyTemplate = new BodyTemplate { ArmorType = ArmorType.HeavyArmor, FirstPersonFlags = BipedObjectFlag.Head };

        var highHelm = mod.Armors.AddNew("HighHelm");
        highHelm.Name = "Ebony Helmet";
        highHelm.BodyTemplate = new BodyTemplate { ArmorType = ArmorType.HeavyArmor, FirstPersonFlags = BipedObjectFlag.Head };

        // CalculateFromAllLevels OFF: at level 15, maxEligible is 12 -> with diffMax=8, [4..12] (so Lv 5 AND Lv 12) are eligible.
        // At level 30, maxEligible is 30 -> with diffMax=8, [22..30] (only Lv 30) is eligible.
        var lvList = mod.LeveledItems.AddNew("DiffMaxHelmList");
        lvList.Flags = 0;
        lvList.Entries =
        [
            new LeveledItemEntry { Data = new LeveledItemEntryData { Level = 5, Count = 1, Reference = lowHelm.ToLink<IItemGetter>() } },
            new LeveledItemEntry { Data = new LeveledItemEntryData { Level = 12, Count = 1, Reference = midHelm.ToLink<IItemGetter>() } },
            new LeveledItemEntry { Data = new LeveledItemEntryData { Level = 30, Count = 1, Reference = highHelm.ToLink<IItemGetter>() } }
        ];

        mod.WriteToBinary(Path.Combine(dataDir, "Skyrim.esm"));
        var catalog = new SkyrimRecordCatalog(new VirtualFileIndex(new PlainSkyrimSource(gameDir)), appDir);

        Assert.Equal(8, catalog.LevelDifferenceMax);
        Assert.Equal("Skyrim.esm", catalog.LevelDifferenceMaxPlugin);

        var ranges = catalog.ComputeLevelRanges(lvList.FormKey);
        Assert.Equal(4, ranges.Count);
        Assert.Equal("1-4", ranges[0].Label);
        Assert.Equal("5-11", ranges[1].Label);
        Assert.Equal("12-29", ranges[2].Label);
        Assert.Equal("30 and up", ranges[3].Label);

        // Default open (playerLevel null) lands on the highest range (30 and up).
        var dDefault = catalog.BuildListDetail(lvList.FormKey.ToString())!;
        Assert.Equal(30, dDefault.PlayerLevel);
        Assert.Equal(100.0, Assert.Single(dDefault.Cards, c => c.Name == "Ebony Helmet").DropChancePercent!.Value, 2);
        Assert.Contains(dDefault.NotAtThisLevel!, n => n.Name == "Iron Helmet" && n.Reason == "Stops after level 29");

        // At level 15 (within 12-29): both Iron (Lv 5, gap 7 <= 8) and Steel (Lv 12) drop 50% each.
        var d15 = catalog.BuildListDetail(lvList.FormKey.ToString(), playerLevel: 15)!;
        Assert.Equal(50.0, Assert.Single(d15.Cards, c => c.Name == "Iron Helmet").DropChancePercent!.Value, 2);
        Assert.Equal(50.0, Assert.Single(d15.Cards, c => c.Name == "Steel Helmet").DropChancePercent!.Value, 2);
        Assert.Contains(d15.NotAtThisLevel!, n => n.Name == "Ebony Helmet" && n.Reason == "Starts at level 30");

        // At level 2 (within 1-4): no armor drops before level 5.
        var d2 = catalog.BuildListDetail(lvList.FormKey.ToString(), playerLevel: 2)!;
        Assert.Equal("No armor drops before level 5.", d2.EmptyAtThisLevelMessage);

        // Direct DropChanceCalculator check: diffMax=0 excludes Lv 5 when maxEligible=12; diffMax=8 includes both.
        var snap = new RawLvliSnapshot(lvList.FormKey, "Snap", "Skyrim.esm", "Skyrim.esm", 0, 0,
            [new RawLvliEntry(5, 1, lowHelm.FormKey), new RawLvliEntry(12, 1, midHelm.FormKey)]);
        var ctx0 = DropChanceCalculator.CreateContext(snap, new Dictionary<FormKey, float>(), playerLevel: 15, levelDifferenceMax: 0);
        Assert.False(DropChanceCalculator.IsEntryEligible(ctx0, 5));
        Assert.True(DropChanceCalculator.IsEntryEligible(ctx0, 12));

        var ctx8 = DropChanceCalculator.CreateContext(snap, new Dictionary<FormKey, float>(), playerLevel: 15, levelDifferenceMax: 8);
        Assert.True(DropChanceCalculator.IsEntryEligible(ctx8, 5));
        Assert.True(DropChanceCalculator.IsEntryEligible(ctx8, 12));
    }

    [Fact]
    public void MixedArmorAndWeaponList_CountsWeaponsInChanceAndReportsHiddenNote()
    {
        var gameDir = Path.Combine(_tempRoot, "MixedWeapGame");
        var dataDir = Path.Combine(gameDir, "Data");
        var appDir = Path.Combine(_tempRoot, "MixedWeapApp");
        Directory.CreateDirectory(dataDir);
        Directory.CreateDirectory(appDir);
        File.WriteAllText(Path.Combine(gameDir, "SkyrimSE.exe"), "");

        var modKey = ModKey.FromNameAndExtension("Skyrim.esm");
        var mod = new SkyrimMod(modKey, SkyrimRelease.SkyrimSE);

        var armor = mod.Armors.AddNew("TestArm");
        armor.Name = "Iron Cuirass";
        armor.BodyTemplate = new BodyTemplate { ArmorType = ArmorType.HeavyArmor, FirstPersonFlags = BipedObjectFlag.Body };

        var sword1 = mod.Weapons.AddNew("TestSw1");
        sword1.Name = "Iron Sword";
        var sword2 = mod.Weapons.AddNew("TestSw2");
        sword2.Name = "Steel Sword";
        var sword3 = mod.Weapons.AddNew("TestSw3");
        sword3.Name = "Silver Sword";

        // 1 armor at Lv 19 + 3 weapons at Lv 1 (CalcAll ON): at Lv 19, armor chance MUST be 1/4 = 25% (weapons stay counted!).
        // At Lv 10, armor message must say "No armor drops before level 19." and mention 3 hidden weapons.
        var list = mod.LeveledItems.AddNew("MixedGearList");
        list.Flags = LeveledItem.Flag.CalculateFromAllLevelsLessThanOrEqualPlayer;
        list.Entries =
        [
            new LeveledItemEntry { Data = new LeveledItemEntryData { Level = 1, Count = 1, Reference = sword1.ToLink<IItemGetter>() } },
            new LeveledItemEntry { Data = new LeveledItemEntryData { Level = 1, Count = 1, Reference = sword2.ToLink<IItemGetter>() } },
            new LeveledItemEntry { Data = new LeveledItemEntryData { Level = 1, Count = 1, Reference = sword3.ToLink<IItemGetter>() } },
            new LeveledItemEntry { Data = new LeveledItemEntryData { Level = 19, Count = 1, Reference = armor.ToLink<IItemGetter>() } }
        ];

        mod.WriteToBinary(Path.Combine(dataDir, "Skyrim.esm"));
        var catalog = new SkyrimRecordCatalog(new VirtualFileIndex(new PlainSkyrimSource(gameDir)), appDir);

        var dHigh = catalog.BuildListDetail(list.FormKey.ToString(), playerLevel: 19)!;
        // Weapons are now first-class cards alongside armor in mixed lists, so all 4 items appear at 25% each.
        Assert.Equal(4, dHigh.Cards.Count);
        var armorCard = Assert.Single(dHigh.Cards, c => c.Kind == CardKind.SinglePiece && c.Name == "Iron Cuirass");
        Assert.Equal(25.0, armorCard.DropChancePercent!.Value, 2);
        Assert.Equal(3, dHigh.Cards.Count(c => c.Kind == CardKind.Weapon));
        Assert.Equal(0, dHigh.HiddenNonArmorEntryCount);

        var dLow = catalog.BuildListDetail(list.FormKey.ToString(), playerLevel: 10)!;
        Assert.Equal(3, dLow.Cards.Count(c => c.DropChancePercent > 0));
        Assert.Contains(dLow.NotAtThisLevel!, n => n.Name == "Iron Cuirass" && n.Reason == "Starts at level 19");
    }

    [Fact]
    public void OpeningUseAllFullSetList_ShowsPiecesWithoutSelfNestingOrMultiRollNote()
    {
        var gameDir = Path.Combine(_tempRoot, "OpenSetGame");
        var dataDir = Path.Combine(gameDir, "Data");
        var appDir = Path.Combine(_tempRoot, "OpenSetApp");
        Directory.CreateDirectory(dataDir);
        Directory.CreateDirectory(appDir);
        File.WriteAllText(Path.Combine(gameDir, "SkyrimSE.exe"), "");

        var mod = new SkyrimMod(ModKey.FromNameAndExtension("Skyrim.esm"), SkyrimRelease.SkyrimSE);
        Armor MakePiece(string edid, string name, BipedObjectFlag slot)
        {
            var a = mod.Armors.AddNew(edid);
            a.Name = name;
            a.BodyTemplate = new BodyTemplate { ArmorType = ArmorType.HeavyArmor, FirstPersonFlags = slot };
            return a;
        }

        var body = MakePiece("SetBody", "Steel Plate Armor", BipedObjectFlag.Body);
        var helm = MakePiece("SetHelm", "Steel Plate Helmet", BipedObjectFlag.Head);

        var subBody = mod.LeveledItems.AddNew("SubBody");
        subBody.Entries = [new LeveledItemEntry { Data = new LeveledItemEntryData { Level = 1, Count = 1, Reference = body.ToLink<IItemGetter>() } }];

        var subHelm = mod.LeveledItems.AddNew("SubHelm");
        subHelm.Entries = [new LeveledItemEntry { Data = new LeveledItemEntryData { Level = 1, Count = 1, Reference = helm.ToLink<IItemGetter>() } }];

        var setList = mod.LeveledItems.AddNew("CR_Set_SteelPlate");
        setList.Flags = LeveledItem.Flag.UseAll;
        setList.Entries =
        [
            new LeveledItemEntry { Data = new LeveledItemEntryData { Level = 1, Count = 1, Reference = subBody.ToLink<IItemGetter>() } },
            new LeveledItemEntry { Data = new LeveledItemEntryData { Level = 1, Count = 1, Reference = subHelm.ToLink<IItemGetter>() } }
        ];

        mod.WriteToBinary(Path.Combine(dataDir, "Skyrim.esm"));
        var catalog = new SkyrimRecordCatalog(new VirtualFileIndex(new PlainSkyrimSource(gameDir)), appDir);

        var detail = catalog.BuildListDetail(setList.FormKey.ToString(), playerLevel: 1)!;
        Assert.Empty(detail.LinkedLists);
        Assert.Null(detail.PicksMultipleTimesNote);
        Assert.Equal(2, detail.Cards.Count);
        Assert.All(detail.Cards, c => Assert.Equal(CardKind.SinglePiece, c.Kind));
        Assert.Contains(detail.Cards, c => c.Name == "Steel Plate Armor" && c.SourceSublistKey == subBody.FormKey.ToString());
        Assert.Contains(detail.Cards, c => c.Name == "Steel Plate Helmet" && c.SourceSublistKey == subHelm.FormKey.ToString());
    }

    [Fact]
    public void FemaleVisualResolution_UsesFemaleMeshAndFlagsMissingFemaleModels()
    {
        var gameDir = Path.Combine(_tempRoot, "FemaleGame");
        var dataDir = Path.Combine(gameDir, "Data");
        var appDir = Path.Combine(_tempRoot, "FemaleApp");
        var meshDir = Path.Combine(dataDir, "meshes", "test");
        Directory.CreateDirectory(meshDir);
        Directory.CreateDirectory(appDir);
        File.WriteAllText(Path.Combine(gameDir, "SkyrimSE.exe"), "");

        // Minimal dummy nif files so ResolveWeight100Mesh finds them
        File.WriteAllBytes(Path.Combine(meshDir, "male_1.nif"), new byte[16]);
        File.WriteAllBytes(Path.Combine(meshDir, "female_1.nif"), new byte[16]);

        var mod = new SkyrimMod(ModKey.FromNameAndExtension("Skyrim.esm"), SkyrimRelease.SkyrimSE);

        var armaBoth = mod.ArmorAddons.AddNew("ArmaBoth");
        armaBoth.WorldModel = new Mutagen.Bethesda.Plugins.Records.GenderedItem<Model?>(
            new Model { File = @"test\male_1.nif" },
            new Model { File = @"test\female_1.nif" });
        var armorBoth = mod.Armors.AddNew("ArmorBoth");
        armorBoth.Name = "Both Armor";
        armorBoth.BodyTemplate = new BodyTemplate { ArmorType = ArmorType.HeavyArmor, FirstPersonFlags = BipedObjectFlag.Body };
        armorBoth.Armature.Add(armaBoth.ToLink());

        var armaMaleOnly = mod.ArmorAddons.AddNew("ArmaMaleOnly");
        armaMaleOnly.WorldModel = new Mutagen.Bethesda.Plugins.Records.GenderedItem<Model?>(
            new Model { File = @"test\male_1.nif" },
            null);
        var armorMaleOnly = mod.Armors.AddNew("ArmorMaleOnly");
        armorMaleOnly.Name = "Male Only Armor";
        armorMaleOnly.BodyTemplate = new BodyTemplate { ArmorType = ArmorType.HeavyArmor, FirstPersonFlags = BipedObjectFlag.Body };
        armorMaleOnly.Armature.Add(armaMaleOnly.ToLink());

        var list = mod.LeveledItems.AddNew("GenderTestList");
        list.Entries =
        [
            new LeveledItemEntry { Data = new LeveledItemEntryData { Level = 1, Count = 1, Reference = armorBoth.ToLink<IItemGetter>() } },
            new LeveledItemEntry { Data = new LeveledItemEntryData { Level = 1, Count = 1, Reference = armorMaleOnly.ToLink<IItemGetter>() } }
        ];

        mod.WriteToBinary(Path.Combine(dataDir, "Skyrim.esm"));
        var catalog = new SkyrimRecordCatalog(new VirtualFileIndex(new PlainSkyrimSource(gameDir)), appDir);
        var detail = catalog.BuildListDetail(list.FormKey.ToString(), playerLevel: 1)!;

        var bothCard = Assert.Single(detail.Cards, c => c.Name == "Both Armor");
        Assert.True(bothCard.HasFemaleModel);
        Assert.Null(bothCard.FemaleModelNote);

        var maleOnlyCard = Assert.Single(detail.Cards, c => c.Name == "Male Only Armor");
        Assert.False(maleOnlyCard.HasFemaleModel);
        Assert.Equal("No female model", maleOnlyCard.FemaleModelNote);
    }
}
