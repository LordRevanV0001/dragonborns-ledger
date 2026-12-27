using System.Globalization;
using System.Text;
using DragonbornsLedger.Core.Records;
using DragonbornsLedger.Core.Storage;

namespace DragonbornsLedger.Core.Diagnostics;

/// <summary>
/// Exports one or all leveled lists to a readable Excel-friendly CSV (UTF-8 BOM)
/// with one row per item and zero personal paths or image rendering.
/// </summary>
public static class CsvReportExporter
{
    public static readonly string[] Header =
    [
        "list alias",
        "list name",
        "list editor id",
        "plugin",
        "item",
        "item editor id",
        "item type",
        "chance",
        "times listed",
        "level range",
        "slot",
        "armor rating",
        "damage",
        "speed",
        "reach",
        "stagger",
        "critical damage",
        "handedness",
        "weight",
        "value",
        "enchantment",
        "enchantment charge",
        "ammo count"
    ];

    public static readonly string[] SingleItemHeader =
    [
        "alias",
        "name",
        "editor id",
        "description",
        "type",
        "plugin",
        "slot",
        "armor rating",
        "damage",
        "speed",
        "reach",
        "stagger",
        "critical damage",
        "handedness",
        "weight",
        "value",
        "enchantment",
        "enchantment charge",
        "containing lists"
    ];

    public static int ExportListsToCsv(
        string outputPath,
        SkyrimRecordCatalog catalog,
        IReadOnlyList<LeveledListSummary> lists,
        IReadOnlyDictionary<string, UserListEdit> userEdits,
        IProgress<(int Done, int Total)>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var sb = new StringBuilder();
        sb.AppendLine(string.Join(",", Header.Select(BulkUserTextService.EscapeCsv)));

        var writtenRows = 0;
        var total = lists.Count;

        for (var i = 0; i < total; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var summary = lists[i];
            userEdits.TryGetValue(summary.FormKeyString, out var edit);
            var alias = edit?.CustomName ?? string.Empty;

            // Emit one row per real armor, weapon, or ammo item (recursively resolving linked lists/sets, deduplicated by FormKey).
            var rows = catalog.CollectReportItems(summary.FormKeyString);
            foreach (var r in rows)
            {
                var isArmor = string.Equals(r.ItemType, "Armor", StringComparison.OrdinalIgnoreCase);
                var isAmmo = string.Equals(r.ItemType, "Ammo", StringComparison.OrdinalIgnoreCase);
                var isWeapon = !isArmor && !isAmmo;

                WriteRow(sb, [
                    alias,
                    summary.DefaultName,
                    summary.EditorId,
                    r.WinningPlugin,
                    r.ItemName,
                    r.ItemEditorId,
                    r.ItemType,
                    FormatChance(r.DropChancePercent, r.IsUseAll),
                    r.TimesListed.ToString(CultureInfo.InvariantCulture),
                    r.LevelRangeLabel,
                    isArmor ? r.SlotSummary : string.Empty,
                    isArmor ? r.ArmorRating.ToString("0.#", CultureInfo.InvariantCulture) : string.Empty,
                    !isArmor ? r.Damage.ToString("0.#", CultureInfo.InvariantCulture) : string.Empty,
                    isWeapon ? r.Speed.ToString("0.##", CultureInfo.InvariantCulture) : string.Empty,
                    isWeapon ? r.Reach.ToString("0.##", CultureInfo.InvariantCulture) : string.Empty,
                    isWeapon ? r.Stagger.ToString("0.##", CultureInfo.InvariantCulture) : string.Empty,
                    isWeapon ? r.CriticalDamage.ToString(CultureInfo.InvariantCulture) : string.Empty,
                    isWeapon ? r.Handedness : string.Empty,
                    r.Weight.ToString("0.#", CultureInfo.InvariantCulture),
                    r.Value.ToString(CultureInfo.InvariantCulture),
                    r.EnchantmentSummary,
                    isWeapon && r.EnchantmentCharge > 0 ? r.EnchantmentCharge.ToString(CultureInfo.InvariantCulture) : string.Empty,
                    isAmmo && r.AmmoCount > 0 ? r.AmmoCount.ToString(CultureInfo.InvariantCulture) : string.Empty
                ]);
                writtenRows++;
            }

            if (i % 10 == 0 || i == total - 1)
            {
                progress?.Report((i + 1, total));
            }
        }

        File.WriteAllText(outputPath, sb.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        return writtenRows;
    }

    public static int ExportSingleItemsToCsv(
        string outputPath,
        IReadOnlyList<SingleItemSummary> items,
        IReadOnlyDictionary<string, UserListEdit> userEdits)
    {
        var sb = new StringBuilder();
        sb.AppendLine(string.Join(",", SingleItemHeader.Select(BulkUserTextService.EscapeCsv)));

        foreach (var it in items)
        {
            userEdits.TryGetValue(it.FormKeyString, out var edit);
            var isGear = !it.IsWeapon && !it.IsAmmo;
            WriteRow(sb, [
                edit?.CustomName ?? string.Empty,
                it.DefaultName,
                it.EditorId,
                edit?.CustomDescription ?? string.Empty,
                it.CategoryLabel,
                it.WinningPlugin,
                isGear ? it.SlotSummary : string.Empty,
                isGear ? it.ArmorRating.ToString("0.#", CultureInfo.InvariantCulture) : string.Empty,
                (it.IsWeapon || it.IsAmmo) ? it.Damage.ToString("0.#", CultureInfo.InvariantCulture) : string.Empty,
                it.IsWeapon ? it.Speed.ToString("0.##", CultureInfo.InvariantCulture) : string.Empty,
                it.IsWeapon ? it.Reach.ToString("0.##", CultureInfo.InvariantCulture) : string.Empty,
                it.IsWeapon ? it.Stagger.ToString("0.##", CultureInfo.InvariantCulture) : string.Empty,
                it.IsWeapon ? it.CriticalDamage.ToString(CultureInfo.InvariantCulture) : string.Empty,
                it.IsWeapon ? it.Handedness : string.Empty,
                it.Weight.ToString("0.#", CultureInfo.InvariantCulture),
                it.Value.ToString(CultureInfo.InvariantCulture),
                string.IsNullOrWhiteSpace(it.EnchantmentName) ? "No" : it.EnchantmentName,
                it.IsWeapon && it.EnchantmentCharge > 0 ? it.EnchantmentCharge.ToString(CultureInfo.InvariantCulture) : string.Empty,
                it.ContainingListCount.ToString(CultureInfo.InvariantCulture)
            ]);
        }

        File.WriteAllText(outputPath, sb.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        return items.Count;
    }

    private static string FormatChance(double? pct, bool isUseAll)
    {
        if (pct is null) return "Unknown";
        if (isUseAll && pct.Value >= 99.95) return "Always";
        if (pct.Value > 0 && pct.Value < 1) return "under 1%";
        return $"{Math.Round(pct.Value)}%";
    }

    private static void WriteRow(StringBuilder sb, string[] cols)
    {
        sb.AppendLine(string.Join(",", cols.Select(BulkUserTextService.EscapeCsv)));
    }
}
