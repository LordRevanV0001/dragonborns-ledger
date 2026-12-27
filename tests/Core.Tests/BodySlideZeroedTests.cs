using DragonbornsLedger.Core.Sources;
using DragonbornsLedger.Core.Vfs;

namespace DragonbornsLedger.Tests;

public sealed class BodySlideZeroedTests : IDisposable
{
    private readonly string _tempRoot;

    public BodySlideZeroedTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"llv_bs_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_tempRoot)) Directory.Delete(_tempRoot, true); } catch { }
    }

    [Fact]
    public void ResolveZeroedMesh_PrefersShapeDataThenOriginalModThenOutputFallback()
    {
        var mo2Dir = Path.Combine(_tempRoot, "MO2");
        var gameDir = Path.Combine(_tempRoot, "Game");
        var dataDir = Path.Combine(gameDir, "Data");
        var modsDir = Path.Combine(mo2Dir, "mods");
        var profDir = Path.Combine(mo2Dir, "profiles", "Default");
        Directory.CreateDirectory(dataDir);
        Directory.CreateDirectory(profDir);

        var outModName = "TestBodySlide_Output";
        var modOrig = Path.Combine(modsDir, "ArmorMod");
        var modOut = Path.Combine(modsDir, outModName);
        Directory.CreateDirectory(Path.Combine(modOrig, "meshes", "armor", "setA"));
        Directory.CreateDirectory(Path.Combine(modOrig, "meshes", "armor", "setB"));
        Directory.CreateDirectory(Path.Combine(modOrig, "CalienteTools", "BodySlide", "SliderSets"));
        Directory.CreateDirectory(Path.Combine(modOrig, "CalienteTools", "BodySlide", "ShapeData", "SetA"));
        Directory.CreateDirectory(Path.Combine(modOut, "meshes", "armor", "setA"));
        Directory.CreateDirectory(Path.Combine(modOut, "meshes", "armor", "setB"));
        Directory.CreateDirectory(Path.Combine(modOut, "meshes", "armor", "setC"));

        // SetA: has ShapeData zeroed mesh + .osp (GenWeights=true) + built output
        File.WriteAllBytes(Path.Combine(modOrig, "CalienteTools", "BodySlide", "ShapeData", "SetA", "cuirass_zeroed.nif"), [1, 2, 3]);
        File.WriteAllBytes(Path.Combine(modOrig, "meshes", "armor", "setA", "cuirass_1.nif"), [4, 5]);
        File.WriteAllBytes(Path.Combine(modOut, "meshes", "armor", "setA", "cuirass_1.nif"), [9, 9]);
        File.WriteAllText(Path.Combine(modOrig, "CalienteTools", "BodySlide", "SliderSets", "SetA.osp"), """
            <SliderSetInfo version="1">
              <SliderSet name="SetA Cuirass">
                <DataFolder>SetA</DataFolder>
                <SourceFile>cuirass_zeroed.nif</SourceFile>
                <OutputPath>meshes\armor\setA</OutputPath>
                <OutputFile GenWeights="true">cuirass</OutputFile>
              </SliderSet>
              <SliderSet name="SetA Single">
                <DataFolder>SetA</DataFolder>
                <SourceFile>cuirass_zeroed.nif</SourceFile>
                <OutputPath>meshes\armor\setA</OutputPath>
                <OutputFile GenWeights="false">single</OutputFile>
              </SliderSet>
            </SliderSetInfo>
            """);

        // SetB: original mod mesh + built output, NO ShapeData
        File.WriteAllBytes(Path.Combine(modOrig, "meshes", "armor", "setB", "boots_1.nif"), [6, 7]);
        File.WriteAllBytes(Path.Combine(modOut, "meshes", "armor", "setB", "boots_1.nif"), [9, 9]);

        // SetC: ONLY exists in built output folder
        File.WriteAllBytes(Path.Combine(modOut, "meshes", "armor", "setC", "helm_1.nif"), [8, 8]);

        File.WriteAllText(Path.Combine(gameDir, "SkyrimSE.exe"), "");
        File.WriteAllText(Path.Combine(mo2Dir, "ModOrganizer.ini"),
            $"[General]\ngamePath=@ByteArray({gameDir.Replace("\\", "\\\\")})\nselected_profile=@ByteArray(Default)\n");
        File.WriteAllLines(Path.Combine(profDir, "modlist.txt"), [$"+{outModName}", "+ArmorMod"]);
        File.WriteAllLines(Path.Combine(profDir, "plugins.txt"), []);

        var vfs = new VirtualFileIndex(new Mo2Source(mo2Dir, "Default"));

        // 1) SetA GenWeights=true -> ShapeData zeroed mesh
        var resA = vfs.ResolveZeroedMesh(@"meshes\armor\setA\cuirass_1.nif", out var kindA);
        Assert.NotNull(resA);
        Assert.Equal(ZeroedMeshResolutionKind.ShapeData, kindA);
        Assert.EndsWith("cuirass_zeroed.nif", resA!.PhysicalPath, StringComparison.OrdinalIgnoreCase);

        // 1b) SetA GenWeights=false -> ShapeData zeroed mesh
        var resASingle = vfs.ResolveZeroedMesh(@"meshes\armor\setA\single.nif", out var kindASingle);
        Assert.NotNull(resASingle);
        Assert.Equal(ZeroedMeshResolutionKind.ShapeData, kindASingle);

        // 2) SetB -> skips built output folder, uses ArmorMod original mesh
        var resB = vfs.ResolveZeroedMesh(@"meshes\armor\setB\boots_1.nif", out var kindB);
        Assert.NotNull(resB);
        Assert.Equal(ZeroedMeshResolutionKind.OriginalModMesh, kindB);
        Assert.Equal("ArmorMod", resB!.ProviderName);

        // 3) SetC -> falls back to built output when nothing else exists
        var resC = vfs.ResolveZeroedMesh(@"meshes\armor\setC\helm_1.nif", out var kindC);
        Assert.NotNull(resC);
        Assert.Equal(ZeroedMeshResolutionKind.BuiltMeshFallback, kindC);
        Assert.Equal(outModName, resC!.ProviderName);
    }
}
