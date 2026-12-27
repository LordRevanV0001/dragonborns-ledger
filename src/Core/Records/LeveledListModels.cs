using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;

namespace DragonbornsLedger.Core.Records;

public enum CardKind
{
    SinglePiece,
    FullSet,
    Weapon,
    Ammo
}

public enum RenderGender
{
    Male,
    Female
}

public enum WeaponCategory
{
    Sword,
    Axe,
    Mace,
    Dagger,
    Greatsword,
    Battleaxe,
    Warhammer,
    Bow,
    Crossbow,
    Staff,
    Ammo,
    Other
}

public enum ItemBrowseCategory
{
    HeavyArmor,
    LightArmor,
    Clothing,
    Shield,
    Necklace,
    Ring,
    Circlet,
    Sword,
    Axe,
    Mace,
    Dagger,
    Greatsword,
    Battleaxe,
    Warhammer,
    Bow,
    Crossbow,
    Staff,
    Ammo,
    Other
}

[Flags]
public enum WeaponCategoryFlags
{
    None = 0,
    Sword = 1 << 0,
    Axe = 1 << 1,
    Mace = 1 << 2,
    Dagger = 1 << 3,
    Greatsword = 1 << 4,
    Battleaxe = 1 << 5,
    Warhammer = 1 << 6,
    Bow = 1 << 7,
    Crossbow = 1 << 8,
    Staff = 1 << 9,
    Ammo = 1 << 10,
    Other = 1 << 11
}

public sealed record WeaponRec(
    FormKey Key,
    string Plugin,
    string EditorId,
    string Name,
    FormKey? TemplateKey,
    FormKey? EnchantmentKey,
    ushort EnchantmentAmount,
    WeaponAnimationType AnimationType,
    bool HasAnimationType,
    float Damage,
    float Speed,
    float Reach,
    float Stagger,
    ushort CriticalDamage,
    float Weight,
    uint Value,
    bool IsNonPlayable,
    string? ModelPath,
    IReadOnlyList<(string ShapeName, int Index, FormKey Txst)> AltTextures,
    IReadOnlyList<FormKey> Keywords);

public sealed record AmmoRec(
    FormKey Key,
    string Plugin,
    string EditorId,
    string Name,
    float Damage,
    float Weight,
    uint Value,
    bool IsNonPlayable,
    bool IsBolt,
    FormKey? ProjectileKey,
    string? ModelPath,
    IReadOnlyList<(string ShapeName, int Index, FormKey Txst)> AltTextures,
    IReadOnlyList<FormKey> Keywords);

public sealed record ProjectileModelRec(
    FormKey Key,
    string Plugin,
    string EditorId,
    string? ModelPath,
    IReadOnlyList<(string ShapeName, int Index, FormKey Txst)> AltTextures);

public sealed record WeaponListSummary(
    string FormKeyString,
    string EditorId,
    string OriginPlugin,
    string WinningPlugin,
    string? ChangedBy,
    bool IsBaseGameList,
    bool IsUseAll,
    bool HasArmor,
    bool HasWeapon,
    bool HasAmmo,
    bool HasEnchanted,
    WeaponCategoryFlags Categories,
    int DirectAndNestedWeaponCount,
    int DirectAndNestedAmmoCount,
    int DirectAndNestedArmorCount,
    int LinkedListCount,
    IReadOnlyList<string> SearchableItemNames);

public sealed record LevelCountEntry(short Level, short Count);

public sealed record EnchantmentEffectView(
    string Name,
    string Description);

public sealed record EnchantedVariantView(
    string FormKeyString,
    string WinningPlugin,
    string Name,
    string EnchantmentName,
    short LowestLevel,
    IReadOnlyList<LevelCountEntry> Occurrences,
    IReadOnlyList<EnchantmentEffectView> Effects,
    int EntryCount = 1,
    short MaxItemCount = 1,
    double? DropChancePercent = null);

