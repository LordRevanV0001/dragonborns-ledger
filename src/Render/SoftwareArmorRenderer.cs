using System.Buffers;
using System.Diagnostics;
using System.Numerics;
using DragonbornsLedger.Core.Diagnostics;
using DragonbornsLedger.Core.Records;
using DragonbornsLedger.Core.Vfs;

namespace DragonbornsLedger.Render;

public sealed class SoftwareArmorRenderer : IArmorRenderer
{
    private readonly DdsTextureDecoder _textureDecoder;
    private readonly object _scratchLock = new();
    private float[]? _zBuffer;
    private float[]? _gBuffer;
    private float[]? _outRgbBuffer;

    public string RendererName => "C# Software GGX Renderer";
    public string RendererVersion => "cs-ggx-1.1";

    public SoftwareArmorRenderer(DdsTextureDecoder? textureDecoder = null)
    {
        _textureDecoder = textureDecoder ?? new DdsTextureDecoder(maxCachedTextures: 12);
    }

    public void ReleaseScratchBuffers()
    {
        lock (_scratchLock)
        {
            _zBuffer = null;
            _gBuffer = null;
            _outRgbBuffer = null;
        }
    }

    private (float[] Z, float[] G, float[] OutRgb) RentScratchBuffers(int pixelCount, int gStride)
    {
        if (_zBuffer is null || _zBuffer.Length < pixelCount)
        {
            _zBuffer = new float[pixelCount];
        }
        var gLen = pixelCount * gStride;
        if (_gBuffer is null || _gBuffer.Length < gLen)
        {
            _gBuffer = new float[gLen];
        }
        var rgbLen = pixelCount * 3;
        if (_outRgbBuffer is null || _outRgbBuffer.Length < rgbLen)
        {
            _outRgbBuffer = new float[rgbLen];
        }
        return (_zBuffer, _gBuffer, _outRgbBuffer);
    }

    public ArmorRenderResult Render(
        ArmorRenderRequest request,
        VirtualFileIndex vfs,
        AppLogger? logger = null)
    {
        var sw = Stopwatch.StartNew();
        var cacheKey = RenderCacheKeyBuilder.Compute(request, vfs, RendererVersion);
        var localSkipped = new List<SkippedShapeEntry>();

        List<ExtractedShape> shapes;
        try
        {
            shapes = NifSceneExtractor.ExtractScene(request, vfs, logger, localSkipped);
        }
        catch (Exception ex)
        {
            logger?.Error($"Failed to read mesh geometry for '{request.Label}'.", ex);
            return new ArmorRenderResult(
                false,
                cacheKey,
                new Dictionary<string, byte[]>(),
                sw.Elapsed.TotalMilliseconds,
                0,
                0,
                $"Mesh extraction error: {ex.Message}",
                localSkipped);
        }

        if (shapes.Count == 0)
        {
            var reason = localSkipped.Count > 0
                ? $"No visible armor geometry remained after filtering {localSkipped.Count} helper/skin shapes."
                : "No armor meshes or textures could be resolved.";
            logger?.Warn($"'{request.Label}': {reason}");
            return new ArmorRenderResult(
                false,
                cacheKey,
                new Dictionary<string, byte[]>(),
                sw.Elapsed.TotalMilliseconds,
                0,
                0,
                reason,
                localSkipped);
        }

        if (request.Mode == RenderMode.Weapon && IsPlaceholderFlatWeaponMesh(shapes))
        {
            return new ArmorRenderResult(
                false,
                cacheKey,
                new Dictionary<string, byte[]>(),
                sw.Elapsed.TotalMilliseconds,
                0,
                0,
                "No visible weapon model",
                localSkipped);
        }

        var targetMipMin = request.Mode == RenderMode.FullSet ? 512 : 1024;
        var maxDimCap = request.Mode == RenderMode.FullSet ? 512 : 1024;
        var prepared = PrepareShapesWithTextures(shapes, vfs, targetMipMin, maxDimCap);
        if (prepared.Count == 0)
        {
            return new ArmorRenderResult(
                false,
                cacheKey,
                new Dictionary<string, byte[]>(),
                sw.Elapsed.TotalMilliseconds,
                0,
                0,
                "Failed to decode armor textures.",
                localSkipped);
        }

        // Compute shared bounding box & camera framing across all requested views
        var isOrientedRing = false;
        if (request.Mode == RenderMode.Weapon)
        {
            OrientWeaponForDisplay(prepared, request.WeaponCategory);
        }
        else if (request.IsJewelry)
        {
            isOrientedRing = OrientJewelryForDisplay(prepared, request.IsRing);
        }
        else
        {
            OrientIfFlatOrSidewaysShield(prepared, request);
        }

        var views = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        lock (_scratchLock)
        {
            if (request.Mode == RenderMode.FullSet)
            {
                var wanted = request.RequestedViews is { Count: > 0 }
                    ? new HashSet<string>(request.RequestedViews, StringComparer.OrdinalIgnoreCase)
                    : null;
                ComputeBoundsAndFraming(prepared, request.Width * 2, request.Height * 2, request.Mode, MathF.PI, out var center, out var scale);
                if (wanted is null || wanted.Contains(RenderViewNames.Front))
                    views[RenderViewNames.Front] = RenderSingleAngleJpeg(prepared, MathF.PI, request.Width, request.Height, center, scale);
                if (wanted is null || wanted.Contains(RenderViewNames.Side))
                {
                    ComputeBoundsAndFraming(prepared, request.Width * 2, request.Height * 2, request.Mode, MathF.PI * 1.5f, out var sideCenter, out var sideScale);
                    views[RenderViewNames.Side] = RenderSingleAngleJpeg(prepared, MathF.PI * 1.5f, request.Width, request.Height, sideCenter, sideScale);
                }
                if (wanted is null || wanted.Contains(RenderViewNames.Back))
                    views[RenderViewNames.Back] = RenderSingleAngleJpeg(prepared, 0f, request.Width, request.Height, center, scale);
            }
            else if (request.Mode == RenderMode.Weapon)
            {
                var wanted = request.RequestedViews is { Count: > 0 }
                    ? new HashSet<string>(request.RequestedViews, StringComparer.OrdinalIgnoreCase)
                    : null;
                ComputeBoundsAndFraming(prepared, request.Width * 2, request.Height * 2, request.Mode, MathF.PI, out var center, out var scale);
                if (wanted is null || wanted.Contains(RenderViewNames.Front))
                    views[RenderViewNames.Front] = RenderSingleAngleJpeg(prepared, MathF.PI, request.Width, request.Height, center, scale);
                if (wanted is not null && wanted.Contains(RenderViewNames.Back))
                    views[RenderViewNames.Back] = RenderSingleAngleJpeg(prepared, 0f, request.Width, request.Height, center, scale);
            }
            else
            {
                // Oriented gem rings already incorporate the ~25° horizontal showcase angle facing camera +Y (angle=PI).
                var angle = isOrientedRing ? MathF.PI : (request.IsJewelry ? MathF.PI + 0.35f : MathF.PI + 0.28f);
                ComputeBoundsAndFraming(prepared, request.Width * 2, request.Height * 2, request.Mode, angle, out var center, out var scale, request.IsJewelry);
                views[RenderViewNames.Single] = RenderSingleAngleJpeg(prepared, angle, request.Width, request.Height, center, scale);
            }
        }

        var totalTris = prepared.Sum(p => p.Shape.Triangles.Length / 3);
        return new ArmorRenderResult(
            true,
            cacheKey,
            views,
            sw.Elapsed.TotalMilliseconds,
            prepared.Count,
            totalTris,
            null,
            localSkipped);
    }

    public static int GetRenderCoreLimit()
    {
        try
        {
            if (Process.GetProcessesByName("SkyrimSE").Length > 0)
            {
                return 1;
            }
        }
        catch
        {
            // Ignore process enumeration permission errors.
        }
        return Math.Max(1, Environment.ProcessorCount / 2);
    }

    internal byte[] RenderExtractedShapesForTest(
        IReadOnlyList<(ExtractedShape Shape, DecodedTexture Diffuse)> items,
        int width,
        int height,
        float angle = MathF.PI)
    {
        var prepared = new List<PreparedShape>(items.Count);
        foreach (var (shape, diffuse) in items)
        {
            var posClone = (Vector3[])shape.Positions.Clone();
            BuildWeldedVertexGroups(posClone, out var groups, out var groupCount);
            prepared.Add(new PreparedShape(shape, posClone, groups, groupCount, diffuse, null, null, null));
        }

        ComputeBoundsAndFraming(prepared, width * 2, height * 2, RenderMode.SinglePiece, angle, out var center, out var scale);
        return RenderSingleAngleJpeg(prepared, angle, width, height, center, scale);
    }

    private sealed record PreparedShape(
        ExtractedShape Shape,
        Vector3[] Positions,
        int[] WeldedGroups,
        int WeldedGroupCount,
        DecodedTexture Diffuse,
        DecodedTexture? Normal,
        DecodedTexture? RmaosOrMask,
        DecodedTexture? Glow);

    private List<PreparedShape> PrepareShapesWithTextures(
        List<ExtractedShape> shapes,
        VirtualFileIndex vfs,
        int targetMipMin,
        int maxDimensionCap)
    {
        var list = new List<PreparedShape>(shapes.Count);

        DecodedTexture? LoadTex(Core.Sources.ResolvedAsset? asset)
        {
            if (asset is null) return null;
            var key = $"{vfs.Source.SourceId}:{asset.RelativePath}@{asset.ProviderName}@{maxDimensionCap}";
            return _textureDecoder.DecodeOrGetCached(
                key,
                (off, len) => vfs.TryReadRange(asset.RelativePath, off, len, out var slice) ? slice : null,
                () => vfs.TryReadAllBytes(asset.RelativePath, out var b, out _) ? b : null,
                targetMinDimension: targetMipMin,
                maxDimensionCap: maxDimensionCap);
        }

        foreach (var sh in shapes)
        {
            var diff = LoadTex(sh.DiffuseAsset);
            if (diff is null)
            {
                continue;
            }

            var norm = LoadTex(sh.NormalAsset);
            var rmaos = LoadTex(sh.RmaosOrEnvMaskAsset);
            var glow = LoadTex(sh.GlowAsset);

            var posClone = (Vector3[])sh.Positions.Clone();
            BuildWeldedVertexGroups(posClone, out var groups, out var groupCount);
            list.Add(new PreparedShape(sh, posClone, groups, groupCount, diff, norm, rmaos, glow));
        }

        return list;
    }

