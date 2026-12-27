using System.Diagnostics;
using System.Text.RegularExpressions;
using DragonbornsLedger.Core.Assets;
using DragonbornsLedger.Core.Diagnostics;
using DragonbornsLedger.Core.Sources;
using DragonbornsLedger.Core.Vfs;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Binary.Parameters;
using Mutagen.Bethesda.Skyrim;
using Mutagen.Bethesda.Strings;

namespace DragonbornsLedger.Core.Records;

public sealed class SkyrimRecordCatalog
{
    private static readonly HashSet<string> BaseGamePlugins = new(StringComparer.OrdinalIgnoreCase)
    {
        "Skyrim.esm",
        "Update.esm",
        "Dawnguard.esm",
        "HearthFires.esm",
        "Dragonborn.esm"
    };

    private static readonly FormKey DefaultRaceKey = ArmorVisualResolver.DefaultRaceKey;
    private static readonly FormKey NordRaceKey = ArmorVisualResolver.NordRaceKey;

    private readonly record struct ArmaLite(
        FormKey Key,
        string Plugin,
        string EditorId,
        FormKey? RaceKey,
        IReadOnlyList<FormKey> AdditionalRaces,
        string? MaleMesh,
        string? FemaleMesh,
        FormKey? MaleSkinTxst,
        FormKey? FemaleSkinTxst,
        IReadOnlyList<(string ShapeName, int Index, FormKey Txst)> MaleAltTextures,
        IReadOnlyList<(string ShapeName, int Index, FormKey Txst)> FemaleAltTextures);

    private readonly record struct ArmorRec(
        FormKey Key,
        string Plugin,
        string EditorId,
        string Name,
        FormKey? TemplateArmor,
        FormKey? EnchantmentKey,
        ArmorType ArmorType,
        BipedObjectFlag SlotFlags,
        bool IsNonPlayable,
        IReadOnlyList<FormKey> Armatures,
        float ArmorRating,
        float Weight,
        uint Value,
        IReadOnlyList<FormKey> Keywords);

    private readonly record struct TxstLite(FormKey Key, string?[] Slots);

    private readonly record struct HeadPartLite(
        FormKey Key,
        string Plugin,
        string EditorId,
        HeadPart.TypeEnum? Type,
        string? Mesh,
        FormKey? TextureSet);

    private readonly record struct RaceSkinLite(
        FormKey Key,
        FormKey? SkinArmor,
        FormKey? MaleFaceTxst,
        IReadOnlyList<FormKey> MaleHeadParts,
        FormKey? FemaleFaceTxst,
        IReadOnlyList<FormKey> FemaleHeadParts);

    private readonly record struct MgefLite(
        string Name,
        string? Description,
        ActorValue PrimaryAv,
        MagicEffectArchetype.TypeEnum Archetype);

    private readonly record struct EnchEffectLite(
        FormKey MgefKey,
        float Magnitude,
        int Duration,
        int Area);

    private readonly record struct EnchLite(
        string Name,
        FormKey? BaseEnchantment,
        IReadOnlyList<EnchEffectLite> Effects);

    private readonly VirtualFileIndex _vfs;
    private readonly AppLogger? _logger;

    private readonly Dictionary<FormKey, RawLvliSnapshot> _lvlis = new();
    private readonly Dictionary<FormKey, ArmorRec> _armors = new();
    private readonly Dictionary<FormKey, WeaponRec> _weapons = new();
    private readonly Dictionary<FormKey, AmmoRec> _ammo = new();
    private readonly Dictionary<FormKey, ProjectileModelRec> _projectiles = new();
    private readonly Dictionary<FormKey, string> _keywords = new();
    private readonly Dictionary<FormKey, ArmaLite> _armas = new();
    private readonly Dictionary<FormKey, TxstLite> _txsts = new();
    private readonly Dictionary<FormKey, HeadPartLite> _headParts = new();
    private readonly Dictionary<FormKey, RaceSkinLite> _races = new();
    private readonly Dictionary<FormKey, MgefLite> _mgefs = new();
    private readonly Dictionary<FormKey, EnchLite> _enchs = new();
    private readonly Dictionary<FormKey, float> _globals = new();
    private readonly Dictionary<FormKey, string> _nonArmorItemCategories = new();
    private int _levelDifferenceMax;
    private string _levelDifferenceMaxPlugin = "Default (not set)";

    private readonly Dictionary<FormKey, bool> _hasArmorCache = new();
    private readonly Dictionary<FormKey, HashSet<FormKey>> _allArmorKeysCache = new();
    private readonly Dictionary<FormKey, HashSet<FormKey>> _allWeaponKeysCache = new();
    private readonly Dictionary<FormKey, HashSet<FormKey>> _allAmmoKeysCache = new();
    private readonly List<LeveledListSummary> _armorListSummaries = new();
    private readonly List<LeveledListSummary> _allListSummaries = new();
    private readonly List<WeaponListSummary> _weaponListSummaries = new();
    private readonly List<SingleItemSummary> _allSingleItems = new();
    private readonly Dictionary<FormKey, SingleItemSummary> _singleItemByKey = new();
    private readonly Dictionary<FormKey, List<ContainingListRef>> _containingListsByItem = new();
    private readonly Dictionary<FormKey, LeveledListSummary> _summaryByKey = new();
    private readonly Dictionary<(FormKey Key, RenderGender Gender), ResolvedArmorVisuals?> _visualCache = new();
    private readonly object _visualLock = new();
    private IReadOnlyList<ResolvedMeshPart>? _maleSkinParts;
    private IReadOnlyList<ResolvedMeshPart>? _femaleSkinParts;
    private bool _useBodySlideBuild;

    public VirtualFileIndex Vfs => _vfs;
    public IGameSource Source => _vfs.Source;
    public CatalogStats Stats { get; }
    public LoadTimingBreakdown Timings { get; }
    public IReadOnlyList<LeveledListSummary> ArmorLists => _armorListSummaries;
    public IReadOnlyList<LeveledListSummary> AllLists => _allListSummaries;
    public IReadOnlyList<WeaponListSummary> WeaponLists => _weaponListSummaries;
    public IReadOnlyList<SingleItemSummary> AllSingleItems => _allSingleItems;
    public int LevelDifferenceMax => _levelDifferenceMax;
    public string LevelDifferenceMaxPlugin => _levelDifferenceMaxPlugin;

    public sealed record ArmorCatalogItem(
        FormKey Key,
        string Plugin,
        string EditorId,
        string Name,
        ArmorType ArmorType,
        BipedObjectFlag SlotFlags,
        bool IsNonPlayable,
        bool IsEnchanted,
        float ArmorRating,
        float Weight,
        uint Value,
        IReadOnlyList<FormKey> Keywords,
        ItemBrowseCategory BrowseCategory);

    public bool TryGetWeapon(FormKey key, out WeaponRec weapon) => _weapons.TryGetValue(key, out weapon!);
    public bool TryGetAmmo(FormKey key, out AmmoRec ammo) => _ammo.TryGetValue(key, out ammo!);
    public bool TryGetProjectile(FormKey key, out ProjectileModelRec proj) => _projectiles.TryGetValue(key, out proj!);
    public bool TryGetKeywordEditorId(FormKey key, out string editorId) => _keywords.TryGetValue(key, out editorId!);
    public IEnumerable<WeaponRec> EnumerateAllWeapons() => _weapons.Values;
    public IEnumerable<AmmoRec> EnumerateAllAmmo() => _ammo.Values;
    public IEnumerable<ArmorCatalogItem> EnumerateAllArmors()
    {
        foreach (var a in _armors.Values)
        {
            var cat = ClassifyArmorBrowseCategory(a);
            yield return new ArmorCatalogItem(
                a.Key,
                a.Plugin,
                a.EditorId,
                a.Name,
                a.ArmorType,
                a.SlotFlags,
                a.IsNonPlayable,
                a.EnchantmentKey is not null,
                a.ArmorRating,
                a.Weight,
                a.Value,
                a.Keywords,
                cat);
        }
    }

    public ItemBrowseCategory ClassifyArmorBrowseCategory(FormKey armorKey)
        => _armors.TryGetValue(armorKey, out var ar) ? ClassifyArmorBrowseCategory(ar) : ItemBrowseCategory.Other;

    private ItemBrowseCategory ClassifyArmorBrowseCategory(ArmorRec ar)
    {
        var kws = ar.Keywords;
        if (kws.Count == 0 && ar.TemplateArmor is { } tk && _armors.TryGetValue(tk, out var tmpl))
        {
            kws = tmpl.Keywords;
        }

        var isFullBodyOrArmorPiece =
            HasKeywordEditorId(kws, "ArmorCuirass") ||
            HasKeywordEditorId(kws, "ClothingBody") ||
            HasKeywordEditorId(kws, "ArmorBoots") ||
            HasKeywordEditorId(kws, "ArmorGauntlets") ||
            HasKeywordEditorId(kws, "ClothingHands");
        var hasBodySlot = (ar.SlotFlags & BipedObjectFlag.Body) != 0;
        var hasHelmetKw = HasKeywordEditorId(kws, "ArmorHelmet");
        var hasCircletSlot = (ar.SlotFlags & BipedObjectFlag.Circlet) != 0;
        var hasEarsSlot = (ar.SlotFlags & BipedObjectFlag.Ears) != 0;

        // 1) Check explicit jewelry keywords FIRST, while preventing armor pieces, full-body outfits,
        //    hats/hoods/helmets/masks/earrings/cloaks/bandages from being mislabeled as jewelry.
        if (HasKeywordEditorId(kws, "ClothingCirclet") &&
            !hasHelmetKw &&
            !isFullBodyOrArmorPiece &&
            !hasBodySlot &&
            !hasEarsSlot &&
            (hasCircletSlot || (ar.SlotFlags & (BipedObjectFlag.Head | BipedObjectFlag.Hair | BipedObjectFlag.LongHair)) == 0) &&
            !LooksLikeHeadgearNotCirclet(ar.Name))
        {
            return ItemBrowseCategory.Circlet;
        }
        if (HasKeywordEditorId(kws, "ClothingNecklace") &&
            !hasHelmetKw &&
            !isFullBodyOrArmorPiece &&
            !hasBodySlot &&
            !LooksLikeCloakNotNecklace(ar.Name))
        {
            return ItemBrowseCategory.Necklace;
        }
        if (HasKeywordEditorId(kws, "ClothingRing") &&
            !hasHelmetKw &&
            !isFullBodyOrArmorPiece)
        {
            return ItemBrowseCategory.Ring;
        }

        // 2) Then check armor/jewelry slots.
        if ((ar.SlotFlags & BipedObjectFlag.Shield) != 0) return ItemBrowseCategory.Shield;
        if ((ar.SlotFlags & BipedObjectFlag.Amulet) != 0 &&
            !hasHelmetKw &&
            !isFullBodyOrArmorPiece &&
            !hasBodySlot &&
            !LooksLikeCloakNotNecklace(ar.Name))
        {
            return ItemBrowseCategory.Necklace;
        }
        if ((ar.SlotFlags & BipedObjectFlag.Ring) != 0 &&
            !hasHelmetKw &&
            !isFullBodyOrArmorPiece &&
            !LooksLikeHeadgearNotCirclet(ar.Name))
        {
            return ItemBrowseCategory.Ring;
        }

        if (hasCircletSlot &&
            !hasHelmetKw &&
            !isFullBodyOrArmorPiece &&
            !hasBodySlot &&
            !hasEarsSlot &&
            (ar.SlotFlags & (BipedObjectFlag.Head | BipedObjectFlag.Hair | BipedObjectFlag.LongHair)) == 0 &&
            !LooksLikeHeadgearNotCirclet(ar.Name))
        {
            return ItemBrowseCategory.Circlet;
        }

        return ar.ArmorType switch
        {
            ArmorType.HeavyArmor => ItemBrowseCategory.HeavyArmor,
            ArmorType.LightArmor => ItemBrowseCategory.LightArmor,
            _ => ItemBrowseCategory.Clothing
        };
    }

    private static readonly Regex NonNecklaceNameRegex = new(
        @"\b(Cloak|Cape|Scarf|Collar|Mantle|Shawl|Stole|Pauldron|Pauldrons|Pouch|Bandolier|Backpack|Satchel|Quiver|Lantern|Belt|Sash|Mask|Coat|Robe|Robes|Tunic|Armor|Helmet|Helm|Hood|Hat|Earring|Earrings|Eyepatch|Armlet|Armlets|Bracelet|Bracelets|Furs|Costume|Clothes|Bandage)\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex NonCircletHeadgearRegex = new(
        @"\b(Hat|Hood|Helmet|Helm|Cap|Mask|Bandage|Headband|Scarf|Blindfold|Eyepatch|Goggles|Glasses|Spectacles|Monocle|Veil|Cowl|Turban|Wig|Hair|Cloak|Cape|Earmuffs|Earmuff|Horns|Braids|Bun|Ear)\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static bool LooksLikeCloakNotNecklace(string? name)
        => !string.IsNullOrWhiteSpace(name) && NonNecklaceNameRegex.IsMatch(name);

    private static bool LooksLikeHeadgearNotCirclet(string? name)
        => !string.IsNullOrWhiteSpace(name) && NonCircletHeadgearRegex.IsMatch(name);

    public bool TryGetEnchantmentName(FormKey key, out string name)
    {
        if (_enchs.TryGetValue(key, out var e))
        {
            name = e.Name;
            return true;
        }
        name = string.Empty;
        return false;
    }

    public sealed record ResolvedWeaponVisuals(
        FormKey ItemKey,
        string WinningPlugin,
        string EditorId,
        string DisplayName,
        WeaponCategory Category,
        bool IsAmmo,
        bool UsedAmmoFallbackModel,
        string? ModelPath,
        IReadOnlyList<ResolvedMeshPart> Parts,
        IReadOnlyList<string> MissingTextures);

    public ResolvedWeaponVisuals? ResolveWeaponVisuals(FormKey weaponKey)
    {
        if (!_weapons.TryGetValue(weaponKey, out var raw))
        {
            return null;
        }

        var w = ResolveEffectiveWeapon(raw);
        var cat = ClassifyWeapon(w);
        var rawModel = w.ModelPath;
        if (string.IsNullOrWhiteSpace(rawModel))
        {
            return new ResolvedWeaponVisuals(w.Key, w.Plugin, w.EditorId, w.Name, cat, IsAmmo: false, UsedAmmoFallbackModel: false, null, Array.Empty<ResolvedMeshPart>(), Array.Empty<string>());
        }

        var normMesh = NifTextureScanner.NormalizeMeshPath(rawModel);
        var winningMesh = _vfs.Resolve(normMesh);
        if (winningMesh is null)
        {
            return new ResolvedWeaponVisuals(w.Key, w.Plugin, w.EditorId, w.Name, cat, IsAmmo: false, UsedAmmoFallbackModel: false, normMesh, Array.Empty<ResolvedMeshPart>(), Array.Empty<string>());
        }

        var part = BuildResolvedMeshPart(w.Key, w.Plugin, w.EditorId, normMesh, winningMesh, w.AltTextures, skinTxstKey: null);
        if (part is null)
        {
            return new ResolvedWeaponVisuals(w.Key, w.Plugin, w.EditorId, w.Name, cat, IsAmmo: false, UsedAmmoFallbackModel: false, normMesh, Array.Empty<ResolvedMeshPart>(), Array.Empty<string>());
        }

        var missing = CollectMissingTextures(part);
        return new ResolvedWeaponVisuals(w.Key, w.Plugin, w.EditorId, w.Name, cat, IsAmmo: false, UsedAmmoFallbackModel: false, normMesh, new[] { part }, missing);
    }

    public ResolvedWeaponVisuals? ResolveAmmoVisuals(FormKey ammoKey)
    {
        if (!_ammo.TryGetValue(ammoKey, out var ammo))
        {
            return null;
        }

        var (rawModel, altTextures, fromProjectile) = ResolveAmmoModel(ammo);
        var usedFallback = !fromProjectile;

        // If PROJ had a model path string that fails to resolve in VFS, fall back to AMMO.Model.
        ResolvedAsset? winningMesh = null;
        string? normMesh = null;
        if (!string.IsNullOrWhiteSpace(rawModel))
        {
            normMesh = NifTextureScanner.NormalizeMeshPath(rawModel);
            winningMesh = _vfs.Resolve(normMesh);
        }

        if (winningMesh is null && fromProjectile && !string.IsNullOrWhiteSpace(ammo.ModelPath))
        {
            normMesh = NifTextureScanner.NormalizeMeshPath(ammo.ModelPath);
            winningMesh = _vfs.Resolve(normMesh);
            altTextures = ammo.AltTextures;
            usedFallback = true;
        }

        if (winningMesh is null || normMesh is null)
        {
            return new ResolvedWeaponVisuals(ammo.Key, ammo.Plugin, ammo.EditorId, ammo.Name, WeaponCategory.Ammo, IsAmmo: true, usedFallback, normMesh, Array.Empty<ResolvedMeshPart>(), Array.Empty<string>());
        }

        var part = BuildResolvedMeshPart(ammo.Key, ammo.Plugin, ammo.EditorId, normMesh, winningMesh, altTextures, skinTxstKey: null);
        if (part is null)
        {
            return new ResolvedWeaponVisuals(ammo.Key, ammo.Plugin, ammo.EditorId, ammo.Name, WeaponCategory.Ammo, IsAmmo: true, usedFallback, normMesh, Array.Empty<ResolvedMeshPart>(), Array.Empty<string>());
        }

        var missing = CollectMissingTextures(part);
        return new ResolvedWeaponVisuals(ammo.Key, ammo.Plugin, ammo.EditorId, ammo.Name, WeaponCategory.Ammo, IsAmmo: true, usedFallback, normMesh, new[] { part }, missing);
    }

    private static List<string> CollectMissingTextures(ResolvedMeshPart part)
    {
        var missing = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var sh in part.Shapes)
        {
            for (var i = 0; i < sh.RawTextureSlots.Count; i++)
            {
                var raw = sh.RawTextureSlots[i];
                if (string.IsNullOrWhiteSpace(raw)) continue;
                var resolved = i < sh.ResolvedTextureSlots.Count ? sh.ResolvedTextureSlots[i] : null;
                if (resolved is null)
                {
                    var norm = NifTextureScanner.NormalizeTextureSlotPath(raw);
                    if (norm.Length > 0 && seen.Add(norm))
                    {
                        missing.Add(norm);
                    }
                }
            }
        }
        return missing;
    }

    public WeaponRec ResolveEffectiveWeapon(WeaponRec w)
    {
        var visited = new HashSet<FormKey> { w.Key };
        var cur = w;
        var model = w.ModelPath;
        var alts = w.AltTextures;
        var ench = w.EnchantmentKey;
        var enchAmt = w.EnchantmentAmount;
        var kws = w.Keywords;
        var dmg = w.Damage;
        var spd = w.Speed;
        var reach = w.Reach;
        var stag = w.Stagger;
        var crit = w.CriticalDamage;
        var wt = w.Weight;
        var val = w.Value;
        var anim = w.AnimationType;
        var hasAnim = w.HasAnimationType;

        while (cur.TemplateKey is { } tk && visited.Add(tk) && _weapons.TryGetValue(tk, out var tmpl))
        {
            if (string.IsNullOrWhiteSpace(model)) { model = tmpl.ModelPath; alts = tmpl.AltTextures; }
            if (ench is null) { ench = tmpl.EnchantmentKey; enchAmt = tmpl.EnchantmentAmount; }
            if (kws.Count == 0) kws = tmpl.Keywords;
            if (dmg <= 0f) dmg = tmpl.Damage;
            if (spd <= 0f) spd = tmpl.Speed;
            if (reach <= 0f) reach = tmpl.Reach;
            if (stag <= 0f) stag = tmpl.Stagger;
            if (crit == 0) crit = tmpl.CriticalDamage;
            if (wt <= 0f) wt = tmpl.Weight;
            if (val == 0) val = tmpl.Value;
            if (!hasAnim && tmpl.HasAnimationType) { anim = tmpl.AnimationType; hasAnim = true; }
            cur = tmpl;
        }

        return w with
        {
            ModelPath = model,
            AltTextures = alts,
            EnchantmentKey = ench,
            EnchantmentAmount = enchAmt,
            Keywords = kws,
            Damage = dmg,
            Speed = spd,
            Reach = reach,
            Stagger = stag,
            CriticalDamage = crit,
            Weight = wt,
            Value = val,
            AnimationType = anim,
            HasAnimationType = hasAnim
        };
    }

