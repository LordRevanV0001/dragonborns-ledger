using System.Text;
using DragonbornsLedger.Core.Assets;
using DragonbornsLedger.Core.Diagnostics;
using DragonbornsLedger.Core.Records;
using DragonbornsLedger.Core.Sources;
using DragonbornsLedger.Core.Vfs;
using DragonbornsLedger.Render;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;

namespace DragonbornsLedger.Cli;

internal static class ClothesJewelrySheetBuilder
{
    private static readonly HashSet<string> CoreBaseGamePlugins = new(StringComparer.OrdinalIgnoreCase)
    {
        "Skyrim.esm",
        "Dawnguard.esm",
        "Dragonborn.esm"
    };

    private static readonly HashSet<string> BaseGamePlugins = new(StringComparer.OrdinalIgnoreCase)
    {
        "Skyrim.esm",
        "Update.esm",
        "Dawnguard.esm",
        "HearthFires.esm",
        "Dragonborn.esm"
    };

    private sealed record PiecePick(
        string SourceLabel,
        SkyrimRecordCatalog Catalog,
        SkyrimRecordCatalog.ArmorCatalogItem Item,
        string GroupLabel,
        bool IsJewelry,
        bool IsModded,
        ResolvedArmorVisuals Visuals);

    public static int Run(string plainDir, string mo2Root, string mo2Profile, string appDataDev, string outDir)
    {
        Directory.CreateDirectory(outDir);
        Console.WriteLine($"Loading Plain Skyrim from {plainDir}...");
        var plainVfs = new VirtualFileIndex(new PlainSkyrimSource(plainDir));
        var plainCat = new SkyrimRecordCatalog(plainVfs, appDataDev);
        Console.WriteLine($"  Plain loaded in {plainCat.Stats.LoadTimeMs:F0} ms.");

        Console.WriteLine($"Loading MO2 profile '{mo2Profile}'...");
        var mo2Vfs = new VirtualFileIndex(new Mo2Source(mo2Root, mo2Profile));
        var mo2Cat = new SkyrimRecordCatalog(mo2Vfs, appDataDev);
        Console.WriteLine($"  MO2 loaded in {mo2Cat.Stats.LoadTimeMs:F0} ms.");

        var picks = SelectTwentyPieces(plainCat, mo2Cat);
        Console.WriteLine($"Selected {picks.Count} clothes & jewelry pieces.");

        var moddedPlugins = picks
            .Where(p => p.IsModded && !BaseGamePlugins.Contains(p.Item.Plugin))
            .Select(p => p.Item.Plugin)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        Console.WriteLine($"Distinct non-base plugins in MO2 picks: {moddedPlugins.Length} ({string.Join(", ", moddedPlugins)})");

        var renderer = new SoftwareArmorRenderer();
        var tiles = new List<ContactSheetTile>(picks.Count);
        var allSkipped = new List<(int Index, string Name, string EditorId, SkippedShapeEntry Skip)>();
        var failedItems = new List<(int Index, string Name, string EditorId, string Plugin, string ModelPath, string Reason)>();
        var missingTexItems = new List<(int Index, string Name, string EditorId, string Plugin, string ModelPath, IReadOnlyList<string> Missing)>();

        var report = new StringBuilder();
        report.AppendLine("ITEMS VIEW — 20-PIECE CLOTHES & JEWELRY TEST SHEET REPORT");
        report.AppendLine($"Generated: {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        report.AppendLine($"Total picks: {picks.Count}");
        report.AppendLine($"Distinct non-base plugins: {moddedPlugins.Length} ({string.Join(", ", moddedPlugins)})");
        report.AppendLine();
        report.AppendLine("=== SELECTED PIECES ===");

        for (var i = 0; i < picks.Count; i++)
        {
            var p = picks[i];
            var idx = i + 1;
            var modelPath = p.Visuals.Parts.FirstOrDefault()?.WinningMesh.RelativePath ?? "<none>";

            var missing = CollectMissingTextures(p.Visuals);
            if (missing.Count > 0)
            {
                missingTexItems.Add((idx, p.Item.Name, p.Item.EditorId, p.Item.Plugin, modelPath, missing));
            }

            byte[]? jpg = null;
            var failed = false;
            string? failReason = null;
            double elapsedMs = 0;
            var shapeCount = 0;
            var triCount = 0;
            var skippedForItem = new List<SkippedShapeEntry>();

            var req = new ArmorRenderRequest(
                Label: $"{p.Item.EditorId} ({p.Item.Name})",
                Mode: RenderMode.SinglePiece,
                ArmorParts: p.Visuals.Parts,
                BareBodyFallbackParts: null,
                Width: 512,
                Height: 512,
                IsShield: false,
                RequestedViews: [RenderViewNames.Single],
                IsFemale: false,
                IsJewelry: p.IsJewelry,
                IsRing: p.Item.BrowseCategory == ItemBrowseCategory.Ring);

            var res = renderer.Render(req, p.Catalog.Vfs, null);
            elapsedMs = res.ElapsedMs;
            shapeCount = res.RenderedShapeCount;
            triCount = res.RenderedTriangleCount;
            skippedForItem.AddRange(res.SkippedShapes);

            if (res.Success && res.ViewsJpeg.TryGetValue(RenderViewNames.Single, out var bytes))
            {
                jpg = bytes;
            }
            else
            {
                failed = true;
                failReason = res.FailureReason ?? "Unknown render error.";
                failedItems.Add((idx, p.Item.Name, p.Item.EditorId, p.Item.Plugin, modelPath, failReason));
            }

            foreach (var sk in skippedForItem)
            {
                allSkipped.Add((idx, p.Item.Name, p.Item.EditorId, sk));
            }

            var statusParts = new List<string>();
            if (failed) statusParts.Add($"FAIL: {failReason}");
            if (skippedForItem.Count > 0) statusParts.Add($"Skipped: {skippedForItem.Count} shape{(skippedForItem.Count == 1 ? "" : "s")}");
            if (missing.Count > 0) statusParts.Add($"Missing tex: {missing.Count}");
            var statusNote = statusParts.Count > 0 ? string.Join(" | ", statusParts) : null;

            tiles.Add(new ContactSheetTile(
                Index: idx,
                JpegBytes: jpg,
                Name: string.IsNullOrWhiteSpace(p.Item.Name) ? p.Item.EditorId : p.Item.Name,
                EditorId: p.Item.EditorId,
                Category: $"{p.GroupLabel} ({p.Item.SlotFlags})",
                Plugin: p.Item.Plugin,
                ModelPath: modelPath,
                BadgeText: $"{p.SourceLabel.ToUpperInvariant()} · {p.GroupLabel.ToUpperInvariant()}",
                StatusNote: statusNote,
                Failed: failed));

            report.AppendLine(
                $"#{idx:00} [{p.SourceLabel}] {p.Item.Name} | EdID={p.Item.EditorId} | Group={p.GroupLabel} | Slot={p.Item.SlotFlags} | Plugin={p.Item.Plugin} | Model={modelPath}" +
                $" | Shapes={shapeCount} | Tris={triCount} | {elapsedMs:F0} ms" +
                (failed ? $" | FAILED={failReason}" : string.Empty));
        }

        report.AppendLine();
        report.AppendLine($"=== SKIPPED SHAPES ({allSkipped.Count} total) ===");
        if (allSkipped.Count == 0) report.AppendLine("None");
        else
        {
            foreach (var s in allSkipped)
                report.AppendLine($"  #{s.Index:00} {s.Name} ({s.EditorId}) :: shape='{s.Skip.ShapeName}' rule={s.Skip.Rule} detail={s.Skip.Detail}");
        }

        report.AppendLine();
        report.AppendLine($"=== FAILED TO RENDER ({failedItems.Count} total) ===");
        if (failedItems.Count == 0) report.AppendLine("None");
        else
        {
            foreach (var f in failedItems)
                report.AppendLine($"  #{f.Index:00} {f.Name} ({f.EditorId}) [{f.Plugin}] model={f.ModelPath} :: {f.Reason}");
        }

        report.AppendLine();
        report.AppendLine($"=== MISSING TEXTURES ({missingTexItems.Count} total) ===");
        if (missingTexItems.Count == 0) report.AppendLine("None");
        else
        {
            foreach (var m in missingTexItems)
                report.AppendLine($"  #{m.Index:00} {m.Name} ({m.EditorId}) [{m.Plugin}] model={m.ModelPath} :: {string.Join(", ", m.Missing)}");
        }

        var sheetPath = Path.Combine(outDir, "clothes-jewelry-sheet-20.png");
        var reportPath = Path.Combine(outDir, "clothes-jewelry-sheet-20-report.txt");
        var subtitle = $"Plain Skyrim + MO2 ({mo2Profile}) | 6 Clothes · 5 Necklaces · 5 Rings · 4 Circlets | {moddedPlugins.Length} non-base mods | {allSkipped.Count} skipped shapes | {failedItems.Count} failed | {missingTexItems.Count} missing tex";
        ContactSheetComposer.SavePng(sheetPath, "Items View — 20-Piece Clothes & Jewelry Test Sheet", subtitle, tiles, columns: 5);
        File.WriteAllText(reportPath, report.ToString(), Encoding.UTF8);

        Console.WriteLine();
        Console.WriteLine($"Sheet saved:  {sheetPath}");
        Console.WriteLine($"Report saved: {reportPath}");
        Console.WriteLine($"Summary: {picks.Count} picks, {moddedPlugins.Length} mods, {allSkipped.Count} skipped shapes, {failedItems.Count} failed, {missingTexItems.Count} with missing textures.");
        return 0;
    }

    private static List<string> CollectMissingTextures(ResolvedArmorVisuals vis)
    {
        var missing = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var part in vis.Parts)
        {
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
                        if (norm.Length > 0 && seen.Add(norm)) missing.Add(norm);
                    }
                }
            }
        }
        return missing;
    }

    private static List<PiecePick> SelectTwentyPieces(SkyrimRecordCatalog plainCat, SkyrimRecordCatalog mo2Cat)
    {
        var picks = new List<PiecePick>(20);
        var usedModels = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var usedKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var usedPlugins = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        bool TryPick(
            string sourceLabel,
            SkyrimRecordCatalog cat,
            bool isModded,
            string groupLabel,
            bool isJewelry,
            Func<SkyrimRecordCatalog.ArmorCatalogItem, bool> pred,
            bool requireCoreBase = false,
            bool requireNonBase = false)
        {
            var candidates = cat.EnumerateAllArmors()
                .Where(a => !a.IsNonPlayable && !string.IsNullOrWhiteSpace(a.Name))
                .Where(pred)
                .Where(a => !requireCoreBase || CoreBaseGamePlugins.Contains(a.Plugin))
                .Where(a => !requireNonBase || !BaseGamePlugins.Contains(a.Plugin))
                .OrderByDescending(a => isModded && !BaseGamePlugins.Contains(a.Plugin) && !usedPlugins.Contains(a.Plugin))
                .ThenBy(a => requireCoreBase ? (a.Plugin.Equals("Skyrim.esm", StringComparison.OrdinalIgnoreCase) ? 0 : 1) : (BaseGamePlugins.Contains(a.Plugin) ? 1 : 0))
                .ThenBy(a => a.EditorId, StringComparer.OrdinalIgnoreCase);

            foreach (var item in candidates)
            {
                var k = $"{sourceLabel}:{item.Key}";
                if (usedKeys.Contains(k)) continue;
                var vis = cat.ResolveArmorVisuals(item.Key, RenderGender.Male);
                if (vis is null || vis.Parts.Count == 0) continue;
                var meshPath = vis.Parts[0].WinningMesh.RelativePath;
                if (usedModels.Contains(meshPath)) continue;
                if (CollectMissingTextures(vis).Count > 1) continue;

                picks.Add(new PiecePick(sourceLabel, cat, item, groupLabel, isJewelry, isModded, vis));
                usedKeys.Add(k);
                usedModels.Add(meshPath);
                if (isModded && !BaseGamePlugins.Contains(item.Plugin)) usedPlugins.Add(item.Plugin);
                return true;
            }
            return false;
        }

        // 6 Clothes: 3 base-game (Skyrim.esm/Dawnguard.esm/Dragonborn.esm: 2 body + 1 boots), 3 MO2 (2 body + 1 hood/hat)
        TryPick("Plain", plainCat, false, "Clothing", false, a => a.BrowseCategory == ItemBrowseCategory.Clothing && (a.SlotFlags & BipedObjectFlag.Body) != 0, requireCoreBase: true);
        TryPick("Plain", plainCat, false, "Clothing", false, a => a.BrowseCategory == ItemBrowseCategory.Clothing && (a.SlotFlags & BipedObjectFlag.Body) != 0, requireCoreBase: true);
        TryPick("MO2", mo2Cat, true, "Clothing", false, a => a.BrowseCategory == ItemBrowseCategory.Clothing && (a.SlotFlags & BipedObjectFlag.Body) != 0, requireNonBase: true);
        TryPick("MO2", mo2Cat, true, "Clothing", false, a => a.BrowseCategory == ItemBrowseCategory.Clothing && (a.SlotFlags & BipedObjectFlag.Body) != 0, requireNonBase: true);
        if (!TryPick("MO2", mo2Cat, true, "Clothing", false, a => a.BrowseCategory == ItemBrowseCategory.Clothing && (a.SlotFlags & (BipedObjectFlag.Head | BipedObjectFlag.Hair | BipedObjectFlag.Circlet)) != 0 && (a.Name.Contains("Hood", StringComparison.OrdinalIgnoreCase) || a.Name.Contains("Hat", StringComparison.OrdinalIgnoreCase) || a.Name.Contains("Cap", StringComparison.OrdinalIgnoreCase)), requireNonBase: true))
            TryPick("MO2", mo2Cat, true, "Clothing", false, a => a.BrowseCategory == ItemBrowseCategory.Clothing && (a.SlotFlags & (BipedObjectFlag.Head | BipedObjectFlag.Hair)) != 0);
        TryPick("Plain", plainCat, false, "Clothing", false, a => a.BrowseCategory == ItemBrowseCategory.Clothing && (a.SlotFlags & BipedObjectFlag.Feet) != 0, requireCoreBase: true);

        // 5 Necklaces (2 core base-game, 3 MO2)
        for (var i = 0; i < 2; i++)
            TryPick("Plain", plainCat, false, "Necklace", true, a => a.BrowseCategory == ItemBrowseCategory.Necklace, requireCoreBase: true);
        for (var i = 0; i < 3; i++)
            if (!TryPick("MO2", mo2Cat, true, "Necklace", true, a => a.BrowseCategory == ItemBrowseCategory.Necklace, requireNonBase: true))
                TryPick("MO2", mo2Cat, true, "Necklace", true, a => a.BrowseCategory == ItemBrowseCategory.Necklace);

        // 5 Rings (2 core base-game, 3 MO2) — include gem/signet rings and plain bands
        for (var i = 0; i < 2; i++)
            TryPick("Plain", plainCat, false, "Ring", true, a => a.BrowseCategory == ItemBrowseCategory.Ring, requireCoreBase: true);
        for (var i = 0; i < 3; i++)
            if (!TryPick("MO2", mo2Cat, true, "Ring", true, a => a.BrowseCategory == ItemBrowseCategory.Ring, requireNonBase: true))
                TryPick("MO2", mo2Cat, true, "Ring", true, a => a.BrowseCategory == ItemBrowseCategory.Ring);

        // 4 Circlets (2 core base-game, 2 MO2) using keyword-first ItemBrowseCategory.Circlet (excludes hats/hoods/helmets)
        for (var i = 0; i < 2; i++)
            TryPick("Plain", plainCat, false, "Circlet", true, a => a.BrowseCategory == ItemBrowseCategory.Circlet, requireCoreBase: true);
        for (var i = 0; i < 2; i++)
            if (!TryPick("MO2", mo2Cat, true, "Circlet", true, a => a.BrowseCategory == ItemBrowseCategory.Circlet, requireNonBase: true))
                TryPick("MO2", mo2Cat, true, "Circlet", true, a => a.BrowseCategory == ItemBrowseCategory.Circlet);

        return picks;
    }
}
