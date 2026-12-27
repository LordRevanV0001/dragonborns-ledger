using System.Collections.Concurrent;
using DragonbornsLedger.Core.Diagnostics;
using DragonbornsLedger.Core.IO;
using DragonbornsLedger.Core.Sources;

namespace DragonbornsLedger.Core.Vfs;

public sealed class VirtualFileIndex
{
    private readonly IGameSource _source;
    private readonly BsaArchiveIndex _bsaIndex;
    private readonly Dictionary<string, List<DataRoot>> _rootsByTopFolder = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, ResolvedAsset?> _winnerCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Lazy<BodySlideProjectIndex> _bodySlideIndex;

    public IGameSource Source => _source;
    public int IndexedBsaFileCount => _bsaIndex.IndexedFileCount;
    public int IndexedZeroedMeshMappingCount => _bodySlideIndex.Value.MappedOutputCount;

    public VirtualFileIndex(
        IGameSource source,
        AppLogger? logger = null,
        IProgress<(string Step, int Percent)>? progress = null,
        CancellationToken ct = default)
    {
        _source = source;
        _bodySlideIndex = new Lazy<BodySlideProjectIndex>(() => new BodySlideProjectIndex(_source.DataRoots));

        progress?.Report(("Indexing mod folders…", 15));

        // Enumerate top-level subdirectories across DataRoots in parallel, then merge strictly in priority order.
        var roots = _source.DataRoots;
        var topFoldersByRoot = new List<string>?[roots.Count];
        Parallel.For(0, roots.Count, new ParallelOptions { CancellationToken = ct }, i =>
        {
            ct.ThrowIfCancellationRequested();
            var root = roots[i];
            if (!Directory.Exists(root.FullPath))
            {
                return;
            }

            try
            {
                var found = new List<string>();
                foreach (var subDir in Directory.EnumerateDirectories(root.FullPath))
                {
                    var topName = Path.GetFileName(subDir);
                    if (!string.IsNullOrEmpty(topName) && !IsSkippedSegment(topName))
                    {
                        found.Add(topName);
                    }
                }
                topFoldersByRoot[i] = found;
            }
            catch (Exception ex)
            {
                logger?.Warn($"Could not enumerate folders in '{root.Name}': {ex.Message}");
            }
        });

        for (var i = 0; i < roots.Count; i++)
        {
            var found = topFoldersByRoot[i];
            if (found is null) continue;
            for (var j = 0; j < found.Count; j++)
            {
                var topName = found[j];
                if (!_rootsByTopFolder.TryGetValue(topName, out var list))
                {
                    list = new List<DataRoot>();
                    _rootsByTopFolder[topName] = list;
                }
                list.Add(roots[i]);
            }
        }

        progress?.Report(("Indexing BSA archives…", 28));
        _bsaIndex = new BsaArchiveIndex(_source.Archives, logger, ct);
    }

    /// <summary>
    /// Validates and normalizes a game-relative asset path from a plugin, NIF, or BodySlide file.
    /// Rejects rooted, UNC, device (\\?\, \\.\), drive/colon, and traversal (..) paths before and after stripping "data\".
    /// </summary>
    public static bool TryNormalizeSafeRelativePath(string? rawPath, out string normalized)
    {
        normalized = string.Empty;
        if (string.IsNullOrWhiteSpace(rawPath))
        {
            return false;
        }

        // Reject control characters (including NUL, CR, LF) and any colon (drive letters, ADS, schemes).
        for (var i = 0; i < rawPath.Length; i++)
        {
            var ch = rawPath[i];
            if (ch < ' ' || ch == ':')
            {
                return false;
            }
        }

        var p = rawPath.Trim().Replace('/', '\\');
        if (p.Length == 0)
        {
            return false;
        }

        // Reject UNC (\\server\share) and device (\\?\, \\.\) prefixes before trimming anything.
        if (p.StartsWith(@"\\", StringComparison.Ordinal))
        {
            return false;
        }

        // Strip at most a single leading backslash (some plugins write "\meshes\...").
        if (p[0] == '\\')
        {
            p = p[1..];
            if (p.Length == 0 || p[0] == '\\')
            {
                return false;
            }
        }

        // Strip a leading "data\" prefix, then re-validate so "data\\\server\share" cannot sneak through.
        if (p.StartsWith("data\\", StringComparison.OrdinalIgnoreCase))
        {
            p = p[5..];
            if (p.Length == 0 || p[0] == '\\' || p.StartsWith(@"\\", StringComparison.Ordinal))
            {
                return false;
            }
        }

        if (Path.IsPathRooted(p))
        {
            return false;
        }

        var segments = p.Split('\\');
        var clean = new List<string>(segments.Length);
        for (var i = 0; i < segments.Length; i++)
        {
            var seg = segments[i];
            if (seg.Length == 0)
            {
                // Ignore harmless trailing or duplicate interior slashes (never leading, already rejected above).
                continue;
            }
            if (seg is "." or "..")
            {
                return false;
            }
            clean.Add(seg);
        }

        if (clean.Count == 0)
        {
            return false;
        }

        normalized = string.Join('\\', clean).ToLowerInvariant();
        return true;
    }