    public WeaponCategory ClassifyWeapon(WeaponRec rawWeapon)
    {
        var w = ResolveEffectiveWeapon(rawWeapon);
        if (!w.HasAnimationType) return WeaponCategory.Other;

        return w.AnimationType switch
        {
            WeaponAnimationType.OneHandSword => WeaponCategory.Sword,
            WeaponAnimationType.OneHandAxe => WeaponCategory.Axe,
            WeaponAnimationType.OneHandMace => WeaponCategory.Mace,
            WeaponAnimationType.OneHandDagger => WeaponCategory.Dagger,
            WeaponAnimationType.TwoHandSword => WeaponCategory.Greatsword,
            WeaponAnimationType.TwoHandAxe => HasKeywordEditorId(w.Keywords, "WeapTypeWarhammer")
                ? WeaponCategory.Warhammer
                : WeaponCategory.Battleaxe,
            WeaponAnimationType.Bow => WeaponCategory.Bow,
            WeaponAnimationType.Crossbow => WeaponCategory.Crossbow,
            WeaponAnimationType.Staff => WeaponCategory.Staff,
            _ => WeaponCategory.Other
        };
    }

    private bool HasKeywordEditorId(IReadOnlyList<FormKey> kwKeys, string targetEditorId)
    {
        for (var i = 0; i < kwKeys.Count; i++)
        {
            if (_keywords.TryGetValue(kwKeys[i], out var edid) &&
                string.Equals(edid, targetEditorId, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// Resolves single arrow/bolt model path: prefers the linked PROJ record's model, falling back to AMMO.Model.
    /// </summary>
    public (string? ModelPath, IReadOnlyList<(string ShapeName, int Index, FormKey Txst)> AltTextures, bool FromProjectile)
        ResolveAmmoModel(AmmoRec ammo)
    {
        if (ammo.ProjectileKey is { } pk &&
            _projectiles.TryGetValue(pk, out var proj) &&
            !string.IsNullOrWhiteSpace(proj.ModelPath))
        {
            return (proj.ModelPath, proj.AltTextures, true);
        }
        return (ammo.ModelPath, ammo.AltTextures, false);
    }

    private static WeaponCategoryFlags ToFlag(WeaponCategory cat) => cat switch
    {
        WeaponCategory.Sword => WeaponCategoryFlags.Sword,
        WeaponCategory.Axe => WeaponCategoryFlags.Axe,
        WeaponCategory.Mace => WeaponCategoryFlags.Mace,
        WeaponCategory.Dagger => WeaponCategoryFlags.Dagger,
        WeaponCategory.Greatsword => WeaponCategoryFlags.Greatsword,
        WeaponCategory.Battleaxe => WeaponCategoryFlags.Battleaxe,
        WeaponCategory.Warhammer => WeaponCategoryFlags.Warhammer,
        WeaponCategory.Bow => WeaponCategoryFlags.Bow,
        WeaponCategory.Crossbow => WeaponCategoryFlags.Crossbow,
        WeaponCategory.Staff => WeaponCategoryFlags.Staff,
        WeaponCategory.Ammo => WeaponCategoryFlags.Ammo,
        _ => WeaponCategoryFlags.Other
    };

    /// <summary>
    /// When false (default), resolves zeroed BodySlide ShapeData meshes or original mod meshes.
    /// When true, uses the user's built BodySlide output meshes.
    /// </summary>
    public bool UseBodySlideBuild
    {
        get => _useBodySlideBuild;
        set
        {
            if (_useBodySlideBuild != value)
            {
                _useBodySlideBuild = value;
                ClearVisualCache();
            }
        }
    }

    public void ClearVisualCache()
    {
        lock (_visualLock)
        {
            _visualCache.Clear();
            _maleSkinParts = null;
            _femaleSkinParts = null;
        }
    }

    public SkyrimRecordCatalog(
        VirtualFileIndex vfs,
        string safeAppDataDir,
        AppLogger? logger = null,
        IProgress<(string Step, int Percent)>? progress = null,
        CancellationToken ct = default)
    {
        var swTotal = Stopwatch.StartNew();
        _vfs = vfs;
        _logger = logger;

        progress?.Report(("Staging string tables…", 40));
        var swStrings = Stopwatch.StartNew();
        var stringsFolder = vfs.StageWinningStringsFolder(safeAppDataDir);
        var stringsMs = swStrings.Elapsed.TotalMilliseconds;
        var targetLang = ArmorVisualResolver.ParseMutagenLanguage(vfs.Source.Language);

        ct.ThrowIfCancellationRequested();
        var swPlugins = Stopwatch.StartNew();
        var plugins = vfs.Source.Plugins;
        for (var i = 0; i < plugins.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            if (i % 15 == 0 || i == plugins.Count - 1)
            {
                var pct = plugins.Count > 0 ? 45 + (int)Math.Round(40.0 * (i + 1) / plugins.Count) : 85;
                progress?.Report(($"Reading plugins ({i + 1} / {plugins.Count})…", pct));
            }
            LoadSinglePlugin(plugins[i], stringsFolder, targetLang);
        }
        var pluginMs = swPlugins.Elapsed.TotalMilliseconds;

        ct.ThrowIfCancellationRequested();
        progress?.Report(("Indexing armor leveled lists…", 90));
        var swAnalysis = Stopwatch.StartNew();

        // Determine which leveled lists reach any armor record (with loop protection).
        var baseTotal = 0;
        var baseArmor = 0;
        var uniqueLooks = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var lvli in _lvlis.Values)
        {
            ct.ThrowIfCancellationRequested();
            var isBase = BaseGamePlugins.Contains(lvli.OriginPlugin);
            if (isBase) baseTotal++;

            var reachableArmors = CollectReachableArmors(lvli.FormKey);
            if (reachableArmors.Count == 0)
            {
                continue;
            }

            if (isBase) baseArmor++;

            foreach (var ak in reachableArmors)
            {
                if (_armors.TryGetValue(ak, out var ar))
                {
                    var lookId = BuildVisualLookSignature(ar);
                    if (lookId.Length > 0) uniqueLooks.Add(lookId);
                }
            }

            var linkedCount = lvli.Entries
                .Select(e => e.ReferenceKey)
                .Where(k => _lvlis.ContainsKey(k) && HasAnyArmor(k))
                .Distinct()
                .Count();

            var isUseAll = (lvli.Flags & LeveledItem.Flag.UseAll) != 0;
            var isFullSet = isUseAll && IsFullSetList(lvli.FormKey);

            var changedBy = isBase && !BaseGamePlugins.Contains(lvli.WinningPlugin)
                ? lvli.WinningPlugin
                : null;

            var searchableNames = reachableArmors
                .Select(k => _armors.TryGetValue(k, out var ar) ? ar.Name : string.Empty)
                .Where(n => n.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();

            bool hasHeavy = false, hasLight = false, hasClothing = false, hasShield = false, hasJewelry = false, hasEnchanted = false;
            foreach (var ak in reachableArmors)
            {
                if (!_armors.TryGetValue(ak, out var ar)) continue;
                if (ar.ArmorType == ArmorType.HeavyArmor) hasHeavy = true;
                else if (ar.ArmorType == ArmorType.LightArmor) hasLight = true;
                else hasClothing = true;
                if ((ar.SlotFlags & BipedObjectFlag.Shield) != 0) hasShield = true;
                if (IsJewelrySlot(ar.SlotFlags)) hasJewelry = true;
                if (ar.EnchantmentKey is not null) hasEnchanted = true;
            }

            var fullSetCount = isFullSet
                ? 1
                : lvli.Entries
                    .Select(e => e.ReferenceKey)
                    .Where(k => _lvlis.ContainsKey(k) && IsFullSetList(k))
                    .Distinct()
                    .Count();

            // No auto-generated alias: default to raw EditorId (or FormKey) so users set aliases themselves.
            var defaultName = string.IsNullOrWhiteSpace(lvli.EditorId) ? lvli.FormKey.ToString() : lvli.EditorId;
            // Descriptions are empty by default; users fill in their own text (never auto-generate boilerplate).
            var defaultDesc = string.Empty;
            var summary = new LeveledListSummary(
                lvli.FormKey.ToString(),
                lvli.EditorId,
                lvli.OriginPlugin,
                lvli.WinningPlugin,
                changedBy,
                defaultName,
                defaultDesc,
                isBase,
                isUseAll,
                isFullSet,
                reachableArmors.Count,
                linkedCount,
                searchableNames,
                hasHeavy,
                hasLight,
                hasClothing,
                hasShield,
                hasJewelry,
                hasEnchanted,
                fullSetCount);

            _armorListSummaries.Add(summary);
            _summaryByKey[lvli.FormKey] = summary;
        }

        _armorListSummaries.Sort((a, b) =>
        {
            var p = string.Compare(a.WinningPlugin, b.WinningPlugin, StringComparison.OrdinalIgnoreCase);
            return p != 0 ? p : string.Compare(a.EditorId, b.EditorId, StringComparison.OrdinalIgnoreCase);
        });

        // Index weapon/ammo leveled lists (including mixed armor+weapon lists) without altering ArmorLists.
        var baseWeaponLists = 0;
        var mixedLists = 0;
        var uniqueWeaponModels = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var uniqueAmmoModels = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var w in _weapons.Values)
        {
            var ew = ResolveEffectiveWeapon(w);
            if (!string.IsNullOrWhiteSpace(ew.ModelPath))
            {
                var sig = $"{NifTextureScanner.NormalizeMeshPath(ew.ModelPath)}|{string.Join(",", ew.AltTextures.Select(a => $"{a.ShapeName}:{a.Txst}"))}";
                uniqueWeaponModels.Add(sig);
            }
        }
        foreach (var am in _ammo.Values)
        {
            var (mp, alts, _) = ResolveAmmoModel(am);
            if (!string.IsNullOrWhiteSpace(mp))
            {
                var sig = $"{NifTextureScanner.NormalizeMeshPath(mp)}|{string.Join(",", alts.Select(a => $"{a.ShapeName}:{a.Txst}"))}";
                uniqueAmmoModels.Add(sig);
            }
        }

        foreach (var lvli in _lvlis.Values)
        {
            ct.ThrowIfCancellationRequested();
            var wKeys = CollectReachableKeys(lvli.FormKey, _weapons, _allWeaponKeysCache);
            var aKeys = CollectReachableKeys(lvli.FormKey, _ammo, _allAmmoKeysCache);
            if (wKeys.Count == 0 && aKeys.Count == 0) continue;

            var arKeys = CollectReachableArmors(lvli.FormKey);
            var hasArmor = arKeys.Count > 0;
            var hasWeapon = wKeys.Count > 0;
            var hasAmmo = aKeys.Count > 0;
            if (hasArmor && (hasWeapon || hasAmmo)) mixedLists++;

            var isBase = BaseGamePlugins.Contains(lvli.OriginPlugin);
            if (isBase) baseWeaponLists++;

            var cats = WeaponCategoryFlags.None;
            var hasEnch = false;
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var wk in wKeys)
            {
                if (!_weapons.TryGetValue(wk, out var wr)) continue;
                var eff = ResolveEffectiveWeapon(wr);
                cats |= ToFlag(ClassifyWeapon(eff));
                if (eff.EnchantmentKey is not null) hasEnch = true;
                if (!string.IsNullOrWhiteSpace(eff.Name)) names.Add(eff.Name);
            }
            if (hasAmmo)
            {
                cats |= WeaponCategoryFlags.Ammo;
                foreach (var ak in aKeys)
                {
                    if (_ammo.TryGetValue(ak, out var ar) && !string.IsNullOrWhiteSpace(ar.Name))
                    {
                        names.Add(ar.Name);
                    }
                }
            }

            var linkedCount = lvli.Entries
                .Select(e => e.ReferenceKey)
                .Where(k => _lvlis.ContainsKey(k) &&
                    (CollectReachableKeys(k, _weapons, _allWeaponKeysCache).Count > 0 ||
                     CollectReachableKeys(k, _ammo, _allAmmoKeysCache).Count > 0 ||
                     HasAnyArmor(k)))
                .Distinct()
                .Count();

            var changedBy = isBase && !BaseGamePlugins.Contains(lvli.WinningPlugin) ? lvli.WinningPlugin : null;
            var wSummary = new WeaponListSummary(
                lvli.FormKey.ToString(),
                lvli.EditorId,
                lvli.OriginPlugin,
                lvli.WinningPlugin,
                changedBy,
                isBase,
                (lvli.Flags & LeveledItem.Flag.UseAll) != 0,
                hasArmor,
                hasWeapon,
                hasAmmo,
                hasEnch,
                cats,
                wKeys.Count,
                aKeys.Count,
                arKeys.Count,
                linkedCount,
                names.ToArray());
            _weaponListSummaries.Add(wSummary);

            // Merge into unified AllLists / _summaryByKey so weapon, ammo, and mixed lists share
            // search, aliases, descriptions, favorites, details, and report export seamlessly.
            if (_summaryByKey.TryGetValue(lvli.FormKey, out var existingArmorSum))
            {
                var mergedNames = existingArmorSum.SearchableArmorNames
                    .Concat(names)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray();
                var merged = existingArmorSum with
                {
                    SearchableArmorNames = mergedNames,
                    HasEnchanted = existingArmorSum.HasEnchanted || hasEnch,
                    HasArmor = true,
                    HasWeapon = hasWeapon,
                    HasAmmo = hasAmmo,
                    WeaponCategories = cats,
                    DirectAndNestedWeaponCount = wKeys.Count,
                    DirectAndNestedAmmoCount = aKeys.Count,
                    LinkedListCount = Math.Max(existingArmorSum.LinkedListCount, linkedCount)
                };
                _summaryByKey[lvli.FormKey] = merged;
            }
            else
            {
                var defaultName = string.IsNullOrWhiteSpace(lvli.EditorId) ? lvli.FormKey.ToString() : lvli.EditorId;
                var unifiedSum = new LeveledListSummary(
                    lvli.FormKey.ToString(),
                    lvli.EditorId,
                    lvli.OriginPlugin,
                    lvli.WinningPlugin,
                    changedBy,
                    defaultName,
                    string.Empty,
                    isBase,
                    (lvli.Flags & LeveledItem.Flag.UseAll) != 0,
                    IsFullSetList: false,
                    DirectAndNestedArmorCount: 0,
                    LinkedListCount: linkedCount,
                    SearchableArmorNames: names.ToArray(),
                    HasHeavy: false,
                    HasLight: false,
                    HasClothing: false,
                    HasShield: false,
                    HasJewelry: false,
                    HasEnchanted: hasEnch,
                    FullSetCount: 0,
                    HasArmor: false,
                    HasWeapon: hasWeapon,
                    HasAmmo: hasAmmo,
                    WeaponCategories: cats,
                    DirectAndNestedWeaponCount: wKeys.Count,
                    DirectAndNestedAmmoCount: aKeys.Count);
                _summaryByKey[lvli.FormKey] = unifiedSum;
            }
        }

        _weaponListSummaries.Sort((a, b) =>
        {
            var p = string.Compare(a.WinningPlugin, b.WinningPlugin, StringComparison.OrdinalIgnoreCase);
            return p != 0 ? p : string.Compare(a.EditorId, b.EditorId, StringComparison.OrdinalIgnoreCase);
        });

        _allListSummaries.AddRange(_summaryByKey.Values);
        _allListSummaries.Sort((a, b) =>
        {
            var p = string.Compare(a.WinningPlugin, b.WinningPlugin, StringComparison.OrdinalIgnoreCase);
            return p != 0 ? p : string.Compare(a.EditorId, b.EditorId, StringComparison.OrdinalIgnoreCase);
        });

        // Build reverse index: item FormKey -> leveled lists containing it (directly or via sublists).
        BuildSingleItemCatalogAndReverseIndex();

        // Release large constructor-only reachability caches to cut steady-state memory usage.
        _allArmorKeysCache.Clear();
        _allArmorKeysCache.TrimExcess();
        _allWeaponKeysCache.Clear();
        _allWeaponKeysCache.TrimExcess();
        _allAmmoKeysCache.Clear();
        _allAmmoKeysCache.TrimExcess();
        _hasArmorCache.Clear();
        _hasArmorCache.TrimExcess();

        var analysisMs = swAnalysis.Elapsed.TotalMilliseconds;
        var totalMs = swTotal.Elapsed.TotalMilliseconds;
        Timings = new LoadTimingBreakdown(
            SourceInitMs: 0,
            VfsIndexMs: 0,
            StringsStageMs: stringsMs,
            PluginLoadMs: pluginMs,
            ListAnalysisMs: analysisMs,
            DbSaveMs: 0,
            TotalMs: totalMs);

        Stats = new CatalogStats(
            TotalLeveledLists: _lvlis.Count,
            ArmorLeveledLists: _armorListSummaries.Count,
            BaseGameTotalLeveledLists: baseTotal,
            BaseGameArmorLeveledLists: baseArmor,
            TotalArmors: _armors.Count,
            UniqueVisualLooks: uniqueLooks.Count,
            SkippedPlugins: logger?.SkippedPlugins.Count ?? 0,
            LoadTimeMs: totalMs,
            WeaponLeveledLists: _weaponListSummaries.Count,
            MixedArmorWeaponLeveledLists: mixedLists,
            BaseGameWeaponLeveledLists: baseWeaponLists,
            TotalWeapons: _weapons.Count,
            TotalAmmo: _ammo.Count,
            UniqueWeaponModels: uniqueWeaponModels.Count,
            UniqueAmmoModels: uniqueAmmoModels.Count);
    }

    public bool TryGetRawLvli(FormKey key, out RawLvliSnapshot snapshot)
        => _lvlis.TryGetValue(key, out snapshot!);

    public IEnumerable<RawLvliSnapshot> EnumerateAllArmorRawLvlis()
    {
        foreach (var s in _armorListSummaries)
        {
            if (FormKey.TryFactory(s.FormKeyString, out var fk) && _lvlis.TryGetValue(fk, out var snap))
            {
                yield return snap;
            }
        }
    }

    public bool TryGetGlobalValue(FormKey key, out float value)
        => _globals.TryGetValue(key, out value);

    public LeveledListSummary? FindListByEditorId(string editorId)
        => _allListSummaries.FirstOrDefault(l => string.Equals(l.EditorId, editorId, StringComparison.OrdinalIgnoreCase));

    public IReadOnlyList<ContainingListRef> GetContainingLists(string itemFormKeyString)
    {
        if (!FormKey.TryFactory(itemFormKeyString, out var fk)) return Array.Empty<ContainingListRef>();
        return _containingListsByItem.TryGetValue(fk, out var list) ? list : Array.Empty<ContainingListRef>();
    }

    public SingleItemSummary? GetSingleItem(string itemFormKeyString)
    {
        if (!FormKey.TryFactory(itemFormKeyString, out var fk)) return null;
        return _singleItemByKey.TryGetValue(fk, out var item) ? item : null;
    }

    public (IReadOnlyList<ResolvedMeshPart> Parts, WeaponCategory? Category, bool IsAmmoFallback) ResolveWeaponCardGeometry(ArmorCardModel card)
    {
        if (!FormKey.TryFactory(card.BaseFormKeyString, out var fk))
            return (Array.Empty<ResolvedMeshPart>(), card.WeaponCategory, card.IsAmmoFallbackModel);

        if (card.Kind == CardKind.Ammo)
        {
            var vis = ResolveAmmoVisuals(fk);
            return (vis?.Parts ?? Array.Empty<ResolvedMeshPart>(), WeaponCategory.Ammo, vis?.UsedAmmoFallbackModel ?? card.IsAmmoFallbackModel);
        }

        var wVis = ResolveWeaponVisuals(fk);
        return (wVis?.Parts ?? Array.Empty<ResolvedMeshPart>(), wVis?.Category ?? card.WeaponCategory, false);
    }

    public (IReadOnlyList<ResolvedMeshPart> Parts, bool IsWeaponOrAmmo, bool IsShield, bool IsJewelry, bool IsRing, WeaponCategory? WeaponCategory, bool IsAmmoFallback, bool HasFemaleModel)
        ResolveSingleItemGeometry(string itemFormKeyString, RenderGender gender = RenderGender.Male)
    {
        if (!FormKey.TryFactory(itemFormKeyString, out var fk))
            return (Array.Empty<ResolvedMeshPart>(), false, false, false, false, null, false, false);

        if (_weapons.ContainsKey(fk))
        {
            var wVis = ResolveWeaponVisuals(fk);
            return (wVis?.Parts ?? Array.Empty<ResolvedMeshPart>(), true, false, false, false, wVis?.Category, false, false);
        }
        if (_ammo.ContainsKey(fk))
        {
            var aVis = ResolveAmmoVisuals(fk);
            return (aVis?.Parts ?? Array.Empty<ResolvedMeshPart>(), true, false, false, false, WeaponCategory.Ammo, aVis?.UsedAmmoFallbackModel ?? false, false);
        }
        if (_armors.TryGetValue(fk, out var ar))
        {
            var cat = ClassifyArmorBrowseCategory(ar);
            var isJewelry = cat is ItemBrowseCategory.Necklace or ItemBrowseCategory.Ring or ItemBrowseCategory.Circlet;
            var isRing = cat == ItemBrowseCategory.Ring;
            var isShield = cat == ItemBrowseCategory.Shield;
            var (hasFemale, _) = CheckFemaleModelAvailability([fk]);
            var vis = ResolveArmorVisuals(fk, isJewelry ? RenderGender.Male : gender);
            return (vis?.Parts ?? Array.Empty<ResolvedMeshPart>(), false, isShield, isJewelry, isRing, null, false, hasFemale);
        }
        return (Array.Empty<ResolvedMeshPart>(), false, false, false, false, null, false, false);
    }

    private void BuildSingleItemCatalogAndReverseIndex()
    {
        _containingListsByItem.Clear();
        _allSingleItems.Clear();
        _singleItemByKey.Clear();

        void AddContaining(FormKey itemKey, ContainingListRef listRef)
        {
            if (!_containingListsByItem.TryGetValue(itemKey, out var list))
            {
                list = new List<ContainingListRef>(2);
                _containingListsByItem[itemKey] = list;
            }
            list.Add(listRef);
        }

        foreach (var sum in _allListSummaries)
        {
            if (!FormKey.TryFactory(sum.FormKeyString, out var lfk)) continue;
            var listRef = new ContainingListRef(sum.FormKeyString, sum.EditorId, sum.DefaultName, sum.WinningPlugin);

            if (_allArmorKeysCache.TryGetValue(lfk, out var arSet))
            {
                foreach (var ak in arSet) AddContaining(ak, listRef);
            }
            if (_allWeaponKeysCache.TryGetValue(lfk, out var wSet))
            {
                foreach (var wk in wSet) AddContaining(wk, listRef);
            }
            if (_allAmmoKeysCache.TryGetValue(lfk, out var aSet))
            {
                foreach (var amk in aSet) AddContaining(amk, listRef);
            }
        }

        foreach (var ar in _armors.Values)
        {
            if (ar.IsNonPlayable || string.IsNullOrWhiteSpace(ar.Name)) continue;
            var cat = ClassifyArmorBrowseCategory(ar);
            var isJewelry = cat is ItemBrowseCategory.Necklace or ItemBrowseCategory.Ring or ItemBrowseCategory.Circlet;
            var isRing = cat == ItemBrowseCategory.Ring;
            var enchName = string.Empty;
            IReadOnlyList<EnchantmentEffectView> enchEffects = Array.Empty<EnchantmentEffectView>();
            if (ar.EnchantmentKey is { } ek)
            {
                (enchName, enchEffects) = ResolveEnchantmentDetails(ek);
            }
            var count = _containingListsByItem.TryGetValue(ar.Key, out var cList) ? cList.Count : 0;
            var item = new SingleItemSummary(
                ar.Key.ToString(),
                ar.EditorId,
                ar.Name,
                ar.Plugin,
                cat,
                FormatBrowseCategoryLabel(cat),
                IsWeapon: false,
                IsAmmo: false,
                IsJewelry: isJewelry,
                IsRing: isRing,
                HasEnchantment: ar.EnchantmentKey is not null,
                HasFemaleModel: !isJewelry,
                ArmorRating: ar.ArmorRating,
                Damage: 0f,
                Speed: 0f,
                Reach: 0f,
                Stagger: 0f,
                CriticalDamage: 0,
                Weight: ar.Weight,
                Value: ar.Value,
                Handedness: string.Empty,
                SlotSummary: FormatSlotSummary(ar.SlotFlags),
                EnchantmentName: enchName,
                EnchantmentCharge: 0,
                EnchantmentEffects: enchEffects,
                ContainingListCount: count);
            _allSingleItems.Add(item);
            _singleItemByKey[ar.Key] = item;
        }

        foreach (var rawW in _weapons.Values)
        {
            var w = ResolveEffectiveWeapon(rawW);
            if (w.IsNonPlayable || string.IsNullOrWhiteSpace(w.Name)) continue;
            var wCat = ClassifyWeapon(w);
            var bCat = ToBrowseCategory(wCat);
            var enchName = string.Empty;
            IReadOnlyList<EnchantmentEffectView> enchEffects = Array.Empty<EnchantmentEffectView>();
            if (w.EnchantmentKey is { } ek)
            {
                (enchName, enchEffects) = ResolveEnchantmentDetails(ek);
            }
            var count = _containingListsByItem.TryGetValue(w.Key, out var cList) ? cList.Count : 0;
            var item = new SingleItemSummary(
                w.Key.ToString(),
                w.EditorId,
                w.Name,
                w.Plugin,
                bCat,
                FormatBrowseCategoryLabel(bCat),
                IsWeapon: true,
                IsAmmo: false,
                IsJewelry: false,
                IsRing: false,
                HasEnchantment: w.EnchantmentKey is not null,
                HasFemaleModel: false,
                ArmorRating: 0f,
                Damage: w.Damage,
                Speed: w.Speed,
                Reach: w.Reach,
                Stagger: w.Stagger,
                CriticalDamage: w.CriticalDamage,
                Weight: w.Weight,
                Value: w.Value,
                Handedness: FormatWeaponHandedness(wCat),
                SlotSummary: string.Empty,
                EnchantmentName: enchName,
                EnchantmentCharge: w.EnchantmentAmount,
                EnchantmentEffects: enchEffects,
                ContainingListCount: count);
            _allSingleItems.Add(item);
            _singleItemByKey[w.Key] = item;
        }

        foreach (var am in _ammo.Values)
        {
            if (am.IsNonPlayable || string.IsNullOrWhiteSpace(am.Name)) continue;
            var count = _containingListsByItem.TryGetValue(am.Key, out var cList) ? cList.Count : 0;
            var item = new SingleItemSummary(
                am.Key.ToString(),
                am.EditorId,
                am.Name,
                am.Plugin,
                ItemBrowseCategory.Ammo,
                "Ammo",
                IsWeapon: false,
                IsAmmo: true,
                IsJewelry: false,
                IsRing: false,
                HasEnchantment: false,
                HasFemaleModel: false,
                ArmorRating: 0f,
                Damage: am.Damage,
                Speed: 0f,
                Reach: 0f,
                Stagger: 0f,
                CriticalDamage: 0,
                Weight: am.Weight,
                Value: am.Value,
                Handedness: am.IsBolt ? "Bolt" : "Arrow",
                SlotSummary: string.Empty,
                EnchantmentName: string.Empty,
                EnchantmentCharge: 0,
                EnchantmentEffects: Array.Empty<EnchantmentEffectView>(),
                ContainingListCount: count);
            _allSingleItems.Add(item);
            _singleItemByKey[am.Key] = item;
        }

        _allSingleItems.Sort((a, b) =>
        {
            var c = string.Compare(a.DefaultName, b.DefaultName, StringComparison.OrdinalIgnoreCase);
            return c != 0 ? c : string.Compare(a.WinningPlugin, b.WinningPlugin, StringComparison.OrdinalIgnoreCase);
        });
    }

    private static ItemBrowseCategory ToBrowseCategory(WeaponCategory cat) => cat switch
    {
        WeaponCategory.Sword => ItemBrowseCategory.Sword,
        WeaponCategory.Axe => ItemBrowseCategory.Axe,
        WeaponCategory.Mace => ItemBrowseCategory.Mace,
        WeaponCategory.Dagger => ItemBrowseCategory.Dagger,
        WeaponCategory.Greatsword => ItemBrowseCategory.Greatsword,
        WeaponCategory.Battleaxe => ItemBrowseCategory.Battleaxe,
        WeaponCategory.Warhammer => ItemBrowseCategory.Warhammer,
        WeaponCategory.Bow => ItemBrowseCategory.Bow,
        WeaponCategory.Crossbow => ItemBrowseCategory.Crossbow,
        WeaponCategory.Staff => ItemBrowseCategory.Staff,
        WeaponCategory.Ammo => ItemBrowseCategory.Ammo,
        _ => ItemBrowseCategory.Other
    };

    public static string FormatBrowseCategoryLabel(ItemBrowseCategory cat) => cat switch
    {
        ItemBrowseCategory.HeavyArmor => "Heavy armor",
        ItemBrowseCategory.LightArmor => "Light armor",
        ItemBrowseCategory.Clothing => "Clothes",
        ItemBrowseCategory.Shield => "Shield",
        ItemBrowseCategory.Necklace => "Necklace",
        ItemBrowseCategory.Ring => "Ring",
        ItemBrowseCategory.Circlet => "Circlet",
        ItemBrowseCategory.Sword => "Sword",
        ItemBrowseCategory.Axe => "Axe",
        ItemBrowseCategory.Mace => "Mace",
        ItemBrowseCategory.Dagger => "Dagger",
        ItemBrowseCategory.Greatsword => "Greatsword",
        ItemBrowseCategory.Battleaxe => "Battleaxe",
        ItemBrowseCategory.Warhammer => "Warhammer",
        ItemBrowseCategory.Bow => "Bow",
        ItemBrowseCategory.Crossbow => "Crossbow",
        ItemBrowseCategory.Staff => "Staff",
        ItemBrowseCategory.Ammo => "Ammo",
        _ => "Other"
    };

    private static string FormatWeaponHandedness(WeaponCategory cat) => cat switch
    {
        WeaponCategory.Greatsword or WeaponCategory.Battleaxe or WeaponCategory.Warhammer or WeaponCategory.Bow or WeaponCategory.Crossbow => "Two-handed",
        WeaponCategory.Sword or WeaponCategory.Axe or WeaponCategory.Mace or WeaponCategory.Dagger or WeaponCategory.Staff => "One-handed",
        WeaponCategory.Ammo => "Ammo",
        _ => "Other"
    };

    public int CountLeveledArmorLists()
    {
        var count = 0;
        foreach (var s in _armorListSummaries)
        {
            if (FormKey.TryFactory(s.FormKeyString, out var fk) && ComputeLevelRanges(fk).Count > 1)
            {
                count++;
            }
        }
        return count;
    }

    public IReadOnlyList<LevelRangeOption> ComputeLevelRanges(FormKey rootKey)
    {
        if (!_lvlis.ContainsKey(rootKey))
        {
            return [new LevelRangeOption(1, null, "1 and up", 1)];
        }

        // Gather every entry level across the root list and all reachable sublists.
        var breakpoints = new SortedSet<int> { 1 };
        var visited = new HashSet<FormKey>();
        void CollectLevels(FormKey key)
        {
            if (!visited.Add(key) || !_lvlis.TryGetValue(key, out var list)) return;
            foreach (var e in list.Entries)
            {
                if (e.Level >= 1) breakpoints.Add(e.Level);
                if (_lvlis.ContainsKey(e.ReferenceKey)) CollectLevels(e.ReferenceKey);
            }
        }
        CollectLevels(rootKey);

        var levels = breakpoints.ToArray();
        var merged = new List<(int Min, string Sig)>();
        for (var i = 0; i < levels.Length; i++)
        {
            var lv = levels[i];
            var sig = BuildLevelResultSignature(rootKey, lv, new HashSet<FormKey>());
            if (merged.Count > 0 && merged[^1].Sig == sig)
            {
                continue;
            }
            merged.Add((lv, sig));
        }

        var result = new List<LevelRangeOption>(merged.Count);
        for (var i = 0; i < merged.Count; i++)
        {
            var min = merged[i].Min;
            int? max = i + 1 < merged.Count ? merged[i + 1].Min - 1 : null;
            var label = max is null
                ? $"{min} and up"
                : (min == max.Value ? $"{min}" : $"{min}-{max.Value}");
            result.Add(new LevelRangeOption(min, max, label, min));
        }

        return result;
    }

    private string BuildLevelResultSignature(FormKey lvliKey, int level, HashSet<FormKey> visiting)
    {
        if (!_lvlis.TryGetValue(lvliKey, out var lvli)) return string.Empty;
        if (!visiting.Add(lvliKey)) return $"loop:{lvliKey}";
        try
        {
            var ctx = DropChanceCalculator.CreateContext(lvli, _globals, level, _levelDifferenceMax);
            var sb = new System.Text.StringBuilder();
            sb.Append(lvliKey).Append(':');
            if (ctx.ChanceNoneUnknown) sb.Append("unk;");
            else sb.Append(ctx.ChanceNonePercent?.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture)).Append(';');

            var eligible = lvli.Entries.Where(e => DropChanceCalculator.IsEntryEligible(ctx, e.Level)).ToList();
            sb.Append(eligible.Count).Append('|');
            foreach (var e in eligible.OrderBy(x => x.ReferenceKey.ToString()).ThenBy(x => x.Count))
            {
                sb.Append(e.ReferenceKey).Append('x').Append(e.Count).Append(',');
                if (_lvlis.ContainsKey(e.ReferenceKey))
                {
                    sb.Append('(').Append(BuildLevelResultSignature(e.ReferenceKey, level, visiting)).Append(')');
                }
            }
            return sb.ToString();
        }
        finally
        {
            visiting.Remove(lvliKey);
        }
    }

    public LeveledListDetail? BuildListDetail(string formKeyString, int? playerLevel = null)
    {
        if (!FormKey.TryFactory(formKeyString, out var fk) || !_lvlis.TryGetValue(fk, out var lvli))
        {
            return null;
        }

        if (!_summaryByKey.TryGetValue(fk, out var summary))
        {
            return null;
        }

        var levelRanges = ComputeLevelRanges(fk);
        // Open on the highest level range by default when no explicit level is requested.
        var effectiveLevel = playerLevel is { } pl
            ? Math.Max(1, pl)
            : levelRanges[^1].SampleLevel;

        var chanceCtx = DropChanceCalculator.CreateContext(lvli, _globals, effectiveLevel, _levelDifferenceMax);

        var linkedCards = new List<LinkedListCardModel>();
        var linkedEntriesByKey = new Dictionary<FormKey, List<RawLvliEntry>>();
        foreach (var entry in lvli.Entries)
        {
            if (!_summaryByKey.ContainsKey(entry.ReferenceKey)) continue;
            if (!linkedEntriesByKey.TryGetValue(entry.ReferenceKey, out var elist))
            {
                elist = new List<RawLvliEntry>();
                linkedEntriesByKey[entry.ReferenceKey] = elist;
            }
            elist.Add(entry);
        }

        var linkedPreviewCards = new List<ArmorCardModel>();
        var seenPreviewIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var kv in linkedEntriesByKey)
        {
            var childSum = _summaryByKey[kv.Key];
            var chance = DropChanceCalculator.ComputeForEntries(chanceCtx, kv.Value);
            var lowest = kv.Value.Min(e => e.Level);
            string? setCardId = childSum.IsFullSetList ? $"set:{kv.Key}" : null;
            if (setCardId is null && _lvlis.TryGetValue(kv.Key, out var childLvli))
            {
                var firstSubSet = childLvli.Entries
                    .Select(e => e.ReferenceKey)
                    .FirstOrDefault(r => _lvlis.ContainsKey(r) && IsFullSetList(r));
                if (!firstSubSet.IsNull)
                {
                    setCardId = $"set:{firstSubSet}";
                }
            }

            string? previewCardId = null;
            var previewIsWeapon = childSum.DirectAndNestedArmorCount == 0 &&
                (childSum.DirectAndNestedWeaponCount > 0 || childSum.DirectAndNestedAmmoCount > 0);
            if (setCardId is null)
            {
                var previewCard = BuildLinkedListPreviewCard(kv.Key, effectiveLevel, weaponOrAmmoOnly: previewIsWeapon);
                if (previewCard is not null)
                {
                    previewCardId = previewCard.CardId;
                    previewIsWeapon = previewCard.Kind is CardKind.Weapon or CardKind.Ammo;
                    if (seenPreviewIds.Add(previewCard.CardId))
                    {
                        linkedPreviewCards.Add(previewCard);
                    }
                }
            }

            var childAnyDrop = ComputeListAnyDropChancePercent(kv.Key, effectiveLevel, new HashSet<FormKey> { lvli.FormKey });
            var combinedChance = DropChanceCalculator.CombineNestedChance(chance.DropChancePercent, childAnyDrop);
            var chanceNote = chance.ChanceNote;
            if (combinedChance is null && string.IsNullOrWhiteSpace(chanceNote))
            {
                chanceNote = "Child list drop chance is unknown";
            }
            else if (childAnyDrop is not null && childAnyDrop.Value < 99.95 && chance.DropChancePercent is not null)
            {
                chanceNote = $"{chance.DropChancePercent:0.#}% entry × {childAnyDrop.Value:0.#}% child list";
            }
            var hasGenderedArmor = ComputeListHasGenderedArmor(kv.Key, new HashSet<FormKey> { lvli.FormKey });

            linkedCards.Add(new LinkedListCardModel(
                childSum.FormKeyString,
                childSum.EditorId,
                childSum.DefaultName,
                childSum.DirectAndNestedArmorCount,
                childSum.IsFullSetList,
                chance.TotalEntryCount,
                chance.MaxItemCount,
                lowest,
                combinedChance,
                combinedChance,
                chanceNote,
                setCardId,
                childSum.FullSetCount,
                childSum.DirectAndNestedWeaponCount,
                childSum.DirectAndNestedAmmoCount,
                previewCardId,
                previewIsWeapon,
                hasGenderedArmor));
        }

        var cards = new List<ArmorCardModel>();
        var isUseAll = chanceCtx.IsUseAll;
        var isSelfFullSetList = isUseAll && IsFullSetList(lvli.FormKey);

        if (isSelfFullSetList)
        {
            // Opening a UseAll full-set list directly shows its individual armor pieces (never itself nested inside itself,
            // and never "No preview" armor-piece-sublist cards). Each piece keeps SourceSublistKey so "Open this list" still works.
            // Preserve nested sublists that contain weapons or ammo (or were not expanded as armor pieces) so mixed UseAll
            // lists never silently drop weapon/ammo sublists.
            var selfPieces = BuildIndividualCardsForUseAllSet(lvli, chanceCtx);
            cards.AddRange(selfPieces);
            var expandedArmorSublists = new HashSet<string>(
                selfPieces.Where(p => !string.IsNullOrWhiteSpace(p.SourceSublistKey)).Select(p => p.SourceSublistKey!),
                StringComparer.OrdinalIgnoreCase);
            linkedCards.RemoveAll(lk =>
                lk.WeaponCount == 0 &&
                lk.AmmoCount == 0 &&
                expandedArmorSublists.Contains(lk.FormKeyString));
            // Keep any direct weapons or ammo in a mixed UseAll list beside the armor pieces.
            AddDirectWeaponAndAmmoCards(lvli, chanceCtx, cards);
        }
        else
        {
            // Collect direct armors + full-set sublist entries (for pick-one lists of full sets).
            var directArmorBuckets = new Dictionary<string, DirectArmorBucket>(StringComparer.OrdinalIgnoreCase);
            var setCardBuckets = new Dictionary<FormKey, List<RawLvliEntry>>();

            foreach (var entry in lvli.Entries)
            {
                if (_armors.TryGetValue(entry.ReferenceKey, out var ar))
                {
                    AddToDirectBucket(directArmorBuckets, ar, entry);
                }
                else if (_lvlis.TryGetValue(entry.ReferenceKey, out var subLvli) &&
                         (subLvli.Flags & LeveledItem.Flag.UseAll) != 0 &&
                         IsFullSetList(subLvli.FormKey))
                {
                    if (!setCardBuckets.TryGetValue(subLvli.FormKey, out var list))
                    {
                        list = new List<RawLvliEntry>();
                        setCardBuckets[subLvli.FormKey] = list;
                    }
                    list.Add(entry);
                }
            }

            foreach (var kv in setCardBuckets)
            {
                var subLvli = _lvlis[kv.Key];
                var parentChance = DropChanceCalculator.ComputeForEntries(chanceCtx, kv.Value);
                var subCtx = DropChanceCalculator.CreateContext(subLvli, _globals, chanceCtx.PlayerLevel, _levelDifferenceMax);
                var subOwnDrop = subCtx.ChanceNoneUnknown ? (double?)null : Math.Max(0.0, 100.0 - (subCtx.ChanceNonePercent ?? 0.0));
                var totalChance = DropChanceCalculator.CombineNestedChance(parentChance.DropChancePercent, subOwnDrop);
                var occ = kv.Value.Select(e => new LevelCountEntry(e.Level, e.Count)).ToArray();

                var (setCard, shields) = BuildFullSetCard(
                    subLvli,
                    occ,
                    subCtx,
                    parentEntryCount: parentChance.TotalEntryCount,
                    parentMaxItemCount: parentChance.MaxItemCount,
                    parentChancePercent: parentChance.DropChancePercent,
                    parentChanceNote: parentChance.ChanceNote,
                    sourceSublistKey: subLvli.FormKey.ToString(),
                    parentTotalChancePercent: totalChance);
                if (setCard is not null)
                {
                    cards.Add(setCard);
                }
                foreach (var sh in shields)
                {
                    if (!cards.Any(c => c.BaseFormKeyString == sh.BaseFormKeyString))
                    {
                        cards.Add(sh);
                    }
                }
            }

            foreach (var bucket in directArmorBuckets.Values)
            {
                cards.Add(FinalizeDirectBucket(bucket, chanceCtx));
            }

            AddDirectWeaponAndAmmoCards(lvli, chanceCtx, cards);
        }

        cards.Sort((a, b) =>
        {
            var setCmp = (b.Kind == CardKind.FullSet ? 1 : 0).CompareTo(a.Kind == CardKind.FullSet ? 1 : 0);
            if (setCmp != 0) return setCmp;
            var chCmp = (b.DropChancePercent ?? -1).CompareTo(a.DropChancePercent ?? -1);
            if (chCmp != 0) return chCmp;
            var lvlCmp = a.LowestLevel.CompareTo(b.LowestLevel);
            return lvlCmp != 0 ? lvlCmp : string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
        });

        // Compute entries excluded at the active level range (only level-gated, not 100% ChanceNone).
        var notAtThisLevel = new List<NotAtThisLevelEntry>();
        foreach (var card in cards)
        {
            if (card.DropChancePercent is 0 && card.Occurrences.Count > 0 && (chanceCtx.ChanceNonePercent ?? 0) < 100.0)
            {
                notAtThisLevel.Add(new NotAtThisLevelEntry(
                    card.Name,
                    card.EditorId,
                    FormatExcludedLevelReason(lvli, card.Occurrences, chanceCtx)));
            }
        }
        foreach (var lk in linkedCards)
        {
            if (lk.DropChancePercent is 0 && (chanceCtx.ChanceNonePercent ?? 0) < 100.0)
            {
                if (FormKey.TryFactory(lk.FormKeyString, out var lfk))
                {
                    var occ = lvli.Entries.Where(e => e.ReferenceKey == lfk).Select(e => new LevelCountEntry(e.Level, e.Count)).ToArray();
                    if (occ.Length > 0)
                    {
                        notAtThisLevel.Add(new NotAtThisLevelEntry(
                            lk.DisplayName,
                            lk.EditorId,
                            FormatExcludedLevelReason(lvli, occ, chanceCtx)));
                    }
                }
            }
        }

        // Count hidden non-armor/non-weapon/non-ammo entries (their rows stay inside lvli.Entries so drop chances remain accurate).
        var hiddenNonArmorCount = 0;
        var hiddenCategories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var earliestItemLevel = int.MaxValue;

        foreach (var e in lvli.Entries)
        {
            if (_armors.ContainsKey(e.ReferenceKey) ||
                _weapons.ContainsKey(e.ReferenceKey) ||
                _ammo.ContainsKey(e.ReferenceKey) ||
                _summaryByKey.ContainsKey(e.ReferenceKey))
            {
                if (e.Level < earliestItemLevel) earliestItemLevel = e.Level;
                continue;
            }

            hiddenNonArmorCount++;
            CollectNonArmorCategories(e.ReferenceKey, hiddenCategories, new HashSet<FormKey>());
        }

        string? hiddenNonArmorNote = null;
        if (hiddenNonArmorCount > 0)
        {
            var catText = hiddenCategories.Count > 0
                ? $" ({string.Join(", ", hiddenCategories.OrderBy(c => c, StringComparer.OrdinalIgnoreCase))})"
                : string.Empty;
            var noun = hiddenNonArmorCount == 1 ? "entry" : "entries";
            var verb = hiddenNonArmorCount == 1 ? "is" : "are";
            hiddenNonArmorNote = $"{hiddenNonArmorCount} other {noun}{catText} {verb} not shown. Their drop chance stays counted.";
        }

        string? emptyAtLevelMsg = null;
        var anyActiveDrop = cards.Any(c => c.DropChancePercent is null || c.DropChancePercent > 0) ||
            linkedCards.Any(l => l.DropChancePercent is null || l.DropChancePercent > 0);
        if (!anyActiveDrop && earliestItemLevel < int.MaxValue && earliestItemLevel > effectiveLevel)
        {
            var subject = summary.HasArmor && (summary.HasWeapon || summary.HasAmmo)
                ? "No armor or weapons drop"
                : (summary.HasWeapon || summary.HasAmmo ? "No weapons or ammo drop" : "No armor drops");
            emptyAtLevelMsg = $"{subject} before level {earliestItemLevel}.";
        }

        string? picksNote = null;
        if (isUseAll && !isSelfFullSetList && lvli.Entries.Count(e => DropChanceCalculator.IsEntryEligible(chanceCtx, e.Level) &&
                _lvlis.TryGetValue(e.ReferenceKey, out var sub) && (sub.Flags & LeveledItem.Flag.UseAll) == 0) >= 2)
        {
            picksNote = "This list rolls multiple times; each percentage is per pick.";
        }

        return new LeveledListDetail(
            summary,
            linkedCards,
            cards,
            chanceCtx.PlayerLevel,
            chanceCtx.ChanceNonePercent,
            chanceCtx.ChanceNoneFromGlobal,
            chanceCtx.CalculateFromAllLevels,
            levelRanges,
            notAtThisLevel,
            emptyAtLevelMsg,
            picksNote,
            _levelDifferenceMax,
            hiddenNonArmorNote,
            hiddenNonArmorCount,
            linkedPreviewCards.Count > 0 ? linkedPreviewCards : null);
    }