    private static void BuildWeldedVertexGroups(Vector3[] positions, out int[] groups, out int groupCount)
    {
        groups = new int[positions.Length];
        var map = new Dictionary<(int, int, int), int>(positions.Length);
        var next = 0;
        for (var i = 0; i < positions.Length; i++)
        {
            var p = positions[i];
            var key = ((int)MathF.Round(p.X * 500f), (int)MathF.Round(p.Y * 500f), (int)MathF.Round(p.Z * 500f));
            if (!map.TryGetValue(key, out var idx))
            {
                idx = next++;
                map[key] = idx;
            }
            groups[i] = idx;
        }
        groupCount = Math.Max(1, next);
    }

    /// <summary>
    /// Computes an orthonormal rotation matrix (for row-vector Transform: v * M) that orients a weapon
    /// with its longest axis upright (+Z), broadside width facing the camera (+X), and grip/origin at the bottom.
    /// </summary>
    public static Matrix4x4 ComputeWeaponOrientationMatrix(IReadOnlyList<Vector3> vertices, WeaponCategory? category)
    {
        var count = 0;
        var sum = Vector3.Zero;
        for (var i = 0; i < vertices.Count; i++)
        {
            var p = vertices[i];
            if (!float.IsFinite(p.X) || !float.IsFinite(p.Y) || !float.IsFinite(p.Z)) continue;
            sum += p;
            count++;
        }

        if (count < 2) return Matrix4x4.Identity;
        var mean = sum / count;

        double cxx = 0, cxy = 0, cxz = 0, cyy = 0, cyz = 0, czz = 0;
        for (var i = 0; i < vertices.Count; i++)
        {
            var p = vertices[i];
            if (!float.IsFinite(p.X) || !float.IsFinite(p.Y) || !float.IsFinite(p.Z)) continue;
            var dx = (double)p.X - mean.X;
            var dy = (double)p.Y - mean.Y;
            var dz = (double)p.Z - mean.Z;
            cxx += dx * dx;
            cxy += dx * dy;
            cxz += dx * dz;
            cyy += dy * dy;
            cyz += dy * dz;
            czz += dz * dz;
        }

        SolveSymmetric3x3Eigen(cxx, cxy, cxz, cyy, cyz, czz, out var e1, out var e2, out var e3);

        // Crossbows: arms span X (~55u) almost equal to stock length Y (~55u), so PCA flips randomly.
        // Map NIF +Y (muzzle forward) -> +Z (up), +X (bow arms) -> +X (broadside horizontal), +Z -> -Y (depth).
        if (category == WeaponCategory.Crossbow)
        {
            return new Matrix4x4(
                1f,  0f, 0f, 0f,
                0f,  0f, 1f, 0f,
                0f, -1f, 0f, 0f,
                0f,  0f, 0f, 1f);
        }

        // Enforce orthonormal right-handed frame: e2 = X (broadside), e3 = Y (depth), e1 = Z (longest vertical).
        e1 = Vector3.Normalize(e1);
        var e2Raw = e2 - e1 * Vector3.Dot(e2, e1);
        if (!float.IsFinite(e2Raw.X) || e2Raw.LengthSquared() < 1e-6f)
        {
            var refAxis = MathF.Abs(e1.X) < 0.8f ? Vector3.UnitX : Vector3.UnitY;
            e2 = Vector3.Normalize(Vector3.Cross(refAxis, e1));
        }
        else
        {
            e2 = Vector3.Normalize(e2Raw);
        }
        e3 = Vector3.Normalize(Vector3.Cross(e1, e2));
        e2 = Vector3.Normalize(Vector3.Cross(e3, e1));

        // Ensure grip at the bottom (local origin (0,0,0) near minZ), tip-up for projectiles, or upright stave for bows.
        var minZ = float.MaxValue;
        var maxZ = float.MinValue;
        for (var i = 0; i < vertices.Count; i++)
        {
            var p = vertices[i];
            if (!float.IsFinite(p.X) || !float.IsFinite(p.Y) || !float.IsFinite(p.Z)) continue;
            var z = Vector3.Dot(p, e1);
            if (z < minZ) minZ = z;
            if (z > maxZ) maxZ = z;
        }

        var len = maxZ - minZ;
        var midZ = (minZ + maxZ) * 0.5f;
        var flip = false;

        if (category == WeaponCategory.Ammo)
        {
            // Skyrim projectile NIFs point forward along +Y with the arrowhead/tip at Y=0 and shaft extending toward -Y.
            // Keep flight direction (+Y) pointing UP (+Z) so arrowheads and bolt tips face up.
            var alignAxis = MathF.Abs(e1.Y) >= MathF.Abs(e1.Z) ? e1.Y : e1.Z;
            if (alignAxis < 0f) flip = true;
        }
        else if (category == WeaponCategory.Bow)
        {
            // Keep bow upright along NIF +Z if mostly vertical, else +Y.
            var alignAxis = MathF.Abs(e1.Z) > 0.5f ? e1.Z : e1.Y;
            if (alignAxis < 0f) flip = true;
        }
        else if (len > 1e-3f)
        {
            // Origin (0,0,0) projects to 0 along e1; if midpoint is negative, origin is in the upper half -> flip.
            if (0f > midZ + 0.03f * len)
            {
                flip = true;
            }
            else if (MathF.Abs(midZ) <= 0.03f * len)
            {
                // Symmetric weapon/staff: prefer NIF +Y (or +Z when mostly vertical).
                var alignAxis = MathF.Abs(e1.Z) > 0.7f ? e1.Z : e1.Y;
                if (alignAxis < 0f) flip = true;
            }
        }

        if (flip)
        {
            e1 = -e1;
            e2 = -e2;
        }

        // Row-vector matrix mapping p -> (dot(p, e2), dot(p, e3), dot(p, e1)).
        var mat = new Matrix4x4(
            e2.X, e3.X, e1.X, 0f,
            e2.Y, e3.Y, e1.Y, 0f,
            e2.Z, e3.Z, e1.Z, 0f,
            0f,   0f,   0f,   1f);

        return float.IsFinite(mat.M11) && float.IsFinite(mat.M22) && float.IsFinite(mat.M33)
            ? mat
            : Matrix4x4.Identity;
    }

    public static void SolveSymmetric3x3Eigen(
        double cxx, double cxy, double cxz, double cyy, double cyz, double czz,
        out Vector3 e1, out Vector3 e2, out Vector3 e3)
    {
        double[,] a =
        {
            { cxx, cxy, cxz },
            { cxy, cyy, cyz },
            { cxz, cyz, czz }
        };
        double[,] v =
        {
            { 1, 0, 0 },
            { 0, 1, 0 },
            { 0, 0, 1 }
        };

        for (var iter = 0; iter < 32; iter++)
        {
            var p = 0;
            var q = 1;
            var maxOff = Math.Abs(a[0, 1]);
            if (Math.Abs(a[0, 2]) > maxOff) { maxOff = Math.Abs(a[0, 2]); p = 0; q = 2; }
            if (Math.Abs(a[1, 2]) > maxOff) { maxOff = Math.Abs(a[1, 2]); p = 1; q = 2; }
            if (maxOff < 1e-12) break;

            var diff = a[q, q] - a[p, p];
            var apq = a[p, q];
            double t;
            if (Math.Abs(apq) < Math.Abs(diff) * 1e-15)
            {
                t = apq / diff;
            }
            else
            {
                var theta = diff / (2.0 * apq);
                t = (theta >= 0.0 ? 1.0 : -1.0) / (Math.Abs(theta) + Math.Sqrt(theta * theta + 1.0));
            }
            var c = 1.0 / Math.Sqrt(1.0 + t * t);
            var s = t * c;
            var tau = s / (1.0 + c);

            a[p, q] = 0;
            a[q, p] = 0;
            a[p, p] -= t * apq;
            a[q, q] += t * apq;

            for (var r = 0; r < 3; r++)
            {
                if (r != p && r != q)
                {
                    var arp = a[r, p];
                    var arq = a[r, q];
                    a[r, p] = a[p, r] = arp - s * (arq + tau * arp);
                    a[r, q] = a[q, r] = arq + s * (arp - tau * arq);
                }
                var vrp = v[r, p];
                var vrq = v[r, q];
                v[r, p] = vrp - s * (vrq + tau * vrp);
                v[r, q] = vrq + s * (vrp - tau * vrq);
            }
        }

        var idx = new[] { 0, 1, 2 };
        Array.Sort(idx, (i, j) => a[j, j].CompareTo(a[i, i]));
        Vector3 Col(int c) => new((float)v[0, c], (float)v[1, c], (float)v[2, c]);
        e1 = Col(idx[0]);
        e2 = Col(idx[1]);
        e3 = Col(idx[2]);
    }

    private static void OrientWeaponForDisplay(List<PreparedShape> shapes, WeaponCategory? category)
    {
        var verts = new List<Vector3>();
        foreach (var ps in shapes)
        {
            if (ps.Shape.MaterialKind == ShapeMaterialKind.EffectGlow && shapes.Count > 1) continue;
            verts.AddRange(ps.Positions);
        }
        if (verts.Count < 2)
        {
            foreach (var ps in shapes) verts.AddRange(ps.Positions);
        }

        var rot = ComputeWeaponOrientationMatrix(verts, category);
        foreach (var ps in shapes)
        {
            for (var i = 0; i < ps.Positions.Length; i++)
            {
                ps.Positions[i] = Vector3.Transform(ps.Positions[i], rot);
            }
        }
    }

