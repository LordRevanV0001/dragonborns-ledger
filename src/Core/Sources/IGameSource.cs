namespace DragonbornsLedger.Core.Sources;

public enum SourceKind
{
    PlainSkyrim,
    Mo2
}

public enum AssetOriginKind
{
    LooseFile,
    BsaArchive
}

/// <summary>
/// A directory contributing loose files/plugins/BSAs to the virtual Data folder.
/// Ordered from highest priority (index 0, wins) to lowest priority (base game Data).
/// </summary>
public sealed record DataRoot(
    string Name,
    string FullPath,
    bool IsBaseData);

/// <summary>
/// An active plugin (.esm/.esp/.esl) in load order from index 0 (earliest) to last (winning override).
/// </summary>
public sealed record PluginEntry(
    string FileName,
    string FullPath,
    string ProviderName,
    int LoadOrderIndex);

/// <summary>
/// An active BSA archive in load order from index 0 (earliest/lowest priority) to last (highest BSA priority).
/// Every loose file still beats every BSA archive.
/// </summary>
public sealed record ArchiveEntry(
    string FileName,
    string FullPath,
    string ProviderName,
    int ArchiveOrderIndex);

public sealed record ResolvedAsset(
    string RelativePath,
    AssetOriginKind OriginKind,
    string ProviderName,
    string PhysicalPath,
    string? ArchiveFileName = null);

public interface IGameSource
{
    SourceKind Kind { get; }
    string DisplayName { get; }
    string SourceId { get; }
    string RootFolder { get; }
    string GameFolder { get; }
    string BaseDataFolder { get; }
    string? ProfileName { get; }
    string Language { get; }

    /// <summary>Ordered highest-priority loose root first (e.g. Overwrite -> enabled mods -> Base Data).</summary>
    IReadOnlyList<DataRoot> DataRoots { get; }

    /// <summary>Ordered earliest loaded first (Skyrim.esm first, winning override last).</summary>
    IReadOnlyList<PluginEntry> Plugins { get; }

    /// <summary>Ordered earliest loaded first (later archive overrides earlier archive).</summary>
    IReadOnlyList<ArchiveEntry> Archives { get; }

    /// <summary>File suffixes to ignore (e.g. .mohidden).</summary>
    IReadOnlyList<string> SkipFileSuffixes { get; }

    /// <summary>Directory names to ignore (e.g. .git).</summary>
    IReadOnlyList<string> SkipDirectories { get; }

    /// <summary>Folders that are strictly read-only and must never hold app cache/databases.</summary>
    IReadOnlyList<string> ProtectedFolders { get; }
}
