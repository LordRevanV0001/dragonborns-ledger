using DragonbornsLedger.Core.Diagnostics;
using DragonbornsLedger.Core.Records;
using DragonbornsLedger.Core.Sources;
using DragonbornsLedger.Core.Vfs;
using DragonbornsLedger.Render;

namespace DragonbornsLedger.Cli;

internal static class PbrAudit
{
    public static int Run(string mo2Dir, string mo2Profile, string appDataDev, IReadOnlyList<string> listEditorIds)
    {
        var source = new Mo2Source(mo2Dir, mo2Profile);
        var vfs = new VirtualFileIndex(source);
        var cat = new SkyrimRecordCatalog(vfs, appDataDev);

        // Match by relative texture subpath under textures\pbr\ (without trailing _rmaos.dds)
        // so unrelated mods sharing generic basenames like "armor" or "boots" do not produce false positives.
        var pbrRmaosBySubpath = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in source.DataRoots)
        {
            var pbrDir = Path.Combine(root.FullPath, "textures", "pbr");
            if (!Directory.Exists(pbrDir)) continue;
            foreach (var file in Directory.EnumerateFiles(pbrDir, "*_rmaos.dds", SearchOption.AllDirectories))
            {
                var relFromPbr = Path.GetRelativePath(pbrDir, file).Replace('/', '\\');
                if (relFromPbr.Length <= 10) continue;
                var key = relFromPbr[..^10];
                if (!pbrRmaosBySubpath.TryGetValue(key, out var list))
                {
                    list = new List<string>();
                    pbrRmaosBySubpath[key] = list;
                }
                list.Add($"{root.Name}: {Path.GetRelativePath(root.FullPath, file)}");
            }
        }
        Console.WriteLine($"Indexed {pbrRmaosBySubpath.Count} unique loose PBR _rmaos.dds subpaths across DataRoots.");

        var log = new AppLogger();
        var totalPbr = 0;
        var totalClassic = 0;
        var classicWithPbrAlt = new List<string>();

        foreach (var edid in listEditorIds)
        {
            var sum = cat.FindListByEditorId(edid);
            if (sum is null)
            {
                Console.WriteLine($"NOT FOUND: {edid}");
                continue;
            }

            var det = cat.BuildListDetail(sum.FormKeyString)!;
            Console.WriteLine($"\n=== PBR Audit: {edid} ({det.Cards.Count} sets/cards) ===");
            foreach (var card in det.Cards)
            {
                var (parts, _, _) = cat.ResolveCardGeometry(card);
                var req = new ArmorRenderRequest(card.Name, RenderMode.FullSet, parts);
                var shapes = NifSceneExtractor.ExtractScene(req, vfs, log, new List<SkippedShapeEntry>());
                var armorShapes = shapes.Where(sh => sh.MaterialKind is ShapeMaterialKind.Pbr or ShapeMaterialKind.Classic).ToList();
                var pbrCount = armorShapes.Count(sh => sh.MaterialKind == ShapeMaterialKind.Pbr);
                var clsShapes = armorShapes.Where(sh => sh.MaterialKind == ShapeMaterialKind.Classic).ToList();
                totalPbr += pbrCount;
                totalClassic += clsShapes.Count;

                foreach (var cs in clsShapes)
                {
                    var normDiff = cs.DiffuseAsset.RelativePath.Replace('/', '\\');
                    if (normDiff.StartsWith(@"textures\", StringComparison.OrdinalIgnoreCase))
                        normDiff = normDiff[9..];
                    if (normDiff.EndsWith(".dds", StringComparison.OrdinalIgnoreCase))
                        normDiff = normDiff[..^4];

                    if (pbrRmaosBySubpath.TryGetValue(normDiff, out var matches))
                    {
                        var line = $"  Set '{card.Name}' | shape='{cs.ShapeName}' | mesh='{cs.MeshPath}' | diff='{cs.DiffuseAsset.RelativePath}' ({cs.DiffuseAsset.ProviderName}) | PBR_EXISTS ({string.Join(" | ", matches.Take(2))})";
                        Console.WriteLine(line);
                        classicWithPbrAlt.Add(line);
                    }
                }
            }
        }

        Console.WriteLine($"\nSummary: PBR shapes={totalPbr}, Classic shapes={totalClassic}, Classic-with-matching-PBR-subpath={classicWithPbrAlt.Count}");
        return 0;
    }
}