    /// <summary>
    /// Computes the display transform for a ring using geometry only (no hardcoded item names).
    /// Returns true if an asymmetric gem/signet was detected and oriented toward the camera at ~25°.
    /// </summary>
    public static bool TryComputeRingOrientationMatrix(IReadOnlyList<Vector3> vertices, out Matrix4x4 rotation, out Vector3 center)
    {
        rotation = Matrix4x4.Identity;
        center = Vector3.Zero;
        if (vertices.Count < 8) return false;

        var minB = new Vector3(float.MaxValue);
        var maxB = new Vector3(float.MinValue);
        var sum = Vector3.Zero;
        var count = 0;
        for (var i = 0; i < vertices.Count; i++)
        {
            var p = vertices[i];
            if (!float.IsFinite(p.X) || !float.IsFinite(p.Y) || !float.IsFinite(p.Z)) continue;
            minB = Vector3.Min(minB, p);
            maxB = Vector3.Max(maxB, p);
            sum += p;
            count++;
        }
        if (count < 8) return false;

        center = (minB + maxB) * 0.5f;
        var mean = sum / count;

        double cxx = 0, cxy = 0, cxz = 0, cyy = 0, cyz = 0, czz = 0;
        for (var i = 0; i < vertices.Count; i++)
        {
            var p = vertices[i];
            if (!float.IsFinite(p.X) || !float.IsFinite(p.Y) || !float.IsFinite(p.Z)) continue;
            var dx = (double)p.X - mean.X;
            var dy = (double)p.Y - mean.Y;
            var dz = (double)p.Z - mean.Z;
            cxx += dx * dx; cxy += dx * dy; cxz += dx * dz;
            cyy += dy * dy; cyz += dy * dz; czz += dz * dz;
        }

        SolveSymmetric3x3Eigen(cxx, cxy, cxz, cyy, cyz, czz, out var e1, out var e2, out var e3);
        // Smallest-variance axis e3 is the ring hole / finger axis; (e1, e2) is the ring plane.
        e3 = Vector3.Normalize(e3);
        var e1Raw = e1 - e3 * Vector3.Dot(e1, e3);
        if (e1Raw.LengthSquared() < 1e-6f) return false;
        e1 = Vector3.Normalize(e1Raw);
        e2 = Vector3.Normalize(Vector3.Cross(e3, e1));

        // Project relative to the ring's inner-band median center (more robust than bbox center for tall settings).
        var dists = new List<(float Dist, float U, float V)>(count);
        for (var i = 0; i < vertices.Count; i++)
        {
            var p = vertices[i];
            if (!float.IsFinite(p.X) || !float.IsFinite(p.Y) || !float.IsFinite(p.Z)) continue;
            var rel = p - center;
            var u = Vector3.Dot(rel, e1);
            var v = Vector3.Dot(rel, e2);
            dists.Add((MathF.Sqrt(u * u + v * v), u, v));
        }
        dists.Sort((a, b) => b.Dist.CompareTo(a.Dist));
        var medianDist = dists[dists.Count / 2].Dist;
        if (medianDist < 1e-4f)
        {
            return false;
        }

        Vector2 gUnit;
        var hasFeature = false;

        // 1) Raised gem / setting: vertices protrude noticeably beyond the circular band radius.
        if (dists[0].Dist >= medianDist * 1.12f)
        {
            var take = Math.Max(4, (int)(dists.Count * 0.15f));
            var gSum = Vector2.Zero;
            for (var i = 0; i < take; i++)
            {
                var len = dists[i].Dist;
                if (len > 1e-4f) gSum += new Vector2(dists[i].U / len, dists[i].V / len);
            }
            var gDir = gSum / take;
            if (gDir.Length() >= 0.35f)
            {
                gUnit = Vector2.Normalize(gDir);
                hasFeature = true;
            }
            else if (dists[0].Dist >= medianDist * 1.15f)
            {
                // 180°-symmetric ornate/twin-crest signet rings cancel out in first-order direction averaging.
                // Use the double-angle nematic vector (cos 2θ, sin 2θ) to align one crest face toward the camera.
                double c2Sum = 0, s2Sum = 0;
                for (var i = 0; i < take; i++)
                {
                    var len = dists[i].Dist;
                    if (len <= 1e-4f) continue;
                    var cu = dists[i].U / len;
                    var sv = dists[i].V / len;
                    c2Sum += cu * cu - sv * sv;
                    s2Sum += 2.0 * cu * sv;
                }
                var c2 = c2Sum / take;
                var s2 = s2Sum / take;
                if (Math.Sqrt(c2 * c2 + s2 * s2) >= 0.25)
                {
                    var theta = 0.5 * Math.Atan2(s2, c2);
                    gUnit = new Vector2((float)Math.Cos(theta), (float)Math.Sin(theta));
                    hasFeature = true;
                }
                else
                {
                    gUnit = Vector2.Zero;
                }
            }
            else
            {
                gUnit = Vector2.Zero;
            }
        }
        else
        {
            gUnit = Vector2.Zero;
        }

        // 2) Flat signet plate / flush bezel: outer radius stays near the band radius,
        //    so detect asymmetry via in-plane centroid shift + angular axial-width or density spike.
        if (!hasFeature)
        {
            var offset = mean - center;
            var offU = Vector3.Dot(offset, e1);
            var offV = Vector3.Dot(offset, e2);
            var offLen = MathF.Sqrt(offU * offU + offV * offV);
            var offRatio = offLen / medianDist;

            if (offRatio >= 0.18f && offLen > 1e-4f)
            {
                const int bins = 16;
                var binCount = new int[bins];
                var binMinZ = new float[bins];
                var binMaxZ = new float[bins];
                for (var b = 0; b < bins; b++)
                {
                    binMinZ[b] = float.MaxValue;
                    binMaxZ[b] = float.MinValue;
                }

                for (var i = 0; i < vertices.Count; i++)
                {
                    var p = vertices[i];
                    if (!float.IsFinite(p.X) || !float.IsFinite(p.Y) || !float.IsFinite(p.Z)) continue;
                    var rel = p - center;
                    var u = Vector3.Dot(rel, e1);
                    var v = Vector3.Dot(rel, e2);
                    var z = Vector3.Dot(rel, e3);
                    var ang = MathF.Atan2(v, u);
                    var b = Math.Clamp((int)((ang + MathF.PI) / (2f * MathF.PI) * bins), 0, bins - 1);
                    binCount[b]++;
                    if (z < binMinZ[b]) binMinZ[b] = z;
                    if (z > binMaxZ[b]) binMaxZ[b] = z;
                }

                var spans = new List<float>(bins);
                var counts = new List<int>(bins);
                for (var b = 0; b < bins; b++)
                {
                    if (binCount[b] <= 0) continue;
                    spans.Add(binMaxZ[b] - binMinZ[b]);
                    counts.Add(binCount[b]);
                }

                if (spans.Count >= 4)
                {
                    spans.Sort();
                    counts.Sort();
                    var medZSpan = MathF.Max(1e-4f, spans[spans.Count / 2]);
                    var maxZSpan = spans[^1];
                    var medBinCount = Math.Max(1, counts[counts.Count / 2]);
                    var maxBinCount = counts[^1];

                    if (maxZSpan / medZSpan >= 1.50f || (float)maxBinCount / medBinCount >= 2.5f)
                    {
                        gUnit = new Vector2(offU / offLen, offV / offLen);
                        hasFeature = true;
                    }
                }
            }
        }

        if (!hasFeature)
        {
            // Plain symmetric circular band — leave default ring tilt unchanged.
            return false;
        }

        // Build ring-plane basis: yRing points toward the gem/signet, zRing is the hole axis, xRing is sideways.
        var yRing = Vector3.Normalize(e1 * gUnit.X + e2 * gUnit.Y);
        var xRing = Vector3.Normalize(Vector3.Cross(yRing, e3));
        var zRing = Vector3.Normalize(Vector3.Cross(xRing, yRing));

        // Map (xRing, yRing, zRing) -> (X, Y, Z), so the gem points straight toward +Y (camera at angle=PI? Note!).
        // Camera at angle=PI looks from -Y toward +Y (Wait: qx = x*cos(PI) = -x, qy = x*sin(PI) + y*cos(PI) = -y, depth = -qy = +y).
        // So +Y points TOWARD the viewer!
        var baseRot = new Matrix4x4(
            xRing.X, yRing.X, zRing.X, 0f,
            xRing.Y, yRing.Y, zRing.Y, 0f,
            xRing.Z, yRing.Z, zRing.Z, 0f,
            0f,      0f,      0f,      1f);

        // Tilt gem upward toward the camera (~32° lift around X) so the top face + band opening are clearly visible,
        // and yaw ~25° around Z so the gem/signet faces the camera at a slight flattering angle showing part of the band.
        var tilt = Matrix4x4.CreateRotationX(-0.56f);
        var yaw = Matrix4x4.CreateRotationZ(-0.44f);
        rotation = baseRot * tilt * yaw;
        return float.IsFinite(rotation.M11) && float.IsFinite(rotation.M22) && float.IsFinite(rotation.M33);
    }

    private static bool OrientJewelryForDisplay(List<PreparedShape> shapes, bool isRing)
    {
        if (isRing)
        {
            var allVerts = new List<Vector3>();
            foreach (var ps in shapes)
            {
                if (ps.Shape.MaterialKind == ShapeMaterialKind.EffectGlow && shapes.Count > 1) continue;
                allVerts.AddRange(ps.Positions);
            }
            if (allVerts.Count == 0)
            {
                foreach (var ps in shapes) allVerts.AddRange(ps.Positions);
            }

            if (TryComputeRingOrientationMatrix(allVerts, out var ringRot, out var ringCenter))
            {
                foreach (var ps in shapes)
                {
                    for (var i = 0; i < ps.Positions.Length; i++)
                    {
                        ps.Positions[i] = Vector3.Transform(ps.Positions[i] - ringCenter, ringRot);
                    }
                }
                return true;
            }
        }

        // Worn jewelry meshes (rings, amulets, circlets) sit at finger/neck/head skeleton coordinates.
        // Recenter on the piece itself (excluding tiny far-away stray pieces) and tilt flat horizontal bands up toward the camera.
        var framingVerts = CollectFramingVertices(shapes, RenderMode.SinglePiece);
        ComputeBoundsOfVertices(framingVerts, out var minB, out var maxB);
        var center = (minB + maxB) * 0.5f;
        var dx = maxB.X - minB.X;
        var dy = maxB.Y - minB.Y;
        var dz = maxB.Z - minB.Z;
        var maxH = MathF.Max(dx, dy);

        // Flat horizontal pieces (rings, circlets, collars) look like thin slivers from straight ahead;
        // tilt them toward the viewer (+Y) around X so the ring opening, band, and gemstone face the camera.
        var shouldTilt = dz < 0.55f * maxH && maxH > 0.05f;
        var tiltAngle = shouldTilt ? -0.78f : -0.18f; // ~45 deg tilt for flat bands, gentle ~10 deg lift otherwise
        var cosT = MathF.Cos(tiltAngle);
        var sinT = MathF.Sin(tiltAngle);

        foreach (var ps in shapes)
        {
            for (var i = 0; i < ps.Positions.Length; i++)
            {
                var p = ps.Positions[i] - center;
                var y = p.Y * cosT - p.Z * sinT;
                var z = p.Y * sinT + p.Z * cosT;
                ps.Positions[i] = new Vector3(p.X, y, z);
            }
        }
        return false;
    }

    private static void OrientIfFlatOrSidewaysShield(List<PreparedShape> shapes, ArmorRenderRequest request)
    {
        if (request.Mode != RenderMode.SinglePiece)
        {
            return;
        }

        if (request.IsShield)
        {
            OrientShieldForDisplay(shapes);
            return;
        }

        ComputeRawBounds(shapes, out var minB, out var maxB);
        var dx = maxB.X - minB.X;
        var dy = maxB.Y - minB.Y;
        var dz = maxB.Z - minB.Z;

        // If a non-shield ground mesh lies flat on XY plane (Z thickness < 35% of X and Y), stand it upright around X
        if (dz < 0.35f * Math.Min(dx, dy) && Math.Min(dx, dy) > 4f)
        {
            foreach (var ps in shapes)
            {
                for (var i = 0; i < ps.Positions.Length; i++)
                {
                    var p = ps.Positions[i];
                    ps.Positions[i] = new Vector3(p.X, -p.Z, p.Y);
                }
            }
        }
    }