public sealed record SetPieceSummary(
    string SlotLabel,
    string FormKeyString,
    string WinningPlugin,
    string Name,
    string ArmorType,
    bool IsEnchanted,
    string? MeshPath,
    float ArmorRating = 0f,
    float Weight = 0f,
    uint Value = 0,
    double? DropChanceInSublistPercent = null,
    double? TotalDropChancePercent = null,
    double? PlainChancePercent = null,
    double? EnchantedChancePercent = null,
    double? MissingChancePercent = null,
    int OtherArmorCount = 0,
    string ChanceBreakdownText = "",
    IReadOnlyList<EnchantedVariantView>? EnchantedVariants = null);

public sealed record ArmorCardModel(
    string CardId,
    CardKind Kind,
    string Name,
    string BaseFormKeyString,
    string WinningPlugin,
    string ArmorType,
    string SlotSummary,
    bool IsShield,
    short LowestLevel,
    IReadOnlyList<LevelCountEntry> Occurrences,
    IReadOnlyList<EnchantedVariantView> EnchantedVariants,
    IReadOnlyList<SetPieceSummary> SetPieces,
    IReadOnlyList<string> ExtraSameSlotNotes,
    IReadOnlyList<FormKey> ComponentArmorKeys,
    IReadOnlyList<string> MissingBodyFallbackSlots,
    string CacheKeyHint,
    int EntryCount = 1,
    short MaxItemCount = 1,
    double? DropChancePercent = null,
    double? TotalDropChancePercent = null,
    string? ChanceNote = null,
    string? MissingSlotsLabel = null,
    float ArmorRating = 0f,
    float Weight = 0f,
    uint Value = 0,
    bool IsJewelry = false,
    bool HasEnchantment = false,
    string? SourceSublistKey = null,
    string EditorId = "",
    double? AnyPieceEnchantedChancePercent = null,
    string SetEnchantedSummary = "No",
    bool HasFemaleModel = true,
    string? FemaleModelNote = null,
    WeaponCategory? WeaponCategory = null,
    string WeaponHandedness = "",
    float Damage = 0f,
    float Speed = 0f,
    float Reach = 0f,
    float Stagger = 0f,
    ushort CriticalDamage = 0,
    ushort EnchantmentCharge = 0,
    string EnchantmentName = "",
    IReadOnlyList<EnchantmentEffectView>? DirectEnchantmentEffects = null,
    bool IsAmmoFallbackModel = false,
    bool IsRing = false);

public sealed record LinkedListCardModel(
    string FormKeyString,
    string EditorId,
    string DisplayName,
    int ArmorCount,
    bool IsFullSet,
    int EntryCount = 1,
    short MaxItemCount = 1,
    short LowestLevel = 1,
    double? DropChancePercent = null,
    double? TotalDropChancePercent = null,
    string? ChanceNote = null,
    string? SetCardId = null,
    int FullSetCount = 0,
    int WeaponCount = 0,
    int AmmoCount = 0,
    string? PreviewCardId = null,
    bool PreviewIsWeapon = false,
    bool HasGenderedArmor = true);

public sealed record LeveledListSummary(
    string FormKeyString,
    string EditorId,
    string OriginPlugin,
    string WinningPlugin,
    string? ChangedBy,
    string DefaultName,
    string DefaultDescription,
    bool IsBaseGameList,
    bool IsUseAll,
    bool IsFullSetList,
    int DirectAndNestedArmorCount,
    int LinkedListCount,
    IReadOnlyList<string> SearchableArmorNames,
    bool HasHeavy = false,
    bool HasLight = false,
    bool HasClothing = false,
    bool HasShield = false,
    bool HasJewelry = false,
    bool HasEnchanted = false,
    int FullSetCount = 0,
    bool HasArmor = true,
    bool HasWeapon = false,
    bool HasAmmo = false,
    WeaponCategoryFlags WeaponCategories = WeaponCategoryFlags.None,
    int DirectAndNestedWeaponCount = 0,
    int DirectAndNestedAmmoCount = 0);

