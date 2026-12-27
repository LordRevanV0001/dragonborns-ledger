using System.Buffers.Binary;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using DragonbornsLedger.Core.Assets;
using DragonbornsLedger.Core.Diagnostics;
using DragonbornsLedger.Core.Records;
using DragonbornsLedger.Core.Sources;
using DragonbornsLedger.Core.Vfs;

namespace DragonbornsLedger.Render;

public enum RenderMode
{
    SinglePiece,
    FullSet,
    Weapon
}

public static class RenderViewNames
{
    public const string Single = "front";
    public const string Front = "front";
    public const string Side = "side";
    public const string Back = "back";
    public const string FemaleFront = "female_front";
    public const string FemaleSide = "female_side";
    public const string FemaleBack = "female_back";
}

public sealed record ArmorRenderRequest(
    string Label,
    RenderMode Mode,
    IReadOnlyList<ResolvedMeshPart> ArmorParts,
    IReadOnlyList<ResolvedMeshPart>? BareBodyFallbackParts = null,
    int Width = 768,
    int Height = 768,
    bool IsShield = false,
    IReadOnlyList<string>? RequestedViews = null,
    bool IsFemale = false,
    WeaponCategory? WeaponCategory = null,
    bool IsAmmoFallback = false,
    bool IsJewelry = false,
    bool IsRing = false);

public sealed record ArmorRenderResult(
    bool Success,
    string CacheKey,
    IReadOnlyDictionary<string, byte[]> ViewsJpeg,
    double ElapsedMs,
    int RenderedShapeCount,
    int RenderedTriangleCount,
    string? FailureReason,
    IReadOnlyList<SkippedShapeEntry> SkippedShapes);

public interface IArmorRenderer
{
    string RendererName { get; }
    string RendererVersion { get; }

    ArmorRenderResult Render(
        ArmorRenderRequest request,
        VirtualFileIndex vfs,
        AppLogger? logger = null);
}

public static class RenderCacheKeyBuilder
{
    public static string Compute(
        ArmorRenderRequest request,
        VirtualFileIndex vfs,
        string rendererVersion)
    {
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        AppendString(sha, rendererVersion);
        AppendString(sha, request.Mode.ToString());
        var jewelrySuffix = request.IsJewelry ? (request.IsRing ? ":jewelry=True:ring=True" : ":jewelry=True") : string.Empty;
        AppendString(sha, $"{request.Width}x{request.Height}:shield={request.IsShield}:female={request.IsFemale}:wcat={request.WeaponCategory}:ammoFb={request.IsAmmoFallback}{jewelrySuffix}");

        AppendParts(sha, "armor", request.ArmorParts, vfs);
        if (request.BareBodyFallbackParts is { Count: > 0 })
        {
            AppendParts(sha, "body", request.BareBodyFallbackParts, vfs);
        }

        return Convert.ToHexString(sha.GetHashAndReset())[..24].ToLowerInvariant();
    }

    private static void AppendParts(
        IncrementalHash sha,
        string tag,
        IReadOnlyList<ResolvedMeshPart> parts,
        VirtualFileIndex vfs)
    {
        AppendString(sha, tag);
        foreach (var part in parts)
        {
            AppendString(sha, part.WinningMesh.RelativePath);
            if (part.WinningMesh.OriginKind == AssetOriginKind.LooseFile && File.Exists(part.WinningMesh.PhysicalPath))
            {
                try
                {
                    var fi = new FileInfo(part.WinningMesh.PhysicalPath);
                    AppendString(sha, $"direct|{part.WinningMesh.ProviderName}|{fi.Length}|{fi.LastWriteTimeUtc.Ticks}");
                }
                catch
                {
                    AppendAssetFingerprint(sha, part.WinningMesh.RelativePath, vfs);
                }
            }
            else
            {
                AppendAssetFingerprint(sha, part.WinningMesh.RelativePath, vfs);
            }

            foreach (var sh in part.Shapes)
            {
                AppendString(sha, $"{sh.ShapeName}:{sh.ShaderType}:{sh.ShaderFlags1:X8}:{sh.ShaderFlags2:X8}");
                for (var s = 0; s < sh.ResolvedTextureSlots.Count; s++)
                {
                    var tex = sh.ResolvedTextureSlots[s];
                    if (tex is not null)
                    {
                        AppendString(sha, $"[{s}]{tex.RelativePath}@{tex.ProviderName}:{tex.ArchiveFileName}");
                        AppendAssetFingerprint(sha, tex.RelativePath, vfs);
                    }
                }
            }
        }
    }

    private static void AppendAssetFingerprint(IncrementalHash sha, string relPath, VirtualFileIndex vfs)
    {
        var resolved = vfs.Resolve(relPath);
        if (resolved is null)
        {
            AppendString(sha, "missing");
            return;
        }

        // Fast metadata-only fingerprint (0 asset bytes read): detects file replacements, overrides, or edits cleanly.
        try
        {
            var fi = new System.IO.FileInfo(resolved.PhysicalPath);
            if (fi.Exists)
            {
                AppendString(sha, $"{resolved.OriginKind}|{resolved.ProviderName}|{resolved.ArchiveFileName}|{fi.Length}|{fi.LastWriteTimeUtc.Ticks}");
                return;
            }
        }
        catch { }

        AppendString(sha, $"{resolved.OriginKind}|{resolved.ProviderName}|{resolved.ArchiveFileName}");
    }

    private static void AppendString(IncrementalHash sha, string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text + "\n");
        sha.AppendData(bytes);
    }
}
