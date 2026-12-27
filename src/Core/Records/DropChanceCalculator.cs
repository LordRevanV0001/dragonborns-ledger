using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;

namespace DragonbornsLedger.Core.Records;

public sealed record ListChanceContext(
    int PlayerLevel,
    bool IsUseAll,
    bool CalculateFromAllLevels,
    double? ChanceNonePercent,
    bool ChanceNoneFromGlobal,
    bool ChanceNoneUnknown,
    int EligibleEntryCount,
    short? HighestEligibleLevel,
    int LevelDifferenceMax = 0);

public sealed record EntryChanceResult(
    int TotalEntryCount,
    int EligibleEntryCount,
    short MaxItemCount,
    double? DropChancePercent,
    string? ChanceNote);

public static class DropChanceCalculator
{
    public static ListChanceContext CreateContext(
        RawLvliSnapshot lvli,
        IReadOnlyDictionary<FormKey, float> globals,
        int playerLevel,
        int levelDifferenceMax = 0)
    {
        var clampedLevel = Math.Max(1, playerLevel);
        var diffMax = Math.Max(0, levelDifferenceMax);
        var isUseAll = (lvli.Flags & LeveledItem.Flag.UseAll) != 0;
        var calcAllLevels = (lvli.Flags & LeveledItem.Flag.CalculateFromAllLevelsLessThanOrEqualPlayer) != 0;

        double? chanceNone;
        var fromGlobal = false;
        var unknown = false;

        if (lvli.ChanceNoneGlobalKey is { } gk)
        {
            fromGlobal = true;
            if (globals.TryGetValue(gk, out var gv))
            {
                chanceNone = Math.Clamp(gv, 0f, 100f);
            }
            else
            {
                chanceNone = null;
                unknown = true;
            }
        }
        else
        {
            chanceNone = Math.Clamp(lvli.ChanceNonePercent, (byte)0, (byte)100);
        }

        short? maxEligible = null;
        var eligibleCount = 0;

        foreach (var e in lvli.Entries)
        {
            if (e.Level <= clampedLevel)
            {
                if (maxEligible is null || e.Level > maxEligible.Value)
                {
                    maxEligible = e.Level;
                }
            }
        }

        if (maxEligible is not null)
        {
            if (isUseAll || calcAllLevels)
            {
                eligibleCount = lvli.Entries.Count(e => e.Level <= clampedLevel);
            }
            else
            {
                // When CalculateFromAllLevels is OFF, Skyrim allows entries within iLevItemLevelDifferenceMax below the highest eligible level.
                var minAllowed = maxEligible.Value - diffMax;
                eligibleCount = lvli.Entries.Count(e => e.Level <= clampedLevel && e.Level >= minAllowed);
            }
        }

        return new ListChanceContext(
            clampedLevel,
            isUseAll,
            calcAllLevels,
            chanceNone,
            fromGlobal,
            unknown,
            eligibleCount,
            maxEligible,
            diffMax);
    }

    public static bool IsEntryEligible(ListChanceContext ctx, short entryLevel)
    {
        if (entryLevel > ctx.PlayerLevel || ctx.HighestEligibleLevel is null)
        {
            return false;
        }

        if (ctx.IsUseAll || ctx.CalculateFromAllLevels)
        {
            return true;
        }

        return entryLevel >= ctx.HighestEligibleLevel.Value - ctx.LevelDifferenceMax;
    }

    public static EntryChanceResult ComputeForEntries(
        ListChanceContext ctx,
        IReadOnlyList<RawLvliEntry> matchingEntries)
    {
        if (matchingEntries.Count == 0)
        {
            return new EntryChanceResult(0, 0, 0, 0, null);
        }

        var totalRows = matchingEntries.Count;
        var maxCount = matchingEntries.Max(e => e.Count);
        var eligibleRows = matchingEntries.Count(e => IsEntryEligible(ctx, e.Level));

        if (ctx.ChanceNoneUnknown || ctx.ChanceNonePercent is null)
        {
            return new EntryChanceResult(
                totalRows,
                eligibleRows,
                maxCount,
                null,
                "ChanceNone uses an unresolved global");
        }

        var dropBase = 100.0 - ctx.ChanceNonePercent.Value;

        if (eligibleRows == 0)
        {
            var lowest = matchingEntries.Min(e => e.Level);
            var reason = lowest > ctx.PlayerLevel
                ? $"Starts at level {lowest}"
                : $"Outside the {ctx.LevelDifferenceMax}-level window below level {ctx.HighestEligibleLevel}";
            return new EntryChanceResult(totalRows, 0, maxCount, 0.0, reason);
        }

        double chance;
        string? note;
        if (ctx.IsUseAll)
        {
            chance = dropBase;
            note = ctx.ChanceNoneFromGlobal
                ? $"Use All at Lv {ctx.PlayerLevel} (global ChanceNone {ctx.ChanceNonePercent.Value:0.#}%)"
                : (ctx.ChanceNonePercent.Value > 0 ? $"Use All (ChanceNone {ctx.ChanceNonePercent.Value:0.#}%)" : "Use All");
        }
        else
        {
            chance = ctx.EligibleEntryCount > 0
                ? dropBase * (eligibleRows / (double)ctx.EligibleEntryCount)
                : 0.0;
            note = ctx.ChanceNoneFromGlobal
                ? $"At Lv {ctx.PlayerLevel} (global ChanceNone {ctx.ChanceNonePercent.Value:0.#}%)"
                : $"At Lv {ctx.PlayerLevel} ({eligibleRows}/{ctx.EligibleEntryCount} eligible)";
        }

        return new EntryChanceResult(
            totalRows,
            eligibleRows,
            maxCount,
            Math.Round(Math.Clamp(chance, 0.0, 100.0), 2),
            note);
    }

    public static double? CombineNestedChance(double? parentPercent, double? childPercent)
    {
        if (parentPercent is null || childPercent is null) return null;
        return Math.Round(Math.Clamp(parentPercent.Value * childPercent.Value / 100.0, 0.0, 100.0), 2);
    }
}