    private ArmorCardModel? BuildLinkedListPreviewCard(FormKey lvliKey, int effectiveLevel, bool weaponOrAmmoOnly)
    {
        // First pass: respect level eligibility at effectiveLevel; second pass: fall back to any reachable item.
        var picked = FindFirstVisiblePreviewCard(lvliKey, effectiveLevel, weaponOrAmmoOnly, enforceLevel: true, new HashSet<FormKey>())
            ?? FindFirstVisiblePreviewCard(lvliKey, effectiveLevel, weaponOrAmmoOnly, enforceLevel: false, new HashSet<FormKey>());
        return picked;
    }

    private ArmorCardModel? FindFirstVisiblePreviewCard(
        FormKey lvliKey,
        int effectiveLevel,
        bool weaponOrAmmoOnly,
        bool enforceLevel,
        HashSet<FormKey> visiting)
    {
        if (!visiting.Add(lvliKey) || !_lvlis.TryGetValue(lvliKey, out var lvli))
        {
            return null;
        }

        try
        {
            var ctx = enforceLevel ? DropChanceCalculator.CreateContext(lvli, _globals, effectiveLevel, _levelDifferenceMax) : null;
            foreach (var entry in lvli.Entries)
            {
                if (ctx is not null && !DropChanceCalculator.IsEntryEligible(ctx, entry.Level))
                {
                    continue;
                }

                var rk = entry.ReferenceKey;
                if (_weapons.TryGetValue(rk, out var rawW))
                {
                    var eff = ResolveEffectiveWeapon(rawW);
                    if (string.IsNullOrWhiteSpace(eff.ModelPath)) continue;
                    var wCat = ClassifyWeapon(eff);
                    return new ArmorCardModel(
                        CardId: $"linkprev:{eff.Key}",
                        Kind: CardKind.Weapon,
                        Name: eff.Name,
                        BaseFormKeyString: eff.Key.ToString(),
                        WinningPlugin: eff.Plugin,
                        ArmorType: FormatBrowseCategoryLabel(ToBrowseCategory(wCat)),
                        SlotSummary: FormatWeaponHandedness(wCat),
                        IsShield: false,
                        LowestLevel: entry.Level,
                        Occurrences: [new LevelCountEntry(entry.Level, entry.Count)],
                        EnchantedVariants: Array.Empty<EnchantedVariantView>(),
                        SetPieces: Array.Empty<SetPieceSummary>(),
                        ExtraSameSlotNotes: Array.Empty<string>(),
                        ComponentArmorKeys: Array.Empty<FormKey>(),
                        MissingBodyFallbackSlots: Array.Empty<string>(),
                        CacheKeyHint: $"{eff.Key}|{eff.ModelPath}",
                        HasFemaleModel: false,
                        FemaleModelNote: null,
                        WeaponCategory: wCat,
                        WeaponHandedness: FormatWeaponHandedness(wCat),
                        Damage: eff.Damage,
                        Speed: eff.Speed,
                        Reach: eff.Reach,
                        Stagger: eff.Stagger,
                        CriticalDamage: eff.CriticalDamage,
                        Weight: eff.Weight,
                        Value: eff.Value,
                        IsJewelry: false,
                        HasEnchantment: eff.EnchantmentKey is not null,
                        EditorId: eff.EditorId);
                }

                if (_ammo.TryGetValue(rk, out var am))
                {
                    var (mp, _, fromProj) = ResolveAmmoModel(am);
                    if (string.IsNullOrWhiteSpace(mp)) continue;
                    return new ArmorCardModel(
                        CardId: $"linkprev:{am.Key}",
                        Kind: CardKind.Ammo,
                        Name: am.Name,
                        BaseFormKeyString: am.Key.ToString(),
                        WinningPlugin: am.Plugin,
                        ArmorType: "Ammo",
                        SlotSummary: am.IsBolt ? "Bolt" : "Arrow",
                        IsShield: false,
                        LowestLevel: entry.Level,
                        Occurrences: [new LevelCountEntry(entry.Level, entry.Count)],
                        EnchantedVariants: Array.Empty<EnchantedVariantView>(),
                        SetPieces: Array.Empty<SetPieceSummary>(),
                        ExtraSameSlotNotes: Array.Empty<string>(),
                        ComponentArmorKeys: Array.Empty<FormKey>(),
                        MissingBodyFallbackSlots: Array.Empty<string>(),
                        CacheKeyHint: $"{am.Key}|{mp}",
                        HasFemaleModel: false,
                        FemaleModelNote: null,
                        WeaponCategory: WeaponCategory.Ammo,
                        WeaponHandedness: am.IsBolt ? "Bolt" : "Arrow",
                        Damage: am.Damage,
                        Weight: am.Weight,
                        Value: am.Value,
                        IsJewelry: false,
                        HasEnchantment: false,
                        EditorId: am.EditorId,
                        IsAmmoFallbackModel: !fromProj);
                }

                if (!weaponOrAmmoOnly && _armors.TryGetValue(rk, out var ar))
                {
                    var browseCat = ClassifyArmorBrowseCategory(ar);
                    var isShield = browseCat == ItemBrowseCategory.Shield;
                    var isJewelry = browseCat is ItemBrowseCategory.Necklace or ItemBrowseCategory.Ring or ItemBrowseCategory.Circlet;
                    var isRing = browseCat == ItemBrowseCategory.Ring;
                    return new ArmorCardModel(
                        CardId: $"linkprev:{ar.Key}",
                        Kind: CardKind.SinglePiece,
                        Name: ar.Name,
                        BaseFormKeyString: ar.Key.ToString(),
                        WinningPlugin: ar.Plugin,
                        ArmorType: FormatArmorType(ar.ArmorType),
                        SlotSummary: FormatSlotSummary(ar.SlotFlags),
                        IsShield: isShield,
                        LowestLevel: entry.Level,
                        Occurrences: [new LevelCountEntry(entry.Level, entry.Count)],
                        EnchantedVariants: Array.Empty<EnchantedVariantView>(),
                        SetPieces: Array.Empty<SetPieceSummary>(),
                        ExtraSameSlotNotes: Array.Empty<string>(),
                        ComponentArmorKeys: [ar.Key],
                        MissingBodyFallbackSlots: Array.Empty<string>(),
                        CacheKeyHint: BuildVisualLookSignature(ar),
                        ArmorRating: ar.ArmorRating,
                        Weight: ar.Weight,
                        Value: ar.Value,
                        IsJewelry: isJewelry,
                        HasEnchantment: ar.EnchantmentKey is not null,
                        EditorId: ar.EditorId,
                        HasFemaleModel: false,
                        FemaleModelNote: null,
                        IsRing: isRing);
                }

                if (_lvlis.ContainsKey(rk))
                {
                    var nested = FindFirstVisiblePreviewCard(rk, effectiveLevel, weaponOrAmmoOnly, enforceLevel, visiting);
                    if (nested is not null) return nested;
                }
            }

            return null;
        }
        finally
        {
            visiting.Remove(lvliKey);
        }
    }