    public static string NormalizeRelativePath(string relativePath)
        => TryNormalizeSafeRelativePath(relativePath, out var norm) ? norm : string.Empty;

    private static bool IsPathInsideRoot(string rootFullPath, string candidateFullPath)
    {
        var fullRoot = Path.GetFullPath(rootFullPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            + Path.DirectorySeparatorChar;
        var fullCandidate = Path.GetFullPath(candidateFullPath);
        return fullCandidate.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase);
    }

    public ResolvedAsset? Resolve(string relativePath)
    {
        if (!TryNormalizeSafeRelativePath(relativePath, out var norm) || ContainsSkippedSegment(norm))
        {
            return null;
        }

        return _winnerCache.GetOrAdd(norm, ResolveCore);
    }

    public bool Exists(string relativePath) => Resolve(relativePath) is not null;

    public static bool IsBuiltOutfitOutputRoot(DataRoot root)
    {
        var name = root.Name;
        return name.Contains("bodyslide", StringComparison.OrdinalIgnoreCase) &&
               name.Contains("output", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Resolves a mesh with BodySlide sliders at 0: prefers the winning BodySlide ShapeData source NIF,
    /// then the mod's own mesh (ignoring BodySlide output folders), and falls back to the normal winner only if nothing else exists.
    /// </summary>
    public ResolvedAsset? ResolveZeroedMesh(string relativePath, out ZeroedMeshResolutionKind kind)
    {
        kind = ZeroedMeshResolutionKind.OriginalModMesh;
        if (!TryNormalizeSafeRelativePath(relativePath, out var norm) || ContainsSkippedSegment(norm))
        {
            return null;
        }

        if (_bodySlideIndex.Value.TryGetZeroedMesh(norm, out var zeroed))
        {
            kind = ZeroedMeshResolutionKind.ShapeData;
            return zeroed;
        }

        var nonBs = ResolveExcludingBuiltOutfitOutput(norm);
        if (nonBs is not null)
        {
            kind = ZeroedMeshResolutionKind.OriginalModMesh;
            return nonBs;
        }

        var fallback = Resolve(norm);
        if (fallback is not null)
        {
            kind = ZeroedMeshResolutionKind.BuiltMeshFallback;
            return fallback;
        }

        return null;
    }

    public ResolvedAsset? ResolveExcludingBuiltOutfitOutput(string relativePath)
    {
        if (!TryNormalizeSafeRelativePath(relativePath, out var norm) || ContainsSkippedSegment(norm))
        {
            return null;
        }

        foreach (var root in GetCandidateRoots(norm))
        {
            if (IsBuiltOutfitOutputRoot(root)) continue;
            var candidate = Path.Combine(root.FullPath, norm);
            if (IsPathInsideRoot(root.FullPath, candidate) && File.Exists(candidate))
            {
                return new ResolvedAsset(norm, AssetOriginKind.LooseFile, root.Name, candidate);
            }
        }

        if (_bsaIndex.TryResolve(norm, out var archive, out _))
        {
            return new ResolvedAsset(norm, AssetOriginKind.BsaArchive, archive.ProviderName, archive.FullPath, archive.FileName);
        }

        return null;
    }

    public byte[] ReadAllBytes(string relativePath)
    {
        if (!TryNormalizeSafeRelativePath(relativePath, out var norm))
        {
            throw new FileNotFoundException($"Asset '{relativePath}' is not a valid relative path.");
        }
        var resolved = Resolve(norm)
            ?? throw new FileNotFoundException($"Asset '{relativePath}' was not found in loose files or BSA archives.");

        if (resolved.OriginKind == AssetOriginKind.LooseFile)
        {
            return FileReadRetry.ReadAllBytes(resolved.PhysicalPath);
        }

        if (_bsaIndex.TryResolve(norm, out _, out var ptr))
        {
            return _bsaIndex.ExtractBytes(norm, ptr);
        }

        throw new FileNotFoundException($"BSA entry '{relativePath}' could not be resolved.");
    }

    public bool TryReadRange(string relativePath, long offset, int length, out byte[] data)
    {
        data = Array.Empty<byte>();
        if (length <= 0 || offset < 0) return false;
        var resolved = Resolve(relativePath);
        if (resolved is null || resolved.OriginKind != AssetOriginKind.LooseFile) return false;
        try
        {
            using var fs = new FileStream(resolved.PhysicalPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (offset >= fs.Length) return false;
            var toRead = (int)Math.Min(length, fs.Length - offset);
            fs.Seek(offset, SeekOrigin.Begin);
            data = new byte[toRead];
            var total = 0;
            while (total < toRead)
            {
                var r = fs.Read(data, total, toRead - total);
                if (r <= 0) break;
                total += r;
            }
            if (total < toRead) Array.Resize(ref data, total);
            return total > 0;
        }
        catch
        {
            data = Array.Empty<byte>();
            return false;
        }
    }

    public bool TryReadAllBytes(string relativePath, out byte[] bytes, out ResolvedAsset? resolved)
    {
        resolved = Resolve(relativePath);
        if (resolved is null)
        {
            bytes = Array.Empty<byte>();
            return false;
        }

        try
        {
            var norm = NormalizeRelativePath(relativePath);
            bytes = resolved.OriginKind == AssetOriginKind.LooseFile
                ? FileReadRetry.ReadAllBytes(resolved.PhysicalPath)
                : (_bsaIndex.TryResolve(norm, out _, out var ptr)
                    ? _bsaIndex.ExtractBytes(norm, ptr)
                    : Array.Empty<byte>());
            return bytes.Length > 0;
        }
        catch
        {
            bytes = Array.Empty<byte>();
            return false;
        }
    }

    /// <summary>
    /// Lists every loose-file and BSA provider for a relative path, ordered from highest-priority winner first to lowest loser last.
    /// </summary>
    public IReadOnlyList<ResolvedAsset> FindAllProviders(string relativePath)
    {
        if (!TryNormalizeSafeRelativePath(relativePath, out var norm) || ContainsSkippedSegment(norm))
        {
            return Array.Empty<ResolvedAsset>();
        }

        var providers = new List<ResolvedAsset>();
        foreach (var root in GetCandidateRoots(norm))
        {
            var candidate = Path.Combine(root.FullPath, norm);
            if (IsPathInsideRoot(root.FullPath, candidate) && File.Exists(candidate))
            {
                providers.Add(new ResolvedAsset(norm, AssetOriginKind.LooseFile, root.Name, candidate));
            }
        }

        foreach (var archive in _bsaIndex.FindAllProviders(norm))
        {
            providers.Add(new ResolvedAsset(norm, AssetOriginKind.BsaArchive, archive.ProviderName, archive.FullPath, archive.FileName));
        }

        return providers;
    }

    /// <summary>
    /// Materializes the winning loose or BSA string table files (*_&lt;lang&gt;.* and *_english.*) into a safe app cache directory
    /// so Mutagen can read localized names and descriptions across split MO2 mod folders and BSAs.
    /// </summary>
    public string StageWinningStringsFolder(string safeAppDataDir)
    {
        StoragePathGuard.EnsureSafeStorageDirectory(safeAppDataDir, _source.ProtectedFolders);

        var targetLang = _source.Language.ToLowerInvariant();
        var stageDir = Path.Combine(safeAppDataDir, "strings-cache", $"{_source.SourceId}_{targetLang}");
        Directory.CreateDirectory(stageDir);

        var suffixes = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            $"_{targetLang}.strings",
            $"_{targetLang}.dlstrings",
            $"_{targetLang}.ilstrings",
            "_english.strings",
            "_english.dlstrings",
            "_english.ilstrings"
        };

        bool MatchesStringsFile(string relPath)
        {
            if (!relPath.StartsWith("strings\\", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            var fileName = Path.GetFileName(relPath);
            foreach (var s in suffixes)
            {
                if (fileName.EndsWith(s, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            return false;
        }

        var candidateRelPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (_rootsByTopFolder.TryGetValue("strings", out var stringRoots))
        {
            foreach (var root in stringRoots)
            {
                var dir = Path.Combine(root.FullPath, "strings");
                if (!Directory.Exists(dir))
                {
                    continue;
                }

                foreach (var file in Directory.EnumerateFiles(dir))
                {
                    var name = Path.GetFileName(file);
                    if (IsSkippedSegment(name))
                    {
                        continue;
                    }

                    var rel = NormalizeRelativePath($"strings\\{name}");
                    if (MatchesStringsFile(rel))
                    {
                        candidateRelPaths.Add(rel);
                    }
                }
            }
        }

        foreach (var bsaRel in _bsaIndex.EnumerateMatchingPaths(MatchesStringsFile))
        {
            candidateRelPaths.Add(bsaRel);
        }

        foreach (var rel in candidateRelPaths)
        {
            var resolved = Resolve(rel);
            if (resolved is null) continue;

            var destPath = Path.Combine(stageDir, Path.GetFileName(rel));
            var sourcePath = resolved.PhysicalPath;
            var sourceMtimeUtc = File.Exists(sourcePath) ? File.GetLastWriteTimeUtc(sourcePath) : DateTime.MinValue;
            var needsRefresh = !File.Exists(destPath);
            if (!needsRefresh && sourceMtimeUtc != DateTime.MinValue)
            {
                var destMtimeUtc = File.GetLastWriteTimeUtc(destPath);
                if (destMtimeUtc != sourceMtimeUtc)
                {
                    needsRefresh = true;
                }
            }

            if (needsRefresh && TryReadAllBytes(rel, out var data, out _))
            {
                File.WriteAllBytes(destPath, data);
                if (sourceMtimeUtc != DateTime.MinValue)
                {
                    try { File.SetLastWriteTimeUtc(destPath, sourceMtimeUtc); } catch { }
                }
            }
        }

        return stageDir;
    }

    private ResolvedAsset? ResolveCore(string norm)
    {
        foreach (var root in GetCandidateRoots(norm))
        {
            var candidate = Path.Combine(root.FullPath, norm);
            if (IsPathInsideRoot(root.FullPath, candidate) && File.Exists(candidate))
            {
                return new ResolvedAsset(norm, AssetOriginKind.LooseFile, root.Name, candidate);
            }
        }

        if (_bsaIndex.TryResolve(norm, out var archive, out _))
        {
            return new ResolvedAsset(norm, AssetOriginKind.BsaArchive, archive.ProviderName, archive.FullPath, archive.FileName);
        }

        return null;
    }

    private IReadOnlyList<DataRoot> GetCandidateRoots(string norm)
    {
        var slash = norm.IndexOf('\\');
        if (slash <= 0)
        {
            return _source.DataRoots;
        }

        var topFolder = norm[..slash];
        return _rootsByTopFolder.TryGetValue(topFolder, out var list)
            ? list
            : Array.Empty<DataRoot>();
    }

    private bool ContainsSkippedSegment(string norm)
    {
        var parts = norm.Split('\\', StringSplitOptions.RemoveEmptyEntries);
        for (var i = 0; i < parts.Length; i++)
        {
            if (IsSkippedSegment(parts[i], isLast: i == parts.Length - 1))
            {
                return true;
            }
        }
        return false;
    }

    private bool IsSkippedSegment(string segment, bool isLast = true)
    {
        for (var i = 0; i < _source.SkipDirectories.Count; i++)
        {
            if (segment.Equals(_source.SkipDirectories[i], StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        for (var i = 0; i < _source.SkipFileSuffixes.Count; i++)
        {
            if (segment.EndsWith(_source.SkipFileSuffixes[i], StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }
}