    public static bool TryComputeShieldOrientationMatrix(
        IReadOnlyList<Vector3> vertices,
        out Matrix4x4 rotation,
        out Vector3 center)
    {
        rotation = Matrix4x4.Identity;
        center = Vector3.Zero;

        var minB = new Vector3(float.MaxValue);
        var maxB = new Vector3(float.MinValue);
        var sum = Vector3.Zero;
        var count = 0;
        for (var i = 0; i < vertices.Count; i++)
        {
            var p = vertices[i];
            if (!float.IsFinite(p.X) || !float.IsFinite(p.Y) || !float.IsFinite(p.Z)) continue;
            minB = Vector3.Min(minB, p);
            maxB = Vector3.Max(maxB, p);
            sum += p;
            count++;
        }
        if (count < 8) return false;

        center = (minB + maxB) * 0.5f;
        var mean = sum / count;

        double cxx = 0, cxy = 0, cxz = 0, cyy = 0, cyz = 0, czz = 0;
        for (var i = 0; i < vertices.Count; i++)
        {
            var p = vertices[i];
            if (!float.IsFinite(p.X) || !float.IsFinite(p.Y) || !float.IsFinite(p.Z)) continue;
            var dx = (double)p.X - mean.X;
            var dy = (double)p.Y - mean.Y;
            var dz = (double)p.Z - mean.Z;
            cxx += dx * dx; cxy += dx * dy; cxz += dx * dz;
            cyy += dy * dy; cyz += dy * dz; czz += dz * dz;
        }

        SolveSymmetric3x3Eigen(cxx, cxy, cxz, cyy, cyz, czz, out var e1, out var e2, out var e3);
        if (e3.LengthSquared() < 1e-6f || e1.LengthSquared() < 1e-6f) return false;
        e3 = Vector3.Normalize(e3);
        e1 = Vector3.Normalize(e1 - e3 * Vector3.Dot(e1, e3));
        e2 = Vector3.Normalize(Vector3.Cross(e3, e1));

        // Measure extents along all three principal axes to reject near-spherical objects.
        float min1 = float.MaxValue, max1 = float.MinValue;
        float min2 = float.MaxValue, max2 = float.MinValue;
        float min3 = float.MaxValue, max3 = float.MinValue;
        for (var i = 0; i < vertices.Count; i++)
        {
            var p = vertices[i];
            if (!float.IsFinite(p.X) || !float.IsFinite(p.Y) || !float.IsFinite(p.Z)) continue;
            var r = p - center;
            var s1 = Vector3.Dot(r, e1);
            var s2 = Vector3.Dot(r, e2);
            var s3 = Vector3.Dot(r, e3);
            if (s1 < min1) min1 = s1; if (s1 > max1) max1 = s1;
            if (s2 < min2) min2 = s2; if (s2 > max2) max2 = s2;
            if (s3 < min3) min3 = s3; if (s3 > max3) max3 = s3;
        }
        var span1 = max1 - min1;
        var span2 = max2 - min2;
        var span3 = max3 - min3;
        if (span2 < 1e-3f || span3 > 0.85f * span2)
        {
            return false;
        }

        // Ensure e1 is the longer axis in the shield plane (PCA eigen-ordering is preserved when non-degenerate,
        // so this also covers near-tie swaps cleanly).
        if (span2 > span1)
        {
            (e1, e2) = (e2, e1);
            (min1, min2) = (min2, min1);
            (max1, max2) = (max2, max1);
            (span1, span2) = (span2, span1);
        }

        // Front/back disambiguation:
        // Skyrim shields lying mostly flat (|e3.Z| >= 0.35) mount with the front facing -Z (straps/handle on +Z).
        // Upright shields keep their original +Y facing.
        var isMostlyFlat = MathF.Abs(e3.Z) >= 0.35f;
        var yNew = e3;
        if (isMostlyFlat)
        {
            if (yNew.Z > 0f) yNew = -yNew;
        }
        else
        {
            if (yNew.Y < 0f) yNew = -yNew;
        }

        // Upright axis: default to the mesh's own equipped up direction projected onto the shield plane.
        var refUp = isMostlyFlat ? Vector3.UnitY : Vector3.UnitZ;
        var equippedUp = refUp - yNew * Vector3.Dot(refUp, yNew);
        if (equippedUp.LengthSquared() < 1e-6f)
        {
            equippedUp = e1;
        }
        equippedUp = Vector3.Normalize(equippedUp);
        var equippedRight = Vector3.Normalize(Vector3.Cross(yNew, equippedUp));
        var zNew = equippedUp;

        // Elongated-shield refinement (long side >= 1.12x short side, measured in the shield plane with PCA):
        // only rotate if the long axis sits > 20 degrees from equipped up AND either the shield lies wider
        // than tall (eqAspect < 1.0) or aligning to PCA improves elongation substantially (eqAspect < 0.75 * aspect),
        // so dense asymmetric detail cannot tilt an already-upright shield.
        var aspect = span1 / span2;
        if (aspect >= 1.12f)
        {
            var angleDeg = MathF.Acos(Math.Clamp(MathF.Abs(Vector3.Dot(e1, equippedUp)), 0f, 1f)) * (180f / MathF.PI);
            if (angleDeg > 20f)
            {
                float minEqU = float.MaxValue, maxEqU = float.MinValue;
                float minEqR = float.MaxValue, maxEqR = float.MinValue;
                for (var i = 0; i < vertices.Count; i++)
                {
                    var p = vertices[i];
                    if (!float.IsFinite(p.X) || !float.IsFinite(p.Y) || !float.IsFinite(p.Z)) continue;
                    var r = p - center;
                    var su = Vector3.Dot(r, equippedUp);
                    var sr = Vector3.Dot(r, equippedRight);
                    if (su < minEqU) minEqU = su;
                    if (su > maxEqU) maxEqU = su;
                    if (sr < minEqR) minEqR = sr;
                    if (sr > maxEqR) maxEqR = sr;
                }
                var hEq = maxEqU - minEqU;
                var wEq = maxEqR - minEqR;
                var eqAspect = wEq > 1e-4f ? hEq / wEq : float.MaxValue;

                if (eqAspect < 1.0f || eqAspect < 0.75f * aspect)
                {
                    if (angleDeg <= 75f)
                    {
                        // Unambiguous tilt: take the smaller rotation from the mesh's own equipped up.
                        zNew = Vector3.Dot(e1, equippedUp) >= 0f ? e1 : -e1;
                    }
                    else
                    {
                        // Close to 90 degrees (ambiguous): put the wider half on top and the narrower end down.
                        var mid1 = 0.5f * (min1 + max1);
                        var posOuterMin = float.MaxValue;
                        var posOuterMax = float.MinValue;
                        var posOuterCount = 0;
                        var negOuterMin = float.MaxValue;
                        var negOuterMax = float.MinValue;
                        var negOuterCount = 0;

                        var posAllMin = float.MaxValue;
                        var posAllMax = float.MinValue;
                        var negAllMin = float.MaxValue;
                        var negAllMax = float.MinValue;

                        for (var i = 0; i < vertices.Count; i++)
                        {
                            var p = vertices[i];
                            if (!float.IsFinite(p.X) || !float.IsFinite(p.Y) || !float.IsFinite(p.Z)) continue;
                            var r = p - center;
                            var s1 = Vector3.Dot(r, e1);
                            var s2 = Vector3.Dot(r, e2);

                            if (s1 >= mid1)
                            {
                                if (s2 < posAllMin) posAllMin = s2;
                                if (s2 > posAllMax) posAllMax = s2;
                                if (s1 >= mid1 + 0.15f * span1)
                                {
                                    if (s2 < posOuterMin) posOuterMin = s2;
                                    if (s2 > posOuterMax) posOuterMax = s2;
                                    posOuterCount++;
                                }
                            }
                            else
                            {
                                if (s2 < negAllMin) negAllMin = s2;
                                if (s2 > negAllMax) negAllMax = s2;
                                if (s1 <= mid1 - 0.15f * span1)
                                {
                                    if (s2 < negOuterMin) negOuterMin = s2;
                                    if (s2 > negOuterMax) negOuterMax = s2;
                                    negOuterCount++;
                                }
                            }
                        }

                        var useOuter = posOuterCount >= 3 && negOuterCount >= 3;
                        var posWidth = useOuter ? (posOuterMax - posOuterMin) : (posAllMax > posAllMin ? posAllMax - posAllMin : 0f);
                        var negWidth = useOuter ? (negOuterMax - negOuterMin) : (negAllMax > negAllMin ? negAllMax - negAllMin : 0f);
                        var maxHalfWidth = MathF.Max(posWidth, negWidth);
                        if (maxHalfWidth > 1e-4f && MathF.Abs(posWidth - negWidth) / maxHalfWidth > 0.05f)
                        {
                            zNew = posWidth > negWidth ? e1 : -e1;
                        }
                        else
                        {
                            // Both halves about equally wide: always rotate deterministically toward equippedRight.
                            zNew = Vector3.Dot(e1, equippedRight) >= 0f ? e1 : -e1;
                        }
                    }
                }
            }
        }

        // Right-handed basis (det = +1, no mirroring): X = Y × Z so +Y faces the camera and +Z points up.
        var xNew = Vector3.Normalize(Vector3.Cross(yNew, zNew));
        zNew = Vector3.Normalize(Vector3.Cross(xNew, yNew));

        rotation = new Matrix4x4(
            xNew.X, yNew.X, zNew.X, 0f,
            xNew.Y, yNew.Y, zNew.Y, 0f,
            xNew.Z, yNew.Z, zNew.Z, 0f,
            0f,     0f,     0f,     1f);
        return float.IsFinite(rotation.M11) && float.IsFinite(rotation.M22) && float.IsFinite(rotation.M33);
    }

    private static void OrientShieldForDisplay(List<PreparedShape> shapes)
    {
        var allVerts = new List<Vector3>();
        foreach (var ps in shapes)
        {
            if (ps.Shape.MaterialKind == ShapeMaterialKind.EffectGlow && shapes.Count > 1) continue;
            allVerts.AddRange(ps.Positions);
        }
        if (allVerts.Count == 0)
        {
            foreach (var ps in shapes) allVerts.AddRange(ps.Positions);
        }

        if (!TryComputeShieldOrientationMatrix(allVerts, out var rot, out var center))
        {
            return;
        }

        foreach (var ps in shapes)
        {
            for (var i = 0; i < ps.Positions.Length; i++)
            {
                ps.Positions[i] = Vector3.Transform(ps.Positions[i] - center, rot);
            }
        }
    }