    private void CollectNonArmorCategories(FormKey key, HashSet<string> categories, HashSet<FormKey> visited)
    {
        if (!visited.Add(key)) return;
        if (_nonArmorItemCategories.TryGetValue(key, out var cat))
        {
            categories.Add(cat);
            return;
        }

        if (_lvlis.TryGetValue(key, out var sub))
        {
            foreach (var e in sub.Entries)
            {
                CollectNonArmorCategories(e.ReferenceKey, categories, visited);
            }
            return;
        }

        categories.Add("other items");
    }

    private string FormatExcludedLevelReason(RawLvliSnapshot lvli, IReadOnlyList<LevelCountEntry> occ, ListChanceContext ctx)
    {
        var lowest = occ.Min(o => o.Level);
        if (lowest > ctx.PlayerLevel)
        {
            return $"Starts at level {lowest}";
        }

        // Find the highest level below the active range where this entry was still eligible.
        var lastEligible = -1;
        var allLevels = lvli.Entries.Select(e => (int)e.Level).Append(1).Distinct().OrderBy(x => x).ToArray();
        for (var i = 0; i < allLevels.Length; i++)
        {
            var lv = allLevels[i];
            if (lv >= ctx.PlayerLevel) break;
            var testCtx = DropChanceCalculator.CreateContext(lvli, _globals, lv, _levelDifferenceMax);
            if (occ.Any(o => DropChanceCalculator.IsEntryEligible(testCtx, o.Level)))
            {
                var nextLv = i + 1 < allLevels.Length ? allLevels[i + 1] - 1 : lv;
                lastEligible = Math.Max(lastEligible, Math.Min(nextLv, ctx.PlayerLevel - 1));
            }
        }

        return lastEligible >= 1
            ? $"Stops after level {lastEligible}"
            : $"Outside level {ctx.PlayerLevel} range";
    }

    public (IReadOnlyList<ResolvedMeshPart> ArmorParts, IReadOnlyList<ResolvedMeshPart>? BareBodyFallbackParts, bool IsShield)
        ResolveCardGeometry(ArmorCardModel card, RenderGender gender = RenderGender.Male)
    {
        var armorParts = new List<ResolvedMeshPart>();
        var coveredHead = false;
        var coveredBody = false;
        var coveredHands = false;
        var coveredFeet = false;

        foreach (var key in card.ComponentArmorKeys)
        {
            if (!_armors.TryGetValue(key, out var ar)) continue;
            var vis = ResolveArmorVisuals(key, gender);
            if (vis is null || vis.Parts.Count == 0) continue;
            armorParts.AddRange(vis.Parts);

            if ((ar.SlotFlags & BipedObjectFlag.Head) != 0) coveredHead = true;
            if ((ar.SlotFlags & BipedObjectFlag.Body) != 0) coveredBody = true;
            if ((ar.SlotFlags & BipedObjectFlag.Hands) != 0) coveredHands = true;
            if ((ar.SlotFlags & BipedObjectFlag.Feet) != 0) coveredFeet = true;
        }

        if (card.Kind != CardKind.FullSet)
        {
            return (armorParts, null, card.IsShield);
        }

        var fallbacks = new List<ResolvedMeshPart>();
        var skinAll = gender == RenderGender.Female
            ? ResolveFemaleHumanSkinAndHead()
            : ResolveMaleHumanSkinAndHead();
        foreach (var sp in skinAll)
        {
            if (sp.EditorId.Contains("Torso", StringComparison.OrdinalIgnoreCase))
            {
                if (!coveredBody) fallbacks.Add(sp);
            }
            else if (sp.EditorId.Contains("Hands", StringComparison.OrdinalIgnoreCase))
            {
                if (!coveredHands) fallbacks.Add(sp);
            }
            else if (sp.EditorId.Contains("Feet", StringComparison.OrdinalIgnoreCase))
            {
                if (!coveredFeet) fallbacks.Add(sp);
            }
            else
            {
                // Head/Eyes/Eyebrows: show bare head unless a slot-30 head-replacing piece is worn.
                if (!coveredHead) fallbacks.Add(sp);
            }
        }

        return (armorParts, fallbacks, false);
    }

    public (bool HasFemaleModel, string? Note) CheckFemaleModelAvailability(IReadOnlyList<FormKey> armorKeys)
    {
        if (armorKeys.Count == 0) return (false, "No female model");
        var withFemale = 0;
        var missingNames = new List<string>();
        foreach (var key in armorKeys)
        {
            if (!_armors.TryGetValue(key, out var armor)) continue;
            var foundFemale = false;
            foreach (var armaKey in ResolveEffectiveArmatures(armor))
            {
                if (_armas.TryGetValue(armaKey, out var arma) &&
                    SupportsHumanRace(arma) &&
                    !string.IsNullOrWhiteSpace(arma.FemaleMesh))
                {
                    foundFemale = true;
                    break;
                }
            }
            if (foundFemale) withFemale++;
            else missingNames.Add(armor.Name);
        }

        if (withFemale == 0) return (false, "No female model");
        if (missingNames.Count > 0)
        {
            return (true, missingNames.Count == 1
                ? $"No female model for {missingNames[0]}"
                : $"No female model for {missingNames.Count} pieces");
        }
        return (true, null);
    }

    public ResolvedArmorVisuals? ResolveArmorVisuals(FormKey armorKey, RenderGender gender = RenderGender.Male)
    {
        lock (_visualLock)
        {
            if (_visualCache.TryGetValue((armorKey, gender), out var cached))
            {
                return cached;
            }
        }

        if (!_armors.TryGetValue(armorKey, out var armor))
        {
            return null;
        }

        var armatures = ResolveEffectiveArmatures(armor);
        var parts = new List<ResolvedMeshPart>();

        foreach (var armaKey in armatures)
        {
            if (!_armas.TryGetValue(armaKey, out var arma) || !SupportsHumanRace(arma))
            {
                continue;
            }

            // Strictly use female mesh when rendering female (do NOT substitute male armor mesh silently).
            var useMale = gender == RenderGender.Male
                ? !string.IsNullOrWhiteSpace(arma.MaleMesh)
                : false;
            var rawMesh = gender == RenderGender.Male
                ? (useMale ? arma.MaleMesh : arma.FemaleMesh)
                : arma.FemaleMesh;
            if (string.IsNullOrWhiteSpace(rawMesh))
            {
                continue;
            }

            var winningMesh = ResolveWeight100Mesh(rawMesh);
            if (winningMesh is null)
            {
                continue;
            }

            var altTextures = useMale ? arma.MaleAltTextures : arma.FemaleAltTextures;
            var skinTxst = useMale ? arma.MaleSkinTxst : arma.FemaleSkinTxst;
            var part = BuildResolvedMeshPart(arma.Key, arma.Plugin, arma.EditorId, rawMesh, winningMesh, altTextures, skinTxst);
            if (part is not null)
            {
                parts.Add(part);
            }
        }

        var result = new ResolvedArmorVisuals(armor.Key, armor.Plugin, armor.EditorId, armor.Name, parts);
        lock (_visualLock)
        {
            _visualCache[(armorKey, gender)] = result;
        }
        return result;
    }

    public IReadOnlyList<ResolvedMeshPart> ResolveMaleHumanSkinAndHead()
        => ResolveHumanSkinAndHead(RenderGender.Male);

    public IReadOnlyList<ResolvedMeshPart> ResolveFemaleHumanSkinAndHead()
        => ResolveHumanSkinAndHead(RenderGender.Female);

    private IReadOnlyList<ResolvedMeshPart> ResolveHumanSkinAndHead(RenderGender gender)
    {
        lock (_visualLock)
        {
            var cached = gender == RenderGender.Female ? _femaleSkinParts : _maleSkinParts;
            if (cached is not null) return cached;
        }

        var parts = new List<ResolvedMeshPart>();
        RaceSkinLite? race = null;
        if (_races.TryGetValue(NordRaceKey, out var nord)) race = nord;
        else if (_races.TryGetValue(DefaultRaceKey, out var def)) race = def;

        if (race?.SkinArmor is { } skinKey)
        {
            var skinVis = ResolveArmorVisuals(skinKey, gender);
            if (skinVis is not null) parts.AddRange(skinVis.Parts);
        }

        if (race is not null)
        {
            var headParts = gender == RenderGender.Female ? race.Value.FemaleHeadParts : race.Value.MaleHeadParts;
            var defaultFaceTxst = gender == RenderGender.Female ? race.Value.FemaleFaceTxst : race.Value.MaleFaceTxst;
            foreach (var hpKey in headParts)
            {
                if (!_headParts.TryGetValue(hpKey, out var hp) || string.IsNullOrWhiteSpace(hp.Mesh)) continue;
                if (hp.Type is not (HeadPart.TypeEnum.Face or HeadPart.TypeEnum.Eyes or HeadPart.TypeEnum.Eyebrows)) continue;

                var winningMesh = ResolveWeight100Mesh(hp.Mesh);
                if (winningMesh is null) continue;

                var txst = hp.TextureSet ?? (hp.Type == HeadPart.TypeEnum.Face ? defaultFaceTxst : null);
                var part = BuildResolvedMeshPart(hp.Key, hp.Plugin, hp.EditorId, hp.Mesh, winningMesh, Array.Empty<(string, int, FormKey)>(), txst);
                if (part is not null) parts.Add(part);
            }
        }

        lock (_visualLock)
        {
            if (gender == RenderGender.Female) _femaleSkinParts = parts;
            else _maleSkinParts = parts;
        }
        return parts;
    }

