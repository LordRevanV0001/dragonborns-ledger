using DragonbornsLedger.Core.Records;
using DragonbornsLedger.Core.Sources;
using DragonbornsLedger.Core.Storage;
using DragonbornsLedger.Core.Vfs;

namespace DragonbornsLedger.Core.Tests;

public sealed class SecurityFixesTests : IDisposable
{
    private readonly string _tempRoot;

    public SecurityFixesTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "dl-sec-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempRoot, recursive: true); } catch { }
    }

    [Theory]
    [InlineData(@"\\server\share\x.nif")]
    [InlineData(@"//server/share/x.nif")]
    [InlineData(@"data\\\server\share\x.nif")]
    [InlineData(@"data\..\..\secret.nif")]
    [InlineData(@"meshes\..\..\secret.nif")]
    [InlineData(@"\\?\C:\Windows\win.ini")]
    [InlineData(@"\\.\pipe\test")]
    [InlineData(@"C:\Windows\win.ini")]
    [InlineData(@"meshes\foo:bar.nif")]
    [InlineData(@"meshes\.\iron.nif")]
    [InlineData("meshes\\bad\0file.nif")]
    public void TryNormalizeSafeRelativePath_RejectsEscapingAndNetworkPaths(string badPath)
    {
        Assert.False(VirtualFileIndex.TryNormalizeSafeRelativePath(badPath, out var norm));
        Assert.Equal(string.Empty, norm);
    }

    [Theory]
    [InlineData(@"meshes\armor\iron\cuirass_1.nif", @"meshes\armor\iron\cuirass_1.nif")]
    [InlineData(@"Data\Meshes/Armor/Iron/Helmet.nif", @"meshes\armor\iron\helmet.nif")]
    [InlineData(@"\textures\armor\steel\a.dds", @"textures\armor\steel\a.dds")]
    public void TryNormalizeSafeRelativePath_AcceptsValidRelativePaths(string raw, string expected)
    {
        Assert.True(VirtualFileIndex.TryNormalizeSafeRelativePath(raw, out var norm));
        Assert.Equal(expected, norm);
    }

    [Fact]
    public void VirtualFileIndex_And_BodySlideProjectIndex_BlockEscapingPaths()
    {
        var outsideFile = Path.Combine(_tempRoot, "outside.nif");
        File.WriteAllText(outsideFile, "secret");

        var gameDir = Path.Combine(_tempRoot, "Game");
        var dataDir = Path.Combine(gameDir, "Data");
        var sliderDir = Path.Combine(dataDir, "CalienteTools", "BodySlide", "SliderSets");
        var shapeDataDir = Path.Combine(dataDir, "CalienteTools", "BodySlide", "ShapeData");
        Directory.CreateDirectory(sliderDir);
        Directory.CreateDirectory(shapeDataDir);
        File.WriteAllText(Path.Combine(gameDir, "SkyrimSE.exe"), "");

        // Write malicious .osp entries pointing to a UNC share and parent directory traversal.
        var ospPath = Path.Combine(sliderDir, "malicious.osp");
        File.WriteAllText(ospPath, """
            <SliderSetInfo version="1">
              <SliderSet name="UncEscape">
                <DataFolder>\\127.0.0.1\nonexistent_share</DataFolder>
                <SourceFile>bad.nif</SourceFile>
                <OutputPath>meshes\armor\test</OutputPath>
                <OutputFile GenWeights="false">bad</OutputFile>
              </SliderSet>
              <SliderSet name="TraversalEscape">
                <DataFolder>..</DataFolder>
                <SourceFile>..\..\..\outside.nif</SourceFile>
                <OutputPath>meshes\armor\test</OutputPath>
                <OutputFile GenWeights="false">trav</OutputFile>
              </SliderSet>
            </SliderSetInfo>
            """);

        var vfs = new VirtualFileIndex(new PlainSkyrimSource(gameDir));
        Assert.Null(vfs.Resolve(@"..\..\outside.nif"));
        Assert.Null(vfs.Resolve(@"data\\\127.0.0.1\share\x.nif"));
        Assert.Null(vfs.Resolve(@"\\127.0.0.1\share\x.nif"));
        Assert.Null(vfs.Resolve(outsideFile));

        var bs = new BodySlideProjectIndex([new DataRoot("Data", dataDir, IsBaseData: true)]);
        Assert.Equal(0, bs.MappedOutputCount);
    }

    [Theory]
    [InlineData("=SUM(A1:A2)", "'=SUM(A1:A2)")]
    [InlineData("+1+2", "'+1+2")]
    [InlineData("-CMD|' /C calc'!A0", "'-CMD|' /C calc'!A0")]
    [InlineData("@HYPERLINK(\"http://x\")", "\"'@HYPERLINK(\"\"http://x\"\")\"")]
    [InlineData("\tTabStart", "'\tTabStart")]
    [InlineData("\rCrStart", "\"'\rCrStart\"")]
    [InlineData("-12.5", "-12.5")]
    [InlineData("42", "42")]
    [InlineData("'Tis a shield", "'Tis a shield")]
    public void CsvEscape_PrefixesFormulasOnlyAndLeavesRealNumbersAlone(string input, string expected)
    {
        Assert.Equal(expected, BulkUserTextService.EscapeCsv(input));
    }

    [Fact]
    public void BulkCsv_FormulaRoundTripPreservesExactTextAndLeavesNormalApostrophe()
    {
        var db = new AppDatabase(Path.Combine(_tempRoot, "Db"));
        var bulk = new BulkUserTextService(db);

        var list = new LeveledListSummary(
            "00012345:Skyrim.esm", "TestList", "Skyrim.esm", "Skyrim.esm", null,
            "Test List", "", true, false, false, 1, 0, []);

        db.SaveUserEdit(list.FormKeyString, "=Bandit +1", "@note - check");
        var csvPath = Path.Combine(_tempRoot, "bulk.csv");
        bulk.ExportCsv(csvPath, [list]);

        var rawCsv = File.ReadAllText(csvPath);
        Assert.Contains("'=Bandit +1", rawCsv);
        Assert.Contains("'@note - check", rawCsv);

        // Clear DB and re-import to verify exact round-trip without extra leading apostrophe.
        db.SaveUserEdit(list.FormKeyString, "", "");
        var preview = bulk.PreviewCsvImport(rawCsv, [list]);
        Assert.Equal(1, preview.ChangedRows);
        Assert.Equal("=Bandit +1", preview.Changes[0].Alias);
        Assert.Equal("@note - check", preview.Changes[0].Description);

        // Verify normal leading apostrophe is untouched.
        Assert.Equal("'Tis a shield", BulkUserTextService.UnescapeCsvFormulaPrefix("'Tis a shield"));
        Assert.Equal("=A1", BulkUserTextService.UnescapeCsvFormulaPrefix("'=A1"));
    }
}
