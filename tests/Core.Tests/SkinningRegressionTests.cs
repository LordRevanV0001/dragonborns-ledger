using System.Numerics;
using System.Text.Json;
using DragonbornsLedger.Core.Diagnostics;
using DragonbornsLedger.Core.Records;
using DragonbornsLedger.Core.Sources;
using DragonbornsLedger.Core.Vfs;
using DragonbornsLedger.Render;

namespace DragonbornsLedger.Tests;

public sealed class SkinningRegressionTests
{
    [Fact]
    public void BoneSkinningMatrix_TransformsUsingBoneWorldNotShapeTranslation()
    {
        // Verify row-vector skinning composition: (v * skinToBone) * boneWorld preserves local offset without shape translation.
        var skinToBone = Matrix4x4.CreateTranslation(0f, 0f, -75f);
        var boneWorld = Matrix4x4.CreateTranslation(0f, 0f, 75f);
        var combined = skinToBone * boneWorld;

        var hipVertex = new Vector3(2f, -3f, 76f);
        var skinned = Vector3.Transform(hipVertex, combined);

        Assert.Equal(hipVertex.X, skinned.X, 3);
        Assert.Equal(hipVertex.Y, skinned.Y, 3);
        Assert.Equal(hipVertex.Z, skinned.Z, 3);
    }

    [Fact]
    public void Tunic4BagsShape_StaysAtWaistAndDoesNotFloat()
    {
        var repoRoot = FindRepoRoot();
        var localCfg = Path.Combine(repoRoot, ".local", "sources.json");
        if (!File.Exists(localCfg))
        {
            return; // Skip gracefully when local MO2 test data is not present (e.g. CI).
        }

        using var doc = JsonDocument.Parse(File.ReadAllText(localCfg));
        if (!doc.RootElement.TryGetProperty("mo2", out var mo2))
        {
            return;
        }

        var mo2Dir = mo2.GetProperty("instanceFolder").GetString();
        var mo2Profile = mo2.GetProperty("profile").GetString();
        if (string.IsNullOrWhiteSpace(mo2Dir) || !Directory.Exists(mo2Dir))
        {
            return;
        }

        var appDataDev = Path.Combine(Path.GetTempPath(), "llv_skin_test_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(appDataDev);
        try
        {
            var source = new Mo2Source(mo2Dir, mo2Profile);
            var vfs = new VirtualFileIndex(source);
            var catalog = new SkyrimRecordCatalog(vfs, appDataDev);

            var merchant = catalog.FindListByEditorId("0CCE_MerchantItemList");
            Assert.NotNull(merchant);

            var detail = catalog.BuildListDetail(merchant!.FormKeyString);
            Assert.NotNull(detail);

            var tunic4 = detail!.Cards.FirstOrDefault(c =>
                c.EditorId.Contains("Tunic4", StringComparison.OrdinalIgnoreCase));
            Assert.NotNull(tunic4);

            var (parts, _, isShield) = catalog.ResolveCardGeometry(tunic4!);
            Assert.NotEmpty(parts);

            var req = new ArmorRenderRequest(tunic4!.Name, RenderMode.SinglePiece, parts, IsShield: isShield);
            var shapes = NifSceneExtractor.ExtractScene(req, vfs, new AppLogger(), new List<SkippedShapeEntry>());
            var bags = shapes.FirstOrDefault(s => s.ShapeName.Equals("Bags", StringComparison.OrdinalIgnoreCase));
            Assert.NotNull(bags);

            var minZ = bags!.Positions.Min(p => p.Z);
            var maxZ = bags.Positions.Max(p => p.Z);
            // At the waist, Bags sits around Z=[71, 82]. Before the skinning fix it floated at Z=[143, 155].
            Assert.InRange(minZ, 60f, 95f);
            Assert.InRange(maxZ, 65f, 105f);
        }
        finally
        {
            try { Directory.Delete(appDataDev, recursive: true); } catch { }
        }
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "DragonbornsLedger.slnx")))
        {
            dir = dir.Parent;
        }
        return dir?.FullName ?? throw new DirectoryNotFoundException("Could not locate repo root.");
    }
}