    private static void ComputeRawBounds(List<PreparedShape> shapes, out Vector3 minB, out Vector3 maxB)
    {
        minB = new Vector3(float.MaxValue);
        maxB = new Vector3(float.MinValue);
        var any = false;

        foreach (var ps in shapes)
        {
            if (ps.Shape.MaterialKind == ShapeMaterialKind.EffectGlow && shapes.Count > 1)
            {
                continue;
            }

            foreach (var p in ps.Positions)
            {
                if (!float.IsFinite(p.X) || !float.IsFinite(p.Y) || !float.IsFinite(p.Z)) continue;
                minB = Vector3.Min(minB, p);
                maxB = Vector3.Max(maxB, p);
                any = true;
            }
        }

        if (!any)
        {
            minB = -Vector3.One;
            maxB = Vector3.One;
        }
    }

    /// <summary>
    /// Detects non-weapon placeholder meshes such as flat 1–4 triangle discs/planes (e.g. unarmed grips)
    /// or sub-1.5-unit dummy stubs so they show "No visible weapon model" instead of rendering a disc.
    /// </summary>
    public static bool IsPlaceholderFlatWeaponMesh(IReadOnlyList<ExtractedShape> shapes)
    {
        if (shapes.Count == 0) return true;
        var totalTris = 0;
        var minB = new Vector3(float.MaxValue);
        var maxB = new Vector3(float.MinValue);
        var any = false;

        for (var s = 0; s < shapes.Count; s++)
        {
            var sh = shapes[s];
            totalTris += sh.Triangles.Length / 3;
            for (var i = 0; i < sh.Positions.Length; i++)
            {
                var p = sh.Positions[i];
                if (!float.IsFinite(p.X) || !float.IsFinite(p.Y) || !float.IsFinite(p.Z)) continue;
                minB = Vector3.Min(minB, p);
                maxB = Vector3.Max(maxB, p);
                any = true;
            }
        }

        if (!any) return true;
        return IsPlaceholderFlatWeaponMesh(totalTris, minB, maxB);
    }

    public static bool IsPlaceholderFlatWeaponMesh(int totalTriangles, Vector3 minB, Vector3 maxB)
    {
        if (totalTriangles <= 0) return true;
        var extents = new[]
        {
            MathF.Max(0f, maxB.X - minB.X),
            MathF.Max(0f, maxB.Y - minB.Y),
            MathF.Max(0f, maxB.Z - minB.Z)
        };
        Array.Sort(extents);
        var eMin = extents[0];
        var eMax = extents[2];
        return (totalTriangles <= 4 && eMin < 0.05f) || eMax < 1.5f;
    }

    /// <summary>
    /// Computes the projected 2D screen bounds of already-oriented vertices using the exact same framing
    /// math as rendering, so tests can verify clear margins on every edge.
    /// </summary>
    public static void ComputeProjectedMarginBounds(
        IReadOnlyList<Vector3> rotatedVertices,
        int width,
        int height,
        float angle,
        RenderMode mode,
        out float minScreenX,
        out float maxScreenX,
        out float minScreenY,
        out float maxScreenY)
    {
        var minB = new Vector3(float.MaxValue);
        var maxB = new Vector3(float.MinValue);
        var any = false;
        for (var i = 0; i < rotatedVertices.Count; i++)
        {
            var p = rotatedVertices[i];
            if (!float.IsFinite(p.X) || !float.IsFinite(p.Y) || !float.IsFinite(p.Z)) continue;
            minB = Vector3.Min(minB, p);
            maxB = Vector3.Max(maxB, p);
            any = true;
        }
        if (!any)
        {
            minScreenX = maxScreenX = width * 0.5f;
            minScreenY = maxScreenY = height * 0.5f;
            return;
        }

        var center = (minB + maxB) * 0.5f;
        var ca = MathF.Cos(angle);
        var sa = MathF.Sin(angle);
        var minQx = float.MaxValue;
        var maxQx = float.MinValue;
        var minQz = float.MaxValue;
        var maxQz = float.MinValue;
        for (var i = 0; i < rotatedVertices.Count; i++)
        {
            var p = rotatedVertices[i];
            if (!float.IsFinite(p.X) || !float.IsFinite(p.Y) || !float.IsFinite(p.Z)) continue;
            var qx = (p.X - center.X) * ca - (p.Y - center.Y) * sa;
            var qz = p.Z - center.Z;
            if (qx < minQx) minQx = qx;
            if (qx > maxQx) maxQx = qx;
            if (qz < minQz) minQz = qz;
            if (qz > maxQz) maxQz = qz;
        }

        var midQx = (minQx + maxQx) * 0.5f;
        center = new Vector3(center.X + midQx * ca, center.Y - midQx * sa, center.Z + (minQz + maxQz) * 0.5f);

        var halfProjX = Math.Max(0.5f, (maxQx - minQx) * 0.5f);
        var halfProjZ = Math.Max(0.5f, (maxQz - minQz) * 0.5f);
        var fillFactor = mode == RenderMode.Weapon ? 0.82f : 0.92f;
        var halfFill = fillFactor * 0.5f;
        var scale = Math.Min(height * halfFill / halfProjZ, width * halfFill / halfProjX);

        var halfW = width * 0.5f;
        var halfH = height * 0.5f;
        minScreenX = float.MaxValue;
        maxScreenX = float.MinValue;
        minScreenY = float.MaxValue;
        maxScreenY = float.MinValue;
        for (var i = 0; i < rotatedVertices.Count; i++)
        {
            var p = rotatedVertices[i];
            if (!float.IsFinite(p.X) || !float.IsFinite(p.Y) || !float.IsFinite(p.Z)) continue;
            var rel = p - center;
            var qx = rel.X * ca - rel.Y * sa;
            var sx = halfW + qx * scale;
            var sy = halfH - rel.Z * scale;
            if (sx < minScreenX) minScreenX = sx;
            if (sx > maxScreenX) maxScreenX = sx;
            if (sy < minScreenY) minScreenY = sy;
            if (sy > maxScreenY) maxScreenY = sy;
        }
    }

    /// <summary>
    /// Returns a vertex mask excluding tiny far-away stray connected components (e.g. a stray detached ring
    /// floating far from an amulet) while preserving real multi-part meshes such as pairs of boots or gauntlets.
    /// </summary>
    public static bool[] ComputeFramingVertexMask(
        IReadOnlyList<Vector3> positions,
        IReadOnlyList<int> triangles)
    {
        var count = positions.Count;
        var keep = new bool[count];
        for (var i = 0; i < count; i++)
        {
            var p = positions[i];
            keep[i] = float.IsFinite(p.X) && float.IsFinite(p.Y) && float.IsFinite(p.Z);
        }
        if (count < 4 || triangles.Count < 3) return keep;

        // Weld nearly identical positions so split UV seams belong to the same connected component.
        var posArray = new Vector3[count];
        for (var i = 0; i < count; i++) posArray[i] = positions[i];
        BuildWeldedVertexGroups(posArray, out var groups, out var groupCount);
        if (groupCount <= 1) return keep;

        var parent = new int[groupCount];
        for (var g = 0; g < groupCount; g++) parent[g] = g;
        int Find(int x)
        {
            while (parent[x] != x)
            {
                parent[x] = parent[parent[x]];
                x = parent[x];
            }
            return x;
        }
        void Union(int a, int b)
        {
            var ra = Find(a);
            var rb = Find(b);
            if (ra != rb) parent[ra] = rb;
        }

        for (var t = 0; t + 2 < triangles.Count; t += 3)
        {
            var i0 = triangles[t];
            var i1 = triangles[t + 1];
            var i2 = triangles[t + 2];
            if ((uint)i0 >= (uint)count || (uint)i1 >= (uint)count || (uint)i2 >= (uint)count) continue;
            Union(groups[i0], groups[i1]);
            Union(groups[i1], groups[i2]);
        }

        var compMin = new Dictionary<int, Vector3>();
        var compMax = new Dictionary<int, Vector3>();
        for (var i = 0; i < count; i++)
        {
            if (!keep[i]) continue;
            var root = Find(groups[i]);
            var p = positions[i];
            if (compMin.TryGetValue(root, out var mn))
            {
                compMin[root] = Vector3.Min(mn, p);
                compMax[root] = Vector3.Max(compMax[root], p);
            }
            else
            {
                compMin[root] = p;
                compMax[root] = p;
            }
        }
        if (compMin.Count <= 1) return keep;

        var mainRoot = -1;
        var maxDiag = 0f;
        var mainCenter = Vector3.Zero;
        foreach (var kv in compMin)
        {
            var d = Vector3.Distance(kv.Value, compMax[kv.Key]);
            if (d > maxDiag)
            {
                maxDiag = d;
                mainRoot = kv.Key;
                mainCenter = (kv.Value + compMax[kv.Key]) * 0.5f;
            }
        }
        if (maxDiag < 1e-4f) return keep;

        var excludedRoots = new HashSet<int>();
        foreach (var kv in compMin)
        {
            if (kv.Key == mainRoot) continue;
            var diag = Vector3.Distance(kv.Value, compMax[kv.Key]);
            var ctr = (kv.Value + compMax[kv.Key]) * 0.5f;
            var dist = Vector3.Distance(ctr, mainCenter);
            if (diag < 0.25f * maxDiag && dist > 1.20f * maxDiag)
            {
                excludedRoots.Add(kv.Key);
            }
        }
        if (excludedRoots.Count == 0) return keep;

        for (var i = 0; i < count; i++)
        {
            if (keep[i] && excludedRoots.Contains(Find(groups[i])))
            {
                keep[i] = false;
            }
        }
        return keep;
    }