    private sealed class DirectArmorBucket
    {
        public required ArmorRec Representative;
        public readonly List<RawLvliEntry> BaseEntries = new();
        public readonly Dictionary<FormKey, (ArmorRec Armor, List<RawLvliEntry> Entries)> EnchantedEntries = new();
    }

    private void AddToDirectBucket(Dictionary<string, DirectArmorBucket> buckets, ArmorRec ar, RawLvliEntry entry)
    {
        var isEnchanted = ar.EnchantmentKey is not null;
        // Merge enchanted variants onto their base armor card; distinct unenchanted armors stay separate cards.
        var targetKey = isEnchanted ? GetBaseTemplateKey(ar) : ar.Key;
        var bucketKey = targetKey.ToString();

        if (!buckets.TryGetValue(bucketKey, out var bucket))
        {
            var rep = _armors.TryGetValue(targetKey, out var baseAr) ? baseAr : ar;
            bucket = new DirectArmorBucket { Representative = rep };
            buckets[bucketKey] = bucket;
        }

        if (isEnchanted)
        {
            if (!bucket.EnchantedEntries.TryGetValue(ar.Key, out var item))
            {
                item = (ar, new List<RawLvliEntry>());
                bucket.EnchantedEntries[ar.Key] = item;
            }
            item.Entries.Add(entry);
        }
        else
        {
            bucket.BaseEntries.Add(entry);
        }
    }

    private ArmorCardModel FinalizeDirectBucket(DirectArmorBucket bucket, ListChanceContext chanceCtx, double? parentChancePercent = null)
    {
        var rep = bucket.Representative;
        var allRaw = bucket.BaseEntries
            .Concat(bucket.EnchantedEntries.Values.SelectMany(v => v.Entries))
            .ToArray();
        var allOcc = allRaw
            .Select(e => new LevelCountEntry(e.Level, e.Count))
            .OrderBy(o => o.Level)
            .ThenBy(o => o.Count)
            .ToArray();

        var chance = DropChanceCalculator.ComputeForEntries(chanceCtx, allRaw);
        var totalChance = parentChancePercent is null
            ? chance.DropChancePercent
            : DropChanceCalculator.CombineNestedChance(parentChancePercent, chance.DropChancePercent);

        var enchViews = new List<EnchantedVariantView>(bucket.EnchantedEntries.Count);
        foreach (var kv in bucket.EnchantedEntries)
        {
            var ear = kv.Value.Armor;
            var eEntries = kv.Value.Entries;
            var eOcc = eEntries.Select(e => new LevelCountEntry(e.Level, e.Count)).OrderBy(o => o.Level).ToArray();
            var eChance = DropChanceCalculator.ComputeForEntries(chanceCtx, eEntries);
            var (enchName, effects) = ResolveEnchantmentDetails(ear.EnchantmentKey!.Value);
            enchViews.Add(new EnchantedVariantView(
                ear.Key.ToString(),
                ear.Plugin,
                ear.Name,
                enchName,
                eOcc[0].Level,
                eOcc,
                effects,
                eChance.TotalEntryCount,
                eChance.MaxItemCount,
                eChance.DropChancePercent));
        }

        var browseCat = ClassifyArmorBrowseCategory(rep);
        var isShield = browseCat == ItemBrowseCategory.Shield;
        var isJewelry = browseCat is ItemBrowseCategory.Necklace or ItemBrowseCategory.Ring or ItemBrowseCategory.Circlet;
        var isRing = browseCat == ItemBrowseCategory.Ring;
        var hasEnch = rep.EnchantmentKey is not null || enchViews.Count > 0;
        var cacheHint = BuildVisualLookSignature(rep);

        var (hasFemale, femaleNote) = isShield || isJewelry
            ? (false, (string?)null)
            : CheckFemaleModelAvailability([rep.Key]);
        return new ArmorCardModel(
            CardId: $"piece:{rep.Key}",
            Kind: CardKind.SinglePiece,
            Name: rep.Name,
            BaseFormKeyString: rep.Key.ToString(),
            WinningPlugin: rep.Plugin,
            ArmorType: FormatArmorType(rep.ArmorType),
            SlotSummary: FormatSlotSummary(rep.SlotFlags),
            IsShield: isShield,
            LowestLevel: allOcc.Length > 0 ? allOcc[0].Level : (short)1,
            Occurrences: allOcc,
            EnchantedVariants: enchViews.OrderBy(v => v.LowestLevel).ThenBy(v => v.Name).ToArray(),
            SetPieces: Array.Empty<SetPieceSummary>(),
            ExtraSameSlotNotes: Array.Empty<string>(),
            ComponentArmorKeys: [rep.Key],
            MissingBodyFallbackSlots: Array.Empty<string>(),
            CacheKeyHint: cacheHint,
            EntryCount: chance.TotalEntryCount,
            MaxItemCount: chance.MaxItemCount,
            DropChancePercent: chance.DropChancePercent,
            TotalDropChancePercent: totalChance,
            ChanceNote: chance.ChanceNote,
            MissingSlotsLabel: null,
            ArmorRating: rep.ArmorRating,
            Weight: rep.Weight,
            Value: rep.Value,
            IsJewelry: isJewelry,
            HasEnchantment: hasEnch,
            SourceSublistKey: null,
            EditorId: rep.EditorId,
            AnyPieceEnchantedChancePercent: hasEnch ? 100.0 : 0.0,
            SetEnchantedSummary: enchViews.Count > 0 ? $"{enchViews.Count} {(enchViews.Count == 1 ? "variant" : "variants")}" : (rep.EnchantmentKey is not null ? "Yes" : "No"),
            HasFemaleModel: hasFemale,
            FemaleModelNote: femaleNote,
            IsRing: isRing);
    }

    private List<ArmorCardModel> BuildIndividualCardsForUseAllSet(RawLvliSnapshot lvli, ListChanceContext chanceCtx)
    {
        var result = new List<ArmorCardModel>();
        var groupedByRef = new Dictionary<FormKey, List<RawLvliEntry>>();
        foreach (var entry in lvli.Entries)
        {
            if (!_armors.ContainsKey(entry.ReferenceKey) && !_lvlis.ContainsKey(entry.ReferenceKey)) continue;
            if (!groupedByRef.TryGetValue(entry.ReferenceKey, out var elist))
            {
                elist = new List<RawLvliEntry>();
                groupedByRef[entry.ReferenceKey] = elist;
            }
            elist.Add(entry);
        }

        foreach (var kv in groupedByRef)
        {
            var refKey = kv.Key;
            var entries = kv.Value;
            var picked = PickMostLikelyArmor(refKey, new HashSet<FormKey>());
            if (picked is not { } rep) continue;

            var entryChance = DropChanceCalculator.ComputeForEntries(chanceCtx, entries);
            var isSublist = _lvlis.ContainsKey(refKey);
            var occ = entries.Select(e => new LevelCountEntry(e.Level, e.Count)).OrderBy(o => o.Level).ToArray();
            var analysis = isSublist
                ? AnalyzeSetPartEntry(refKey, rep, chanceCtx.PlayerLevel, entryChance.DropChancePercent)
                : null;

            var enchVariants = analysis?.EnchantedVariants ?? Array.Empty<EnchantedVariantView>();
            if (!isSublist && rep.EnchantmentKey is { } ek)
            {
                var (enName, effs) = ResolveEnchantmentDetails(ek);
                enchVariants =
                [
                    new EnchantedVariantView(rep.Key.ToString(), rep.Plugin, rep.Name, enName, occ[0].Level, occ, effs, entryChance.TotalEntryCount, entryChance.MaxItemCount, entryChance.DropChancePercent)
                ];
            }

            var browseCat = ClassifyArmorBrowseCategory(rep);
            var isShield = browseCat == ItemBrowseCategory.Shield;
            var isJewelry = browseCat is ItemBrowseCategory.Necklace or ItemBrowseCategory.Ring or ItemBrowseCategory.Circlet;
            var isRing = browseCat == ItemBrowseCategory.Ring;
            var hasEnch = rep.EnchantmentKey is not null || enchVariants.Count > 0;
            var enchSummary = analysis is not null && !string.IsNullOrEmpty(analysis.BreakdownText)
                ? analysis.BreakdownText
                : (rep.EnchantmentKey is not null ? "Yes" : "No");

            var (hasFemale, femaleNote) = isShield || isJewelry
                ? (false, (string?)null)
                : CheckFemaleModelAvailability([rep.Key]);
            result.Add(new ArmorCardModel(
                CardId: $"piece:{rep.Key}",
                Kind: CardKind.SinglePiece,
                Name: rep.Name,
                BaseFormKeyString: rep.Key.ToString(),
                WinningPlugin: rep.Plugin,
                ArmorType: FormatArmorType(rep.ArmorType),
                SlotSummary: FormatSlotSummary(rep.SlotFlags),
                IsShield: isShield,
                LowestLevel: occ.Length > 0 ? occ[0].Level : (short)1,
                Occurrences: occ,
                EnchantedVariants: enchVariants,
                SetPieces: Array.Empty<SetPieceSummary>(),
                ExtraSameSlotNotes: Array.Empty<string>(),
                ComponentArmorKeys: [rep.Key],
                MissingBodyFallbackSlots: Array.Empty<string>(),
                CacheKeyHint: BuildVisualLookSignature(rep),
                EntryCount: entryChance.TotalEntryCount,
                MaxItemCount: entryChance.MaxItemCount,
                DropChancePercent: entryChance.DropChancePercent,
                TotalDropChancePercent: entryChance.DropChancePercent,
                ChanceNote: entryChance.ChanceNote,
                MissingSlotsLabel: null,
                ArmorRating: rep.ArmorRating,
                Weight: rep.Weight,
                Value: rep.Value,
                IsJewelry: isJewelry,
                HasEnchantment: hasEnch,
                SourceSublistKey: isSublist ? refKey.ToString() : null,
                EditorId: rep.EditorId,
                AnyPieceEnchantedChancePercent: analysis?.EnchantedPercent ?? (hasEnch ? 100.0 : 0.0),
                SetEnchantedSummary: enchSummary,
                HasFemaleModel: hasFemale,
                FemaleModelNote: femaleNote,
                IsRing: isRing));
        }

        return result;
    }

    private FormKey GetBaseWeaponTemplateKey(WeaponRec w)
    {
        var cur = w;
        var visited = new HashSet<FormKey> { w.Key };
        while (cur.TemplateKey is { } tk && visited.Add(tk) && _weapons.TryGetValue(tk, out var tmpl))
        {
            cur = tmpl;
        }
        return cur.Key;
    }

    private void AddDirectWeaponAndAmmoCards(RawLvliSnapshot lvli, ListChanceContext chanceCtx, List<ArmorCardModel> cards)
    {
        var weaponBuckets = new Dictionary<FormKey, (WeaponRec Rep, List<RawLvliEntry> BaseEntries, Dictionary<FormKey, (WeaponRec W, List<RawLvliEntry> Entries)> EnchEntries)>();
        var ammoBuckets = new Dictionary<FormKey, (AmmoRec Ammo, List<RawLvliEntry> Entries)>();

        foreach (var entry in lvli.Entries)
        {
            if (_weapons.TryGetValue(entry.ReferenceKey, out var rawW))
            {
                var eff = ResolveEffectiveWeapon(rawW);
                var isEnch = eff.EnchantmentKey is not null;
                var targetKey = isEnch ? GetBaseWeaponTemplateKey(rawW) : rawW.Key;
                if (!weaponBuckets.TryGetValue(targetKey, out var wb))
                {
                    var rep = _weapons.TryGetValue(targetKey, out var baseW) ? ResolveEffectiveWeapon(baseW) : eff;
                    wb = (rep, new List<RawLvliEntry>(), new Dictionary<FormKey, (WeaponRec, List<RawLvliEntry>)>());
                    weaponBuckets[targetKey] = wb;
                }
                if (isEnch)
                {
                    if (!wb.EnchEntries.TryGetValue(rawW.Key, out var eb))
                    {
                        eb = (eff, new List<RawLvliEntry>());
                        wb.EnchEntries[rawW.Key] = eb;
                    }
                    eb.Entries.Add(entry);
                }
                else
                {
                    wb.BaseEntries.Add(entry);
                }
            }
            else if (_ammo.TryGetValue(entry.ReferenceKey, out var ammo))
            {
                if (!ammoBuckets.TryGetValue(ammo.Key, out var ab))
                {
                    ab = (ammo, new List<RawLvliEntry>());
                    ammoBuckets[ammo.Key] = ab;
                }
                ab.Entries.Add(entry);
            }
        }

        foreach (var kv in weaponBuckets)
        {
            var rep = kv.Value.Rep;
            var allRaw = kv.Value.BaseEntries.Concat(kv.Value.EnchEntries.Values.SelectMany(v => v.Entries)).ToArray();
            var occ = allRaw.Select(e => new LevelCountEntry(e.Level, e.Count)).OrderBy(o => o.Level).ThenBy(o => o.Count).ToArray();
            var chance = DropChanceCalculator.ComputeForEntries(chanceCtx, allRaw);
            var wCat = ClassifyWeapon(rep);

            var enchViews = new List<EnchantedVariantView>(kv.Value.EnchEntries.Count);
            foreach (var ev in kv.Value.EnchEntries.Values)
            {
                var eOcc = ev.Entries.Select(e => new LevelCountEntry(e.Level, e.Count)).OrderBy(o => o.Level).ToArray();
                var eCh = DropChanceCalculator.ComputeForEntries(chanceCtx, ev.Entries);
                var (enName, effs) = ResolveEnchantmentDetails(ev.W.EnchantmentKey!.Value);
                enchViews.Add(new EnchantedVariantView(
                    ev.W.Key.ToString(),
                    ev.W.Plugin,
                    ev.W.Name,
                    enName,
                    eOcc[0].Level,
                    eOcc,
                    effs,
                    eCh.TotalEntryCount,
                    eCh.MaxItemCount,
                    eCh.DropChancePercent));
            }

            var directEnchName = string.Empty;
            IReadOnlyList<EnchantmentEffectView>? directEffects = null;
            if (rep.EnchantmentKey is { } dek)
            {
                (directEnchName, directEffects) = ResolveEnchantmentDetails(dek);
            }

            var hasEnch = rep.EnchantmentKey is not null || enchViews.Count > 0;
            cards.Add(new ArmorCardModel(
                CardId: $"weapon:{rep.Key}",
                Kind: CardKind.Weapon,
                Name: rep.Name,
                BaseFormKeyString: rep.Key.ToString(),
                WinningPlugin: rep.Plugin,
                ArmorType: FormatBrowseCategoryLabel(ToBrowseCategory(wCat)),
                SlotSummary: FormatWeaponHandedness(wCat),
                IsShield: false,
                LowestLevel: occ.Length > 0 ? occ[0].Level : (short)1,
                Occurrences: occ,
                EnchantedVariants: enchViews,
                SetPieces: Array.Empty<SetPieceSummary>(),
                ExtraSameSlotNotes: Array.Empty<string>(),
                ComponentArmorKeys: Array.Empty<FormKey>(),
                MissingBodyFallbackSlots: Array.Empty<string>(),
                CacheKeyHint: $"{rep.Key}|{rep.ModelPath}",
                EntryCount: chance.TotalEntryCount,
                MaxItemCount: chance.MaxItemCount,
                DropChancePercent: chance.DropChancePercent,
                TotalDropChancePercent: chance.DropChancePercent,
                ChanceNote: chance.ChanceNote,
                MissingSlotsLabel: null,
                ArmorRating: 0f,
                Weight: rep.Weight,
                Value: rep.Value,
                IsJewelry: false,
                HasEnchantment: hasEnch,
                SourceSublistKey: null,
                EditorId: rep.EditorId,
                AnyPieceEnchantedChancePercent: null,
                SetEnchantedSummary: hasEnch ? "Yes" : "No",
                HasFemaleModel: false,
                FemaleModelNote: null,
                WeaponCategory: wCat,
                WeaponHandedness: FormatWeaponHandedness(wCat),
                Damage: rep.Damage,
                Speed: rep.Speed,
                Reach: rep.Reach,
                Stagger: rep.Stagger,
                CriticalDamage: rep.CriticalDamage,
                EnchantmentCharge: rep.EnchantmentAmount,
                EnchantmentName: directEnchName,
                DirectEnchantmentEffects: directEffects,
                IsAmmoFallbackModel: false,
                IsRing: false));
        }

        foreach (var kv in ammoBuckets)
        {
            var am = kv.Value.Ammo;
            var occ = kv.Value.Entries.Select(e => new LevelCountEntry(e.Level, e.Count)).OrderBy(o => o.Level).ThenBy(o => o.Count).ToArray();
            var chance = DropChanceCalculator.ComputeForEntries(chanceCtx, kv.Value.Entries);
            var (_, _, fromProj) = ResolveAmmoModel(am);
            cards.Add(new ArmorCardModel(
                CardId: $"ammo:{am.Key}",
                Kind: CardKind.Ammo,
                Name: am.Name,
                BaseFormKeyString: am.Key.ToString(),
                WinningPlugin: am.Plugin,
                ArmorType: "Ammo",
                SlotSummary: am.IsBolt ? "Bolt" : "Arrow",
                IsShield: false,
                LowestLevel: occ.Length > 0 ? occ[0].Level : (short)1,
                Occurrences: occ,
                EnchantedVariants: Array.Empty<EnchantedVariantView>(),
                SetPieces: Array.Empty<SetPieceSummary>(),
                ExtraSameSlotNotes: Array.Empty<string>(),
                ComponentArmorKeys: Array.Empty<FormKey>(),
                MissingBodyFallbackSlots: Array.Empty<string>(),
                CacheKeyHint: $"{am.Key}|{am.ModelPath}",
                EntryCount: chance.TotalEntryCount,
                MaxItemCount: chance.MaxItemCount,
                DropChancePercent: chance.DropChancePercent,
                TotalDropChancePercent: chance.DropChancePercent,
                ChanceNote: chance.ChanceNote,
                MissingSlotsLabel: null,
                ArmorRating: 0f,
                Weight: am.Weight,
                Value: am.Value,
                IsJewelry: false,
                HasEnchantment: false,
                SourceSublistKey: null,
                EditorId: am.EditorId,
                AnyPieceEnchantedChancePercent: null,
                SetEnchantedSummary: "No",
                HasFemaleModel: false,
                FemaleModelNote: null,
                WeaponCategory: WeaponCategory.Ammo,
                WeaponHandedness: am.IsBolt ? "Bolt" : "Arrow",
                Damage: am.Damage,
                IsAmmoFallbackModel: !fromProj,
                IsRing: false));
        }
    }

