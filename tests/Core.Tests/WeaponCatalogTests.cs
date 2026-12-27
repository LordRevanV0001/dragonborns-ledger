using System.Text;
using DragonbornsLedger.Core.Diagnostics;
using DragonbornsLedger.Core.Records;
using DragonbornsLedger.Core.Sources;
using DragonbornsLedger.Core.Vfs;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;

namespace DragonbornsLedger.Tests;

public sealed class WeaponCatalogTests : IDisposable
{
    private readonly string _tempRoot;

    public WeaponCatalogTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"llv_weap_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_tempRoot)) Directory.Delete(_tempRoot, true); } catch { }
    }

    [Fact]
    public void DeletedOverrides_NeverLetOlderVersionWin()
    {
        var gameDir = Path.Combine(_tempRoot, "DelGame");
        var mo2Dir = Path.Combine(_tempRoot, "DelMO2");
        var dataDir = Path.Combine(gameDir, "Data");
        var profDir = Path.Combine(mo2Dir, "profiles", "Default");
        var appDir = Path.Combine(_tempRoot, "DelApp");
        Directory.CreateDirectory(dataDir);
        Directory.CreateDirectory(Path.Combine(mo2Dir, "mods"));
        Directory.CreateDirectory(profDir);
        Directory.CreateDirectory(appDir);
        File.WriteAllText(Path.Combine(gameDir, "SkyrimSE.exe"), "");

        var esmKey = ModKey.FromNameAndExtension("Skyrim.esm");
        var esm = new SkyrimMod(esmKey, SkyrimRelease.SkyrimSE);
        var armor = esm.Armors.AddNew("DelArmor");
        armor.Name = "Old Armor";
        var weapon = esm.Weapons.AddNew("DelWeapon");
        weapon.Name = "Old Sword";
        var lvli = esm.LeveledItems.AddNew("DelList");
        lvli.Entries = [new LeveledItemEntry { Data = new LeveledItemEntryData { Level = 1, Count = 1, Reference = weapon.ToLink<IItemGetter>() } }];
        esm.WriteToBinary(Path.Combine(dataDir, "Skyrim.esm"));

        var patchKey = ModKey.FromNameAndExtension("DeletePatch.esp");
        var patch = new SkyrimMod(patchKey, SkyrimRelease.SkyrimSE);
        var dArmor = patch.Armors.GetOrAddAsOverride(armor);
        dArmor.IsDeleted = true;
        var dWeapon = patch.Weapons.GetOrAddAsOverride(weapon);
        dWeapon.IsDeleted = true;
        var dLvli = patch.LeveledItems.GetOrAddAsOverride(lvli);
        dLvli.IsDeleted = true;
        patch.WriteToBinary(Path.Combine(dataDir, "DeletePatch.esp"));

        File.WriteAllText(Path.Combine(mo2Dir, "ModOrganizer.ini"),
            $"[General]\ngamePath=@ByteArray({gameDir.Replace("\\", "\\\\")})\nselected_profile=@ByteArray(Default)\n");
        File.WriteAllLines(Path.Combine(profDir, "plugins.txt"), ["*Skyrim.esm", "*DeletePatch.esp"]);
        File.WriteAllLines(Path.Combine(profDir, "loadorder.txt"), ["Skyrim.esm", "DeletePatch.esp"]);

        var cat = new SkyrimRecordCatalog(new VirtualFileIndex(new Mo2Source(mo2Dir, "Default")), appDir);
        Assert.False(cat.TryGetWeapon(weapon.FormKey, out _));
        Assert.False(cat.TryGetRawLvli(lvli.FormKey, out _));
        Assert.DoesNotContain(cat.WeaponLists, w => w.EditorId == "DelList");
        Assert.Null(cat.ResolveArmorVisuals(armor.FormKey));
    }

    [Fact]
    public void CorruptPlugin_IsSkippedAtomicallyWithZeroPartialRecords()
    {
        var gameDir = Path.Combine(_tempRoot, "CorruptGame");
        var mo2Dir = Path.Combine(_tempRoot, "CorruptMO2");
        var dataDir = Path.Combine(gameDir, "Data");
        var profDir = Path.Combine(mo2Dir, "profiles", "Default");
        var appDir = Path.Combine(_tempRoot, "CorruptApp");
        Directory.CreateDirectory(dataDir);
        Directory.CreateDirectory(Path.Combine(mo2Dir, "mods"));
        Directory.CreateDirectory(profDir);
        Directory.CreateDirectory(appDir);
        File.WriteAllText(Path.Combine(gameDir, "SkyrimSE.exe"), "");

        var esm = new SkyrimMod(ModKey.FromNameAndExtension("Skyrim.esm"), SkyrimRelease.SkyrimSE);
        esm.WriteToBinary(Path.Combine(dataDir, "Skyrim.esm"));

        var brokenMod = new SkyrimMod(ModKey.FromNameAndExtension("Broken.esp"), SkyrimRelease.SkyrimSE);
        var w = brokenMod.Weapons.AddNew("ShouldNotLoad");
        w.Name = "Ghost Sword";
        var brokenPath = Path.Combine(dataDir, "Broken.esp");
        brokenMod.WriteToBinary(brokenPath);

        // Truncate right after writing so reading fails mid-plugin.
        var bytes = File.ReadAllBytes(brokenPath);
        File.WriteAllBytes(brokenPath, bytes[..(bytes.Length / 2)]);

        File.WriteAllText(Path.Combine(mo2Dir, "ModOrganizer.ini"),
            $"[General]\ngamePath=@ByteArray({gameDir.Replace("\\", "\\\\")})\nselected_profile=@ByteArray(Default)\n");
        File.WriteAllLines(Path.Combine(profDir, "plugins.txt"), ["*Skyrim.esm", "*Broken.esp"]);
        File.WriteAllLines(Path.Combine(profDir, "loadorder.txt"), ["Skyrim.esm", "Broken.esp"]);
        var logger = new AppLogger();
        var cat = new SkyrimRecordCatalog(new VirtualFileIndex(new Mo2Source(mo2Dir, "Default")), appDir, logger);

        Assert.False(cat.TryGetWeapon(w.FormKey, out _));
        Assert.Contains(logger.SkippedPlugins, s => s.PluginName == "Broken.esp");
    }

    [Fact]
    public void StageWinningStringsFolder_RefreshesWhenSameSizeSourceTimestampChanges()
    {
        var gameDir = Path.Combine(_tempRoot, "StrGame");
        var dataDir = Path.Combine(gameDir, "Data");
        var strDir = Path.Combine(dataDir, "strings");
        var appDir = Path.Combine(_tempRoot, "StrApp");
        Directory.CreateDirectory(strDir);
        Directory.CreateDirectory(appDir);
        File.WriteAllText(Path.Combine(gameDir, "SkyrimSE.exe"), "");

        var srcFile = Path.Combine(strDir, "Skyrim_english.strings");
        File.WriteAllBytes(srcFile, Encoding.ASCII.GetBytes("AAAA"));
        var t1 = new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(srcFile, t1);

        var vfs = new VirtualFileIndex(new PlainSkyrimSource(gameDir));
        var stagedDir = vfs.StageWinningStringsFolder(appDir);
        var stagedFile = Path.Combine(stagedDir, "Skyrim_english.strings");
        Assert.Equal("AAAA", File.ReadAllText(stagedFile));

        // Same byte length (4 bytes), newer timestamp -> cache MUST refresh!
        File.WriteAllBytes(srcFile, Encoding.ASCII.GetBytes("BBBB"));
        var t2 = new DateTime(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(srcFile, t2);

        vfs.StageWinningStringsFolder(appDir);
        Assert.Equal("BBBB", File.ReadAllText(stagedFile));
    }

    [Fact]
    public void WeaponCatalog_HandlesTemplatesAmmoProjFallbackWarhammerOtherAndMixedLists()
    {
        var gameDir = Path.Combine(_tempRoot, "WeapGame");
        var dataDir = Path.Combine(gameDir, "Data");
        var appDir = Path.Combine(_tempRoot, "WeapApp");
        Directory.CreateDirectory(dataDir);
        Directory.CreateDirectory(appDir);
        File.WriteAllText(Path.Combine(gameDir, "SkyrimSE.exe"), "");

        var mod = new SkyrimMod(ModKey.FromNameAndExtension("Skyrim.esm"), SkyrimRelease.SkyrimSE);

        var kwHammer = mod.Keywords.AddNew("WeapTypeWarhammer");
        var baseSword = mod.Weapons.AddNew("BaseSword");
        baseSword.Name = "Iron Sword";
        baseSword.Model = new Model { File = @"weapons\iron\ironsword.nif" };
        baseSword.BasicStats = new WeaponBasicStats { Damage = 10, Weight = 9f, Value = 25 };
        baseSword.Data = new WeaponData { AnimationType = WeaponAnimationType.OneHandSword, Speed = 1.0f, Reach = 1.0f, Stagger = 0.75f };
        baseSword.Critical = new CriticalData { Damage = 5 };

        var ench = mod.ObjectEffects.AddNew("TestFireEnch");
        ench.Name = "Fire";
        var templatedSword = mod.Weapons.AddNew("EnchSword");
        templatedSword.Name = "Iron Sword of Fire";
        templatedSword.Template.SetTo(baseSword);
        templatedSword.ObjectEffect.SetTo(ench);
        templatedSword.EnchantmentAmount = 500;

        var battleaxe = mod.Weapons.AddNew("TestBattleaxe");
        battleaxe.Name = "Iron Battleaxe";
        battleaxe.Data = new WeaponData { AnimationType = WeaponAnimationType.TwoHandAxe };

        var warhammer = mod.Weapons.AddNew("TestWarhammer");
        warhammer.Name = "Iron Warhammer";
        warhammer.Data = new WeaponData { AnimationType = WeaponAnimationType.TwoHandAxe };
        warhammer.Keywords = [kwHammer.ToLink()];

        var otherWeapon = mod.Weapons.AddNew("TestOther");
        otherWeapon.Name = "Special Unlisted Weapon";
        otherWeapon.Data = new WeaponData { AnimationType = WeaponAnimationType.HandToHand };

        var proj = mod.Projectiles.AddNew("IronArrowProj");
        proj.Model = new Model { File = @"weapons\iron\ironarrowflight.nif" };

        var arrowWithProj = mod.Ammunitions.AddNew("IronArrow");
        arrowWithProj.Name = "Iron Arrow";
        arrowWithProj.Model = new Model { File = @"weapons\iron\ironarrowquiver.nif" };
        arrowWithProj.Projectile.SetTo(proj);
        arrowWithProj.Damage = 8f;

        var arrowFallback = mod.Ammunitions.AddNew("FallbackArrow");
        arrowFallback.Name = "Fallback Arrow";
        arrowFallback.Model = new Model { File = @"weapons\iron\fallbackarrow.nif" };
        arrowFallback.Damage = 6f;

        var armor = mod.Armors.AddNew("MixArmor");
        armor.Name = "Iron Cuirass";
        armor.BodyTemplate = new BodyTemplate { ArmorType = ArmorType.HeavyArmor, FirstPersonFlags = BipedObjectFlag.Body };

        var mixedList = mod.LeveledItems.AddNew("MixedLoot");
        mixedList.Entries =
        [
            new LeveledItemEntry { Data = new LeveledItemEntryData { Level = 1, Count = 1, Reference = armor.ToLink<IItemGetter>() } },
            new LeveledItemEntry { Data = new LeveledItemEntryData { Level = 1, Count = 1, Reference = templatedSword.ToLink<IItemGetter>() } },
            new LeveledItemEntry { Data = new LeveledItemEntryData { Level = 1, Count = 12, Reference = arrowWithProj.ToLink<IItemGetter>() } }
        ];

        mod.WriteToBinary(Path.Combine(dataDir, "Skyrim.esm"));
        var cat = new SkyrimRecordCatalog(new VirtualFileIndex(new PlainSkyrimSource(gameDir)), appDir);

        // Template inheritance
        Assert.True(cat.TryGetWeapon(templatedSword.FormKey, out var rawEnch));
        var effEnch = cat.ResolveEffectiveWeapon(rawEnch);
        Assert.Equal(@"weapons\iron\ironsword.nif", effEnch.ModelPath);
        Assert.Equal(10f, effEnch.Damage);
        Assert.Equal((ushort)500, effEnch.EnchantmentAmount);
        Assert.Equal(WeaponCategory.Sword, cat.ClassifyWeapon(effEnch));

        // Warhammer vs Battleaxe vs Other
        Assert.True(cat.TryGetWeapon(battleaxe.FormKey, out var bRec));
        Assert.True(cat.TryGetWeapon(warhammer.FormKey, out var hRec));
        Assert.True(cat.TryGetWeapon(otherWeapon.FormKey, out var oRec));
        Assert.Equal(WeaponCategory.Battleaxe, cat.ClassifyWeapon(bRec));
        Assert.Equal(WeaponCategory.Warhammer, cat.ClassifyWeapon(hRec));
        Assert.Equal(WeaponCategory.Other, cat.ClassifyWeapon(oRec));

        // Ammo: PROJ model first, AMMO model fallback
        Assert.True(cat.TryGetAmmo(arrowWithProj.FormKey, out var a1));
        Assert.True(cat.TryGetAmmo(arrowFallback.FormKey, out var a2));
        var m1 = cat.ResolveAmmoModel(a1);
        var m2 = cat.ResolveAmmoModel(a2);
        Assert.True(m1.FromProjectile);
        Assert.Equal(@"weapons\iron\ironarrowflight.nif", m1.ModelPath);
        Assert.False(m2.FromProjectile);
        Assert.Equal(@"weapons\iron\fallbackarrow.nif", m2.ModelPath);

        // Mixed list appears in BOTH ArmorLists and WeaponLists
        Assert.Contains(cat.ArmorLists, l => l.EditorId == "MixedLoot");
        var wl = Assert.Single(cat.WeaponLists, l => l.EditorId == "MixedLoot");
        Assert.True(wl.HasArmor && wl.HasWeapon && wl.HasAmmo && wl.HasEnchanted);
        Assert.True(wl.Categories.HasFlag(WeaponCategoryFlags.Sword));
        Assert.True(wl.Categories.HasFlag(WeaponCategoryFlags.Ammo));
    }
}