    private static List<Vector3> CollectFramingVertices(List<PreparedShape> shapes, RenderMode mode)
    {
        var candidates = new List<PreparedShape>(shapes.Count);
        foreach (var ps in shapes)
        {
            if (ps.Shape.MaterialKind == ShapeMaterialKind.EffectGlow && shapes.Count > 1) continue;
            candidates.Add(ps);
        }
        if (candidates.Count == 0) candidates.AddRange(shapes);

        // Full-set renders always frame the entire body and worn pieces.
        if (mode != RenderMode.SinglePiece && mode != RenderMode.Weapon)
        {
            var all = new List<Vector3>();
            foreach (var ps in candidates)
            {
                foreach (var p in ps.Positions)
                {
                    if (float.IsFinite(p.X) && float.IsFinite(p.Y) && float.IsFinite(p.Z)) all.Add(p);
                }
            }
            return all;
        }

        // Step A: exclude tiny far-away whole shapes relative to the largest shape.
        var shapeStats = new List<(PreparedShape Ps, Vector3 Center, float Diag)>(candidates.Count);
        var maxShapeDiag = 0f;
        var mainShapeCenter = Vector3.Zero;
        foreach (var ps in candidates)
        {
            var mn = new Vector3(float.MaxValue);
            var mx = new Vector3(float.MinValue);
            var any = false;
            foreach (var p in ps.Positions)
            {
                if (!float.IsFinite(p.X) || !float.IsFinite(p.Y) || !float.IsFinite(p.Z)) continue;
                mn = Vector3.Min(mn, p);
                mx = Vector3.Max(mx, p);
                any = true;
            }
            if (!any) continue;
            var diag = Vector3.Distance(mn, mx);
            var ctr = (mn + mx) * 0.5f;
            shapeStats.Add((ps, ctr, diag));
            if (diag > maxShapeDiag)
            {
                maxShapeDiag = diag;
                mainShapeCenter = ctr;
            }
        }

        var keptShapes = new List<PreparedShape>(shapeStats.Count);
        foreach (var st in shapeStats)
        {
            var dist = Vector3.Distance(st.Center, mainShapeCenter);
            if (shapeStats.Count > 1 && maxShapeDiag > 1e-4f && st.Diag < 0.30f * maxShapeDiag && dist > 1.20f * maxShapeDiag)
            {
                continue;
            }
            keptShapes.Add(st.Ps);
        }
        if (keptShapes.Count == 0) keptShapes.AddRange(candidates);

        // Step B: across the remaining shapes, exclude tiny far-away connected components.
        var combinedPos = new List<Vector3>();
        var combinedTris = new List<int>();
        foreach (var ps in keptShapes)
        {
            var vBase = combinedPos.Count;
            combinedPos.AddRange(ps.Positions);
            var tris = ps.Shape.Triangles;
            for (var i = 0; i < tris.Length; i++)
            {
                combinedTris.Add(tris[i] + vBase);
            }
        }

        var mask = ComputeFramingVertexMask(combinedPos, combinedTris);
        var result = new List<Vector3>(combinedPos.Count);
        for (var i = 0; i < combinedPos.Count; i++)
        {
            if (mask[i]) result.Add(combinedPos[i]);
        }

        if (result.Count == 0)
        {
            foreach (var p in combinedPos)
            {
                if (float.IsFinite(p.X) && float.IsFinite(p.Y) && float.IsFinite(p.Z)) result.Add(p);
            }
        }
        return result;
    }

    private static void ComputeBoundsOfVertices(IReadOnlyList<Vector3> verts, out Vector3 minB, out Vector3 maxB)
    {
        minB = new Vector3(float.MaxValue);
        maxB = new Vector3(float.MinValue);
        var any = false;
        for (var i = 0; i < verts.Count; i++)
        {
            var p = verts[i];
            if (!float.IsFinite(p.X) || !float.IsFinite(p.Y) || !float.IsFinite(p.Z)) continue;
            minB = Vector3.Min(minB, p);
            maxB = Vector3.Max(maxB, p);
            any = true;
        }
        if (!any)
        {
            minB = -Vector3.One;
            maxB = Vector3.One;
        }
    }

    private static void ComputeBoundsAndFraming(
        List<PreparedShape> shapes,
        int ssaaW,
        int ssaaH,
        RenderMode mode,
        float angle,
        out Vector3 center,
        out float scale,
        bool isJewelry = false)
    {
        var framingVerts = CollectFramingVertices(shapes, mode);
        ComputeBoundsOfVertices(framingVerts, out var minB, out var maxB);
        center = (minB + maxB) * 0.5f;

        // Project every framing vertex at the actual viewing angle.
        // Weapons use 82% fill (9% margin on every side), jewelry 84% (8% margin, allowing small rings to zoom in cleanly),
        // and armor stays at 92%.
        var ca = MathF.Cos(angle);
        var sa = MathF.Sin(angle);
        var minQx = float.MaxValue;
        var maxQx = float.MinValue;
        var minQz = float.MaxValue;
        var maxQz = float.MinValue;
        var any = false;

        foreach (var p in framingVerts)
        {
            if (!float.IsFinite(p.X) || !float.IsFinite(p.Y) || !float.IsFinite(p.Z)) continue;
            var qx = (p.X - center.X) * ca - (p.Y - center.Y) * sa;
            var qz = p.Z - center.Z;
            if (qx < minQx) minQx = qx;
            if (qx > maxQx) maxQx = qx;
            if (qz < minQz) minQz = qz;
            if (qz > maxQz) maxQz = qz;
            any = true;
        }

        if (!any)
        {
            scale = 1f;
            return;
        }

        // Recenter horizontally on the projected silhouette so asymmetrical pauldrons/shields stay balanced.
        var midQx = (minQx + maxQx) * 0.5f;
        center = new Vector3(center.X + midQx * ca, center.Y - midQx * sa, center.Z + (minQz + maxQz) * 0.5f);

        var minHalf = isJewelry ? 0.05f : 0.5f;
        var halfProjX = Math.Max(minHalf, (maxQx - minQx) * 0.5f);
        var halfProjZ = Math.Max(minHalf, (maxQz - minQz) * 0.5f);
        var fillFactor = mode == RenderMode.Weapon ? 0.82f : (isJewelry ? 0.84f : 0.92f);
        var halfFill = fillFactor * 0.5f;
        scale = Math.Min(ssaaH * halfFill / halfProjZ, ssaaW * halfFill / halfProjX);
    }

    private sealed class TransformedShapeData
    {
        public required PreparedShape Source;
        public required Vector3[] Q;
        public required Vector3[] SmoothNormals;
        public required Vector3[] BackSmoothNormals;
        public required Vector3[] FaceNormals;
        public required Vector3[] Edge1;
        public required Vector3[] Edge2;
        public required float[] ScreenX;
        public required float[] ScreenY;
        public required float[] Depth;
    }