    public IReadOnlyList<ReportItemRow> CollectReportItems(string formKeyString, int? playerLevel = null)
    {
        if (!FormKey.TryFactory(formKeyString, out var rootKey) || !_lvlis.TryGetValue(rootKey, out var rootLvli))
        {
            return Array.Empty<ReportItemRow>();
        }

        var ranges = ComputeLevelRanges(rootKey);
        var effectiveLevel = playerLevel is { } pl ? Math.Max(1, pl) : ranges[^1].SampleLevel;
        var rangeLabel = ranges.Count <= 1 ? "All levels" : string.Join(" / ", ranges.Select(r => r.Label));
        var rootIsUseAll = (rootLvli.Flags & LeveledItem.Flag.UseAll) != 0;

        // Accumulate real armor, weapon, and ammo items (deduplicated by FormKey) by walking nested lists.
        var armorAccum = new Dictionary<FormKey, (ArmorRec Armor, double Prob, bool UnknownProb, int Count, bool AnyUseAll)>();
        var weaponAccum = new Dictionary<FormKey, (WeaponRec Weapon, double Prob, bool UnknownProb, int Count, bool AnyUseAll)>();
        var ammoAccum = new Dictionary<FormKey, (AmmoRec Ammo, double Prob, bool UnknownProb, int Count, bool AnyUseAll, short MaxCount)>();

        void AddArmor(ArmorRec ar, double weight, bool unknown, int entryCount, bool isUseAllPath)
        {
            if (armorAccum.TryGetValue(ar.Key, out var cur))
                armorAccum[ar.Key] = (cur.Armor, Math.Min(1.0, cur.Prob + weight), cur.UnknownProb || unknown, cur.Count + entryCount, cur.AnyUseAll && isUseAllPath);
            else
                armorAccum[ar.Key] = (ar, weight, unknown, entryCount, isUseAllPath);
        }

        void AddWeapon(WeaponRec w, double weight, bool unknown, int entryCount, bool isUseAllPath)
        {
            if (weaponAccum.TryGetValue(w.Key, out var cur))
                weaponAccum[w.Key] = (cur.Weapon, Math.Min(1.0, cur.Prob + weight), cur.UnknownProb || unknown, cur.Count + entryCount, cur.AnyUseAll && isUseAllPath);
            else
                weaponAccum[w.Key] = (w, weight, unknown, entryCount, isUseAllPath);
        }

        void AddAmmo(AmmoRec am, double weight, bool unknown, int entryCount, bool isUseAllPath, short maxCount)
        {
            if (ammoAccum.TryGetValue(am.Key, out var cur))
                ammoAccum[am.Key] = (cur.Ammo, Math.Min(1.0, cur.Prob + weight), cur.UnknownProb || unknown, cur.Count + entryCount, cur.AnyUseAll && isUseAllPath, Math.Max(cur.MaxCount, maxCount));
            else
                ammoAccum[am.Key] = (am, weight, unknown, entryCount, isUseAllPath, maxCount);
        }

        void Walk(FormKey key, double weight, bool unknown, bool isUseAllPath, int depth, HashSet<FormKey> visiting)
        {
            if (depth > 16 || !visiting.Add(key)) return;
            try
            {
                if (!_lvlis.TryGetValue(key, out var lvli)) return;
                var ctx = DropChanceCalculator.CreateContext(lvli, _globals, effectiveLevel, _levelDifferenceMax);
                var stepUnknown = unknown || ctx.ChanceNoneUnknown || ctx.ChanceNonePercent is null;
                var activeFrac = stepUnknown ? 1.0 : Math.Clamp(1.0 - (ctx.ChanceNonePercent!.Value / 100.0), 0.0, 1.0);
                var stepWeight = weight * activeFrac;
                if (!stepUnknown && stepWeight <= 0.0) return;

                var eligible = lvli.Entries.Where(e => DropChanceCalculator.IsEntryEligible(ctx, e.Level)).ToList();
                if (eligible.Count == 0) return;

                foreach (var g in eligible.GroupBy(e => e.ReferenceKey))
                {
                    var refKey = g.Key;
                    var count = g.Count();
                    var branchFrac = ctx.IsUseAll ? 1.0 : (double)count / eligible.Count;
                    var branchWeight = stepWeight * branchFrac;

                    if (_armors.TryGetValue(refKey, out var ar))
                        AddArmor(ar, branchWeight, stepUnknown, count, isUseAllPath && ctx.IsUseAll);
                    else if (_weapons.TryGetValue(refKey, out var rawW))
                        AddWeapon(ResolveEffectiveWeapon(rawW), branchWeight, stepUnknown, count, isUseAllPath && ctx.IsUseAll);
                    else if (_ammo.TryGetValue(refKey, out var am))
                        AddAmmo(am, branchWeight, stepUnknown, count, isUseAllPath && ctx.IsUseAll, g.Max(e => e.Count));
                    else if (_lvlis.ContainsKey(refKey))
                        Walk(refKey, branchWeight, stepUnknown, isUseAllPath && ctx.IsUseAll, depth + 1, visiting);
                }
            }
            finally
            {
                visiting.Remove(key);
            }
        }

        Walk(rootKey, 1.0, unknown: false, isUseAllPath: rootIsUseAll, depth: 0, new HashSet<FormKey>());

        var rows = new List<ReportItemRow>(armorAccum.Count + weaponAccum.Count + ammoAccum.Count);
        foreach (var x in armorAccum.Values)
        {
            var ar = x.Armor;
            var enchText = ar.EnchantmentKey is { } ek ? ResolveEnchantmentDetails(ek).EnchantmentName : "No";
            double? pct = x.UnknownProb ? null : Math.Round(x.Prob * 100.0, 2);
            rows.Add(new ReportItemRow(
                ar.Name, ar.Plugin, pct, x.Count, rangeLabel,
                FormatSlotSummary(ar.SlotFlags), ar.ArmorRating, ar.Weight, ar.Value,
                enchText, x.AnyUseAll, "Armor", ItemEditorId: ar.EditorId));
        }
        foreach (var x in weaponAccum.Values)
        {
            var w = x.Weapon;
            var wCat = ClassifyWeapon(w);
            var enchText = w.EnchantmentKey is { } ek ? ResolveEnchantmentDetails(ek).EnchantmentName : "No";
            double? pct = x.UnknownProb ? null : Math.Round(x.Prob * 100.0, 2);
            rows.Add(new ReportItemRow(
                w.Name, w.Plugin, pct, x.Count, rangeLabel,
                string.Empty, 0f, w.Weight, w.Value, enchText, x.AnyUseAll,
                FormatBrowseCategoryLabel(ToBrowseCategory(wCat)),
                Damage: w.Damage, Speed: w.Speed, Reach: w.Reach, Stagger: w.Stagger,
                CriticalDamage: w.CriticalDamage, Handedness: FormatWeaponHandedness(wCat),
                EnchantmentCharge: w.EnchantmentAmount, ItemEditorId: w.EditorId));
        }
        foreach (var x in ammoAccum.Values)
        {
            var am = x.Ammo;
            double? pct = x.UnknownProb ? null : Math.Round(x.Prob * 100.0, 2);
            rows.Add(new ReportItemRow(
                am.Name, am.Plugin, pct, x.Count, rangeLabel,
                string.Empty, 0f, am.Weight, am.Value, "No", x.AnyUseAll,
                "Ammo", Damage: am.Damage, AmmoCount: x.MaxCount, ItemEditorId: am.EditorId));
        }

        return rows
            .OrderByDescending(r => r.DropChancePercent ?? -1)
            .ThenBy(r => r.ItemName, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private double? ComputeListAnyDropChancePercent(FormKey lvliKey, int playerLevel, HashSet<FormKey> visited)
    {
        if (!_lvlis.TryGetValue(lvliKey, out var childLvli))
        {
            return null;
        }
        if (!visited.Add(lvliKey))
        {
            return 0.0;
        }

        try
        {
            var ctx = DropChanceCalculator.CreateContext(childLvli, _globals, playerLevel, _levelDifferenceMax);
            if (ctx.ChanceNoneUnknown || ctx.ChanceNonePercent is null)
            {
                return null;
            }

            var ownDrop = Math.Clamp(100.0 - ctx.ChanceNonePercent.Value, 0.0, 100.0);
            if (ownDrop <= 0.0 || ctx.EligibleEntryCount == 0)
            {
                return 0.0;
            }

            var eligible = childLvli.Entries.Where(e => DropChanceCalculator.IsEntryEligible(ctx, e.Level)).ToList();
            if (eligible.Count == 0)
            {
                return 0.0;
            }

            if (ctx.IsUseAll)
            {
                var probNone = 1.0;
                foreach (var e in eligible)
                {
                    double subDrop;
                    if (_lvlis.ContainsKey(e.ReferenceKey))
                    {
                        var rec = ComputeListAnyDropChancePercent(e.ReferenceKey, playerLevel, visited);
                        if (rec is null) return null;
                        subDrop = rec.Value;
                    }
                    else
                    {
                        subDrop = 100.0;
                    }
                    probNone *= (1.0 - Math.Clamp(subDrop / 100.0, 0.0, 1.0));
                }
                return DropChanceCalculator.CombineNestedChance(ownDrop, (1.0 - probNone) * 100.0);
            }
            else
            {
                var sum = 0.0;
                foreach (var e in eligible)
                {
                    double subDrop;
                    if (_lvlis.ContainsKey(e.ReferenceKey))
                    {
                        var rec = ComputeListAnyDropChancePercent(e.ReferenceKey, playerLevel, visited);
                        if (rec is null) return null;
                        subDrop = rec.Value;
                    }
                    else
                    {
                        subDrop = 100.0;
                    }
                    sum += Math.Clamp(subDrop, 0.0, 100.0);
                }
                return DropChanceCalculator.CombineNestedChance(ownDrop, sum / eligible.Count);
            }
        }
        finally
        {
            visited.Remove(lvliKey);
        }
    }

    private bool ComputeListHasGenderedArmor(FormKey lvliKey, HashSet<FormKey> visited)
    {
        if (!_lvlis.TryGetValue(lvliKey, out var lvli) || !visited.Add(lvliKey))
        {
            return false;
        }
        try
        {
            foreach (var e in lvli.Entries)
            {
                if (_armors.TryGetValue(e.ReferenceKey, out var ar))
                {
                    var cat = ClassifyArmorBrowseCategory(ar);
                    if (cat is not (ItemBrowseCategory.Shield or ItemBrowseCategory.Ring or ItemBrowseCategory.Necklace or ItemBrowseCategory.Circlet))
                    {
                        return true;
                    }
                }
                else if (_lvlis.ContainsKey(e.ReferenceKey) && ComputeListHasGenderedArmor(e.ReferenceKey, visited))
                {
                    return true;
                }
            }
            return false;
        }
        finally
        {
            visited.Remove(lvliKey);
        }
    }

    private (ArmorCardModel? SetCard, IReadOnlyList<ArmorCardModel> SeparateShields) BuildFullSetCard(
        RawLvliSnapshot lvli,
        IReadOnlyList<LevelCountEntry> parentOccurrences,
        ListChanceContext subCtx,
        int parentEntryCount,
        short parentMaxItemCount,
        double? parentChancePercent,
        string? parentChanceNote,
        string? sourceSublistKey,
        double? parentTotalChancePercent)
    {
        var chosenBySlot = new Dictionary<string, (ArmorRec Armor, RawLvliEntry Entry)>(StringComparer.OrdinalIgnoreCase);
        var extraNotes = new List<string>();
        var shields = new List<ArmorCardModel>();
        var shieldBuckets = new Dictionary<FormKey, DirectArmorBucket>();

        foreach (var entry in lvli.Entries)
        {
            var picked = PickMostLikelyArmor(entry.ReferenceKey, new HashSet<FormKey>());
            if (picked is not { } ar) continue;

            if ((ar.SlotFlags & BipedObjectFlag.Shield) != 0)
            {
                if (!shieldBuckets.TryGetValue(ar.Key, out var sb))
                {
                    sb = new DirectArmorBucket { Representative = ar };
                    shieldBuckets[ar.Key] = sb;
                }
                sb.BaseEntries.Add(entry);
                continue;
            }

            var wornSlot = ClassifyWornBodySlot(ar.SlotFlags);
            if (wornSlot is null) continue;

            if (chosenBySlot.TryGetValue(wornSlot, out var first))
            {
                if (first.Armor.Key != ar.Key)
                {
                    extraNotes.Add($"{wornSlot}: also contains {ar.Name} ({ar.Key})");
                }
            }
            else
            {
                chosenBySlot[wornSlot] = (ar, entry);
            }
        }

        foreach (var sb in shieldBuckets.Values)
        {
            shields.Add(FinalizeDirectBucket(sb, subCtx, parentChancePercent));
        }

        if (chosenBySlot.Count == 0)
        {
            return (null, shields);
        }

        var missingSlots = new List<string>();
        if (!chosenBySlot.ContainsKey("Head")) missingSlots.Add("Head");
        if (!chosenBySlot.ContainsKey("Body")) missingSlots.Add("Body");
        if (!chosenBySlot.ContainsKey("Hands")) missingSlots.Add("Hands");
        if (!chosenBySlot.ContainsKey("Feet")) missingSlots.Add("Feet");

        var slotOrder = new[] { "Head", "Body", "Hands", "Feet" };
        var pieces = new List<SetPieceSummary>();
        var componentKeys = new List<FormKey>();
        float totalRating = 0f;
        float totalWeight = 0f;
        uint totalValue = 0;
        var anyEnchanted = false;
        double probNoPieceEnchanted = 1.0;
        var pieceEnchPcts = new List<double>();
        var unknownChanceSeen = false;

        foreach (var slot in slotOrder)
        {
            if (chosenBySlot.TryGetValue(slot, out var chosen))
            {
                var ar = chosen.Armor;
                componentKeys.Add(ar.Key);
                totalRating += ar.ArmorRating;
                totalWeight += ar.Weight;
                totalValue += ar.Value;

                var pieceChance = DropChanceCalculator.ComputeForEntries(subCtx, [chosen.Entry]);
                var totalPieceChance = sourceSublistKey is null
                    ? pieceChance.DropChancePercent
                    : DropChanceCalculator.CombineNestedChance(parentChancePercent, pieceChance.DropChancePercent);

                var analysis = AnalyzeSetPartEntry(chosen.Entry.ReferenceKey, ar, subCtx.PlayerLevel, pieceChance.DropChancePercent);
                if (analysis.EnchantedPercent is null || analysis.PlainPercent is null)
                {
                    unknownChanceSeen = true;
                }
                else
                {
                    pieceEnchPcts.Add(analysis.EnchantedPercent.Value);
                    probNoPieceEnchanted *= (1.0 - Math.Clamp(analysis.EnchantedPercent.Value / 100.0, 0.0, 1.0));
                    if (analysis.EnchantedPercent.Value > 0.001) anyEnchanted = true;
                }
                if (ar.EnchantmentKey is not null) anyEnchanted = true;

                var meshPath = FirstHumanMeshPath(ar);
                pieces.Add(new SetPieceSummary(
                    slot,
                    ar.Key.ToString(),
                    ar.Plugin,
                    ar.Name,
                    FormatArmorType(ar.ArmorType),
                    ar.EnchantmentKey is not null,
                    meshPath,
                    ar.ArmorRating,
                    ar.Weight,
                    ar.Value,
                    pieceChance.DropChancePercent,
                    totalPieceChance,
                    analysis.PlainPercent,
                    analysis.EnchantedPercent,
                    analysis.MissingPercent,
                    analysis.OtherBaseArmorCount,
                    analysis.BreakdownText,
                    analysis.EnchantedVariants));
            }
        }

        double? anyPieceEnchPct = unknownChanceSeen ? null : Math.Round((1.0 - probNoPieceEnchanted) * 100.0, 1);
        string setEnchSummary;
        if (unknownChanceSeen)
        {
            setEnchSummary = anyEnchanted ? "Yes (global chance unknown)" : "Unknown";
        }
        else if (!anyEnchanted || anyPieceEnchPct is null or <= 0.0)
        {
            setEnchSummary = "No";
        }
        else if (pieceEnchPcts.Count > 0 && pieceEnchPcts.All(p => Math.Abs(p - pieceEnchPcts[0]) < 0.05))
        {
            setEnchSummary = string.Format(
                System.Globalization.CultureInfo.InvariantCulture,
                "{0:0.#}% per piece ({1:0.#}% at least one)",
                pieceEnchPcts[0],
                anyPieceEnchPct);
        }
        else
        {
            setEnchSummary = string.Format(
                System.Globalization.CultureInfo.InvariantCulture,
                "{0:0.#}% chance at least one piece",
                anyPieceEnchPct);
        }

        var sortedOcc = parentOccurrences.OrderBy(o => o.Level).ToArray();
        var setTitle = string.IsNullOrWhiteSpace(lvli.EditorId) ? lvli.FormKey.ToString() : lvli.EditorId;
        var cacheHint = string.Join("|", componentKeys.Select(k => _armors.TryGetValue(k, out var a) ? BuildVisualLookSignature(a) : k.ToString()));
        var missingLabel = FormatMissingSlotsLabel(missingSlots);

        var (hasFemaleSet, femaleSetNote) = CheckFemaleModelAvailability(componentKeys);
        var setCard = new ArmorCardModel(
            CardId: $"set:{lvli.FormKey}",
            Kind: CardKind.FullSet,
            Name: setTitle,
            BaseFormKeyString: lvli.FormKey.ToString(),
            WinningPlugin: lvli.WinningPlugin,
            ArmorType: pieces.Select(p => p.ArmorType).Distinct().Count() == 1 ? pieces[0].ArmorType : "Mixed",
            SlotSummary: string.Join(", ", pieces.Select(p => p.SlotLabel)),
            IsShield: false,
            LowestLevel: sortedOcc.Length > 0 ? sortedOcc[0].Level : (short)1,
            Occurrences: sortedOcc,
            EnchantedVariants: Array.Empty<EnchantedVariantView>(),
            SetPieces: pieces,
            ExtraSameSlotNotes: extraNotes,
            ComponentArmorKeys: componentKeys,
            MissingBodyFallbackSlots: missingSlots,
            CacheKeyHint: cacheHint,
            EntryCount: parentEntryCount,
            MaxItemCount: parentMaxItemCount,
            DropChancePercent: parentChancePercent,
            TotalDropChancePercent: parentTotalChancePercent,
            ChanceNote: parentChanceNote,
            MissingSlotsLabel: missingLabel,
            ArmorRating: totalRating,
            Weight: totalWeight,
            Value: totalValue,
            IsJewelry: false,
            HasEnchantment: anyEnchanted,
            SourceSublistKey: sourceSublistKey,
            EditorId: lvli.EditorId,
            AnyPieceEnchantedChancePercent: anyPieceEnchPct,
            SetEnchantedSummary: setEnchSummary,
            HasFemaleModel: hasFemaleSet,
            FemaleModelNote: femaleSetNote);

        return (setCard, shields);
    }

    private sealed record SetPartAnalysis(
        double? PlainPercent,
        double? EnchantedPercent,
        double? MissingPercent,
        int OtherBaseArmorCount,
        string BreakdownText,
        IReadOnlyList<EnchantedVariantView> EnchantedVariants);

    private SetPartAnalysis AnalyzeSetPartEntry(
        FormKey refKey,
        ArmorRec picturedArmor,
        int playerLevel,
        double? parentSlotDropPercent)
    {
        var picturedBaseKey = GetBaseTemplateKey(picturedArmor);
        double plainProb = 0.0;
        double enchProb = 0.0;
        double missingProb = 0.0;
        var unknown = false;
        var otherBaseKeys = new HashSet<FormKey>();
        var enchByKey = new Dictionary<FormKey, (ArmorRec Armor, double Prob, short MinLevel)>();

        void Walk(FormKey key, double weight, HashSet<FormKey> visiting)
        {
            if (weight <= 0.0 || !visiting.Add(key)) return;
            try
            {
                if (_armors.TryGetValue(key, out var ar))
                {
                    var baseKey = GetBaseTemplateKey(ar);
                    if (baseKey != picturedBaseKey) otherBaseKeys.Add(baseKey);

                    if (ar.EnchantmentKey is not null)
                    {
                        enchProb += weight;
                        if (enchByKey.TryGetValue(ar.Key, out var cur))
                        {
                            enchByKey[ar.Key] = (ar, cur.Prob + weight, cur.MinLevel);
                        }
                        else
                        {
                            enchByKey[ar.Key] = (ar, weight, (short)1);
                        }
                    }
                    else
                    {
                        plainProb += weight;
                    }
                    return;
                }

                if (!_lvlis.TryGetValue(key, out var sub))
                {
                    missingProb += weight;
                    return;
                }

                var ctx = DropChanceCalculator.CreateContext(sub, _globals, playerLevel, _levelDifferenceMax);
                if (ctx.ChanceNoneUnknown || ctx.ChanceNonePercent is null)
                {
                    unknown = true;
                    return;
                }

                var noneFrac = Math.Clamp(ctx.ChanceNonePercent.Value / 100.0, 0.0, 1.0);
                missingProb += weight * noneFrac;
                var activeWeight = weight * (1.0 - noneFrac);
                if (activeWeight <= 0.0) return;

                var eligible = sub.Entries.Where(e => DropChanceCalculator.IsEntryEligible(ctx, e.Level)).ToList();
                if (eligible.Count == 0)
                {
                    missingProb += activeWeight;
                    return;
                }

                if (ctx.IsUseAll)
                {
                    // Rare UseAll sub-part: follow the first matching armor branch so we don't double-count probability
                    var first = eligible[0];
                    Walk(first.ReferenceKey, activeWeight, visiting);
                }
                else
                {
                    var perEntry = activeWeight / eligible.Count;
                    foreach (var e in eligible)
                    {
                        var before = enchByKey.Count;
                        Walk(e.ReferenceKey, perEntry, visiting);
                        if (_armors.TryGetValue(e.ReferenceKey, out var ea) && ea.EnchantmentKey is not null && enchByKey.TryGetValue(ea.Key, out var ev))
                        {
                            if (before < enchByKey.Count || e.Level < ev.MinLevel)
                            {
                                enchByKey[ea.Key] = (ev.Armor, ev.Prob, e.Level);
                            }
                        }
                    }
                }
            }
            finally
            {
                visiting.Remove(key);
            }
        }

        // Factor in parent slot chanceNone if parentSlotDropPercent < 100
        var startWeight = parentSlotDropPercent is { } pp ? Math.Clamp(pp / 100.0, 0.0, 1.0) : 1.0;
        missingProb += 1.0 - startWeight;
        Walk(refKey, startWeight, new HashSet<FormKey>());

        if (unknown)
        {
            var unkVariants = enchByKey.Values
                .Select(ev =>
                {
                    var (enName, effects) = ResolveEnchantmentDetails(ev.Armor.EnchantmentKey!.Value);
                    return new EnchantedVariantView(ev.Armor.Key.ToString(), ev.Armor.Plugin, ev.Armor.Name, enName, ev.MinLevel, Array.Empty<LevelCountEntry>(), effects, 1, 1, null);
                })
                .OrderBy(v => v.Name)
                .ToArray();
            return new SetPartAnalysis(null, null, null, otherBaseKeys.Count, "Chance uses unresolved global", unkVariants);
        }

        var plainPct = Math.Round(Math.Clamp(plainProb * 100.0, 0.0, 100.0), 1);
        var enchPct = Math.Round(Math.Clamp(enchProb * 100.0, 0.0, 100.0), 1);
        var missPct = Math.Round(Math.Clamp(missingProb * 100.0, 0.0, 100.0), 1);

        var parts = new List<string>();
        if (plainPct > 0) parts.Add(string.Format(System.Globalization.CultureInfo.InvariantCulture, "{0:0.#}% plain", plainPct));
        if (enchPct > 0) parts.Add(string.Format(System.Globalization.CultureInfo.InvariantCulture, "{0:0.#}% enchanted", enchPct));
        if (missPct > 0.05) parts.Add(string.Format(System.Globalization.CultureInfo.InvariantCulture, "{0:0.#}% none", missPct));
        var text = parts.Count > 0 ? string.Join(", ", parts) : "0%";
        if (otherBaseKeys.Count > 0)
        {
            text += $" (or {otherBaseKeys.Count} {(otherBaseKeys.Count == 1 ? "other" : "others")})";
        }

        var variants = enchByKey.Values
            .Select(ev =>
            {
                var (enName, effects) = ResolveEnchantmentDetails(ev.Armor.EnchantmentKey!.Value);
                return new EnchantedVariantView(
                    ev.Armor.Key.ToString(),
                    ev.Armor.Plugin,
                    ev.Armor.Name,
                    enName,
                    ev.MinLevel,
                    Array.Empty<LevelCountEntry>(),
                    effects,
                    1,
                    1,
                    Math.Round(ev.Prob * 100.0, 2));
            })
            .OrderByDescending(v => v.DropChancePercent ?? 0)
            .ThenBy(v => v.Name)
            .ToArray();

        return new SetPartAnalysis(plainPct, enchPct, missPct, otherBaseKeys.Count, text, variants);
    }

    public static string? FormatMissingSlotsLabel(IReadOnlyList<string> missingSlots)
    {
        if (missingSlots.Count == 0) return null;
        var names = new List<string>(missingSlots.Count);
        foreach (var s in missingSlots)
        {
            var word = s switch
            {
                "Head" => "helmet",
                "Body" => "cuirass",
                "Hands" => "gloves",
                "Feet" => "boots",
                _ => s.ToLowerInvariant()
            };
            names.Add(names.Count == 0 ? $"No {word}" : $"no {word}");
        }
        return string.Join(", ", names);
    }

    private ArmorRec? PickMostLikelyArmor(FormKey refKey, HashSet<FormKey> visited)
    {
        if (_armors.TryGetValue(refKey, out var direct))
        {
            return direct;
        }

        if (!_lvlis.TryGetValue(refKey, out var sub) || !visited.Add(refKey))
        {
            return null;
        }

        // Follow sublists to pick the most likely unenchanted armor (lowest level unenchanted first, else lowest level enchanted).
        var candidates = new List<(short Level, ArmorRec Armor)>();
        foreach (var e in sub.Entries)
        {
            var picked = PickMostLikelyArmor(e.ReferenceKey, new HashSet<FormKey>(visited));
            if (picked is { } ar)
            {
                candidates.Add((e.Level, ar));
            }
        }

        if (candidates.Count == 0)
        {
            return null;
        }

        var unenchanted = candidates.Where(c => c.Armor.EnchantmentKey is null).OrderBy(c => c.Level).ToList();
        if (unenchanted.Count > 0)
        {
            return unenchanted[0].Armor;
        }

        return candidates.OrderBy(c => c.Level).First().Armor;
    }

    private bool IsFullSetList(FormKey lvliKey)
    {
        if (!_lvlis.TryGetValue(lvliKey, out var lvli) || (lvli.Flags & LeveledItem.Flag.UseAll) == 0)
        {
            return false;
        }

        // Strict A2 rule: UseAll alone is NOT enough. If two direct entries in this UseAll list
        // claim the same worn body slot (Head, Body, Hands, Feet), it is NOT a full set (e.g. merchant stock).
        // A pick-one variant sublist (plain or enchanted) counts as ONE piece for its slot.
        var claimedSlots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in lvli.Entries)
        {
            if (_armors.TryGetValue(entry.ReferenceKey, out var directAr))
            {
                var slot = ClassifyWornBodySlot(directAr.SlotFlags);
                if (slot is null) continue;
                if (!claimedSlots.Add(slot))
                {
                    return false;
                }
            }
            else if (_lvlis.TryGetValue(entry.ReferenceKey, out var subLvli))
            {
                if ((subLvli.Flags & LeveledItem.Flag.UseAll) != 0)
                {
                    var subSlots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    CollectUseAllWornSlots(subLvli.FormKey, new HashSet<FormKey> { lvliKey }, subSlots);
                    foreach (var s in subSlots)
                    {
                        if (!claimedSlots.Add(s))
                        {
                            return false;
                        }
                    }
                }
                else
                {
                    var picked = PickMostLikelyArmor(subLvli.FormKey, new HashSet<FormKey> { lvliKey });
                    if (picked is null) continue;
                    var slot = ClassifyWornBodySlot(picked.Value.SlotFlags);
                    if (slot is null) continue;
                    if (!claimedSlots.Add(slot))
                    {
                        return false;
                    }
                }
            }
        }

        return claimedSlots.Count >= 2;
    }

    private void CollectUseAllWornSlots(FormKey lvliKey, HashSet<FormKey> visited, HashSet<string> output)
    {
        if (!visited.Add(lvliKey) || !_lvlis.TryGetValue(lvliKey, out var lvli)) return;
        foreach (var entry in lvli.Entries)
        {
            if (_armors.TryGetValue(entry.ReferenceKey, out var ar))
            {
                var slot = ClassifyWornBodySlot(ar.SlotFlags);
                if (slot is not null) output.Add(slot);
            }
            else if (_lvlis.TryGetValue(entry.ReferenceKey, out var sub))
            {
                if ((sub.Flags & LeveledItem.Flag.UseAll) != 0)
                {
                    CollectUseAllWornSlots(sub.FormKey, visited, output);
                }
                else
                {
                    var picked = PickMostLikelyArmor(sub.FormKey, new HashSet<FormKey>(visited));
                    if (picked is not null)
                    {
                        var slot = ClassifyWornBodySlot(picked.Value.SlotFlags);
                        if (slot is not null) output.Add(slot);
                    }
                }
            }
        }
    }

    public static bool IsJewelrySlot(BipedObjectFlag flags)
        => (flags & (BipedObjectFlag.Amulet | BipedObjectFlag.Ring | BipedObjectFlag.Circlet)) != 0;

    private static string? ClassifyWornBodySlot(BipedObjectFlag flags)
    {
        if ((flags & BipedObjectFlag.Shield) != 0) return null;
        if ((flags & BipedObjectFlag.Body) != 0) return "Body";
        if ((flags & BipedObjectFlag.Hands) != 0) return "Hands";
        if ((flags & BipedObjectFlag.Feet) != 0) return "Feet";
        if ((flags & (BipedObjectFlag.Head | BipedObjectFlag.Hair | BipedObjectFlag.Circlet | BipedObjectFlag.LongHair)) != 0)
            return "Head";
        return null;
    }

    private bool HasAnyArmor(FormKey lvliKey)
    {
        if (_hasArmorCache.TryGetValue(lvliKey, out var cached)) return cached;
        var found = CollectReachableArmors(lvliKey).Count > 0;
        _hasArmorCache[lvliKey] = found;
        return found;
    }

    private HashSet<FormKey> CollectReachableKeys<T>(
        FormKey lvliKey,
        Dictionary<FormKey, T> table,
        Dictionary<FormKey, HashSet<FormKey>> cache)
    {
        if (cache.TryGetValue(lvliKey, out var cached)) return cached;
        var result = new HashSet<FormKey>();
        var visiting = new HashSet<FormKey>();

        void Walk(FormKey key)
        {
            if (!visiting.Add(key) || !_lvlis.TryGetValue(key, out var lvli)) return;
            foreach (var entry in lvli.Entries)
            {
                var r = entry.ReferenceKey;
                if (table.ContainsKey(r))
                {
                    result.Add(r);
                }
                else if (_lvlis.ContainsKey(r))
                {
                    if (cache.TryGetValue(r, out var subCached)) result.UnionWith(subCached);
                    else Walk(r);
                }
            }
            visiting.Remove(key);
        }

        Walk(lvliKey);
        cache[lvliKey] = result;
        return result;
    }

    private HashSet<FormKey> CollectReachableArmors(FormKey lvliKey)
    {
        if (_allArmorKeysCache.TryGetValue(lvliKey, out var cached)) return cached;
        var result = new HashSet<FormKey>();
        var visiting = new HashSet<FormKey>();
        CollectArmorRecursive(lvliKey, visiting, result);
        _allArmorKeysCache[lvliKey] = result;
        _hasArmorCache[lvliKey] = result.Count > 0;
        return result;
    }

    private void CollectArmorRecursive(FormKey lvliKey, HashSet<FormKey> visiting, HashSet<FormKey> output)
    {
        if (!visiting.Add(lvliKey) || !_lvlis.TryGetValue(lvliKey, out var lvli))
        {
            return;
        }

        foreach (var entry in lvli.Entries)
        {
            var r = entry.ReferenceKey;
            if (_armors.ContainsKey(r))
            {
                output.Add(r);
            }
            else if (_lvlis.ContainsKey(r))
            {
                if (_allArmorKeysCache.TryGetValue(r, out var subCached))
                {
                    output.UnionWith(subCached);
                }
                else
                {
                    CollectArmorRecursive(r, visiting, output);
                }
            }
        }

        visiting.Remove(lvliKey);
    }

    private FormKey GetBaseTemplateKey(ArmorRec armor)
    {
        var cur = armor.Key;
        var visited = new HashSet<FormKey>();
        while (visited.Add(cur) && _armors.TryGetValue(cur, out var a))
        {
            if (a.TemplateArmor is { } tmpl && _armors.ContainsKey(tmpl))
            {
                cur = tmpl;
            }
            else
            {
                break;
            }
        }
        return cur;
    }

    private (string EnchantmentName, IReadOnlyList<EnchantmentEffectView> Effects) ResolveEnchantmentDetails(FormKey enchKey)
    {
        if (!_enchs.TryGetValue(enchKey, out var ench))
        {
            return ("Enchanted", Array.Empty<EnchantmentEffectView>());
        }

        var effList = ench.Effects;
        var name = ench.Name;
        var visited = new HashSet<FormKey> { enchKey };
        var cur = ench.BaseEnchantment;
        while (effList.Count == 0 && cur is { } bk && visited.Add(bk) && _enchs.TryGetValue(bk, out var baseEnch))
        {
            if (string.IsNullOrWhiteSpace(name)) name = baseEnch.Name;
            effList = baseEnch.Effects;
            cur = baseEnch.BaseEnchantment;
        }

        var views = new List<EnchantmentEffectView>(effList.Count);
        foreach (var ef in effList)
        {
            if (_mgefs.TryGetValue(ef.MgefKey, out var mgef))
            {
                views.Add(EnchantmentFormatter.FormatEffect(
                    mgef.Name,
                    mgef.Description,
                    mgef.PrimaryAv,
                    ef.Magnitude,
                    ef.Duration,
                    ef.Area,
                    mgef.Archetype));
            }
        }

        return (string.IsNullOrWhiteSpace(name) ? "Enchanted" : name, views);
    }

    private string BuildVisualLookSignature(ArmorRec armor)
    {
        var armatures = ResolveEffectiveArmatures(armor);
        var parts = new List<string>(armatures.Count);
        foreach (var ak in armatures)
        {
            if (!_armas.TryGetValue(ak, out var arma) || !SupportsHumanRace(arma)) continue;
            var useMale = !string.IsNullOrWhiteSpace(arma.MaleMesh);
            var mesh = useMale ? arma.MaleMesh : arma.FemaleMesh;
            if (string.IsNullOrWhiteSpace(mesh)) continue;
            var alts = useMale ? arma.MaleAltTextures : arma.FemaleAltTextures;
            var altStr = alts.Count > 0
                ? string.Join(",", alts.Select(x => $"{x.ShapeName}:{x.Txst}"))
                : string.Empty;
            parts.Add($"{NifTextureScanner.NormalizeMeshPath(mesh)}|{altStr}");
        }
        return string.Join(";", parts);
    }

    private string? FirstHumanMeshPath(ArmorRec armor)
    {
        foreach (var ak in ResolveEffectiveArmatures(armor))
        {
            if (_armas.TryGetValue(ak, out var arma) && SupportsHumanRace(arma))
            {
                return !string.IsNullOrWhiteSpace(arma.MaleMesh) ? arma.MaleMesh : arma.FemaleMesh;
            }
        }
        return null;
    }

    private IReadOnlyList<FormKey> ResolveEffectiveArmatures(ArmorRec armor)
    {
        if (armor.Armatures.Count > 0) return armor.Armatures;
        var cur = armor.TemplateArmor;
        var visited = new HashSet<FormKey> { armor.Key };
        while (cur is { } tKey && visited.Add(tKey) && _armors.TryGetValue(tKey, out var tmpl))
        {
            if (tmpl.Armatures.Count > 0) return tmpl.Armatures;
            cur = tmpl.TemplateArmor;
        }
        return Array.Empty<FormKey>();
    }

    private static bool SupportsHumanRace(ArmaLite arma)
    {
        if (arma.RaceKey is null || arma.RaceKey == DefaultRaceKey || arma.RaceKey == NordRaceKey) return true;
        for (var i = 0; i < arma.AdditionalRaces.Count; i++)
        {
            var r = arma.AdditionalRaces[i];
            if (r == DefaultRaceKey || r == NordRaceKey) return true;
        }
        return false;
    }

    private ResolvedAsset? ResolveWeight100Mesh(string rawMeshPath)
        => ResolveWeight100Mesh(rawMeshPath, out _);

    public ResolvedAsset? ResolveWeight100Mesh(string rawMeshPath, out ZeroedMeshResolutionKind kind)
    {
        kind = ZeroedMeshResolutionKind.OriginalModMesh;
        var norm = NifTextureScanner.NormalizeMeshPath(rawMeshPath);
        if (norm.Length == 0) return null;

        ResolvedAsset? ResolveOne(string path, out ZeroedMeshResolutionKind k)
        {
            if (_useBodySlideBuild)
            {
                k = ZeroedMeshResolutionKind.BuiltMeshFallback;
                return _vfs.Resolve(path);
            }
            return _vfs.ResolveZeroedMesh(path, out k);
        }

        if (norm.EndsWith("_0.nif", StringComparison.OrdinalIgnoreCase))
        {
            var res100 = ResolveOne(norm[..^6] + "_1.nif", out kind);
            if (res100 is not null) return res100;
        }

        var exact = ResolveOne(norm, out kind);
        if (exact is not null) return exact;

        if (norm.EndsWith(".nif", StringComparison.OrdinalIgnoreCase) &&
            !norm.EndsWith("_1.nif", StringComparison.OrdinalIgnoreCase))
        {
            return ResolveOne(norm[..^4] + "_1.nif", out kind);
        }

        return null;
    }

    public IReadOnlyList<(string SetName, string PieceName, string Gender, string RawMesh, ZeroedMeshResolutionKind Kind, string Provider)> AuditZeroedMeshes(string listEditorId)
    {
        var results = new List<(string, string, string, string, ZeroedMeshResolutionKind, string)>();
        var sum = FindListByEditorId(listEditorId);
        if (sum is null) return results;
        var det = BuildListDetail(sum.FormKeyString);
        if (det is null) return results;

        var prev = _useBodySlideBuild;
        _useBodySlideBuild = false;
        try
        {
            foreach (var card in det.Cards)
            {
                foreach (var key in card.ComponentArmorKeys)
                {
                    if (!_armors.TryGetValue(key, out var armor)) continue;
                    foreach (var armaKey in ResolveEffectiveArmatures(armor))
                    {
                        if (!_armas.TryGetValue(armaKey, out var arma) || !SupportsHumanRace(arma)) continue;
                        if (!string.IsNullOrWhiteSpace(arma.MaleMesh))
                        {
                            var res = ResolveWeight100Mesh(arma.MaleMesh, out var kind);
                            results.Add((card.Name, armor.Name, "Male", arma.MaleMesh, kind, res?.ProviderName ?? "MISSING"));
                        }
                        if (!string.IsNullOrWhiteSpace(arma.FemaleMesh))
                        {
                            var res = ResolveWeight100Mesh(arma.FemaleMesh, out var kind);
                            results.Add((card.Name, armor.Name, "Female", arma.FemaleMesh, kind, res?.ProviderName ?? "MISSING"));
                        }
                    }
                }
            }
        }
        finally
        {
            _useBodySlideBuild = prev;
        }
        return results;
    }

    private ResolvedMeshPart? BuildResolvedMeshPart(
        FormKey recKey,
        string pluginName,
        string editorId,
        string requestedMesh,
        ResolvedAsset winningMesh,
        IReadOnlyList<(string ShapeName, int Index, FormKey Txst)> altTextures,
        FormKey? skinTxstKey)
    {
        byte[] nifBytes;
        if (winningMesh.OriginKind == AssetOriginKind.LooseFile && File.Exists(winningMesh.PhysicalPath))
        {
            try
            {
                nifBytes = DragonbornsLedger.Core.IO.FileReadRetry.ReadAllBytes(winningMesh.PhysicalPath);
            }
            catch
            {
                return null;
            }
        }
        else if (!_vfs.TryReadAllBytes(winningMesh.RelativePath, out nifBytes, out _))
        {
            return null;
        }

        var scanned = NifTextureScanner.ScanShapes(nifBytes);
        var shapeList = new List<ResolvedShapeAssets>(scanned.Count);

        for (var idx = 0; idx < scanned.Count; idx++)
        {
            var sh = scanned[idx];
            var rawSlots = new string[Math.Max(9, sh.TextureSlots.Count)];
            for (var s = 0; s < sh.TextureSlots.Count; s++) rawSlots[s] = sh.TextureSlots[s];

            var isSkinShader = sh.ShaderType is 1 or 2 or 5;
            if (skinTxstKey is { } skKey &&
                _txsts.TryGetValue(skKey, out var skTxst) &&
                (isSkinShader || string.IsNullOrWhiteSpace(rawSlots[0])))
            {
                OverlayTxstSlots(rawSlots, skTxst, isSkinShader);
            }

            foreach (var alt in altTextures)
            {
                var nameMatches = !string.IsNullOrEmpty(alt.ShapeName) &&
                    alt.ShapeName.Equals(sh.ShapeName, StringComparison.OrdinalIgnoreCase);
                var indexMatches = string.IsNullOrEmpty(alt.ShapeName) && alt.Index == idx;
                if ((nameMatches || indexMatches) && _txsts.TryGetValue(alt.Txst, out var altTxst))
                {
                    OverlayTxstSlots(rawSlots, altTxst, isSkinShader);
                }
            }

            var resolvedSlots = new ResolvedAsset?[rawSlots.Length];
            for (var s = 0; s < rawSlots.Length; s++)
            {
                var normSlot = NifTextureScanner.NormalizeTextureSlotPath(rawSlots[s]);
                if (normSlot.Length > 0) resolvedSlots[s] = _vfs.Resolve(normSlot);
            }

            shapeList.Add(new ResolvedShapeAssets(
                sh.ShapeName, sh.ShaderType, sh.ShaderFlags1, sh.ShaderFlags2, resolvedSlots, rawSlots));
        }

        return new ResolvedMeshPart(recKey, pluginName, editorId, requestedMesh, winningMesh, shapeList);
    }

    private static void OverlayTxstSlots(string[] rawSlots, TxstLite txst, bool isSkinShader)
    {
        if (!string.IsNullOrWhiteSpace(txst.Slots[0]))
        {
            var newDiff = txst.Slots[0]!;
            rawSlots[0] = newDiff;
            if (!newDiff.Contains("\\pbr\\", StringComparison.OrdinalIgnoreCase) &&
                !newDiff.Contains("/pbr/", StringComparison.OrdinalIgnoreCase) &&
                string.IsNullOrWhiteSpace(txst.Slots[2]) &&
                rawSlots.Length > 5 &&
                !string.IsNullOrWhiteSpace(rawSlots[5]) &&
                (rawSlots[5].Contains("\\pbr\\", StringComparison.OrdinalIgnoreCase) ||
                 rawSlots[5].EndsWith("_rmaos.dds", StringComparison.OrdinalIgnoreCase)))
            {
                rawSlots[5] = string.Empty;
            }
        }

        if (!string.IsNullOrWhiteSpace(txst.Slots[1])) rawSlots[1] = txst.Slots[1]!;
        if (!string.IsNullOrWhiteSpace(txst.Slots[2])) rawSlots[isSkinShader ? 2 : 5] = txst.Slots[2]!;
        if (!string.IsNullOrWhiteSpace(txst.Slots[3])) rawSlots[2] = txst.Slots[3]!;
        if (!string.IsNullOrWhiteSpace(txst.Slots[4])) rawSlots[3] = txst.Slots[4]!;
        if (!string.IsNullOrWhiteSpace(txst.Slots[5])) rawSlots[4] = txst.Slots[5]!;
        if (!string.IsNullOrWhiteSpace(txst.Slots[6]) && rawSlots.Length > 6) rawSlots[6] = txst.Slots[6]!;
        if (!string.IsNullOrWhiteSpace(txst.Slots[7]) && rawSlots.Length > 7) rawSlots[7] = txst.Slots[7]!;
    }

    private void LoadSinglePlugin(PluginEntry plugin, string stringsFolder, Language targetLang)
    {
        const int maxAttempts = 3;
        for (var attempt = 1; attempt <= maxAttempts; attempt++)
        {
            try
            {
                var readParams = new BinaryReadParameters
                {
                    StringsParam = new StringsReadParameters
                    {
                        StringsFolderOverride = stringsFolder,
                        TargetLanguage = targetLang
                    }
                };

                // Stage all additions and deletions locally so a half-failed plugin NEVER leaves partial state.
                var txstUp = new Dictionary<FormKey, TxstLite>();
                var txstDel = new List<FormKey>();
                var armaUp = new Dictionary<FormKey, ArmaLite>();
                var armaDel = new List<FormKey>();
                var armoUp = new Dictionary<FormKey, ArmorRec>();
                var armoDel = new List<FormKey>();
                var kwUp = new Dictionary<FormKey, string>();
                var kwDel = new List<FormKey>();
                var projUp = new Dictionary<FormKey, ProjectileModelRec>();
                var projDel = new List<FormKey>();
                var weapUp = new Dictionary<FormKey, WeaponRec>();
                var weapDel = new List<FormKey>();
                var ammoUp = new Dictionary<FormKey, AmmoRec>();
                var ammoDel = new List<FormKey>();
                var mgefUp = new Dictionary<FormKey, MgefLite>();
                var mgefDel = new List<FormKey>();
                var enchUp = new Dictionary<FormKey, EnchLite>();
                var enchDel = new List<FormKey>();
                var globUp = new Dictionary<FormKey, float>();
                var globDel = new List<FormKey>();
                var nonArmorUp = new Dictionary<FormKey, string>();
                var nonArmorDel = new List<FormKey>();
                var lvliUp = new Dictionary<FormKey, RawLvliSnapshot>();
                var lvliDel = new List<FormKey>();
                var hpUp = new Dictionary<FormKey, HeadPartLite>();
                var hpDel = new List<FormKey>();
                var raceUp = new Dictionary<FormKey, RaceSkinLite>();
                var raceDel = new List<FormKey>();
                int? newDiffMax = null;

                using (var mod = SkyrimMod.CreateFromBinaryOverlay(
                    new ModPath(ModKey.FromFileName(plugin.FileName), plugin.FullPath),
                    SkyrimRelease.SkyrimSE,
                    readParams))
                {
                    foreach (var txst in mod.TextureSets)
                    {
                        if (txst.IsDeleted) { txstDel.Add(txst.FormKey); continue; }
                        txstUp[txst.FormKey] = new TxstLite(txst.FormKey,
                        [
                            txst.Diffuse?.GivenPath,
                            txst.NormalOrGloss?.GivenPath,
                            txst.EnvironmentMaskOrSubsurfaceTint?.GivenPath,
                            txst.GlowOrDetailMap?.GivenPath,
                            txst.Height?.GivenPath,
                            txst.Environment?.GivenPath,
                            txst.Multilayer?.GivenPath,
                            txst.BacklightMaskOrSpecular?.GivenPath
                        ]);
                    }

                    foreach (var kw in mod.Keywords)
                    {
                        if (kw.IsDeleted) { kwDel.Add(kw.FormKey); continue; }
                        kwUp[kw.FormKey] = kw.EditorID ?? string.Empty;
                    }

                    foreach (var arma in mod.ArmorAddons)
                    {
                        if (arma.IsDeleted) { armaDel.Add(arma.FormKey); continue; }
                        armaUp[arma.FormKey] = new ArmaLite(
                            arma.FormKey,
                            plugin.FileName,
                            arma.EditorID ?? string.Empty,
                            arma.Race.IsNull ? null : arma.Race.FormKey,
                            arma.AdditionalRaces.Select(r => r.FormKey).ToArray(),
                            arma.WorldModel?.Male?.File.GivenPath,
                            arma.WorldModel?.Female?.File.GivenPath,
                            arma.SkinTexture?.Male is { IsNull: false } ms ? ms.FormKey : null,
                            arma.SkinTexture?.Female is { IsNull: false } fsKey ? fsKey.FormKey : null,
                            ExtractAltTextures(arma.WorldModel?.Male),
                            ExtractAltTextures(arma.WorldModel?.Female));
                    }

                    foreach (var armo in mod.Armors)
                    {
                        if (armo.IsDeleted) { armoDel.Add(armo.FormKey); continue; }
                        var name = ArmorVisualResolver.ResolveTranslatedString(armo.Name, targetLang)
                            ?? armo.EditorID
                            ?? armo.FormKey.ToString();
                        var bt = armo.BodyTemplate;
                        var nonPlayable = (armo.MajorFlags & Armor.MajorFlag.NonPlayable) != 0 ||
                            (bt is not null && (bt.Flags & BodyTemplate.Flag.NonPlayable) != 0);
                        armoUp[armo.FormKey] = new ArmorRec(
                            armo.FormKey,
                            plugin.FileName,
                            armo.EditorID ?? string.Empty,
                            name,
                            armo.TemplateArmor.IsNull ? null : armo.TemplateArmor.FormKey,
                            armo.ObjectEffect.IsNull ? null : armo.ObjectEffect.FormKey,
                            bt?.ArmorType ?? ArmorType.Clothing,
                            bt?.FirstPersonFlags ?? 0,
                            nonPlayable,
                            armo.Armature.Select(a => a.FormKey).ToArray(),
                            armo.ArmorRating,
                            armo.Weight,
                            armo.Value,
                            armo.Keywords is { Count: > 0 } akw
                                ? akw.Where(k => !k.IsNull).Select(k => k.FormKey).ToArray()
                                : Array.Empty<FormKey>());
                    }

                    foreach (var proj in mod.Projectiles)
                    {
                        if (proj.IsDeleted) { projDel.Add(proj.FormKey); continue; }
                        projUp[proj.FormKey] = new ProjectileModelRec(
                            proj.FormKey,
                            plugin.FileName,
                            proj.EditorID ?? string.Empty,
                            proj.Model?.File.GivenPath,
                            ExtractAltTextures(proj.Model));
                    }

                    foreach (var weap in mod.Weapons)
                    {
                        if (weap.IsDeleted)
                        {
                            weapDel.Add(weap.FormKey);
                            nonArmorDel.Add(weap.FormKey);
                            continue;
                        }

                        var name = ArmorVisualResolver.ResolveTranslatedString(weap.Name, targetLang)
                            ?? weap.EditorID
                            ?? weap.FormKey.ToString();
                        var wData = weap.Data;
                        var wStats = weap.BasicStats;
                        var wCrit = weap.Critical;
                        var nonPlayable = (weap.MajorFlags & Weapon.MajorFlag.NonPlayable) != 0 ||
                            (wData is not null && (wData.Flags & WeaponData.Flag.NonPlayable) != 0);

                        weapUp[weap.FormKey] = new WeaponRec(
                            weap.FormKey,
                            plugin.FileName,
                            weap.EditorID ?? string.Empty,
                            name,
                            weap.Template.IsNull ? null : weap.Template.FormKey,
                            weap.ObjectEffect.IsNull ? null : weap.ObjectEffect.FormKey,
                            weap.EnchantmentAmount ?? 0,
                            wData?.AnimationType ?? WeaponAnimationType.HandToHand,
                            wData is not null,
                            wStats?.Damage ?? 0,
                            wData?.Speed ?? 0f,
                            wData?.Reach ?? 0f,
                            wData?.Stagger ?? 0f,
                            wCrit?.Damage ?? 0,
                            wStats?.Weight ?? 0f,
                            wStats?.Value ?? 0,
                            nonPlayable,
                            weap.Model?.File.GivenPath, // Strictly world model, NEVER FirstPersonModel!
                            ExtractAltTextures(weap.Model),
                            weap.Keywords?.Select(k => k.FormKey).ToArray() ?? Array.Empty<FormKey>());

                        nonArmorUp[weap.FormKey] = "weapons";
                    }

                    foreach (var ammo in mod.Ammunitions)
                    {
                        if (ammo.IsDeleted)
                        {
                            ammoDel.Add(ammo.FormKey);
                            nonArmorDel.Add(ammo.FormKey);
                            continue;
                        }

                        var name = ArmorVisualResolver.ResolveTranslatedString(ammo.Name, targetLang)
                            ?? ammo.EditorID
                            ?? ammo.FormKey.ToString();
                        var nonPlayable = (ammo.Flags & Ammunition.Flag.NonPlayable) != 0;
                        var isBolt = (ammo.Flags & Ammunition.Flag.NonBolt) == 0;

                        ammoUp[ammo.FormKey] = new AmmoRec(
                            ammo.FormKey,
                            plugin.FileName,
                            ammo.EditorID ?? string.Empty,
                            name,
                            ammo.Damage,
                            ammo.Weight,
                            ammo.Value,
                            nonPlayable,
                            isBolt,
                            ammo.Projectile.IsNull ? null : ammo.Projectile.FormKey,
                            ammo.Model?.File.GivenPath,
                            ExtractAltTextures(ammo.Model),
                            ammo.Keywords?.Select(k => k.FormKey).ToArray() ?? Array.Empty<FormKey>());

                        nonArmorUp[ammo.FormKey] = "ammo";
                    }

                    foreach (var mgef in mod.MagicEffects)
                    {
                        if (mgef.IsDeleted) { mgefDel.Add(mgef.FormKey); continue; }
                        var name = ArmorVisualResolver.ResolveTranslatedString(mgef.Name, targetLang) ?? mgef.EditorID ?? string.Empty;
                        var desc = ArmorVisualResolver.ResolveTranslatedString(mgef.Description, targetLang);
                        mgefUp[mgef.FormKey] = new MgefLite(name, desc, mgef.Archetype.ActorValue, mgef.Archetype.Type);
                    }

                    foreach (var ench in mod.ObjectEffects)
                    {
                        if (ench.IsDeleted) { enchDel.Add(ench.FormKey); continue; }
                        var name = ArmorVisualResolver.ResolveTranslatedString(ench.Name, targetLang) ?? ench.EditorID ?? string.Empty;
                        var effects = ench.Effects
                            .Where(e => !e.BaseEffect.IsNull)
                            .Select(e => new EnchEffectLite(
                                e.BaseEffect.FormKey,
                                e.Data?.Magnitude ?? 0f,
                                e.Data?.Duration ?? 0,
                                e.Data?.Area ?? 0))
                            .ToArray();
                        enchUp[ench.FormKey] = new EnchLite(
                            name,
                            ench.BaseEnchantment.IsNull ? null : ench.BaseEnchantment.FormKey,
                            effects);
                    }

                    foreach (var g in mod.Globals)
                    {
                        if (g.IsDeleted) { globDel.Add(g.FormKey); continue; }
                        float? val = g switch
                        {
                            IGlobalFloatGetter gf => gf.Data,
                            IGlobalIntGetter gi => gi.Data,
                            IGlobalShortGetter gs => gs.Data,
                            _ => null
                        };
                        if (val is { } fv) globUp[g.FormKey] = fv;
                    }

                    foreach (var gs in mod.GameSettings)
                    {
                        if (gs.IsDeleted) continue;
                        if (string.Equals(gs.EditorID, "iLevItemLevelDifferenceMax", StringComparison.OrdinalIgnoreCase) &&
                            gs is IGameSettingIntGetter gsi &&
                            gsi.Data is { } diffVal)
                        {
                            newDiffMax = Math.Max(0, diffVal);
                        }
                    }

                    foreach (var ing in mod.Ingestibles)
                    {
                        if (ing.IsDeleted) nonArmorDel.Add(ing.FormKey);
                        else nonArmorUp[ing.FormKey] = "potions";
                    }
                    foreach (var bk in mod.Books)
                    {
                        if (bk.IsDeleted) nonArmorDel.Add(bk.FormKey);
                        else nonArmorUp[bk.FormKey] = "books";
                    }
                    foreach (var ingr in mod.Ingredients)
                    {
                        if (ingr.IsDeleted) nonArmorDel.Add(ingr.FormKey);
                        else nonArmorUp[ingr.FormKey] = "ingredients";
                    }
                    foreach (var misc in mod.MiscItems)
                    {
                        if (misc.IsDeleted) nonArmorDel.Add(misc.FormKey);
                        else nonArmorUp[misc.FormKey] = "misc";
                    }
                    foreach (var sg in mod.SoulGems)
                    {
                        if (sg.IsDeleted) nonArmorDel.Add(sg.FormKey);
                        else nonArmorUp[sg.FormKey] = "soul gems";
                    }
                    foreach (var ky in mod.Keys)
                    {
                        if (ky.IsDeleted) nonArmorDel.Add(ky.FormKey);
                        else nonArmorUp[ky.FormKey] = "keys";
                    }
                    foreach (var sc in mod.Scrolls)
                    {
                        if (sc.IsDeleted) nonArmorDel.Add(sc.FormKey);
                        else nonArmorUp[sc.FormKey] = "scrolls";
                    }

                    foreach (var lvli in mod.LeveledItems)
                    {
                        if (lvli.IsDeleted)
                        {
                            lvliDel.Add(lvli.FormKey);
                            continue;
                        }

                        var origin = _lvlis.TryGetValue(lvli.FormKey, out var prev)
                            ? prev.OriginPlugin
                            : lvli.FormKey.ModKey.FileName.String;

                        var entries = new List<RawLvliEntry>();
                        if (lvli.Entries is not null)
                        {
                            foreach (var e in lvli.Entries)
                            {
                                if (e.Data is null || e.Data.Reference.IsNull) continue;
                                entries.Add(new RawLvliEntry(e.Data.Level, e.Data.Count, e.Data.Reference.FormKey));
                            }
                        }

                        lvliUp[lvli.FormKey] = new RawLvliSnapshot(
                            lvli.FormKey,
                            lvli.EditorID ?? string.Empty,
                            origin,
                            plugin.FileName,
                            lvli.Flags,
                            (byte)Math.Clamp(Math.Round(lvli.ChanceNone.Value * 100.0), 0, 100),
                            entries,
                            lvli.Global.IsNull ? null : lvli.Global.FormKey);
                    }

                    if (plugin.FileName.Equals("Skyrim.esm", StringComparison.OrdinalIgnoreCase) || _races.Count > 0)
                    {
                        foreach (var hp in mod.HeadParts)
                        {
                            if (hp.IsDeleted) { hpDel.Add(hp.FormKey); continue; }
                            hpUp[hp.FormKey] = new HeadPartLite(
                                hp.FormKey,
                                plugin.FileName,
                                hp.EditorID ?? string.Empty,
                                hp.Type,
                                hp.Model?.File.GivenPath,
                                hp.TextureSet.IsNull ? null : hp.TextureSet.FormKey);
                        }

                        foreach (var race in mod.Races)
                        {
                            if (race.IsDeleted) { raceDel.Add(race.FormKey); continue; }
                            if (race.FormKey != NordRaceKey && race.FormKey != DefaultRaceKey) continue;
                            var mHead = race.HeadData?.Male;
                            var fHead = race.HeadData?.Female;
                            raceUp[race.FormKey] = new RaceSkinLite(
                                race.FormKey,
                                race.Skin.IsNull ? null : race.Skin.FormKey,
                                mHead?.DefaultFaceTexture is { IsNull: false } dft ? dft.FormKey : null,
                                mHead?.HeadParts
                                    .Where(p => p.Head is { IsNull: false })
                                    .Select(p => p.Head.FormKey)
                                    .ToArray() ?? Array.Empty<FormKey>(),
                                fHead?.DefaultFaceTexture is { IsNull: false } fDft ? fDft.FormKey : null,
                                fHead?.HeadParts
                                    .Where(p => p.Head is { IsNull: false })
                                    .Select(p => p.Head.FormKey)
                                    .ToArray() ?? Array.Empty<FormKey>());
                        }
                    }
                }

                // Atomic commit: apply deletions & additions ONLY after the entire plugin read succeeded.
                void Commit<T>(Dictionary<FormKey, T> target, List<FormKey> dels, Dictionary<FormKey, T> ups)
                {
                    foreach (var k in dels) target.Remove(k);
                    foreach (var kv in ups) target[kv.Key] = kv.Value;
                }

                Commit(_txsts, txstDel, txstUp);
                Commit(_keywords, kwDel, kwUp);
                Commit(_armas, armaDel, armaUp);
                Commit(_armors, armoDel, armoUp);
                Commit(_projectiles, projDel, projUp);
                Commit(_weapons, weapDel, weapUp);
                Commit(_ammo, ammoDel, ammoUp);
                Commit(_mgefs, mgefDel, mgefUp);
                Commit(_enchs, enchDel, enchUp);
                Commit(_globals, globDel, globUp);
                Commit(_nonArmorItemCategories, nonArmorDel, nonArmorUp);
                Commit(_lvlis, lvliDel, lvliUp);
                Commit(_headParts, hpDel, hpUp);
                Commit(_races, raceDel, raceUp);
                if (newDiffMax is { } dVal)
                {
                    _levelDifferenceMax = dVal;
                    _levelDifferenceMaxPlugin = plugin.FileName;
                }

                return;
            }
            catch (IOException) when (attempt < maxAttempts)
            {
                Thread.Sleep(150 * attempt);
            }
            catch (Exception ex)
            {
                _logger?.LogSkippedPlugin(plugin.FileName, ex.Message);
                return;
            }
        }
    }

    private static IReadOnlyList<(string ShapeName, int Index, FormKey Txst)> ExtractAltTextures(IModelGetter? model)
    {
        if (model?.AlternateTextures is not { Count: > 0 } alts) return Array.Empty<(string, int, FormKey)>();
        return alts.Where(a => !a.NewTexture.IsNull).Select(a => (a.Name ?? string.Empty, a.Index, a.NewTexture.FormKey)).ToArray();
    }

    private static string FormatArmorType(ArmorType type) => type switch
    {
        ArmorType.HeavyArmor => "Heavy",
        ArmorType.LightArmor => "Light",
        _ => "Clothing"
    };

    private static string FormatSlotSummary(BipedObjectFlag flags)
    {
        var names = new List<string>();
        if ((flags & BipedObjectFlag.Head) != 0 || (flags & BipedObjectFlag.Hair) != 0 || (flags & BipedObjectFlag.Circlet) != 0) names.Add("Head");
        if ((flags & BipedObjectFlag.Body) != 0) names.Add("Body");
        if ((flags & BipedObjectFlag.Hands) != 0) names.Add("Hands");
        if ((flags & BipedObjectFlag.Feet) != 0) names.Add("Feet");
        if ((flags & BipedObjectFlag.Shield) != 0) names.Add("Shield");
        return names.Count > 0 ? string.Join(", ", names) : flags.ToString();
    }

    public static string HumanizeEditorId(string? editorId, string fallback)
    {
        if (string.IsNullOrWhiteSpace(editorId)) return fallback;
        var s = Regex.Replace(editorId, @"^(LItem|LL_|Sublist|Vendor)", "", RegexOptions.IgnoreCase);
        var segments = s.Split('_', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (segments.Length == 0) return fallback;

        var parts = new List<string>(segments.Length);
        foreach (var raw in segments)
        {
            var seg = raw;
            // Keep digit+uppercase mod prefixes together (e.g. ClothesFarm3DNPC -> Clothes Farm 3DNPC, 0CCE -> 0CCE, 3DMCue2Death -> 3DM Cue2 Death)
            seg = Regex.Replace(seg, @"([a-z])([0-9]+[A-Z]{2,})", "$1 $2");
            // Split camelCase lowercase->Uppercase without breaking leading digits off uppercase prefixes
            seg = Regex.Replace(seg, @"([a-z])([A-Z])", "$1 $2");
            // Split word-ending digits before a CamelCase word (Cue2Death -> Cue2 Death)
            seg = Regex.Replace(seg, @"([a-z][0-9]+)([A-Z][a-z])", "$1 $2");
            // Split uppercase acronym before CamelCase word (e.g. 3DMCue -> 3DM Cue, DNPCItem -> DNPC Item)
            seg = Regex.Replace(seg, @"([A-Z]+)([A-Z][a-z])", "$1 $2");
            parts.Add(seg);
        }

        var result = Regex.Replace(string.Join(' ', parts), @"\s+", " ").Trim();
        return result.Length > 0 ? result : fallback;
    }
}
