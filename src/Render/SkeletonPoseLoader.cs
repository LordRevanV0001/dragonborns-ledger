using System.Collections.Concurrent;
using System.IO;
using System.Numerics;
using DragonbornsLedger.Core.Vfs;
using NiflySharp;
using NiflySharp.Blocks;

namespace DragonbornsLedger.Render;

public sealed class SkeletonPose
{
    public IReadOnlyDictionary<string, Matrix4x4> BoneWorldMatrices { get; }
    public string? SourcePath { get; }

    public SkeletonPose(IReadOnlyDictionary<string, Matrix4x4> boneWorldMatrices, string? sourcePath)
    {
        BoneWorldMatrices = boneWorldMatrices;
        SourcePath = sourcePath;
    }

    public bool TryGetBoneWorld(string name, out Matrix4x4 world)
        => BoneWorldMatrices.TryGetValue(name, out world);
}

public static class SkeletonPoseLoader
{
    private const string DefaultMaleSkeletonPath = "meshes\\actors\\character\\character assets\\skeleton.nif";
    private const string DefaultFemaleSkeletonPath = "meshes\\actors\\character\\character assets female\\skeleton_female.nif";
    private static readonly ConcurrentDictionary<string, SkeletonPose> Cache = new(StringComparer.OrdinalIgnoreCase);

    public static void ClearCache() => Cache.Clear();

    public static SkeletonPose GetWinningSkeleton(VirtualFileIndex vfs, bool isFemale = false)
    {
        var key = $"{vfs.Source.SourceId}|{(isFemale ? "F" : "M")}";
        return Cache.GetOrAdd(key, _ => LoadSkeleton(vfs, isFemale));
    }

    private static SkeletonPose LoadSkeleton(VirtualFileIndex vfs, bool isFemale)
    {
        string path = isFemale ? DefaultFemaleSkeletonPath : DefaultMaleSkeletonPath;
        if (!vfs.TryReadAllBytes(path, out var bytes, out _))
        {
            if (isFemale && vfs.TryReadAllBytes(DefaultMaleSkeletonPath, out bytes, out _))
            {
                path = DefaultMaleSkeletonPath;
            }
            else
            {
                return new SkeletonPose(new Dictionary<string, Matrix4x4>(StringComparer.OrdinalIgnoreCase), null);
            }
        }

        var nif = new NifFile();
        using (var ms = new MemoryStream(bytes, writable: false))
        {
            if (nif.Load(ms) != 0 || !nif.Valid)
            {
                return new SkeletonPose(new Dictionary<string, Matrix4x4>(StringComparer.OrdinalIgnoreCase), null);
            }
        }

        return new SkeletonPose(BuildNodeWorldMap(nif), path);
    }

    public static Dictionary<string, Matrix4x4> BuildNodeWorldMap(NifFile nif)
    {
        var map = new Dictionary<string, Matrix4x4>(StringComparer.OrdinalIgnoreCase);
        var computed = new Dictionary<INiObject, Matrix4x4>();

        Matrix4x4 GetWorld(INiObject obj, int depth)
        {
            if (computed.TryGetValue(obj, out var cached)) return cached;
            if (depth > 64) return Matrix4x4.Identity;

            var local = Matrix4x4.Identity;
            if (obj is NiAVObject av)
            {
                local = ToRowVectorMatrix(av);
            }

            var parent = nif.GetParentNode(obj);
            var world = parent is not null ? local * GetWorld(parent, depth + 1) : local;
            computed[obj] = world;
            return world;
        }

        foreach (var blk in nif.Blocks)
        {
            if (blk is NiAVObject av && !string.IsNullOrEmpty(av.Name?.String))
            {
                var name = av.Name.String;
                if (!map.ContainsKey(name))
                {
                    map[name] = GetWorld(av, 0);
                }
            }
        }

        return map;
    }

    public static Matrix4x4 ToRowVectorMatrix(NiAVObject av)
    {
        // NiflySharp's Matrix33 property layout is already transposed relative to raw NIF row-major floats;
        // verified empirically against XP32 skeleton.nif & NiSkinData (M_skinToBone * M_boneWorld = Identity to 0.0000).
        var r = av.Rotation;
        var s = av.Scale;
        var t = av.Translation;
        return new Matrix4x4(
            r.M11 * s, r.M12 * s, r.M13 * s, 0f,
            r.M21 * s, r.M22 * s, r.M23 * s, 0f,
            r.M31 * s, r.M32 * s, r.M33 * s, 0f,
            t.X,       t.Y,       t.Z,       1f);
    }

    public static Matrix4x4 ToRowVectorMatrix(ReadOnlySpan<float> m9, float tx, float ty, float tz, float s)
    {
        // NIF stores 3x3 rotation row-major (R*p*s + T). In System.Numerics row-vector convention (p*M), transpose R!
        return new Matrix4x4(
            m9[0] * s, m9[3] * s, m9[6] * s, 0f,
            m9[1] * s, m9[4] * s, m9[7] * s, 0f,
            m9[2] * s, m9[5] * s, m9[8] * s, 0f,
            tx,        ty,        tz,        1f);
    }
}