    private byte[] RenderSingleAngleJpeg(
        List<PreparedShape> shapes,
        float angle,
        int outWidth,
        int outHeight,
        Vector3 center,
        float scale)
    {
        var W = outWidth * 2;
        var H = outHeight * 2;
        var ca = MathF.Cos(angle);
        var sa = MathF.Sin(angle);

        var transformed = new List<TransformedShapeData>(shapes.Count);
        foreach (var ps in shapes)
        {
            var pos = ps.Positions;
            var vCount = pos.Length;
            var q = new Vector3[vCount];
            var sx = new float[vCount];
            var sy = new float[vCount];
            var dp = new float[vCount];
            var halfW = W * 0.5f;
            var halfH = H * 0.5f;

            for (var i = 0; i < vCount; i++)
            {
                var p = pos[i] - center;
                var qx = p.X * ca - p.Y * sa;
                var qy = p.X * sa + p.Y * ca;
                var qz = p.Z;
                q[i] = new Vector3(qx, qy, qz);
                sx[i] = halfW + qx * scale;
                sy[i] = halfH - qz * scale;
                dp[i] = -qy;
            }

            var tris = ps.Shape.Triangles;
            var triCount = tris.Length / 3;
            var fn = new Vector3[triCount];
            var e1Arr = new Vector3[triCount];
            var e2Arr = new Vector3[triCount];
            var frontAccum = new Vector3[ps.WeldedGroupCount];
            var backAccum = new Vector3[ps.WeldedGroupCount];
            var groups = ps.WeldedGroups;

            for (var t = 0; t < triCount; t++)
            {
                var i0 = tris[t * 3];
                var i1 = tris[t * 3 + 1];
                var i2 = tris[t * 3 + 2];
                var e1 = q[i1] - q[i0];
                var e2 = q[i2] - q[i0];
                var n = Vector3.Cross(e1, e2);
                e1Arr[t] = e1;
                e2Arr[t] = e2;
                fn[t] = n;
                // Keep front-facing and back-facing normal sums separate so coplanar inner/outer
                // cloth shells never cancel each other's smooth normals.
                var acc = n.Y > 0f ? backAccum : frontAccum;
                acc[groups[i0]] += n;
                acc[groups[i1]] += n;
                acc[groups[i2]] += n;
            }

            for (var g = 0; g < frontAccum.Length; g++)
            {
                var fLen = frontAccum[g].Length();
                var bLen = backAccum[g].Length();
                var fNorm = fLen > 1e-9f ? frontAccum[g] / fLen : (bLen > 1e-9f ? backAccum[g] / bLen : new Vector3(0f, -1f, 0f));
                var bNorm = bLen > 1e-9f ? backAccum[g] / bLen : fNorm;
                frontAccum[g] = fNorm;
                backAccum[g] = bNorm;
            }

            var smooth = new Vector3[vCount];
            var backSmooth = new Vector3[vCount];
            for (var i = 0; i < vCount; i++)
            {
                smooth[i] = frontAccum[groups[i]];
                backSmooth[i] = backAccum[groups[i]];
            }

            transformed.Add(new TransformedShapeData
            {
                Source = ps,
                Q = q,
                SmoothNormals = smooth,
                BackSmoothNormals = backSmooth,
                FaceNormals = fn,
                Edge1 = e1Arr,
                Edge2 = e2Arr,
                ScreenX = sx,
                ScreenY = sy,
                Depth = dp
            });
        }

        var pixelCount = W * H;
        const int GStride = 14;
        // Owned reusable scratch buffers instead of ArrayPool.Shared (which retains LOH arrays indefinitely).
        var (Z, G, outRgb) = RentScratchBuffers(pixelCount, GStride);
        Array.Fill(Z, -1e9f, 0, pixelCount);
        Array.Clear(G, 0, pixelCount * GStride);

        var parallelOpts = new ParallelOptions { MaxDegreeOfParallelism = GetRenderCoreLimit() };
        var numBands = Math.Clamp(parallelOpts.MaxDegreeOfParallelism * 2, 4, 32);
        var bandHeight = (H + numBands - 1) / numBands;

        // Pass 1: Opaque and Alpha-Test Cutout shapes
        var opaqueShapes = transformed.Where(t => !t.Source.Shape.IsAlphaBlended).ToArray();
        Parallel.For(0, numBands, parallelOpts, band =>
        {
            var bandY0 = band * bandHeight;
            var bandY1 = Math.Min(H, bandY0 + bandHeight);
            if (bandY0 >= bandY1) return;

            foreach (var td in opaqueShapes)
            {
                RasterizeShapeInBand(td, W, bandY0, bandY1, ca, sa, Z, G, isAdditiveOverlay: false);
            }
        });

        // Pass 2: Alpha-blended / BSEffectShaderProperty glow overlays
        var overlayShapes = transformed.Where(t => t.Source.Shape.IsAlphaBlended).ToArray();
        if (overlayShapes.Length > 0)
        {
            Parallel.For(0, numBands, parallelOpts, band =>
            {
                var bandY0 = band * bandHeight;
                var bandY1 = Math.Min(H, bandY0 + bandHeight);
                if (bandY0 >= bandY1) return;

                foreach (var td in overlayShapes)
                {
                    RasterizeShapeInBand(td, W, bandY0, bandY1, ca, sa, Z, G, isAdditiveOverlay: true);
                }
            });
        }

        // Pass 3: Deferred lighting + screen-space depth crease AO + tonemap + #44443f background
        // Precompute light directions & half-vectors (camera V = [0, -1, 0])
        var V = new Vector3(0f, -1f, 0f);
        ReadOnlySpan<(Vector3 Dir, Vector3 Col)> lights =
        [
            (Vector3.Normalize(new Vector3(0.50f, -0.75f, 0.62f)), new Vector3(3.55f, 3.35f, 3.05f)),
            (Vector3.Normalize(new Vector3(-0.85f, -0.45f, 0.25f)), new Vector3(1.15f, 1.30f, 1.55f)),
            (Vector3.Normalize(new Vector3(-0.42f, 0.78f, 0.52f)), new Vector3(2.85f, 2.98f, 3.35f)),
            (Vector3.Normalize(new Vector3(0.75f, 0.60f, 0.35f)), new Vector3(1.85f, 1.72f, 1.58f))
        ];

        var lightDirs = new Vector3[lights.Length];
        var lightHalfs = new Vector3[lights.Length];
        var lightCols = new Vector3[lights.Length];
        var lightHV5 = new float[lights.Length];
        for (var i = 0; i < lights.Length; i++)
        {
            lightDirs[i] = lights[i].Dir;
            lightHalfs[i] = Vector3.Normalize(lights[i].Dir + V);
            lightCols[i] = lights[i].Col;
            var hv = Math.Max(0f, Vector3.Dot(lightHalfs[i], V));
            var om = 1f - hv;
            lightHV5[i] = om * om * om * om * om;
        }

        Span<int> radii = [6, 14, 30];
        var aoOffsets = new (int Dx, int Dy)[24];
        var aoIdx = 0;
        foreach (var rad in radii)
        {
            for (var an = 0; an < 8; an++)
            {
                var theta = an * MathF.PI * 0.25f;
                aoOffsets[aoIdx++] = ((int)MathF.Round(rad * MathF.Cos(theta)), (int)MathF.Round(rad * MathF.Sin(theta)));
            }
        }

        // Background matches card stage #2f3335 (sRGB 47, 51, 53) at edges so images fill cards with no dark side bars,
        // with a subtle studio center lift so dark armors remain clearly readable.
        const float bgR = 47f / 255f;
        const float bgG = 51f / 255f;
        const float bgB = 53f / 255f;
        Parallel.For(0, H, parallelOpts, y =>
        {
            var nyBg = (y - H * 0.46f) / H;
            for (var x = 0; x < W; x++)
            {
                var px = y * W + x;
                var go = px * GStride;
                var outOff = px * 3;

                if (G[go + 13] <= 0f)
                {
                    var nxBg = (x - W * 0.5f) / W;
                    var dist = Math.Clamp(MathF.Sqrt(nxBg * nxBg + nyBg * nyBg) * 1.45f, 0f, 1f);
                    var lift = (1f - dist) * 0.036f;
                    var rBg = bgR + lift;
                    var gBg = bgG + lift;
                    var bBg = bgB + lift;

                    // Composite additive EffectGlow emissions over the studio background without turning
                    // transparent or black corners of additive billboards into opaque black boxes.
                    var emR = G[go + 10];
                    var emG = G[go + 11];
                    var emB = G[go + 12];
                    if (emR > 0f || emG > 0f || emB > 0f)
                    {
                        rBg = Math.Clamp(rBg + TonemapAcesSrgb(emR * 0.92f), 0f, 1f);
                        gBg = Math.Clamp(gBg + TonemapAcesSrgb(emG * 0.92f), 0f, 1f);
                        bBg = Math.Clamp(bBg + TonemapAcesSrgb(emB * 0.92f), 0f, 1f);
                    }

                    outRgb[outOff] = rBg;
                    outRgb[outOff + 1] = gBg;
                    outRgb[outOff + 2] = bBg;
                    continue;
                }

                var alb = new Vector3(G[go], G[go + 1], G[go + 2]);
                var N = new Vector3(G[go + 3], G[go + 4], G[go + 5]);
                var nLen = N.Length();
                N = nLen > 1e-6f ? N / nLen : V;

                var ro = Math.Clamp(G[go + 6], 0.08f, 1f);
                var me = Math.Clamp(G[go + 7], 0f, 1f);
                var ao = Math.Clamp(G[go + 8], 0f, 1f);
                var sp = Math.Clamp(G[go + 9], 0.001f, 1f);
                var em = new Vector3(G[go + 10], G[go + 11], G[go + 12]);

                // Screen-space depth crease occlusion
                var zCenter = Z[px];
                if (zCenter > -1e8f)
                {
                    var occ = 0f;
                    for (var k = 0; k < 24; k++)
                    {
                        var sx = x - aoOffsets[k].Dx;
                        var sy = y - aoOffsets[k].Dy;
                        if ((uint)sx >= (uint)W || (uint)sy >= (uint)H) continue;
                        var spx = sy * W + sx;
                        if (G[spx * GStride + 13] <= 0f) continue;
                        var df = Z[spx] - zCenter;
                        if (df > 0.15f && df < 9f)
                        {
                            occ += Math.Clamp((df - 0.15f) / 2.2f, 0f, 1f) * (1f / 24f);
                        }
                    }
                    ao *= 1f - Math.Clamp(occ * 1.5f, 0f, 0.8f);
                }

                var nv = Math.Clamp(-N.Y, 0.03f, 1f);
                var f0 = new Vector3(sp * (1f - me)) + alb * me;
                var dif = alb * (1f - me);
                var rad = Vector3.Zero;

                var ro2 = ro * ro;
                var a2 = ro2 * ro2;
                var kk = (ro + 1f) * (ro + 1f) * 0.125f;
                var aoTerm = 0.35f + 0.65f * ao;

                for (var li = 0; li < lightDirs.Length; li++)
                {
                    var nl = Math.Clamp(Vector3.Dot(N, lightDirs[li]), 0f, 1f);
                    if (nl <= 0f) continue;
                    var nh = Math.Clamp(Vector3.Dot(N, lightHalfs[li]), 0f, 1f);
                    var denom = nh * nh * (a2 - 1f) + 1f;
                    var D = a2 / (MathF.PI * denom * denom + 1e-9f);
                    var vis = 1f / (4f * (nl * (1f - kk) + kk) * (nv * (1f - kk) + kk));
                    var fr = f0 + (Vector3.One - f0) * lightHV5[li];
                    var brdf = dif * (1f / MathF.PI) + fr * (D * vis);
                    rad += brdf * (nl * aoTerm) * lightCols[li];
                }

                // Sky / horizon reflection + ambient hemisphere
                var rf = 2f * (-N.Y) * N - V;
                var up = rf.Z;
                var skyBase = up > 0f ? 0.34f + 0.55f * up : 0.34f + 0.20f * up;
                var bandTerm = (up - 0.45f) / 0.18f;
                var horizon = 0.9f * MathF.Exp(-bandTerm * bandTerm) * Math.Clamp(rf.X * 0.7f - rf.Y * 0.5f + 0.3f, 0f, 1f);
                var env = (skyBase + horizon) * (1f - ro) + (0.36f - 0.14f * me) * ro;

                var omNv = 1f - nv;
                var omNv5 = omNv * omNv * omNv * omNv * omNv;
                var maxSmoothF0 = Vector3.Max(new Vector3(1f - ro), f0);
                var envFresnel = f0 + (maxSmoothF0 - f0) * omNv5;

                rad += dif * ((0.42f + 0.22f * N.Z) * ao) + envFresnel * (env * ao);
                rad += em;

                // ACES Filmic tonemap + sRGB gamma
                rad *= 0.92f;
                outRgb[outOff] = TonemapAcesSrgb(rad.X);
                outRgb[outOff + 1] = TonemapAcesSrgb(rad.Y);
                outRgb[outOff + 2] = TonemapAcesSrgb(rad.Z);
            }
        });

        var downsampledRgba = ImageCodec.Downsample2xRgba(outRgb, W, H);
        return ImageCodec.EncodeJpeg(downsampledRgba, outWidth, outHeight, quality: 92);
    }

    private static float TonemapAcesSrgb(float x)
    {
        if (x <= 0f) return 0f;
        var mapped = (x * (2.51f * x + 0.03f)) / (x * (2.43f * x + 0.59f) + 0.14f);
        mapped = Math.Clamp(mapped, 0f, 1f);
        return MathF.Pow(mapped, 1f / 2.2f);
    }

