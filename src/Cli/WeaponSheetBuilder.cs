using System.Diagnostics;
using System.Text;
using DragonbornsLedger.Core.Assets;
using DragonbornsLedger.Core.Diagnostics;
using DragonbornsLedger.Core.Records;
using DragonbornsLedger.Core.Sources;
using DragonbornsLedger.Core.Vfs;
using DragonbornsLedger.Render;
using Mutagen.Bethesda.Plugins;

namespace DragonbornsLedger.Cli;

internal static class WeaponSheetBuilder
{
    private static readonly HashSet<string> BaseGamePlugins = new(StringComparer.OrdinalIgnoreCase)
    {
        "Skyrim.esm",
        "Update.esm",
        "Dawnguard.esm",
        "HearthFires.esm",
        "Dragonborn.esm"
    };

    private sealed record CandidatePick(
        string SourceLabel,
        SkyrimRecordCatalog Catalog,
        FormKey Key,
        string Name,
        string EditorId,
        WeaponCategory Category,
        string Plugin,
        bool IsAmmo,
        bool IsModded,
        SkyrimRecordCatalog.ResolvedWeaponVisuals Visuals,
        IReadOnlyList<string> Tags);

    public static int Run(string plainDir, string mo2Root, string mo2Profile, string appDataDev, string outDir)
    {
        Directory.CreateDirectory(outDir);
        Console.WriteLine($"Loading Plain Skyrim from {plainDir}...");
        var plainVfs = new VirtualFileIndex(new PlainSkyrimSource(plainDir));
        var plainCat = new SkyrimRecordCatalog(plainVfs, appDataDev);
        Console.WriteLine($"  Plain loaded in {plainCat.Stats.LoadTimeMs:F0} ms ({plainCat.Stats.TotalWeapons} weapons, {plainCat.Stats.TotalAmmo} ammo).");

        Console.WriteLine($"Loading MO2 profile '{mo2Profile}'...");
        var mo2Vfs = new VirtualFileIndex(new Mo2Source(mo2Root, mo2Profile));
        var mo2Cat = new SkyrimRecordCatalog(mo2Vfs, appDataDev);
        Console.WriteLine($"  MO2 loaded in {mo2Cat.Stats.LoadTimeMs:F0} ms ({mo2Cat.Stats.TotalWeapons} weapons, {mo2Cat.Stats.TotalAmmo} ammo).");

        var picks = SelectThirtyWeapons(plainCat, mo2Cat);
        Console.WriteLine($"Selected {picks.Count} weapons/ammo.");

        var moddedPlugins = picks
            .Where(p => p.IsModded && !BaseGamePlugins.Contains(p.Plugin))
            .Select(p => p.Plugin)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        Console.WriteLine($"Distinct non-base plugins in MO2 picks: {moddedPlugins.Length} ({string.Join(", ", moddedPlugins)})");

        var renderer = new SoftwareArmorRenderer();
        var tiles = new List<ContactSheetTile>(picks.Count);
        var allSkipped = new List<(int Index, string Name, string EditorId, SkippedShapeEntry Skip)>();
        var failedItems = new List<(int Index, string Name, string EditorId, string Plugin, string ModelPath, string Reason)>();
        var missingTexItems = new List<(int Index, string Name, string EditorId, string Plugin, string ModelPath, IReadOnlyList<string> Missing)>();
        var backViewCheckLine = string.Empty;

        var report = new StringBuilder();
        report.AppendLine("WEAPONS STEP 2 — 30-WEAPON PICTURE SHEET REPORT");
        report.AppendLine($"Generated: {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        report.AppendLine($"Total picks: {picks.Count}");
        report.AppendLine($"Distinct non-base plugins: {moddedPlugins.Length} ({string.Join(", ", moddedPlugins)})");
        report.AppendLine();
        report.AppendLine("=== SELECTED WEAPONS ===");

        for (var i = 0; i < picks.Count; i++)
        {
            var p = picks[i];
            var idx = i + 1;
            var modelPath = p.Visuals.ModelPath ?? "<none>";

            if (p.Visuals.MissingTextures.Count > 0)
            {
                missingTexItems.Add((idx, p.Name, p.EditorId, p.Plugin, modelPath, p.Visuals.MissingTextures));
            }

            byte[]? frontJpg = null;
            var failed = false;
            var isPlaceholder = false;
            string? failReason = null;
            double elapsedMs = 0;
            int shapeCount = 0;
            int triCount = 0;
            var skippedForItem = new List<SkippedShapeEntry>();

            if (p.Visuals.Parts.Count == 0)
            {
                failed = true;
                failReason = "Model could not be resolved in VFS.";
            }
            else
            {
                var req = new ArmorRenderRequest(
                    Label: $"{p.EditorId} ({p.Name})",
                    Mode: RenderMode.Weapon,
                    ArmorParts: p.Visuals.Parts,
                    BareBodyFallbackParts: null,
                    Width: 512,
                    Height: 512,
                    IsShield: false,
                    RequestedViews: [RenderViewNames.Front],
                    IsFemale: false,
                    WeaponCategory: p.Category,
                    IsAmmoFallback: p.Visuals.UsedAmmoFallbackModel);

                var res = renderer.Render(req, p.Catalog.Vfs, null);
                elapsedMs = res.ElapsedMs;
                shapeCount = res.RenderedShapeCount;
                triCount = res.RenderedTriangleCount;
                skippedForItem.AddRange(res.SkippedShapes);

                if (res.Success && res.ViewsJpeg.TryGetValue(RenderViewNames.Front, out var jpg))
                {
                    frontJpg = jpg;
                }
                else
                {
                    failReason = res.FailureReason ?? "Unknown render error.";
                    if (string.Equals(failReason, "No visible weapon model", StringComparison.OrdinalIgnoreCase))
                    {
                        isPlaceholder = true;
                    }
                    else
                    {
                        failed = true;
                    }
                }

                // Verify on-demand Back view works on the first rendered non-ammo weapon.
                if (backViewCheckLine.Length == 0 && !failed && !p.IsAmmo)
                {
                    var backReq = req with { RequestedViews = [RenderViewNames.Back] };
                    var backRes = renderer.Render(backReq, p.Catalog.Vfs, null);
                    var hasBack = backRes.Success && backRes.ViewsJpeg.TryGetValue(RenderViewNames.Back, out var bj) && bj.Length > 0;
                    var hasFront = backRes.ViewsJpeg.ContainsKey(RenderViewNames.Front);
                    backViewCheckLine = $"On-demand Back check on #{idx:00} {p.EditorId}: success={backRes.Success}, hasBack={hasBack}, hasFront={hasFront}, bytes={(hasBack ? backRes.ViewsJpeg[RenderViewNames.Back].Length : 0)}, {backRes.ElapsedMs:F0} ms";
                }
            }

            foreach (var sk in skippedForItem)
            {
                allSkipped.Add((idx, p.Name, p.EditorId, sk));
            }
            if (failed)
            {
                failedItems.Add((idx, p.Name, p.EditorId, p.Plugin, modelPath, failReason!));
            }

            var tagText = p.Tags.Count > 0 ? string.Join(" · ", p.Tags) : null;
            var statusParts = new List<string>();
            if (isPlaceholder) statusParts.Add(failReason!);
            else if (failed) statusParts.Add($"FAIL: {failReason}");
            if (skippedForItem.Count > 0) statusParts.Add($"Skipped: {skippedForItem.Count} shape{(skippedForItem.Count == 1 ? "" : "s")}");
            if (p.Visuals.MissingTextures.Count > 0) statusParts.Add($"Missing tex: {p.Visuals.MissingTextures.Count}");
            var statusNote = statusParts.Count > 0 ? string.Join(" | ", statusParts) : null;

            tiles.Add(new ContactSheetTile(
                Index: idx,
                JpegBytes: frontJpg,
                Name: string.IsNullOrWhiteSpace(p.Name) ? p.EditorId : p.Name,
                EditorId: p.EditorId,
                Category: p.Category.ToString(),
                Plugin: p.Plugin,
                ModelPath: modelPath,
                BadgeText: tagText,
                StatusNote: statusNote,
                Failed: failed,
                PlaceholderMessage: isPlaceholder ? failReason : null,
                IsPlaceholder: isPlaceholder));

            report.AppendLine(
                $"#{idx:00} [{p.SourceLabel}] {p.Name} | EdID={p.EditorId} | Cat={p.Category} | Plugin={p.Plugin} | Model={modelPath}" +
                $" | Tags=[{string.Join(", ", p.Tags)}] | Shapes={shapeCount} | Tris={triCount} | {elapsedMs:F0} ms" +
                (p.IsAmmo ? $" | AmmoModelSource={(p.Visuals.UsedAmmoFallbackModel ? "AMMO-fallback" : "PROJ")}" : string.Empty) +
                (isPlaceholder ? $" | PLACEHOLDER={failReason}" : (failed ? $" | FAILED={failReason}" : string.Empty)));
        }

        report.AppendLine();
        report.AppendLine(backViewCheckLine);
        report.AppendLine();
        report.AppendLine($"=== SKIPPED SHAPES ({allSkipped.Count} total) ===");
        if (allSkipped.Count == 0)
        {
            report.AppendLine("None");
        }
        else
        {
            foreach (var s in allSkipped)
            {
                report.AppendLine($"  #{s.Index:00} {s.Name} ({s.EditorId}) :: shape='{s.Skip.ShapeName}' rule={s.Skip.Rule} detail={s.Skip.Detail}");
            }
        }

        report.AppendLine();
        report.AppendLine($"=== FAILED TO RENDER ({failedItems.Count} total) ===");
        if (failedItems.Count == 0)
        {
            report.AppendLine("None");
        }
        else
        {
            foreach (var f in failedItems)
            {
                report.AppendLine($"  #{f.Index:00} {f.Name} ({f.EditorId}) [{f.Plugin}] model={f.ModelPath} :: {f.Reason}");
            }
        }

        report.AppendLine();
        report.AppendLine($"=== MISSING TEXTURES ({missingTexItems.Count} total) ===");
        if (missingTexItems.Count == 0)
        {
            report.AppendLine("None");
        }
        else
        {
            foreach (var m in missingTexItems)
            {
                report.AppendLine($"  #{m.Index:00} {m.Name} ({m.EditorId}) [{m.Plugin}] model={m.ModelPath} :: {string.Join(", ", m.Missing)}");
            }
        }

        var sheetPath = Path.Combine(outDir, "weapon-sheet-30.png");
        var reportPath = Path.Combine(outDir, "weapon-sheet-30-report.txt");
        var subtitle = $"Plain Skyrim + MO2 ({mo2Profile}) | {moddedPlugins.Length} distinct non-base mods | {allSkipped.Count} skipped shapes | {failedItems.Count} failed | {missingTexItems.Count} with missing textures";
        ContactSheetComposer.SavePng(sheetPath, "Weapons Step 2 — 30-Weapon Contact Sheet", subtitle, tiles, columns: 6);
        File.WriteAllText(reportPath, report.ToString(), Encoding.UTF8);

        Console.WriteLine();
        Console.WriteLine($"Sheet saved:  {sheetPath}");
        Console.WriteLine($"Report saved: {reportPath}");
        Console.WriteLine(backViewCheckLine);
        Console.WriteLine($"Summary: {picks.Count} picks, {moddedPlugins.Length} mods, {allSkipped.Count} skipped shapes, {failedItems.Count} failed, {missingTexItems.Count} with missing textures.");
        return 0;
    }

    private static List<CandidatePick> SelectThirtyWeapons(SkyrimRecordCatalog plainCat, SkyrimRecordCatalog mo2Cat)
    {
        var picks = new List<CandidatePick>(30);
        var usedKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var usedModels = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var usedPlugins = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        bool AlreadyUsed(string sourceLabel, FormKey fk, string? modelPath)
        {
            if (usedKeys.Contains($"{sourceLabel}:{fk}")) return true;
            if (!string.IsNullOrWhiteSpace(modelPath) && usedModels.Contains(modelPath)) return true;
            return false;
        }

        void AddPick(CandidatePick p)
        {
            picks.Add(p);
            usedKeys.Add($"{p.SourceLabel}:{p.Key}");
            if (!string.IsNullOrWhiteSpace(p.Visuals.ModelPath))
                usedModels.Add(p.Visuals.ModelPath);
            if (p.IsModded && !BaseGamePlugins.Contains(p.Plugin))
                usedPlugins.Add(p.Plugin);
        }

        bool HasValidVisuals(SkyrimRecordCatalog.ResolvedWeaponVisuals? vis) =>
            vis is not null && vis.Parts.Count > 0 && vis.Parts[0].Shapes.Count > 0;

        bool HasKeywordMatch(SkyrimRecordCatalog cat, WeaponRec w, params string[] tokens)
        {
            foreach (var kw in w.Keywords)
            {
                if (!cat.TryGetKeywordEditorId(kw, out var edid)) continue;
                foreach (var t in tokens)
                {
                    if (edid.Contains(t, StringComparison.OrdinalIgnoreCase)) return true;
                }
            }
            return false;
        }

        bool TextMatch(WeaponRec w, params string[] tokens)
        {
            foreach (var t in tokens)
            {
                if (w.Name.Contains(t, StringComparison.OrdinalIgnoreCase) ||
                    w.EditorId.Contains(t, StringComparison.OrdinalIgnoreCase) ||
                    (w.ModelPath?.Contains(t, StringComparison.OrdinalIgnoreCase) ?? false))
                {
                    return true;
                }
            }
            return false;
        }

        bool ShapePredicate(SkyrimRecordCatalog.ResolvedWeaponVisuals vis, Func<ResolvedShapeAssets, bool> pred) =>
            vis.Parts.Count > 0 && vis.Parts[0].Shapes.Any(pred);

        bool IsPbr(SkyrimRecordCatalog.ResolvedWeaponVisuals vis) =>
            ShapePredicate(vis, sh =>
                (sh.ShaderFlags2 & 0x00800000u) != 0 ||
                sh.RawTextureSlots.Any(s =>
                    !string.IsNullOrWhiteSpace(s) &&
                    (s.Contains("\\pbr\\", StringComparison.OrdinalIgnoreCase) ||
                     s.EndsWith("_rmaos.dds", StringComparison.OrdinalIgnoreCase))));

        bool HasGlow(SkyrimRecordCatalog.ResolvedWeaponVisuals vis) =>
            ShapePredicate(vis, sh =>
                (sh.ShaderType == 2u || (sh.ShaderFlags2 & 0x00000040u) != 0) &&
                sh.ResolvedTextureSlots.Count > 2 && sh.ResolvedTextureSlots[2] is not null);

        bool HasScabbard(SkyrimRecordCatalog.ResolvedWeaponVisuals vis) =>
            ShapePredicate(vis, sh => NifSceneExtractor.GetWeaponShapeSkipReason(sh.ShapeName, false) == "Scabbard");

        bool HasBlood(SkyrimRecordCatalog.ResolvedWeaponVisuals vis) =>
            ShapePredicate(vis, sh => NifSceneExtractor.GetWeaponShapeSkipReason(sh.ShapeName, false) == "BloodEffect");

        CandidatePick? TryFindWeapon(
            string sourceLabel,
            SkyrimRecordCatalog cat,
            bool isModded,
            Func<WeaponRec, WeaponCategory, bool> recFilter,
            Func<WeaponRec, SkyrimRecordCatalog.ResolvedWeaponVisuals, bool>? visFilter,
            bool preferNewPlugin,
            bool requireNonBasePlugin,
            params string[] tags)
        {
            var candidates = cat.EnumerateAllWeapons()
                .Select(r => (Raw: r, Eff: cat.ResolveEffectiveWeapon(r), Cat: cat.ClassifyWeapon(r)))
                .Where(x => !x.Eff.IsNonPlayable && !string.IsNullOrWhiteSpace(x.Eff.Name) && !string.IsNullOrWhiteSpace(x.Eff.ModelPath))
                .Where(x => !requireNonBasePlugin || !BaseGamePlugins.Contains(x.Eff.Plugin))
                .Where(x => recFilter(x.Eff, x.Cat))
                .OrderByDescending(x => preferNewPlugin && !BaseGamePlugins.Contains(x.Eff.Plugin) && !usedPlugins.Contains(x.Eff.Plugin))
                .ThenBy(x => BaseGamePlugins.Contains(x.Eff.Plugin))
                .ThenBy(x => x.Eff.EditorId, StringComparer.OrdinalIgnoreCase);

            foreach (var x in candidates)
            {
                if (AlreadyUsed(sourceLabel, x.Eff.Key, null)) continue;
                var vis = cat.ResolveWeaponVisuals(x.Eff.Key);
                if (!HasValidVisuals(vis)) continue;
                if (AlreadyUsed(sourceLabel, x.Eff.Key, vis!.ModelPath)) continue;
                if (visFilter is not null && !visFilter(x.Eff, vis)) continue;
                // Avoid broken/zero-texture picks unless specifically desired.
                if (vis.MissingTextures.Count > 2) continue;

                var autoTags = new List<string>(tags);
                if (x.Raw.TemplateKey is not null && x.Eff.EnchantmentKey is not null && !autoTags.Contains("ENCHANTED"))
                    autoTags.Add("ENCHANTED");
                if (IsPbr(vis) && !autoTags.Contains("PBR")) autoTags.Add("PBR");
                if (HasGlow(vis) && !autoTags.Contains("GLOW")) autoTags.Add("GLOW");
                if (HasScabbard(vis) && !autoTags.Contains("SCABBARD")) autoTags.Add("SCABBARD");
                if (HasBlood(vis) && !autoTags.Contains("BLOOD")) autoTags.Add("BLOOD");

                return new CandidatePick(sourceLabel, cat, x.Eff.Key, x.Eff.Name, x.Eff.EditorId, x.Cat, x.Eff.Plugin, false, isModded, vis, autoTags);
            }
            return null;
        }

        CandidatePick? TryFindAmmo(
            string sourceLabel,
            SkyrimRecordCatalog cat,
            bool isModded,
            bool wantBolt,
            bool requireNonBasePlugin,
            bool preferProjectile,
            params string[] tags)
        {
            var candidates = cat.EnumerateAllAmmo()
                .Where(a => !a.IsNonPlayable && !string.IsNullOrWhiteSpace(a.Name) && a.IsBolt == wantBolt)
                .Where(a => !requireNonBasePlugin || !BaseGamePlugins.Contains(a.Plugin))
                .OrderByDescending(a => preferProjectile && a.ProjectileKey is not null)
                .ThenBy(a => a.EditorId, StringComparer.OrdinalIgnoreCase);

            foreach (var a in candidates)
            {
                if (AlreadyUsed(sourceLabel, a.Key, null)) continue;
                var vis = cat.ResolveAmmoVisuals(a.Key);
                if (!HasValidVisuals(vis)) continue;
                if (AlreadyUsed(sourceLabel, a.Key, vis!.ModelPath)) continue;
                var autoTags = new List<string>(tags)
                {
                    vis.UsedAmmoFallbackModel ? "AMMO-FB" : "PROJ"
                };
                return new CandidatePick(sourceLabel, cat, a.Key, a.Name, a.EditorId, WeaponCategory.Ammo, a.Plugin, true, isModded, vis, autoTags);
            }
            return null;
        }

        void TryAdd(CandidatePick? p)
        {
            if (p is not null && picks.Count < 30) AddPick(p);
        }

        // 1) Special required weapons from MO2
        TryAdd(TryFindWeapon("MO2", mo2Cat, true,
            (w, c) => HasKeywordMatch(mo2Cat, w, "Spear", "Halberd", "Pike") || TextMatch(w, "Spear"),
            null, true, true, "SPEAR"));

        TryAdd(TryFindWeapon("MO2", mo2Cat, true,
            (w, c) => HasKeywordMatch(mo2Cat, w, "Katana") || TextMatch(w, "Katana"),
            null, true, true, "KATANA"));

        TryAdd(TryFindWeapon("MO2", mo2Cat, true,
            (w, c) => w.TemplateKey is not null && w.EnchantmentKey is not null,
            null, true, false, "TMPL-ENCH"));

        TryAdd(TryFindWeapon("MO2", mo2Cat, true,
            (w, c) => true,
            (w, v) => IsPbr(v),
            true, false, "PBR"));

        TryAdd(TryFindWeapon("MO2", mo2Cat, true,
            (w, c) => c is WeaponCategory.Sword or WeaponCategory.Dagger or WeaponCategory.Greatsword,
            (w, v) => HasScabbard(v),
            true, false, "SCABBARD"));

        TryAdd(TryFindWeapon("MO2", mo2Cat, true,
            (w, c) => c is WeaponCategory.Sword or WeaponCategory.Axe or WeaponCategory.Mace or WeaponCategory.Battleaxe or WeaponCategory.Greatsword,
            (w, v) => HasBlood(v),
            true, false, "BLOOD"));

        // 2) Glowing weapon (Staff or Enchanted/Effect weapon)
        TryAdd(TryFindWeapon("MO2", mo2Cat, true,
            (w, c) => c == WeaponCategory.Staff,
            (w, v) => HasGlow(v),
            true, false, "STAFF", "GLOW"));
        if (!picks.Any(p => p.Tags.Contains("GLOW")))
        {
            TryAdd(TryFindWeapon("MO2", mo2Cat, true,
                (w, c) => true,
                (w, v) => HasGlow(v),
                true, false, "GLOW"));
        }

        // 3) Vanilla & Modded Arrows and Bolts (4 picks)
        TryAdd(TryFindAmmo("Plain", plainCat, false, wantBolt: false, requireNonBasePlugin: false, preferProjectile: true, "VANILLA-ARROW"));
        TryAdd(TryFindAmmo("Plain", plainCat, false, wantBolt: true, requireNonBasePlugin: false, preferProjectile: true, "VANILLA-BOLT"));
        TryAdd(TryFindAmmo("MO2", mo2Cat, true, wantBolt: false, requireNonBasePlugin: true, preferProjectile: true, "MOD-ARROW"));
        TryAdd(TryFindAmmo("MO2", mo2Cat, true, wantBolt: true, requireNonBasePlugin: true, preferProjectile: true, "MOD-BOLT"));

        // 4) Two from "Other" category (prefer modded, fall back to plain if needed)
        for (var k = 0; k < 2; k++)
        {
            var other = TryFindWeapon("MO2", mo2Cat, true, (w, c) => c == WeaponCategory.Other, null, true, false, "OTHER")
                ?? TryFindWeapon("Plain", plainCat, false, (w, c) => c == WeaponCategory.Other, null, false, false, "OTHER");
            TryAdd(other);
        }

        // 5) Ensure every single weapon category is represented at least once
        var requiredCats = new[]
        {
            WeaponCategory.Sword,
            WeaponCategory.Axe,
            WeaponCategory.Mace,
            WeaponCategory.Dagger,
            WeaponCategory.Greatsword,
            WeaponCategory.Battleaxe,
            WeaponCategory.Warhammer,
            WeaponCategory.Bow,
            WeaponCategory.Crossbow,
            WeaponCategory.Staff
        };
        foreach (var cat in requiredCats)
        {
            if (picks.Any(p => p.Category == cat)) continue;
            var picked = TryFindWeapon("MO2", mo2Cat, true, (w, c) => c == cat, null, true, true)
                ?? TryFindWeapon("MO2", mo2Cat, true, (w, c) => c == cat, null, true, false)
                ?? TryFindWeapon("Plain", plainCat, false, (w, c) => c == cat, null, false, false);
            TryAdd(picked);
        }

        // 6) Ensure at least 8 distinct non-base mods in MO2 picks, prioritizing diverse categories
        var fillerCats = new[]
        {
            WeaponCategory.Bow, WeaponCategory.Crossbow, WeaponCategory.Sword, WeaponCategory.Greatsword,
            WeaponCategory.Axe, WeaponCategory.Battleaxe, WeaponCategory.Mace, WeaponCategory.Warhammer,
            WeaponCategory.Dagger, WeaponCategory.Staff
        };
        var round = 0;
        while (picks.Count < 30 && round < 4)
        {
            foreach (var cat in fillerCats)
            {
                if (picks.Count >= 30) break;
                var requireNewMod = usedPlugins.Count < 10 && round < 2;
                var p = TryFindWeapon("MO2", mo2Cat, true,
                    (w, c) => c == cat && (!requireNewMod || (!BaseGamePlugins.Contains(w.Plugin) && !usedPlugins.Contains(w.Plugin))),
                    null, preferNewPlugin: true, requireNonBasePlugin: true);
                if (p is not null)
                {
                    AddPick(p);
                }
            }
            round++;
        }

        // Final fallback from Plain Skyrim if fewer than 30
        if (picks.Count < 30)
        {
            foreach (var cat in fillerCats)
            {
                if (picks.Count >= 30) break;
                TryAdd(TryFindWeapon("Plain", plainCat, false, (w, c) => c == cat, null, false, false, "VANILLA"));
            }
        }

        return picks;
    }
}