public sealed record LevelRangeOption(
    int MinLevel,
    int? MaxLevel,
    string Label,
    int SampleLevel);

public sealed record NotAtThisLevelEntry(
    string Name,
    string EditorId,
    string Reason);

public sealed record LeveledListDetail(
    LeveledListSummary Summary,
    IReadOnlyList<LinkedListCardModel> LinkedLists,
    IReadOnlyList<ArmorCardModel> Cards,
    int PlayerLevel = 1,
    double? ChanceNonePercent = 0,
    bool ChanceNoneFromGlobal = false,
    bool CalculateFromAllLevels = false,
    IReadOnlyList<LevelRangeOption>? LevelRanges = null,
    IReadOnlyList<NotAtThisLevelEntry>? NotAtThisLevel = null,
    string? EmptyAtThisLevelMessage = null,
    string? PicksMultipleTimesNote = null,
    int LevelDifferenceMax = 0,
    string? HiddenNonArmorNote = null,
    int HiddenNonArmorEntryCount = 0,
    IReadOnlyList<ArmorCardModel>? LinkedPreviewCards = null);

public sealed record RawLvliEntry(
    short Level,
    short Count,
    FormKey ReferenceKey);

public sealed record RawLvliSnapshot(
    FormKey FormKey,
    string EditorId,
    string OriginPlugin,
    string WinningPlugin,
    LeveledItem.Flag Flags,
    byte ChanceNonePercent,
    IReadOnlyList<RawLvliEntry> Entries,
    FormKey? ChanceNoneGlobalKey = null);

public sealed record CatalogStats(
    int TotalLeveledLists,
    int ArmorLeveledLists,
    int BaseGameTotalLeveledLists,
    int BaseGameArmorLeveledLists,
    int TotalArmors,
    int UniqueVisualLooks,
    int SkippedPlugins,
    double LoadTimeMs,
    int WeaponLeveledLists = 0,
    int MixedArmorWeaponLeveledLists = 0,
    int BaseGameWeaponLeveledLists = 0,
    int TotalWeapons = 0,
    int TotalAmmo = 0,
    int UniqueWeaponModels = 0,
    int UniqueAmmoModels = 0);

public sealed record ReportItemRow(
    string ItemName,
    string WinningPlugin,
    double? DropChancePercent,
    int TimesListed,
    string LevelRangeLabel,
    string SlotSummary,
    float ArmorRating,
    float Weight,
    uint Value,
    string EnchantmentSummary,
    bool IsUseAll,
    string ItemType = "Armor",
    float Damage = 0f,
    float Speed = 0f,
    float Reach = 0f,
    float Stagger = 0f,
    ushort CriticalDamage = 0,
    string Handedness = "",
    ushort EnchantmentCharge = 0,
    short AmmoCount = 0,
    string ItemEditorId = "");

public sealed record ContainingListRef(
    string FormKeyString,
    string EditorId,
    string DefaultName,
    string WinningPlugin);

public sealed record SingleItemSummary(
    string FormKeyString,
    string EditorId,
    string DefaultName,
    string WinningPlugin,
    ItemBrowseCategory Category,
    string CategoryLabel,
    bool IsWeapon,
    bool IsAmmo,
    bool IsJewelry,
    bool IsRing,
    bool HasEnchantment,
    bool HasFemaleModel,
    float ArmorRating,
    float Damage,
    float Speed,
    float Reach,
    float Stagger,
    ushort CriticalDamage,
    float Weight,
    uint Value,
    string Handedness,
    string SlotSummary,
    string EnchantmentName,
    ushort EnchantmentCharge,
    IReadOnlyList<EnchantmentEffectView> EnchantmentEffects,
    int ContainingListCount);

public sealed record LoadTimingBreakdown(
    double SourceInitMs,
    double VfsIndexMs,
    double StringsStageMs,
    double PluginLoadMs,
    double ListAnalysisMs,
    double DbSaveMs,
    double TotalMs,
    bool FromSessionCache = false);