    private static void RasterizeShapeInBand(
        TransformedShapeData td,
        int W,
        int bandY0,
        int bandY1,
        float ca,
        float sa,
        float[] Z,
        float[] G,
        bool isAdditiveOverlay)
    {
        const int GStride = 14;
        var ps = td.Source;
        var sh = ps.Shape;
        var tris = sh.Triangles;
        var triCount = tris.Length / 3;
        var sx = td.ScreenX;
        var sy = td.ScreenY;
        var dp = td.Depth;
        var uvs = sh.Uvs;
        var vCols = sh.VertexColors;
        var smooth = td.SmoothNormals;
        var backSmooth = td.BackSmoothNormals;
        var fn = td.FaceNormals;
        var e1Arr = td.Edge1;
        var e2Arr = td.Edge2;

        var diffTex = ps.Diffuse;
        var normTex = ps.Normal;
        var rmaosTex = ps.RmaosOrMask;
        var glowTex = ps.Glow;
        var cut = sh.AlphaTestThreshold;
        var matKind = sh.MaterialKind;

        for (var t = 0; t < triCount; t++)
        {
            var i0 = tris[t * 3];
            var i1 = tris[t * 3 + 1];
            var i2 = tris[t * 3 + 2];

            float x0 = sx[i0], x1 = sx[i1], x2 = sx[i2];
            float y0 = sy[i0], y1 = sy[i1], y2 = sy[i2];

            var minY = MathF.Min(y0, MathF.Min(y1, y2));
            var maxY = MathF.Max(y0, MathF.Max(y1, y2));
            var iy0 = Math.Max(bandY0, (int)MathF.Floor(minY));
            var iy1 = Math.Min(bandY1, (int)MathF.Ceiling(maxY) + 1);
            if (iy1 <= iy0) continue;

            var minX = MathF.Min(x0, MathF.Min(x1, x2));
            var maxX = MathF.Max(x0, MathF.Max(x1, x2));
            var ix0 = Math.Max(0, (int)MathF.Floor(minX));
            var ix1 = Math.Min(W, (int)MathF.Ceiling(maxX) + 1);
            if (ix1 <= ix0) continue;

            var denom = (y1 - y2) * (x0 - x2) + (x2 - x1) * (y0 - y2);
            if (MathF.Abs(denom) < 1e-7f) continue;
            var invDenom = 1f / denom;

            var uv0 = uvs[i0];
            var uv1 = uvs[i1];
            var uv2 = uvs[i2];

            // Precompute triangle tangent & bitangent if normal map is tangent-space
            var hasTbn = false;
            Vector3 tg = default, bt = default;
            if (normTex is not null && !sh.IsModelSpaceNormal && matKind is not ShapeMaterialKind.EffectGlow)
            {
                var du1 = uv1.X - uv0.X;
                var dv1 = uv1.Y - uv0.Y;
                var du2 = uv2.X - uv0.X;
                var dv2 = uv2.Y - uv0.Y;
                var r = du1 * dv2 - du2 * dv1;
                if (MathF.Abs(r) > 1e-11f)
                {
                    var invR = 1f / r;
                    var e1 = e1Arr[t];
                    var e2 = e2Arr[t];
                    tg = (e1 * dv2 - e2 * dv1) * invR;
                    bt = (e2 * du1 - e1 * du2) * invR;
                    var tgLen = tg.Length();
                    var btLen = bt.Length();
                    if (tgLen > 1e-8f && btLen > 1e-8f)
                    {
                        tg /= tgLen;
                        bt /= btLen;
                        hasTbn = true;
                    }
                }
            }

            float d0 = dp[i0], d1 = dp[i1], d2 = dp[i2];
            var flipBackface = fn[t].Y > 0f;
            var nArr = flipBackface ? backSmooth : smooth;
            var n0 = nArr[i0];
            var n1 = nArr[i1];
            var n2 = nArr[i2];

            var dy12 = y1 - y2;
            var dx21 = x2 - x1;
            var dy20 = y2 - y0;
            var dx02 = x0 - x2;

            for (var py = iy0; py < iy1; py++)
            {
                var gy = py - y2;
                var rowOff = py * W;
                for (var px = ix0; px < ix1; px++)
                {
                    var gx = px - x2;
                    var a = (dy12 * gx + dx21 * gy) * invDenom;
                    if (a < -1e-5f) continue;
                    var b = (dy20 * gx + dx02 * gy) * invDenom;
                    if (b < -1e-5f) continue;
                    var g = 1f - a - b;
                    if (g < -1e-5f) continue;

                    var z = a * d0 + b * d1 + g * d2;
                    // Push coplanar back-facing inner duplicates slightly behind outer front-facing faces
                    // so double-sided cloth skirts never Z-fight, while still rendering true open interiors.
                    if (!isAdditiveOverlay && flipBackface) z -= 0.08f;
                    var pIdx = rowOff + px;

                    if (isAdditiveOverlay)
                    {
                        if (z < Z[pIdx] - 0.02f) continue;
                    }
                    else
                    {
                        if (z <= Z[pIdx]) continue;
                    }

                    var u = a * uv0.X + b * uv1.X + g * uv2.X;
                    var v = a * uv0.Y + b * uv1.Y + g * uv2.Y;
                    diffTex.SampleBilinear(u, v, out var cr, out var cg, out var cb, out var caTex);

                    if (cut >= 0 && caTex * 255f <= cut)
                    {
                        continue;
                    }

                    var go = pIdx * GStride;

                    if (matKind == ShapeMaterialKind.EffectGlow)
                    {
                        var vc = Vector4.One;
                        if (vCols is not null)
                        {
                            vc = a * vCols[i0] + b * vCols[i1] + g * vCols[i2];
                        }

                        var weight = caTex * vc.W * sh.EmissiveMultiple;
                        if (weight <= 0.005f) continue;
                        var addR = MathF.Pow(cr * vc.X, 2.2f) * sh.EmissiveColor.X * weight * 1.6f;
                        var addG = MathF.Pow(cg * vc.Y, 2.2f) * sh.EmissiveColor.Y * weight * 1.6f;
                        var addB = MathF.Pow(cb * vc.Z, 2.2f) * sh.EmissiveColor.Z * weight * 1.6f;
                        if (addR + addG + addB <= 1e-4f) continue;

                        G[go + 10] += addR;
                        G[go + 11] += addG;
                        G[go + 12] += addB;
                        continue;
                    }

                    if (isAdditiveOverlay)
                    {
                        // Alpha-blended cloth/trim layer
                        var blend = Math.Clamp(caTex, 0f, 1f);
                        if (blend < 0.05f) continue;
                        var albLinR = MathF.Pow(cr, 2.2f);
                        var albLinG = MathF.Pow(cg, 2.2f);
                        var albLinB = MathF.Pow(cb, 2.2f);
                        if (G[go + 13] > 0f)
                        {
                            G[go] = G[go] * (1f - blend) + albLinR * blend;
                            G[go + 1] = G[go + 1] * (1f - blend) + albLinG * blend;
                            G[go + 2] = G[go + 2] * (1f - blend) + albLinB * blend;
                            continue;
                        }
                    }

                    var N = a * n0 + b * n1 + g * n2;
                    var nLen = N.Length();
                    N = nLen > 1e-8f ? N / nLen : new Vector3(0f, -1f, 0f);
                    if (flipBackface)
                    {
                        N = -N;
                    }

                    float albR = MathF.Pow(cr, 2.2f);
                    float albG = MathF.Pow(cg, 2.2f);
                    float albB = MathF.Pow(cb, 2.2f);
                    float ro = 0.60f, me = 0f, ao = 1f, sp = 0.04f;

                    if (matKind == ShapeMaterialKind.Skin)
                    {
                        albR = MathF.Pow(Math.Clamp(cr * 1.12f, 0f, 1.4f), 2.2f);
                        albG = MathF.Pow(Math.Clamp(cg * 0.96f, 0f, 1.4f), 2.2f);
                        albB = MathF.Pow(Math.Clamp(cb * 0.86f, 0f, 1.4f), 2.2f);
                        ro = 0.50f;
                        sp = 0.028f;

                        if (normTex is not null && sh.IsModelSpaceNormal)
                        {
                            normTex.SampleBilinear(u, v, out var mnx, out var mny, out var mnz, out _);
                            // Skyrim MSN maps X->R, Z->G, Y->B (or object XYZ); mild blend with smooth normal avoids seam artifacts
                            var objN = new Vector3(mnx * 2f - 1f, mnz * 2f - 1f, mny * 2f - 1f);
                            var rotN = new Vector3(objN.X * ca - objN.Y * sa, objN.X * sa + objN.Y * ca, objN.Z);
                            N = Vector3.Normalize(N * 0.65f + rotN * 0.35f);
                        }
                    }
                    else
                    {
                        var normAlpha = 0.35f;
                        if (normTex is not null)
                        {
                            normTex.SampleBilinear(u, v, out var nr, out var ng, out _, out normAlpha);
                            if (hasTbn)
                            {
                                var nx = nr * 2f - 1f;
                                var ny = ng * 2f - 1f;
                                var nz = MathF.Sqrt(Math.Clamp(1f - nx * nx - ny * ny, 0.0025f, 1f));
                                N = Vector3.Normalize(tg * nx + bt * ny + N * nz);
                            }
                        }

                        if (matKind == ShapeMaterialKind.Pbr && rmaosTex is not null)
                        {
                            rmaosTex.SampleBilinear(u, v, out ro, out me, out ao, out var rmaosA);
                            sp = rmaosA * 0.08f + 0.004f;
                        }
                        else
                        {
                            ro = Math.Clamp(1f - 0.58f * normAlpha, 0.14f, 0.95f);
                            sp = 0.035f + 0.13f * normAlpha * Math.Clamp(sh.SpecularStrength, 0.3f, 2f);

                            if (sh.IsEnvironmentMapped)
                            {
                                var maskVal = normAlpha;
                                if (rmaosTex is not null)
                                {
                                    rmaosTex.SampleBilinear(u, v, out maskVal, out _, out _, out _);
                                }
                                var envMetal = Math.Clamp(maskVal * sh.EnvironmentMapScale * 0.65f, 0f, 0.82f);
                                me = envMetal;
                                ro = Math.Clamp(ro * (1f - 0.38f * envMetal), 0.12f, 0.92f);
                            }
                        }
                    }

                    float emR = 0f, emG = 0f, emB = 0f;
                    if (sh.EmissiveMultiple > 0f)
                    {
                        if (glowTex is not null)
                        {
                            glowTex.SampleBilinear(u, v, out var gr, out var gg, out var gb, out _);
                            emR = MathF.Pow(gr, 2.2f) * sh.EmissiveColor.X * sh.EmissiveMultiple;
                            emG = MathF.Pow(gg, 2.2f) * sh.EmissiveColor.Y * sh.EmissiveMultiple;
                            emB = MathF.Pow(gb, 2.2f) * sh.EmissiveColor.Z * sh.EmissiveMultiple;
                        }
                        else if (matKind != ShapeMaterialKind.Skin &&
                                 sh.EmissiveMultiple > 0.05f &&
                                 (sh.EmissiveColor.X + sh.EmissiveColor.Y + sh.EmissiveColor.Z) > 0.02f)
                        {
                            emR = albR * sh.EmissiveColor.X * sh.EmissiveMultiple * 0.5f;
                            emG = albG * sh.EmissiveColor.Y * sh.EmissiveMultiple * 0.5f;
                            emB = albB * sh.EmissiveColor.Z * sh.EmissiveMultiple * 0.5f;
                        }
                    }

                    Z[pIdx] = z;
                    G[go] = albR;
                    G[go + 1] = albG;
                    G[go + 2] = albB;
                    G[go + 3] = N.X;
                    G[go + 4] = N.Y;
                    G[go + 5] = N.Z;
                    G[go + 6] = ro;
                    G[go + 7] = me;
                    G[go + 8] = ao;
                    G[go + 9] = sp;
                    G[go + 10] = emR;
                    G[go + 11] = emG;
                    G[go + 12] = emB;
                    G[go + 13] = 1f;
                }
            }
        }
    }
}
