using System.Xml.Linq;
using DragonbornsLedger.Core.Sources;

namespace DragonbornsLedger.Core.Vfs;

public enum ZeroedMeshResolutionKind
{
    ShapeData,
    OriginalModMesh,
    BuiltMeshFallback
}

/// <summary>
/// Lazily indexes BodySlide SliderSets (*.osp) across active DataRoots to map built output mesh paths
/// back to their zeroed base ShapeData NIF files (all sliders at 0).
/// </summary>
public sealed class BodySlideProjectIndex
{
    private readonly Dictionary<string, ResolvedAsset> _zeroedByOutputPath = new(StringComparer.OrdinalIgnoreCase);

    public int MappedOutputCount => _zeroedByOutputPath.Count;

    public BodySlideProjectIndex(IReadOnlyList<DataRoot> dataRoots)
    {
        // Pre-index ShapeData folders across roots in priority order (highest priority first).
        var shapeDataRoots = new List<DataRoot>();
        var sliderSetRoots = new List<DataRoot>();

        foreach (var root in dataRoots)
        {
            if (Directory.Exists(Path.Combine(root.FullPath, "CalienteTools", "BodySlide", "ShapeData")))
            {
                shapeDataRoots.Add(root);
            }
            if (Directory.Exists(Path.Combine(root.FullPath, "CalienteTools", "BodySlide", "SliderSets")))
            {
                sliderSetRoots.Add(root);
            }
        }

        if (sliderSetRoots.Count == 0 || shapeDataRoots.Count == 0)
        {
            return;
        }

        // First winning SliderSet per output path wins (roots are ordered highest priority first).
        foreach (var root in sliderSetRoots)
        {
            var sliderDir = Path.Combine(root.FullPath, "CalienteTools", "BodySlide", "SliderSets");
            IEnumerable<string> ospFiles;
            try
            {
                ospFiles = Directory.EnumerateFiles(sliderDir, "*.osp", SearchOption.AllDirectories);
            }
            catch
            {
                continue;
            }

            foreach (var ospFile in ospFiles)
            {
                ParseOsp(ospFile, shapeDataRoots);
            }
        }
    }

    public bool TryGetZeroedMesh(string normalizedOutputPath, out ResolvedAsset zeroedAsset)
        => _zeroedByOutputPath.TryGetValue(normalizedOutputPath, out zeroedAsset!);

    private void ParseOsp(string ospPath, List<DataRoot> shapeDataRoots)
    {
        XDocument doc;
        try
        {
            doc = XDocument.Load(ospPath);
        }
        catch
        {
            return;
        }

        var root = doc.Root;
        if (root is null) return;

        foreach (var ss in root.Elements("SliderSet"))
        {
            var rawDataFolder = (ss.Element("DataFolder")?.Value ?? string.Empty).Trim();
            var rawSourceFile = (ss.Element("SourceFile")?.Value ?? string.Empty).Trim();
            var rawOutputPath = (ss.Element("OutputPath")?.Value ?? string.Empty).Trim();
            var outputFileEl = ss.Element("OutputFile");
            var rawOutputFile = (outputFileEl?.Value ?? string.Empty).Trim();

            if (rawSourceFile.Length == 0 || rawOutputFile.Length == 0)
            {
                continue;
            }

            if (!VirtualFileIndex.TryNormalizeSafeRelativePath(rawSourceFile, out var sourceFile) ||
                !VirtualFileIndex.TryNormalizeSafeRelativePath(rawOutputFile, out var outputFile))
            {
                continue;
            }

            var dataFolder = string.Empty;
            if (rawDataFolder.Length > 0 && !VirtualFileIndex.TryNormalizeSafeRelativePath(rawDataFolder, out dataFolder))
            {
                continue;
            }

            var outputPath = string.Empty;
            if (rawOutputPath.Length > 0 && !VirtualFileIndex.TryNormalizeSafeRelativePath(rawOutputPath, out outputPath))
            {
                continue;
            }

            var genWeightsAttr = outputFileEl?.Attribute("GenWeights")?.Value;
            var genWeights = string.Equals(genWeightsAttr, "true", StringComparison.OrdinalIgnoreCase);

            var rawRelSource = dataFolder.Length > 0
                ? $"CalienteTools\\BodySlide\\ShapeData\\{dataFolder}\\{sourceFile}"
                : $"CalienteTools\\BodySlide\\ShapeData\\{sourceFile}";

            if (!VirtualFileIndex.TryNormalizeSafeRelativePath(rawRelSource, out var relSource))
            {
                continue;
            }

            var rawOutBase = outputPath.Length > 0
                ? $"{outputPath}\\{outputFile}"
                : outputFile;
            if (!VirtualFileIndex.TryNormalizeSafeRelativePath(rawOutBase, out var normOutBase))
            {
                continue;
            }
            if (normOutBase.EndsWith(".nif", StringComparison.OrdinalIgnoreCase))
            {
                normOutBase = normOutBase[..^4];
            }
            if (!normOutBase.StartsWith("meshes\\", StringComparison.OrdinalIgnoreCase))
            {
                normOutBase = "meshes\\" + normOutBase;
            }

            var candidateOutputs = genWeights
                ? new[] { $"{normOutBase}_1.nif", $"{normOutBase}_0.nif" }
                : new[] { $"{normOutBase}.nif" };

            // Avoid disk I/O unless at least one output path is not already mapped.
            if (candidateOutputs.All(p => _zeroedByOutputPath.ContainsKey(p)))
            {
                continue;
            }

            ResolvedAsset? winner = null;
            foreach (var sdRoot in shapeDataRoots)
            {
                var rootFull = Path.GetFullPath(sdRoot.FullPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                    + Path.DirectorySeparatorChar;
                var fullSrc = Path.GetFullPath(Path.Combine(sdRoot.FullPath, relSource));
                if (!fullSrc.StartsWith(rootFull, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                if (File.Exists(fullSrc))
                {
                    winner = new ResolvedAsset(
                        relSource,
                        AssetOriginKind.LooseFile,
                        sdRoot.Name,
                        fullSrc);
                    break;
                }
            }

            if (winner is null) continue;

            foreach (var outRel in candidateOutputs)
            {
                _zeroedByOutputPath.TryAdd(outRel, winner);
            }
        }
    }
}
