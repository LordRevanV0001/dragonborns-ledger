using System.Diagnostics;
using System.Text.Json;
using DragonbornsLedger.Core.Assets;
using DragonbornsLedger.Core.Diagnostics;
using DragonbornsLedger.Core.Records;
using DragonbornsLedger.Core.Sources;
using DragonbornsLedger.Core.Vfs;
using DragonbornsLedger.Render;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Binary.Parameters;
using Mutagen.Bethesda.Skyrim;
using Mutagen.Bethesda.Strings;

var cmd = args.Length > 0 ? args[0] : "prove-finder";
var repoRoot = FindRepoRoot();
var localConfigPath = Path.Combine(repoRoot, ".local", "sources.json");
var appDataDev = Path.Combine(repoRoot, "appdata-dev");
Directory.CreateDirectory(appDataDev);

if (!File.Exists(localConfigPath))
{
    Console.Error.WriteLine($"Missing local config at {localConfigPath}");
    return 1;
}

using var doc = JsonDocument.Parse(File.ReadAllText(localConfigPath));
var root = doc.RootElement;

if (cmd == "audit-mixed")
{
    var plainDir = root.GetProperty("plainSkyrim").GetProperty("gameFolder").GetString()!;
    var mo2Dir = root.GetProperty("mo2").GetProperty("instanceFolder").GetString()!;
    var mo2Profile = root.GetProperty("mo2").GetProperty("profile").GetString()!;

    void CheckMixed(string label, IGameSource src)
    {
        var vfs = new VirtualFileIndex(src);
        var cat = new SkyrimRecordCatalog(vfs, appDataDev);
        var mixed = cat.AllLists.Where(l => l.HasArmor && (l.HasWeapon || l.HasAmmo)).ToList();
        var missingWeapon = new List<string>();
        var missingAmmo = new List<string>();
        foreach (var m in mixed)
        {
            var det = cat.BuildListDetail(m.FormKeyString);
            if (det is null) continue;
            var hasWeapShown = det.Cards.Any(c => c.Kind == CardKind.Weapon) || det.LinkedLists.Any(lk => lk.WeaponCount > 0);
            var hasAmmoShown = det.Cards.Any(c => c.Kind == CardKind.Ammo) || det.LinkedLists.Any(lk => lk.AmmoCount > 0);
            if (m.HasWeapon && !hasWeapShown)
                missingWeapon.Add($"{m.EditorId} ({m.FormKeyString}) [weap={m.DirectAndNestedWeaponCount}, cards={det.Cards.Count}, links={det.LinkedLists.Count}]");
            if (m.HasAmmo && !hasAmmoShown)
                missingAmmo.Add($"{m.EditorId} ({m.FormKeyString}) [ammo={m.DirectAndNestedAmmoCount}, cards={det.Cards.Count}, links={det.LinkedLists.Count}]");
        }
        Console.WriteLine($"[{label}] mixed={mixed.Count} | missingWeapon={missingWeapon.Count} | missingAmmo={missingAmmo.Count}");
        foreach (var x in missingWeapon.Take(20)) Console.WriteLine($"  MISSING WEAPON: {x}");
        foreach (var x in missingAmmo.Take(20)) Console.WriteLine($"  MISSING AMMO: {x}");

        var miraak = cat.FindListByEditorId("DLC2DeathItemMiraak");
        if (miraak is not null)
        {
            var md = cat.BuildListDetail(miraak.FormKeyString)!;
            Console.WriteLine($"  DLC2DeathItemMiraak: cards={md.Cards.Count}, linked={md.LinkedLists.Count}, hiddenNonArmor={md.HiddenNonArmorEntryCount}");
            foreach (var c in md.Cards) Console.WriteLine($"    CARD [{c.Kind}] {c.Name} ({c.EditorId})");
            foreach (var lk in md.LinkedLists) Console.WriteLine($"    LINK {lk.EditorId} '{lk.DisplayName}' (armor={lk.ArmorCount}, weap={lk.WeaponCount}, ammo={lk.AmmoCount}, chance={lk.DropChancePercent?.ToString("0.##") ?? "n/a"}%)");
        }
    }

    CheckMixed("Plain Skyrim", new PlainSkyrimSource(plainDir));
    CheckMixed($"MO2 {mo2Profile}", new Mo2Source(mo2Dir, mo2Profile));
    return 0;
}

if (cmd == "audit-jewelry")
{
    var mo2Dir = root.GetProperty("mo2").GetProperty("instanceFolder").GetString()!;
    var mo2Profile = root.GetProperty("mo2").GetProperty("profile").GetString()!;
    var outPath = args.Length >= 2 ? Path.GetFullPath(args[1]) : Path.Combine(repoRoot, "test-output", "jewelry-audit.csv");
    Directory.CreateDirectory(Path.GetDirectoryName(outPath)!);

    var vfs = new VirtualFileIndex(new Mo2Source(mo2Dir, mo2Profile));
    var cat = new SkyrimRecordCatalog(vfs, appDataDev);
    var sb = new System.Text.StringBuilder();
    sb.AppendLine("Category,FormKey,Plugin,EditorId,Name,ArmorType,BipedSlots,Keywords");
    string Esc(string? s) => string.IsNullOrEmpty(s) ? "" : (s.IndexOfAny([',', '"', '\r', '\n']) >= 0 ? "\"" + s.Replace("\"", "\"\"") + "\"" : s);
    var count = 0;
    var counts = new Dictionary<ItemBrowseCategory, int>();
    foreach (var item in cat.EnumerateAllArmors()
        .Where(a => !a.IsNonPlayable && !string.IsNullOrWhiteSpace(a.Name))
        .Where(a => a.BrowseCategory is ItemBrowseCategory.Necklace or ItemBrowseCategory.Ring or ItemBrowseCategory.Circlet)
        .OrderBy(a => a.BrowseCategory).ThenBy(a => a.Name, StringComparer.OrdinalIgnoreCase).ThenBy(a => a.Plugin, StringComparer.OrdinalIgnoreCase))
    {
        var kwNames = item.Keywords
            .Select(k => cat.TryGetKeywordEditorId(k, out var ed) ? ed : string.Empty)
            .Where(s => s.Length > 0);
        sb.AppendLine(string.Join(",",
            Esc(item.BrowseCategory.ToString()),
            Esc(item.Key.ToString()),
            Esc(item.Plugin),
            Esc(item.EditorId),
            Esc(item.Name),
            Esc(item.ArmorType.ToString()),
            Esc(item.SlotFlags.ToString()),
            Esc(string.Join("; ", kwNames))));
        counts[item.BrowseCategory] = counts.GetValueOrDefault(item.BrowseCategory) + 1;
        count++;
    }
    File.WriteAllText(outPath, sb.ToString(), new System.Text.UTF8Encoding(true));
    Console.WriteLine($"Exported {count} jewelry items to {outPath}");
    Console.WriteLine("Counts: " + string.Join(", ", counts.OrderBy(k => k.Key).Select(k => $"{k.Key}={k.Value}")));
    return 0;
}

if (cmd == "inspect-ring")
{
    var mo2Dir = root.GetProperty("mo2").GetProperty("instanceFolder").GetString()!;
    var mo2Profile = root.GetProperty("mo2").GetProperty("profile").GetString()!;
    var vfs = new VirtualFileIndex(new Mo2Source(mo2Dir, mo2Profile));
    var cat = new SkyrimRecordCatalog(vfs, appDataDev);
    var targets = args.Length > 1 ? args.Skip(1).ToArray() : ["DA05HircinesRing", "DA11RingofNamira", "0001_NakedRingHHDUPLICATE001", "0WHVampQuestWeddingRingA", "aaaHOTRRing"];
    foreach (var edid in targets)
    {
        var item = cat.EnumerateAllArmors().FirstOrDefault(a => a.EditorId.Equals(edid, StringComparison.OrdinalIgnoreCase));
        if (item is null) { Console.WriteLine($"NOT FOUND: {edid}"); continue; }
        var vis = cat.ResolveArmorVisuals(item.Key, RenderGender.Male);
        if (vis is null || vis.Parts.Count == 0) { Console.WriteLine($"NO VIS: {edid}"); continue; }
        var req = new ArmorRenderRequest(edid, RenderMode.SinglePiece, vis.Parts, IsJewelry: true, IsRing: true);
        var shapes = NifSceneExtractor.ExtractScene(req, vfs, new AppLogger(), new List<SkippedShapeEntry>());
        var verts = shapes.SelectMany(s => s.Positions).Where(p => float.IsFinite(p.X) && float.IsFinite(p.Y) && float.IsFinite(p.Z)).ToList();
        var minB = verts[0]; var maxB = verts[0]; var sum = System.Numerics.Vector3.Zero;
        foreach (var v in verts) { minB = System.Numerics.Vector3.Min(minB, v); maxB = System.Numerics.Vector3.Max(maxB, v); sum += v; }
        var center = (minB + maxB) * 0.5f;
        var mean = sum / verts.Count;
        double cxx=0,cxy=0,cxz=0,cyy=0,cyz=0,czz=0;
        foreach (var p in verts) { double dx=p.X-mean.X,dy=p.Y-mean.Y,dz=p.Z-mean.Z; cxx+=dx*dx;cxy+=dx*dy;cxz+=dx*dz;cyy+=dy*dy;cyz+=dy*dz;czz+=dz*dz; }
        SoftwareArmorRenderer.SolveSymmetric3x3Eigen(cxx,cxy,cxz,cyy,cyz,czz, out var e1, out var e2, out var e3);
        e3 = System.Numerics.Vector3.Normalize(e3);
        var e1Raw = e1 - e3 * System.Numerics.Vector3.Dot(e1, e3);
        e1 = System.Numerics.Vector3.Normalize(e1Raw);
        e2 = System.Numerics.Vector3.Normalize(System.Numerics.Vector3.Cross(e3, e1));
        var dists = verts.Select(p => { var r = p - center; float u=System.Numerics.Vector3.Dot(r,e1), v=System.Numerics.Vector3.Dot(r,e2), z=System.Numerics.Vector3.Dot(r,e3); return (Dist: MathF.Sqrt(u*u+v*v), U: u, V: v, Z: z); }).OrderByDescending(x => x.Dist).ToList();
        var medDist = dists[dists.Count/2].Dist;
        var offset = mean - center;
        var offPlane = MathF.Sqrt(MathF.Pow(System.Numerics.Vector3.Dot(offset,e1),2) + MathF.Pow(System.Numerics.Vector3.Dot(offset,e2),2));
        // Sector analysis: 16 angular bins
        var bins = 16;
        var binCount = new int[bins];
        var binMinZ = Enumerable.Repeat(float.MaxValue, bins).ToArray();
        var binMaxZ = Enumerable.Repeat(float.MinValue, bins).ToArray();
        var binMaxR = new float[bins];
        foreach (var d in dists)
        {
            var ang = MathF.Atan2(d.V, d.U);
            var b = Math.Clamp((int)((ang + MathF.PI) / (2 * MathF.PI) * bins), 0, bins - 1);
            binCount[b]++;
            if (d.Z < binMinZ[b]) binMinZ[b] = d.Z;
            if (d.Z > binMaxZ[b]) binMaxZ[b] = d.Z;
            if (d.Dist > binMaxR[b]) binMaxR[b] = d.Dist;
        }
        var zSpans = Enumerable.Range(0, bins).Where(b => binCount[b] > 0).Select(b => binMaxZ[b] - binMinZ[b]).OrderBy(x => x).ToArray();
        var medZSpan = zSpans[zSpans.Length / 2];
        var maxZSpan = zSpans[^1];
        var medCount = binCount.Where(c => c > 0).OrderBy(x => x).ToArray()[zSpans.Length / 2];
        var maxCount = binCount.Max();
        var maxR = dists[0].Dist;
        var triggered = SoftwareArmorRenderer.TryComputeRingOrientationMatrix(verts, out _, out _);
        Console.WriteLine($"[{edid}] '{item.Name}' verts={verts.Count} triggered={triggered}");
        Console.WriteLine($"  model={vis.Parts[0].WinningMesh.RelativePath}");
        Console.WriteLine($"  maxR/medR={maxR/medDist:F3} ({maxR:F3}/{medDist:F3}) | centroidOff/medR={offPlane/medDist:F3}");
        Console.WriteLine($"  maxZSpan/medZSpan={maxZSpan/Math.Max(1e-4f,medZSpan):F3} ({maxZSpan:F3}/{medZSpan:F3}) | maxBinCount/medBinCount={(float)maxCount/Math.Max(1,medCount):F3} ({maxCount}/{medCount})");
        Console.WriteLine($"  binZSpan: {string.Join(" ", Enumerable.Range(0, bins).Select(b => binCount[b] > 0 ? (binMaxZ[b]-binMinZ[b]).ToString("F2") : "-"))}");
        Console.WriteLine($"  binCount: {string.Join(" ", binCount)}");
        Console.WriteLine($"  binMaxR:  {string.Join(" ", binMaxR.Select(r => r.ToString("F2")))}");
    }
    return 0;
}

if (cmd == "render-shield-sheet")
{
    var mo2Dir = root.GetProperty("mo2").GetProperty("instanceFolder").GetString()!;
    var mo2Profile = root.GetProperty("mo2").GetProperty("profile").GetString()!;
    var outDir = args.Length >= 2 ? Path.GetFullPath(args[1]) : Path.Combine(repoRoot, "test-output", "shield-sheet");
    Directory.CreateDirectory(outDir);

    var vfs = new VirtualFileIndex(new Mo2Source(mo2Dir, mo2Profile));
    var cat = new SkyrimRecordCatalog(vfs, appDataDev);
    var seenModels = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    var shields = new List<(SkyrimRecordCatalog.ArmorCatalogItem Item, ResolvedArmorVisuals Vis, string ModelPath)>();

    foreach (var ar in cat.EnumerateAllArmors()
        .Where(a => !a.IsNonPlayable && !string.IsNullOrWhiteSpace(a.Name) && a.BrowseCategory == ItemBrowseCategory.Shield)
        .OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase)
        .ThenBy(a => a.Plugin, StringComparer.OrdinalIgnoreCase))
    {
        var vis = cat.ResolveArmorVisuals(ar.Key, RenderGender.Male);
        if (vis is null || vis.Parts.Count == 0) continue;
        var p0 = vis.Parts[0];
        var sig = p0.WinningMesh.RelativePath + "|" + string.Join(",", p0.Shapes.Select(s => string.Join(":", s.ResolvedTextureSlots.Select(t => t?.RelativePath ?? ""))));
        if (!seenModels.Add(sig)) continue;
        shields.Add((ar, vis, p0.WinningMesh.RelativePath));
    }

    Console.WriteLine($"Found {shields.Count} unique winning shield models on MO2 '{mo2Profile}'.");

    var renderer = new SoftwareArmorRenderer();
    var allTiles = new List<ContactSheetTile>(shields.Count);
    var report = new System.Text.StringBuilder();
    report.AppendLine($"ALL SHIELDS CONTACT SHEET REPORT — {shields.Count} unique winning models");
    report.AppendLine($"Generated: {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
    report.AppendLine();

    for (var i = 0; i < shields.Count; i++)
    {
        var (item, vis, modelPath) = shields[i];
        var req = new ArmorRenderRequest(
            item.Name,
            RenderMode.SinglePiece,
            vis.Parts,
            BareBodyFallbackParts: null,
            Width: 384,
            Height: 384,
            IsShield: true,
            RequestedViews: [RenderViewNames.Single]);

        // Print detailed geometry diagnostics for Histus or if raw bounds look flat/sideways
        var rawShapes = NifSceneExtractor.ExtractScene(req, vfs, new AppLogger(), new List<SkippedShapeEntry>());
        var allVerts = rawShapes.SelectMany(s => s.Positions).Where(p => float.IsFinite(p.X) && float.IsFinite(p.Y) && float.IsFinite(p.Z)).ToList();
        var dx = 0f; var dy = 0f; var dz = 0f;
        var avgNorm = System.Numerics.Vector3.Zero;
        if (allVerts.Count > 0)
        {
            var minB = allVerts[0]; var maxB = allVerts[0];
            foreach (var v in allVerts) { minB = System.Numerics.Vector3.Min(minB, v); maxB = System.Numerics.Vector3.Max(maxB, v); }
            dx = maxB.X - minB.X; dy = maxB.Y - minB.Y; dz = maxB.Z - minB.Z;
            foreach (var sh in rawShapes)
            {
                for (var t = 0; t + 2 < sh.Triangles.Length; t += 3)
                {
                    var p0 = sh.Positions[sh.Triangles[t]];
                    var p1 = sh.Positions[sh.Triangles[t + 1]];
                    var p2 = sh.Positions[sh.Triangles[t + 2]];
                    avgNorm += System.Numerics.Vector3.Cross(p1 - p0, p2 - p0);
                }
            }
            if (avgNorm.LengthSquared() > 1e-6f) avgNorm = System.Numerics.Vector3.Normalize(avgNorm);
        }

        var res = renderer.Render(req, vfs, null);
        var jpg = res.Success && res.ViewsJpeg.TryGetValue(RenderViewNames.Single, out var b) ? b : null;
        var ratio = $"dx={dx:F1} dy={dy:F1} dz={dz:F1}";
        var isHistus = item.Name.Contains("Histus", StringComparison.OrdinalIgnoreCase);
        if (isHistus || dz < 0.45f * Math.Min(dx, dy) || dx < 0.45f * Math.Min(dy, dz))
        {
            Console.WriteLine($"  #{i + 1:000} '{item.Name}' ({item.Plugin}) {ratio} avgN=({avgNorm.X:F2},{avgNorm.Y:F2},{avgNorm.Z:F2}) model={modelPath}");
        }
        report.AppendLine($"#{i + 1:000} {item.Name} | EdID={item.EditorId} | Plugin={item.Plugin} | {ratio} | avgN=({avgNorm.X:F2},{avgNorm.Y:F2},{avgNorm.Z:F2}) | {modelPath}");
        allTiles.Add(new ContactSheetTile(
            Index: i + 1,
            JpegBytes: jpg,
            Name: item.Name,
            EditorId: item.EditorId,
            Category: ratio,
            Plugin: item.Plugin,
            ModelPath: modelPath,
            BadgeText: $"#{i + 1:000} · SHIELD",
            StatusNote: res.Success ? null : (res.FailureReason ?? "Failed"),
            Failed: !res.Success));
    }

    const int perSheet = 25;
    var sheetCount = (allTiles.Count + perSheet - 1) / perSheet;
    for (var s = 0; s < sheetCount; s++)
    {
        var batch = allTiles.Skip(s * perSheet).Take(perSheet).ToList();
        var path = Path.Combine(outDir, $"shields-sheet-{s + 1:00}.png");
        ContactSheetComposer.SavePng(path, $"All Shields — Sheet {s + 1} of {sheetCount}", $"MO2 ({mo2Profile}) | {allTiles.Count} unique winning shields", batch, columns: 5);
        Console.WriteLine($"Saved {path}");
    }
    File.WriteAllText(Path.Combine(outDir, "shields-report.txt"), report.ToString(), new System.Text.UTF8Encoding(true));
    return 0;
}

if (cmd == "render-clothes-jewelry-sheet")
{
    var plainDir = root.GetProperty("plainSkyrim").GetProperty("gameFolder").GetString()!;
    var mo2Dir = root.GetProperty("mo2").GetProperty("instanceFolder").GetString()!;
    var mo2Profile = root.GetProperty("mo2").GetProperty("profile").GetString()!;
    var outDir = args.Length >= 2
        ? Path.GetFullPath(args[1])
        : Path.Combine(repoRoot, "test-output", "clothes-jewelry-sheet");
    return DragonbornsLedger.Cli.ClothesJewelrySheetBuilder.Run(plainDir, mo2Dir, mo2Profile, appDataDev, outDir);
}

if (cmd == "render-weapon-sheet")
{
    var plainDir = root.GetProperty("plainSkyrim").GetProperty("gameFolder").GetString()!;
    var mo2Dir = root.GetProperty("mo2").GetProperty("instanceFolder").GetString()!;
    var mo2Profile = root.GetProperty("mo2").GetProperty("profile").GetString()!;
    var outDir = args.Length >= 2
        ? Path.GetFullPath(args[1])
        : Path.Combine(repoRoot, "test-output", "weapon-step2");
    return DragonbornsLedger.Cli.WeaponSheetBuilder.Run(plainDir, mo2Dir, mo2Profile, appDataDev, outDir);
}

if (cmd == "audit-weapons")
{
    var plainDir = root.GetProperty("plainSkyrim").GetProperty("gameFolder").GetString()!;
    var mo2Dir = root.GetProperty("mo2").GetProperty("instanceFolder").GetString()!;
    var mo2Profile = root.GetProperty("mo2").GetProperty("profile").GetString()!;

    void AuditSource(string label, IGameSource src, int sampleCount)
    {
        var vfs = new VirtualFileIndex(src);
        var cat = new SkyrimRecordCatalog(vfs, appDataDev);
        var st = cat.Stats;
        Console.WriteLine($"\n=== Weapon Catalog: {label} ===");
        Console.WriteLine($"  Total LVLIs: {st.TotalLeveledLists}");
        Console.WriteLine($"  Armor lists: {st.ArmorLeveledLists} (base-game: {st.BaseGameArmorLeveledLists})");
        Console.WriteLine($"  Weapon/Ammo lists: {st.WeaponLeveledLists} (base-game: {st.BaseGameWeaponLeveledLists})");
        Console.WriteLine($"  Mixed Armor+Weapon lists: {st.MixedArmorWeaponLeveledLists}");
        Console.WriteLine($"  Winning weapons: {st.TotalWeapons} | Unique weapon models: {st.UniqueWeaponModels}");
        Console.WriteLine($"  Winning ammo: {st.TotalAmmo} | Unique ammo models (PROJ-first/AMMO-fallback): {st.UniqueAmmoModels}");
        Console.WriteLine($"  Skipped plugins: {st.SkippedPlugins} | Load time: {st.LoadTimeMs:F0} ms");

        var byCat = new Dictionary<WeaponCategory, int>();
        foreach (var w in cat.EnumerateAllWeapons())
        {
            var c = cat.ClassifyWeapon(w);
            byCat[c] = byCat.GetValueOrDefault(c) + 1;
        }
        Console.WriteLine("  Weapon counts by category: " + string.Join(", ", byCat.OrderBy(k => k.Key).Select(k => $"{k.Key}={k.Value}")));

        // Pick diverse sample lists (mixed + ammo + ranged + melee + staff) and verify against IndependentLvliBinaryReader.
        var samples = new List<WeaponListSummary>();
        void PickFirst(Func<WeaponListSummary, bool> pred)
        {
            var hit = cat.WeaponLists.FirstOrDefault(w => !samples.Contains(w) && pred(w));
            if (hit is not null) samples.Add(hit);
        }
        PickFirst(w => w.HasArmor && w.HasWeapon);
        PickFirst(w => w.HasAmmo && !w.HasWeapon);
        PickFirst(w => w.Categories.HasFlag(WeaponCategoryFlags.Bow));
        PickFirst(w => w.Categories.HasFlag(WeaponCategoryFlags.Crossbow));
        PickFirst(w => w.Categories.HasFlag(WeaponCategoryFlags.Staff));
        PickFirst(w => w.Categories.HasFlag(WeaponCategoryFlags.Warhammer));
        PickFirst(w => w.Categories.HasFlag(WeaponCategoryFlags.Battleaxe));
        PickFirst(w => w.Categories.HasFlag(WeaponCategoryFlags.Greatsword));
        PickFirst(w => w.Categories.HasFlag(WeaponCategoryFlags.Dagger));
        PickFirst(w => w.Categories.HasFlag(WeaponCategoryFlags.Sword));
        foreach (var extra in cat.WeaponLists)
        {
            if (samples.Count >= sampleCount) break;
            if (!samples.Contains(extra)) samples.Add(extra);
        }

        var binCache = new Dictionary<string, Dictionary<FormKey, IndependentLvliBinaryReader.BinaryLvliRecord>>(StringComparer.OrdinalIgnoreCase);
        var verified = 0;
        var mismatches = 0;
        Console.WriteLine($"\n  Verifying {samples.Count} lists against raw binary LVLI records:");
        foreach (var s in samples)
        {
            if (!FormKey.TryFactory(s.FormKeyString, out var fk) || !cat.TryGetRawLvli(fk, out var mutLvli))
            {
                Console.WriteLine($"    FAIL (missing): {s.EditorId} ({s.FormKeyString})");
                mismatches++;
                continue;
            }
            if (!binCache.TryGetValue(s.WinningPlugin, out var pluginMap))
            {
                var pEntry = src.Plugins.FirstOrDefault(p => p.FileName.Equals(s.WinningPlugin, StringComparison.OrdinalIgnoreCase));
                pluginMap = pEntry is not null
                    ? IndependentLvliBinaryReader.ReadPluginLvlis(pEntry.FullPath, pEntry.FileName)
                    : new();
                binCache[s.WinningPlugin] = pluginMap;
            }
            if (!pluginMap.TryGetValue(fk, out var binLvli))
            {
                Console.WriteLine($"    FAIL (not in winner plugin): {s.EditorId} in {s.WinningPlugin}");
                mismatches++;
                continue;
            }

            var okFlags = (byte)mutLvli.Flags == binLvli.Flags;
            var okCount = mutLvli.Entries.Count == binLvli.Entries.Count;
            var okEntries = okCount && mutLvli.Entries.Zip(binLvli.Entries).All(pair =>
                pair.First.Level == pair.Second.Level &&
                pair.First.Count == pair.Second.Count &&
                pair.First.ReferenceKey == pair.Second.ReferenceKey);

            if (okFlags && okCount && okEntries)
            {
                verified++;
                Console.WriteLine($"    OK   {s.EditorId} ({s.WinningPlugin}) entries={mutLvli.Entries.Count} flags=0x{binLvli.Flags:X2} cats=[{s.Categories}] mixed={s.HasArmor && s.HasWeapon}");
            }
            else
            {
                mismatches++;
                Console.WriteLine($"    DIFF {s.EditorId} ({s.WinningPlugin}) mutEntries={mutLvli.Entries.Count} binEntries={binLvli.Entries.Count} mutFlags=0x{(byte)mutLvli.Flags:X2} binFlags=0x{binLvli.Flags:X2}");
            }
        }
        Console.WriteLine($"  Verification result for {label}: {verified}/{samples.Count} EXACT MATCH (mismatches={mismatches})");
    }

    AuditSource("Plain Skyrim", new PlainSkyrimSource(plainDir), 10);
    AuditSource($"MO2 ({mo2Profile})", new Mo2Source(mo2Dir, mo2Profile), 10);
    return 0;
}

if (cmd == "audit-pbr")
{
    var mo2Dir = root.GetProperty("mo2").GetProperty("instanceFolder").GetString()!;
    var mo2Profile = root.GetProperty("mo2").GetProperty("profile").GetString()!;
    return DragonbornsLedger.Cli.PbrAudit.Run(mo2Dir, mo2Profile, appDataDev, args.Skip(1).ToArray());
}

if (cmd == "audit-zeroed")
{
    if (args.Length < 2 || string.IsNullOrWhiteSpace(args[1]))
    {
        Console.Error.WriteLine("Usage: audit-zeroed <ListEditorId>");
        return 1;
    }
    var mo2Dir = root.GetProperty("mo2").GetProperty("instanceFolder").GetString()!;
    var mo2Profile = root.GetProperty("mo2").GetProperty("profile").GetString()!;
    var listEdid = args[1];
    var vfs = new VirtualFileIndex(new Mo2Source(mo2Dir, mo2Profile));
    var cat = new SkyrimRecordCatalog(vfs, appDataDev) { UseBodySlideBuild = false };
    Console.WriteLine($"Indexed {vfs.IndexedZeroedMeshMappingCount} BodySlide output->ShapeData mappings.");
    var rows = cat.AuditZeroedMeshes(listEdid);
    var byKind = rows.GroupBy(r => r.Kind).ToDictionary(g => g.Key, g => g.Count());
    Console.WriteLine($"Zeroed mesh audit for {listEdid}: total={rows.Count}, ShapeData={byKind.GetValueOrDefault(ZeroedMeshResolutionKind.ShapeData)}, OriginalModMesh={byKind.GetValueOrDefault(ZeroedMeshResolutionKind.OriginalModMesh)}, BuiltMeshFallback={byKind.GetValueOrDefault(ZeroedMeshResolutionKind.BuiltMeshFallback)}");
    var fallbacks = rows.Where(r => r.Kind == ZeroedMeshResolutionKind.BuiltMeshFallback).ToList();
    if (fallbacks.Count > 0)
    {
        Console.WriteLine("Pieces with NO zeroed mesh (fell back to BodySlide output):");
        foreach (var f in fallbacks)
        {
            Console.WriteLine($"  [{f.SetName}] {f.PieceName} ({f.Gender}): {f.RawMesh} -> {f.Provider}");
        }
    }
    var originals = rows.Where(r => r.Kind == ZeroedMeshResolutionKind.OriginalModMesh).ToList();
    Console.WriteLine($"Pieces using OriginalModMesh (no ShapeData mapping): {originals.Count}");
    foreach (var o in originals.Take(20))
    {
        Console.WriteLine($"  [{o.SetName}] {o.PieceName} ({o.Gender}): {o.RawMesh} -> {o.Provider}");
    }
    if (originals.Count > 20) Console.WriteLine($"  ... +{originals.Count - 20} more");
    return 0;
}

if (cmd == "audit-levels")
{
    var plainDir = root.GetProperty("plainSkyrim").GetProperty("gameFolder").GetString()!;
    var mo2Dir = root.GetProperty("mo2").GetProperty("instanceFolder").GetString()!;
    var mo2Profile = root.GetProperty("mo2").GetProperty("profile").GetString()!;
    var headListEdid = args.Length > 1 ? args[1] : null;

    var plainCat = new SkyrimRecordCatalog(new VirtualFileIndex(new PlainSkyrimSource(plainDir)), appDataDev);
    Console.WriteLine($"[Plain Skyrim] iLevItemLevelDifferenceMax = {plainCat.LevelDifferenceMax} (winner: {plainCat.LevelDifferenceMaxPlugin})");
    var plainLeveled = plainCat.CountLeveledArmorLists();
    Console.WriteLine($"[Plain Skyrim] Armor lists that change with level: {plainLeveled} / {plainCat.ArmorLists.Count}");

    // Find one real dropping vanilla Skyrim.esm full-set list (ChanceNone < 100%, preferring one with enchanted variants).
    var vanillaCandidates = plainCat.ArmorLists
        .Where(l => l.IsFullSetList && string.Equals(l.OriginPlugin, "Skyrim.esm", StringComparison.OrdinalIgnoreCase))
        .OrderByDescending(l => l.HasEnchanted)
        .ToList();
    LeveledListSummary? vanillaFullSet = null;
    LeveledListDetail? vanillaDetail = null;
    foreach (var cand in vanillaCandidates)
    {
        var det = plainCat.BuildListDetail(cand.FormKeyString);
        if (det is not null && (det.ChanceNonePercent ?? 100) < 100 && det.Cards.Any(c => c.Kind == CardKind.FullSet))
        {
            vanillaFullSet = cand;
            vanillaDetail = det;
            break;
        }
    }
    if (vanillaFullSet is not null && vanillaDetail is not null)
    {
        var vCard = vanillaDetail.Cards.First(c => c.Kind == CardKind.FullSet);
        Console.WriteLine($"\n[Vanilla A2 Full-Set Check] {vanillaFullSet.EditorId} ({vanillaFullSet.FormKeyString}) ChanceNone={vanillaDetail.ChanceNonePercent}%");
        Console.WriteLine($"  SetEnchantedSummary: {vCard.SetEnchantedSummary} | AnyPieceEnch%: {vCard.AnyPieceEnchantedChancePercent}");
        foreach (var p in vCard.SetPieces)
        {
            Console.WriteLine($"    * {p.SlotLabel}: {p.Name} -> {p.ChanceBreakdownText} (enchVariants={p.EnchantedVariants?.Count ?? 0})");
        }
    }

    var mo2Cat = new SkyrimRecordCatalog(new VirtualFileIndex(new Mo2Source(mo2Dir, mo2Profile)), appDataDev);
    Console.WriteLine($"\n[MO2 {mo2Profile}] iLevItemLevelDifferenceMax = {mo2Cat.LevelDifferenceMax} (winner: {mo2Cat.LevelDifferenceMaxPlugin})");
    var mo2LeveledLists = new List<(LeveledListSummary Summary, IReadOnlyList<LevelRangeOption> Ranges)>();
    foreach (var s in mo2Cat.ArmorLists)
    {
        if (FormKey.TryFactory(s.FormKeyString, out var fk))
        {
            var ranges = mo2Cat.ComputeLevelRanges(fk);
            if (ranges.Count > 1) mo2LeveledLists.Add((s, ranges));
        }
    }
    Console.WriteLine($"[MO2 {mo2Profile}] Armor lists that change with level: {mo2LeveledLists.Count} / {mo2Cat.ArmorLists.Count}");
    foreach (var (sum, ranges) in mo2LeveledLists.OrderByDescending(x => x.Ranges.Count).Take(8))
    {
        Console.WriteLine($"  - {sum.EditorId} ({sum.WinningPlugin}): [{string.Join("] [", ranges.Select(r => r.Label))}]");
    }

    if (!string.IsNullOrWhiteSpace(headListEdid))
    {
        var headSum = mo2Cat.FindListByEditorId(headListEdid);
        if (headSum is not null && FormKey.TryFactory(headSum.FormKeyString, out var hfk) && mo2Cat.TryGetRawLvli(hfk, out var hRaw))
        {
            Console.WriteLine($"\n[Raw Plugin Inspection] {hRaw.EditorId} ({hRaw.FormKey}) winner={hRaw.WinningPlugin} flags={hRaw.Flags}");
            foreach (var e in hRaw.Entries)
            {
                if (mo2Cat.TryGetRawLvli(e.ReferenceKey, out var subRaw))
                {
                    Console.WriteLine($"  Lv {e.Level} x{e.Count} -> SUBLIST {subRaw.EditorId} ({subRaw.FormKey}) winner={subRaw.WinningPlugin} ({subRaw.Entries.Count} entries)");
                    foreach (var se in subRaw.Entries.Take(20))
                    {
                        var vis = mo2Cat.ResolveArmorVisuals(se.ReferenceKey);
                        Console.WriteLine($"      Lv {se.Level} x{se.Count} -> {(vis is not null ? $"{vis.DisplayName} ({vis.EditorId}, {vis.WinningPlugin})" : se.ReferenceKey.ToString())}");
                    }
                    if (subRaw.Entries.Count > 20) Console.WriteLine($"      ... +{subRaw.Entries.Count - 20} more");
                }
                else
                {
                    var vis = mo2Cat.ResolveArmorVisuals(e.ReferenceKey);
                    Console.WriteLine($"  Lv {e.Level} x{e.Count} -> {(vis is not null ? $"{vis.DisplayName} ({vis.EditorId}, {vis.WinningPlugin})" : e.ReferenceKey.ToString())}");
                }
            }
            var hDet = mo2Cat.BuildListDetail(hRaw.FormKey.ToString(), playerLevel: 1)!;
            Console.WriteLine($"  [At Lv 1] Empty='{hDet.EmptyAtThisLevelMessage}' | Hidden='{hDet.HiddenNonArmorNote}' (count={hDet.HiddenNonArmorEntryCount})");
        }
        else
        {
            Console.WriteLine($"\n[Raw Plugin Inspection] NOT FOUND: {headListEdid}");
        }
    }
    return 0;
}

if (cmd == "inspect-set-bones")
{
    var mo2Dir = root.GetProperty("mo2").GetProperty("instanceFolder").GetString()!;
    var mo2Profile = root.GetProperty("mo2").GetProperty("profile").GetString()!;
    var source = new Mo2Source(mo2Dir, mo2Profile);
    var vfs = new VirtualFileIndex(source);
    var cat = new SkyrimRecordCatalog(vfs, appDataDev);
    var skel = SkeletonPoseLoader.GetWinningSkeleton(vfs);
    Console.WriteLine($"Winning skeleton: {skel.SourcePath} ({skel.BoneWorldMatrices.Count} bones)");

    foreach (var edid in args.Skip(1))
    {
        var sum = cat.FindListByEditorId(edid);
        if (sum is null) { Console.WriteLine($"NOT FOUND: {edid}"); continue; }
        var det = cat.BuildListDetail(sum.FormKeyString, 30)!;
        var card = det.Cards.First();
        var (parts, body, sh) = cat.ResolveCardGeometry(card);
        var req = new ArmorRenderRequest(card.Name, RenderMode.FullSet, parts, body);
        var log = new AppLogger();
        var shapes = NifSceneExtractor.ExtractScene(req, vfs, log, new List<SkippedShapeEntry>());
        Console.WriteLine($"\n=== {edid} ({shapes.Count} shapes) ===");
        foreach (var sp in shapes)
        {
            var minZ = sp.Positions.Min(p => p.Z);
            var maxZ = sp.Positions.Max(p => p.Z);
            var minX = sp.Positions.Min(p => p.X);
            var maxX = sp.Positions.Max(p => p.X);
            if (minZ < -20 || maxZ > 180 || minX < -80 || maxX > 80 || sp.ShapeName.Contains("Fur", StringComparison.OrdinalIgnoreCase) || sp.ShapeName.Contains("Cape", StringComparison.OrdinalIgnoreCase) || sp.ShapeName.Contains("Loin", StringComparison.OrdinalIgnoreCase) || sp.ShapeName.Contains("Skirt", StringComparison.OrdinalIgnoreCase) || sp.ShapeName.Contains("Tasset", StringComparison.OrdinalIgnoreCase) || sp.ShapeName.Contains("Cloak", StringComparison.OrdinalIgnoreCase) || sp.ShapeName.Contains("Pelt", StringComparison.OrdinalIgnoreCase) || sp.ShapeName.Contains("Belt", StringComparison.OrdinalIgnoreCase) || sp.ShapeName.Contains("Tabard", StringComparison.OrdinalIgnoreCase))
            {
                Console.WriteLine($"  OUTLIER '{sp.ShapeName}' in {sp.MeshPath}: X=[{minX:F1},{maxX:F1}] Z=[{minZ:F1},{maxZ:F1}]");
            }
        }
        foreach (var w in log.Entries.Where(e => e.Contains("WARN"))) Console.WriteLine("  " + w);
        // Also report total scene bounds
        Console.WriteLine($"  ALL bounds: Z=[{shapes.Min(s=>s.Positions.Min(p=>p.Z)):F1}, {shapes.Max(s=>s.Positions.Max(p=>p.Z)):F1}]");
        foreach (var sp in shapes.OrderBy(s => s.Positions.Min(p => p.Z)).Take(3))
            Console.WriteLine($"  Lowest '{sp.ShapeName}' ({sp.MeshPath}): Z=[{sp.Positions.Min(p=>p.Z):F1}, {sp.Positions.Max(p=>p.Z):F1}]");
    }
    return 0;
}

if (cmd == "audit-skinning")
{
    var mo2Dir = root.GetProperty("mo2").GetProperty("instanceFolder").GetString()!;
    var mo2Profile = root.GetProperty("mo2").GetProperty("profile").GetString()!;
    var meshProbe = args.Length > 1 ? args[1] : null;

    var source = new Mo2Source(mo2Dir, mo2Profile);
    var vfs = new VirtualFileIndex(source);
    var cat = new SkyrimRecordCatalog(vfs, appDataDev);

    if (meshProbe is not null)
    {
        var probeArmor = cat.EnumerateAllArmorRawLvlis()
            .SelectMany(l => l.Entries)
            .Select(e => e.ReferenceKey)
            .Distinct()
            .Select(k => cat.ResolveArmorVisuals(k))
            .FirstOrDefault(v => v is not null && v.Parts.Any(p => p.WinningMesh.RelativePath.Contains(meshProbe, StringComparison.OrdinalIgnoreCase)));
        if (probeArmor is not null)
        {
            Console.WriteLine($"Probe armor: {probeArmor.DisplayName} ({probeArmor.ArmorKey})");
            foreach (var mode in new[] { ("BEFORE (legacy shape transform)", true), ("AFTER (bone skinning)", false) })
            {
                var log = new AppLogger();
                var req = new ArmorRenderRequest("probe", RenderMode.SinglePiece, probeArmor.Parts);
                var shapes = NifSceneExtractor.ExtractScene(req, vfs, log, new List<SkippedShapeEntry>(), mode.Item2);
                Console.WriteLine($"  {mode.Item1}: {shapes.Count} shapes, warnings={log.Entries.Count(e => e.Contains("WARN"))}");
                foreach (var sh in shapes)
                {
                    var minZ = sh.Positions.Min(p => p.Z);
                    var maxZ = sh.Positions.Max(p => p.Z);
                    Console.WriteLine($"    Shape '{sh.ShapeName}': Z=[{minZ:F1}, {maxZ:F1}], tris={sh.Triangles.Length / 3}");
                }
            }
        }
        else
        {
            Console.WriteLine($"Probe mesh '{meshProbe}' not found in armor records.");
        }
    }

    // Deduplicate unique meshes across all armor lists
    var seenMeshes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    var beforeWarnings = 0;
    var afterWarnings = 0;
    var checkedMeshes = 0;
    var sampleAfter = new List<string>();

    foreach (var sum in cat.ArmorLists)
    {
        var det = cat.BuildListDetail(sum.FormKeyString, 30);
        if (det is null) continue;
        foreach (var card in det.Cards)
        {
            foreach (var ak in card.ComponentArmorKeys)
            {
                var vis = cat.ResolveArmorVisuals(ak);
                if (vis is null) continue;
                var newParts = vis.Parts.Where(p => seenMeshes.Add(p.WinningMesh.RelativePath)).ToArray();
                if (newParts.Length == 0) continue;
                checkedMeshes += newParts.Length;

                var req = new ArmorRenderRequest(vis.DisplayName, RenderMode.FullSet, newParts);
                var logBefore = new AppLogger();
                var logAfter = new AppLogger();
                _ = NifSceneExtractor.ExtractScene(req, vfs, logBefore, new List<SkippedShapeEntry>(), useLegacyShapeTransform: true);
                _ = NifSceneExtractor.ExtractScene(req, vfs, logAfter, new List<SkippedShapeEntry>(), useLegacyShapeTransform: false);
                var bw = logBefore.Entries.Count(e => e.Contains("vertex-to-bone distance p90="));
                var aw = logAfter.Entries.Count(e => e.Contains("vertex-to-bone distance p90="));
                beforeWarnings += bw;
                afterWarnings += aw;
                if (aw > 0 && sampleAfter.Count < 10)
                {
                    sampleAfter.AddRange(logAfter.Entries.Where(e => e.Contains("vertex-to-bone distance p90=")));
                }
            }
        }
    }

    Console.WriteLine($"Checked {checkedMeshes} unique winning meshes.");
    Console.WriteLine($"Per-vertex bone-distance outlier shapes (p90 > 25 units): BEFORE={beforeWarnings} | AFTER={afterWarnings}");
    foreach (var s in sampleAfter.Take(10)) Console.WriteLine($"  AFTER OUTLIER: {s}");
    return 0;
}

if (cmd == "inspect-lists")
{
    var plainDir = root.GetProperty("plainSkyrim").GetProperty("gameFolder").GetString()!;
    var mo2Dir = root.GetProperty("mo2").GetProperty("instanceFolder").GetString()!;
    var mo2Profile = root.GetProperty("mo2").GetProperty("profile").GetString()!;
    var editorIds = args.Skip(1).ToArray();

    var plainCat = new SkyrimRecordCatalog(new VirtualFileIndex(new PlainSkyrimSource(plainDir)), appDataDev);
    Console.WriteLine($"Plain Skyrim full-set UseAll lists (strict A2): {plainCat.ArmorLists.Count(l => l.IsFullSetList)} / {plainCat.ArmorLists.Count} armor lists");

    var mo2Cat = new SkyrimRecordCatalog(new VirtualFileIndex(new Mo2Source(mo2Dir, mo2Profile)), appDataDev);
    Console.WriteLine($"MO2 Default full-set UseAll lists (strict A2): {mo2Cat.ArmorLists.Count(l => l.IsFullSetList)} / {mo2Cat.ArmorLists.Count} armor lists");

    foreach (var edid in editorIds)
    {
        var sum = mo2Cat.FindListByEditorId(edid);
        if (sum is null)
        {
            Console.WriteLine($"\n[NOT FOUND] {edid}");
            continue;
        }
        var det = mo2Cat.BuildListDetail(sum.FormKeyString, playerLevel: 30)!;
        Console.WriteLine($"\n=== {sum.EditorId} ({sum.FormKeyString}) ===");
        Console.WriteLine($"  Winner={sum.WinningPlugin} | Origin={sum.OriginPlugin} | Desc='{sum.DefaultDescription}' | UseAll={sum.IsUseAll} | FullSet={sum.IsFullSetList}");
        Console.WriteLine($"  ChanceNone={det.ChanceNonePercent}% (global={det.ChanceNoneFromGlobal}) | CalcAllLevels={det.CalculateFromAllLevels} | PlayerLv={det.PlayerLevel}");
        Console.WriteLine($"  LinkedLists ({det.LinkedLists.Count}):");
        foreach (var lk in det.LinkedLists)
        {
            Console.WriteLine($"    - {lk.EditorId} '{lk.DisplayName}' | x{lk.EntryCount} (maxQty={lk.MaxItemCount}) | Lv {lk.LowestLevel} | chance={lk.DropChancePercent?.ToString("0.##") ?? "n/a"}% | isSet={lk.IsFullSet} | note={lk.ChanceNote}");
        }
        Console.WriteLine($"  Cards ({det.Cards.Count}):");
        foreach (var c in det.Cards)
        {
            Console.WriteLine($"    - [{c.Kind}] {c.Name} (EDID={c.EditorId}) | x{c.EntryCount} (maxQty={c.MaxItemCount}) | Lv {c.LowestLevel} | chance={c.DropChancePercent?.ToString("0.##") ?? "n/a"}% (total={c.TotalDropChancePercent?.ToString("0.##") ?? "n/a"}%) | Ench='{c.SetEnchantedSummary}' | missing='{c.MissingSlotsLabel}' | AR={c.ArmorRating:0.#} W={c.Weight:0.#} V={c.Value}");
            foreach (var p in c.SetPieces)
            {
                Console.WriteLine($"        * {p.SlotLabel}: {p.Name} -> {p.ChanceBreakdownText} (variants={p.EnchantedVariants?.Count ?? 0})");
            }
        }
    }
    return 0;
}

if (cmd == "verify-lists")
{
    var plainDir = root.GetProperty("plainSkyrim").GetProperty("gameFolder").GetString()!;
    var mo2Dir = root.GetProperty("mo2").GetProperty("instanceFolder").GetString()!;
    var mo2Profile = root.GetProperty("mo2").GetProperty("profile").GetString()!;

    VerifyCatalog("Plain Skyrim", new PlainSkyrimSource(plainDir), appDataDev, sampleCount: 15);
    Console.WriteLine();
    VerifyCatalog("MO2 Default", new Mo2Source(mo2Dir, mo2Profile), appDataDev, sampleCount: 20);
    return 0;
}

if (cmd == "prove-finder")
{
    var plainDir = root.GetProperty("plainSkyrim").GetProperty("gameFolder").GetString()!;
    var mo2Dir = root.GetProperty("mo2").GetProperty("instanceFolder").GetString()!;
    var mo2Profile = root.GetProperty("mo2").GetProperty("profile").GetString()!;

    RunFinderProof("Plain Skyrim", new PlainSkyrimSource(plainDir), appDataDev);
    Console.WriteLine();
    RunFinderProof("MO2 Default", new Mo2Source(mo2Dir, mo2Profile), appDataDev);
    return 0;
}

if (cmd == "render-bench")
{
    var plainDir = root.GetProperty("plainSkyrim").GetProperty("gameFolder").GetString()!;
    var mo2Dir = root.GetProperty("mo2").GetProperty("instanceFolder").GetString()!;
    var mo2Profile = root.GetProperty("mo2").GetProperty("profile").GetString()!;
    var blenderExe = root.GetProperty("blenderExe").GetString()!;

    var outDir = Path.Combine(repoRoot, "test-output", "step3-renders");
    Directory.CreateDirectory(outDir);

    var plainSource = new PlainSkyrimSource(plainDir);
    var plainVfs = new VirtualFileIndex(plainSource);
    var plainResolver = new ArmorVisualResolver(plainVfs, appDataDev);

    var mo2Logger = new AppLogger();
    var mo2Source = new Mo2Source(mo2Dir, mo2Profile);
    var mo2Vfs = new VirtualFileIndex(mo2Source, mo2Logger);
    var mo2Resolver = new ArmorVisualResolver(mo2Vfs, appDataDev, mo2Logger);

    var csRenderer = new SoftwareArmorRenderer();
    var blRenderer = new BlenderArmorRenderer(blenderExe);

    var skyrim = ModKey.FromNameAndExtension("Skyrim.esm");

    // 1) Full Male Iron Set (Front, Side, Back) in MO2 Default
    var ironCuirass = mo2Resolver.ResolveArmor(new FormKey(skyrim, 0x012E49))!;
    var ironGauntlets = mo2Resolver.ResolveArmor(new FormKey(skyrim, 0x012E46))!;
    var ironBoots = mo2Resolver.ResolveArmor(new FormKey(skyrim, 0x012E4B))!;
    var ironHelmet = mo2Resolver.ResolveArmor(new FormKey(skyrim, 0x012E4D))!;
    var skinParts = mo2Resolver.ResolveMaleHumanSkinAndHead();
    // Iron helmet is open-faced, so keep head+eyes+eyebrows from skinParts (torso/hands/feet covered by iron armor!)
    var headOnly = skinParts
        .Where(p => !p.EditorId.StartsWith("Naked", StringComparison.OrdinalIgnoreCase))
        .ToArray();

    var ironSetParts = ironCuirass.Parts
        .Concat(ironGauntlets.Parts)
        .Concat(ironBoots.Parts)
        .Concat(ironHelmet.Parts)
        .ToArray();

    var setReq = new ArmorRenderRequest("Male Iron Set", RenderMode.FullSet, ironSetParts, headOnly, Width: 768, Height: 1024);
    var setResCs = csRenderer.Render(setReq, mo2Vfs, mo2Logger);
    var setResBl = blRenderer.Render(setReq, mo2Vfs);
    Console.WriteLine($"[Iron Full Set - 3 views] C#: {setResCs.ElapsedMs:F1} ms ({setResCs.RenderedShapeCount} shapes, {setResCs.RenderedTriangleCount} tris) | Blender ({blRenderer.LastDeviceUsed}): {setResBl.ElapsedMs:F1} ms");
    foreach (var kv in setResCs.ViewsJpeg)
    {
        File.WriteAllBytes(Path.Combine(outDir, $"iron-set-cs-{kv.Key}.jpg"), kv.Value);
    }
    foreach (var kv in setResBl.ViewsJpeg)
    {
        File.WriteAllBytes(Path.Combine(outDir, $"iron-set-blender-{kv.Key}.jpg"), kv.Value);
    }

    var ironSetRows = new List<(string Title, string Subtitle, byte[] Left, byte[] Right)>
    {
        ("Male Iron Set — Front", $"C#: {setResCs.ElapsedMs / 3.0:F0} ms/view  |  Blender: {setResBl.ElapsedMs / 3.0:F0} ms/view", setResCs.ViewsJpeg[RenderViewNames.Front], setResBl.ViewsJpeg[RenderViewNames.Front]),
        ("Male Iron Set — Side", "Worn full set resolved automatically from winning meshes, PBR textures, and male skin", setResCs.ViewsJpeg[RenderViewNames.Side], setResBl.ViewsJpeg[RenderViewNames.Side]),
        ("Male Iron Set — Back", "Double-sided cloth skirt with alpha-test cutout", setResCs.ViewsJpeg[RenderViewNames.Back], setResBl.ViewsJpeg[RenderViewNames.Back]),
    };
    File.WriteAllBytes(
        Path.Combine(outDir, "side-by-side-iron-set.png"),
        ImageCodec.CreateSideBySideSheetPng(ironSetRows, "Our C# Renderer", $"Blender 5.2.6 ({blRenderer.LastDeviceUsed})"));

    // 2) The 7 Test Armors (768x768)
    // Pick Snow Prince Helmet & Modded non-PBR Cuirass dynamically by record query (zero hardcoded mod names in code!)
    var snowPrinceKey = mo2Resolver.EnumerateArmors()
        .First(a => a.Name.Contains("Snow Prince", StringComparison.OrdinalIgnoreCase) &&
                    a.Name.Contains("Helmet", StringComparison.OrdinalIgnoreCase) &&
                    !a.Name.Contains("Replica", StringComparison.OrdinalIgnoreCase)).Key;

    var baseFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "Skyrim.esm", "Update.esm", "Dawnguard.esm", "HearthFires.esm", "Dragonborn.esm"
    };
    var classicModdedKey = mo2Resolver.EnumerateArmors()
        .Where(a => !baseFiles.Contains(a.Key.ModKey.FileName) &&
                    !a.Key.ModKey.FileName.String.StartsWith("cc", StringComparison.OrdinalIgnoreCase) &&
                    a.Name.Contains("Cuirass", StringComparison.OrdinalIgnoreCase))
        .Select(a => mo2Resolver.ResolveArmor(a.Key))
        .First(v => v is not null && v.Parts.Count == 1 &&
                    v.Parts[0].Shapes.Any(s => s.ResolvedTextureSlots[0] != null) &&
                    v.Parts[0].Shapes.Where(s => s.ResolvedTextureSlots[0] != null).All(s =>
                        !s.ResolvedTextureSlots[0]!.RelativePath.Contains("\\pbr\\", StringComparison.OrdinalIgnoreCase) &&
                        s.ResolvedTextureSlots[5] == null))!.ArmorKey;

    var specs = new (string Title, string Why, VirtualFileIndex Vfs, ResolvedArmorVisuals Vis)[]
    {
        ("Iron Armor (Vanilla)", "Vanilla, classic materials", plainVfs, plainResolver.ResolveArmor(new FormKey(skyrim, 0x012E49))!),
        ("Modded Classic Cuirass", "Modded mesh & classic diffuse/normal", mo2Vfs, mo2Resolver.ResolveArmor(classicModdedKey)!),
        ("Daedric Cuirass (01396B)", "Modded PBR, many shapes, glow runes, dark metal", mo2Vfs, mo2Resolver.ResolveArmor(new FormKey(skyrim, 0x01396B))!),
        ("Iron Cuirass (012E49)", "PBR, embedded body skin & physics shapes filtered", mo2Vfs, mo2Resolver.ResolveArmor(new FormKey(skyrim, 0x012E49))!),
        ("Snow Prince's Helmet", "Mesh & textures inside mod BSAs", mo2Vfs, mo2Resolver.ResolveArmor(snowPrinceKey)!),
        ("The Rift Guard (021507)", "Shared mesh, Riften texture set", mo2Vfs, mo2Resolver.ResolveArmor(new FormKey(skyrim, 0x021507))!),
        ("Whiterun Guard (02150D)", "Shared mesh, Whiterun texture set", mo2Vfs, mo2Resolver.ResolveArmor(new FormKey(skyrim, 0x02150D))!),
    };

    var sheetRows = new List<(string Title, string Subtitle, byte[] Left, byte[] Right)>();
    var csResults = new List<ArmorRenderResult>();

    // Warm up JIT once
    _ = csRenderer.Render(new ArmorRenderRequest("warmup", RenderMode.SinglePiece, specs[0].Vis.Parts), specs[0].Vfs);

    for (var i = 0; i < specs.Length; i++)
    {
        var sp = specs[i];
        var req = new ArmorRenderRequest(sp.Title, RenderMode.SinglePiece, sp.Vis.Parts, Width: 768, Height: 768);
        var resCs = csRenderer.Render(req, sp.Vfs, mo2Logger);
        var resBl = blRenderer.Render(req, sp.Vfs);
        csResults.Add(resCs);

        var csJpg = resCs.ViewsJpeg[RenderViewNames.Single];
        var blJpg = resBl.ViewsJpeg[RenderViewNames.Single];
        File.WriteAllBytes(Path.Combine(outDir, $"{i + 1:D2}-cs.jpg"), csJpg);
        File.WriteAllBytes(Path.Combine(outDir, $"{i + 1:D2}-blender.jpg"), blJpg);

        Console.WriteLine($"  #{i + 1} {sp.Title} ({sp.Vis.ArmorKey}): C#={resCs.ElapsedMs:F1}ms (key={resCs.CacheKey}, skipped={resCs.SkippedShapes.Count}) | Blender={resBl.ElapsedMs:F1}ms");
        foreach (var sk in resCs.SkippedShapes)
        {
            Console.WriteLine($"      Skipped '{sk.ShapeName}' -> {sk.Rule}");
        }

        sheetRows.Add((
            $"{sp.Title} [{sp.Vis.DisplayName}]",
            $"{sp.Why}  |  C#: {resCs.ElapsedMs:F0} ms   Blender ({blRenderer.LastDeviceUsed}): {resBl.ElapsedMs:F0} ms",
            csJpg,
            blJpg));
    }

    // Verify #6 and #7 differ in cache key and pixels
    var key6 = csResults[5].CacheKey;
    var key7 = csResults[6].CacheKey;
    var px6 = ImageCodec.DecodeImageToRgba(csResults[5].ViewsJpeg[RenderViewNames.Single], out _, out _);
    var px7 = ImageCodec.DecodeImageToRgba(csResults[6].ViewsJpeg[RenderViewNames.Single], out _, out _);
    var diffPixels = 0;
    for (var p = 0; p < px6.Length; p += 4)
    {
        if (Math.Abs(px6[p] - px7[p]) + Math.Abs(px6[p + 1] - px7[p + 1]) + Math.Abs(px6[p + 2] - px7[p + 2]) > 12)
        {
            diffPixels++;
        }
    }
    Console.WriteLine($"Guard #6 vs #7 check: key6={key6}, key7={key7}, keysDiffer={key6 != key7}, differingPixels={diffPixels}");

    // Also measure 1 forced-CPU Blender render for the plan's GPU vs CPU timing report
    var blCpu = new BlenderArmorRenderer(blenderExe, forceCpu: true);
    var cpuRes = blCpu.Render(new ArmorRenderRequest("CPU Probe", RenderMode.SinglePiece, specs[3].Vis.Parts), specs[3].Vfs);
    Console.WriteLine($"Blender forced-CPU single armor: {cpuRes.ElapsedMs:F1} ms | Peak combined App+Blender RAM: {Math.Max(blRenderer.PeakCombinedWorkingSetBytes, blCpu.PeakCombinedWorkingSetBytes) / (1024 * 1024)} MB");
    GC.Collect();
    GC.WaitForPendingFinalizers();
    GC.Collect();
    Console.WriteLine($"C# App WorkingSet after GC: {Process.GetCurrentProcess().WorkingSet64 / (1024 * 1024)} MB");

    var sheetPng = ImageCodec.CreateSideBySideSheetPng(sheetRows, "Our C# Renderer", $"Blender 5.2.6 ({blRenderer.LastDeviceUsed})");
    var sheetPath = Path.Combine(outDir, "side-by-side-7-armors.png");
    File.WriteAllBytes(sheetPath, sheetPng);
    Console.WriteLine($"Saved side-by-side comparison sheet: {sheetPath}");
    return 0;
}

if (cmd == "scan-test-armors")
{
    var mo2Dir = root.GetProperty("mo2").GetProperty("instanceFolder").GetString()!;
    var mo2Profile = root.GetProperty("mo2").GetProperty("profile").GetString()!;
    var source = new Mo2Source(mo2Dir, mo2Profile);
    var vfs = new VirtualFileIndex(source);
    var resolver = new ArmorVisualResolver(vfs, appDataDev);
    var skyrim = ModKey.FromNameAndExtension("Skyrim.esm");

    Console.WriteLine("--- Checking Daedric (01396B), Rift Guard (021507), Whiterun Guard (02150D) ---");
    foreach (var id in new uint[] { 0x01396B, 0x021507, 0x02150D })
    {
        PrintVisuals(resolver.ResolveArmor(new FormKey(skyrim, id)));
    }

    Console.WriteLine("--- Searching Snow Prince helmet ---");
    foreach (var a in resolver.EnumerateArmors()
        .Where(x => (x.Name.Contains("Snow Prince", StringComparison.OrdinalIgnoreCase) ||
                     x.EditorId.Contains("SnowPrince", StringComparison.OrdinalIgnoreCase)) &&
                    (x.Name.Contains("Helm", StringComparison.OrdinalIgnoreCase) ||
                     x.Name.Contains("Crown", StringComparison.OrdinalIgnoreCase) ||
                     x.EditorId.Contains("Helm", StringComparison.OrdinalIgnoreCase))))
    {
        var vis = resolver.ResolveArmor(a.Key);
        if (vis is not null && vis.Parts.Count > 0)
        {
            PrintVisuals(vis);
        }
    }

    Console.WriteLine("--- Scanning for a modded classic (non-PBR, non-vanilla) cuirass ---");
    var baseMods = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "Skyrim.esm", "Update.esm", "Dawnguard.esm", "HearthFires.esm", "Dragonborn.esm"
    };
    var foundClassic = 0;
    foreach (var a in resolver.EnumerateArmors())
    {
        if (baseMods.Contains(a.Key.ModKey.FileName) ||
            a.Key.ModKey.FileName.String.StartsWith("cc", StringComparison.OrdinalIgnoreCase))
        {
            continue;
        }
        if (!a.Name.Contains("Cuirass", StringComparison.OrdinalIgnoreCase) &&
            !a.Name.Contains("Armor", StringComparison.OrdinalIgnoreCase))
        {
            continue;
        }

        var vis = resolver.ResolveArmor(a.Key);
        if (vis is null || vis.Parts.Count == 0) continue;
        var allClassic = vis.Parts.All(p =>
            !p.WinningMesh.RelativePath.StartsWith("meshes\\armor\\iron", StringComparison.OrdinalIgnoreCase) &&
            p.Shapes.Where(s => s.ResolvedTextureSlots[0] != null).All(s =>
                !s.ResolvedTextureSlots[0]!.RelativePath.Contains("\\pbr\\", StringComparison.OrdinalIgnoreCase) &&
                s.ResolvedTextureSlots[5] == null));
        var hasShaded = vis.Parts.Any(p => p.Shapes.Any(s => s.ResolvedTextureSlots[0] != null));
        if (allClassic && hasShaded)
        {
            PrintVisuals(vis);
            if (++foundClassic >= 4) break;
        }
    }
    return 0;
}

static void PrintVisuals(ResolvedArmorVisuals? vis)
{
    if (vis is null) { Console.WriteLine("NULL"); return; }
    Console.WriteLine($"ARMOR {vis.ArmorKey} '{vis.DisplayName}' (EDID={vis.EditorId}, Winner={vis.WinningPlugin})");
    foreach (var p in vis.Parts)
    {
        Console.WriteLine($"  Part {p.EditorId}: {p.WinningMesh.RelativePath} -> [{p.WinningMesh.OriginKind}] {p.WinningMesh.ProviderName} ({p.WinningMesh.ArchiveFileName ?? "loose"})");
        foreach (var s in p.Shapes)
        {
            Console.WriteLine($"    Shape '{s.ShapeName}' type={s.ShaderType} sf1=0x{s.ShaderFlags1:X8} sf2=0x{s.ShaderFlags2:X8}");
            for (var i = 0; i < s.ResolvedTextureSlots.Count; i++)
            {
                if (s.ResolvedTextureSlots[i] is { } t)
                    Console.WriteLine($"      [{i}] {t.RelativePath} -> [{t.OriginKind}] {t.ProviderName} ({t.ArchiveFileName ?? "loose"})");
                else if (!string.IsNullOrWhiteSpace(s.RawTextureSlots[i]))
                    Console.WriteLine($"      [{i}] {s.RawTextureSlots[i]} -> MISSING");
            }
        }
    }
}

Console.Error.WriteLine($"Unknown command: {cmd}");
return 1;

static void VerifyCatalog(string label, IGameSource source, string appDataDev, int sampleCount)
{
    var logger = new AppLogger();
    var vfs = new VirtualFileIndex(source, logger);
    var cat = new SkyrimRecordCatalog(vfs, appDataDev, logger);
    var st = cat.Stats;

    Console.WriteLine($"=== Verify Lists: {label} ({source.DisplayName}) ===");
    Console.WriteLine($"Load time: {st.LoadTimeMs:F0} ms | WorkingSet: {Process.GetCurrentProcess().WorkingSet64 / (1024 * 1024)} MB");
    Console.WriteLine($"Total LVLIs: {st.TotalLeveledLists} | Armor LVLIs: {st.ArmorLeveledLists}");
    Console.WriteLine($"Base-game LVLIs: {st.BaseGameTotalLeveledLists} | Base-game Armor LVLIs: {st.BaseGameArmorLeveledLists}");
    Console.WriteLine($"Total Armors: {st.TotalArmors} | Unique visual looks: {st.UniqueVisualLooks} | Skipped plugins: {st.SkippedPlugins}");

    var rng = new Random(20261226);
    var allArmorLvlis = cat.EnumerateAllArmorRawLvlis().ToList();
    var samples = allArmorLvlis.OrderBy(_ => rng.Next()).Take(sampleCount).ToList();

    // Cache independent binary reader results per winning plugin file
    var pluginPaths = source.Plugins.ToDictionary(p => p.FileName, p => p.FullPath, StringComparer.OrdinalIgnoreCase);
    var binCache = new Dictionary<string, Dictionary<FormKey, IndependentLvliBinaryReader.BinaryLvliRecord>>(StringComparer.OrdinalIgnoreCase);

    var matches = 0;
    var mismatches = 0;
    foreach (var snap in samples)
    {
        if (!binCache.TryGetValue(snap.WinningPlugin, out var binMap))
        {
            binMap = IndependentLvliBinaryReader.ReadPluginLvlis(pluginPaths[snap.WinningPlugin], snap.WinningPlugin);
            binCache[snap.WinningPlugin] = binMap;
        }

        if (!binMap.TryGetValue(snap.FormKey, out var bin))
        {
            Console.WriteLine($"  MISMATCH {snap.FormKey} ({snap.EditorId}): missing in binary reader for {snap.WinningPlugin}");
            mismatches++;
            continue;
        }

        var flagsOk = (byte)snap.Flags == bin.Flags;
        var countOk = snap.Entries.Count == bin.Entries.Count;
        var entriesOk = countOk;
        if (countOk)
        {
            for (var i = 0; i < snap.Entries.Count; i++)
            {
                if (snap.Entries[i].Level != bin.Entries[i].Level ||
                    snap.Entries[i].Count != bin.Entries[i].Count ||
                    snap.Entries[i].ReferenceKey != bin.Entries[i].ReferenceKey)
                {
                    entriesOk = false;
                    break;
                }
            }
        }

        if (flagsOk && entriesOk)
        {
            matches++;
            Console.WriteLine($"  OK {snap.FormKey} '{snap.EditorId}' | Winner={snap.WinningPlugin} | Entries={snap.Entries.Count} | Flags=0x{bin.Flags:X2}");
        }
        else
        {
            mismatches++;
            Console.WriteLine($"  MISMATCH {snap.FormKey} '{snap.EditorId}' | Winner={snap.WinningPlugin} | flagsOk={flagsOk} (mut={snap.Flags}, bin=0x{bin.Flags:X2}) | countOk={countOk} (mut={snap.Entries.Count}, bin={bin.Entries.Count})");
        }
    }

    Console.WriteLine($"Independent binary cross-check: {matches}/{samples.Count} exact matches, {mismatches} mismatches.");
    var fullSets = cat.ArmorLists.Count(l => l.IsFullSetList);
    Console.WriteLine($"Full-set UseAll lists detected: {fullSets}");
    foreach (var fs in cat.ArmorLists.Where(l => l.IsFullSetList).Take(5))
    {
        var det = cat.BuildListDetail(fs.FormKeyString);
        var sc = det?.Cards.FirstOrDefault(c => c.Kind == CardKind.FullSet);
        Console.WriteLine($"  Sample Set: {fs.FormKeyString} '{fs.EditorId}' ({fs.WinningPlugin}) -> {sc?.SetPieces.Count ?? 0} worn pieces, missing=[{string.Join(",", sc?.MissingBodyFallbackSlots ?? [])}]");
    }
}

static void RunFinderProof(string label, IGameSource source, string appDataDev)
{
    var sw = Stopwatch.StartNew();
    var logger = new AppLogger();
    var vfs = new VirtualFileIndex(source, logger);
    var vfsMs = sw.ElapsedMilliseconds;

    Console.WriteLine($"=== {label}: {source.DisplayName} ===");
    Console.WriteLine($"Language: {source.Language} | DataRoots: {source.DataRoots.Count} | Active Plugins: {source.Plugins.Count} | Active BSAs: {source.Archives.Count} | Indexed BSA files: {vfs.IndexedBsaFileCount} ({vfsMs} ms)");

    var resolver = new ArmorVisualResolver(vfs, appDataDev, logger);
    Console.WriteLine($"Plugins scanned in {sw.ElapsedMilliseconds - vfsMs} ms | Armors: {resolver.LoadedArmorCount} | ARMAs: {resolver.LoadedArmorAddonCount} | TXSTs: {resolver.LoadedTextureSetCount} | Skipped plugins: {logger.SkippedPlugins.Count}");
    Console.WriteLine($"Process WorkingSet: {Process.GetCurrentProcess().WorkingSet64 / (1024 * 1024)} MB");

    var skyrim = ModKey.FromNameAndExtension("Skyrim.esm");
    var ironSet = new (string Label, FormKey Key)[]
    {
        ("Iron Cuirass", new FormKey(skyrim, 0x012E49)),
        ("Iron Gauntlets", new FormKey(skyrim, 0x012E46)),
        ("Iron Boots", new FormKey(skyrim, 0x012E4B)),
        ("Iron Helmet", new FormKey(skyrim, 0x012E4D)),
    };

    foreach (var (pieceLabel, key) in ironSet)
    {
        var vis = resolver.ResolveArmor(key);
        if (vis is null)
        {
            Console.WriteLine($"  [{pieceLabel}] NOT FOUND");
            continue;
        }

        Console.WriteLine($"  [{pieceLabel}] {vis.DisplayName} (record winner: {vis.WinningPlugin})");
        foreach (var part in vis.Parts)
        {
            Console.WriteLine($"    Mesh: {part.WinningMesh.RelativePath} -> [{part.WinningMesh.OriginKind}] {part.WinningMesh.ProviderName} ({part.WinningMesh.ArchiveFileName ?? "loose"})");
            foreach (var sh in part.Shapes)
            {
                Console.WriteLine($"      Shape '{sh.ShapeName}' (hasShader={sh.ShaderFlags1 != 0 || sh.ResolvedTextureSlots.Any(t => t != null)}, shaderType={sh.ShaderType}):");
                for (var s = 0; s < sh.ResolvedTextureSlots.Count; s++)
                {
                    var tex = sh.ResolvedTextureSlots[s];
                    if (tex is not null)
                    {
                        Console.WriteLine($"        Slot[{s}]: {tex.RelativePath} -> [{tex.OriginKind}] {tex.ProviderName} ({tex.ArchiveFileName ?? "loose"})");
                    }
                    else if (!string.IsNullOrWhiteSpace(sh.RawTextureSlots[s]))
                    {
                        Console.WriteLine($"        Slot[{s}]: {sh.RawTextureSlots[s]} -> MISSING");
                    }
                }
            }
        }
    }

    Console.WriteLine("  [Male Human Skin & Head]");
    foreach (var part in resolver.ResolveMaleHumanSkinAndHead())
    {
        Console.WriteLine($"    {part.EditorId}: {part.WinningMesh.RelativePath} -> [{part.WinningMesh.OriginKind}] {part.WinningMesh.ProviderName} ({part.WinningMesh.ArchiveFileName ?? "loose"})");
        foreach (var sh in part.Shapes)
        {
            var slot0 = sh.ResolvedTextureSlots.Count > 0 ? sh.ResolvedTextureSlots[0] : null;
            if (slot0 is not null)
            {
                Console.WriteLine($"      Shape '{sh.ShapeName}' Tex[0]: {slot0.RelativePath} -> [{slot0.OriginKind}] {slot0.ProviderName}");
            }
        }
    }
}

static string FindRepoRoot()
{
    var dir = new DirectoryInfo(AppContext.BaseDirectory);
    while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "DragonbornsLedger.slnx")))
    {
        dir = dir.Parent;
    }
    return dir?.FullName ?? Directory.GetCurrentDirectory();
}
