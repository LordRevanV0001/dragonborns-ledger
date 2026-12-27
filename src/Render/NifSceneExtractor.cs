using System.Buffers.Binary;
using System.IO;
using System.Numerics;
using System.Text;
using DragonbornsLedger.Core.Assets;
using DragonbornsLedger.Core.Diagnostics;
using DragonbornsLedger.Core.Sources;
using DragonbornsLedger.Core.Vfs;
using NiflySharp;
using NiflySharp.Blocks;

namespace DragonbornsLedger.Render;

public enum ShapeMaterialKind
{
    Classic,
    Pbr,
    Skin,
    EffectGlow
}

public sealed record ExtractedShape(
    string MeshPath,
    string ShapeName,
    Vector3[] Positions,
    Vector2[] Uvs,
    Vector4[]? VertexColors,
    int[] Triangles,
    ShapeMaterialKind MaterialKind,
    bool IsModelSpaceNormal,
    bool IsEnvironmentMapped,
    float EnvironmentMapScale,
    int AlphaTestThreshold,
    bool IsAlphaBlended,
    Vector3 EmissiveColor,
    float EmissiveMultiple,
    float SpecularStrength,
    ResolvedAsset DiffuseAsset,
    ResolvedAsset? NormalAsset,
    ResolvedAsset? RmaosOrEnvMaskAsset,
    ResolvedAsset? GlowAsset);

public static class NifSceneExtractor
{
    static NifSceneExtractor()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    public static string? GetWeaponShapeSkipReason(string shapeName, bool isAmmoFallback)
    {
        if (string.IsNullOrWhiteSpace(shapeName)) return null;

        if (shapeName.Equals("Scb", StringComparison.OrdinalIgnoreCase) ||
            shapeName.EndsWith("_Scb", StringComparison.OrdinalIgnoreCase) ||
            shapeName.EndsWith(" Scb", StringComparison.OrdinalIgnoreCase) ||
            shapeName.Contains("Scabbard", StringComparison.OrdinalIgnoreCase) ||
            shapeName.Contains("Sheath", StringComparison.OrdinalIgnoreCase))
        {
            return "Scabbard";
        }

        if (shapeName.Contains("Blood", StringComparison.OrdinalIgnoreCase))
        {
            return "BloodEffect";
        }

        if (isAmmoFallback && shapeName.Contains("Quiver", StringComparison.OrdinalIgnoreCase))
        {
            return "Quiver";
        }

        return null;
    }

    public static List<ExtractedShape> ExtractScene(
        ArmorRenderRequest request,
        VirtualFileIndex vfs,
        AppLogger? logger,
        List<SkippedShapeEntry> localSkipped,
        bool useLegacyShapeTransform = false)
    {
        var shapes = new List<ExtractedShape>();
        // Weapons (including skinned bows and crossbows) use their own NIF skeleton hierarchy, never human skeleton.nif.
        var skeleton = request.Mode == RenderMode.Weapon
            ? null
            : SkeletonPoseLoader.GetWinningSkeleton(vfs, request.IsFemale);

        foreach (var part in request.ArmorParts)
        {
            if (request.Mode == RenderMode.Weapon)
            {
                var beforeCount = shapes.Count;
                var pendingSkips = new List<SkippedShapeEntry>();
                ExtractMeshPart(part, isBareBodyFallback: false, request.Mode, vfs, skeleton, logger, pendingSkips, shapes, useLegacyShapeTransform, applyWeaponFilter: true, isAmmoFallback: request.IsAmmoFallback, deferWeaponFilterLog: true);
                if (shapes.Count > beforeCount)
                {
                    foreach (var entry in pendingSkips)
                    {
                        localSkipped.Add(entry);
                        logger?.LogSkippedShape(entry.MeshPath, entry.ShapeName, entry.Rule, entry.Detail);
                    }
                }
                else
                {
                    // Never filter a weapon down to nothing: retry without weapon-name filters (still honoring HiddenFlag).
                    logger?.Warn($"'{part.WinningMesh.RelativePath}': weapon shape filter removed all shapes; retrying without scabbard/blood/quiver filter.");
                    ExtractMeshPart(part, isBareBodyFallback: false, request.Mode, vfs, skeleton, logger, localSkipped, shapes, useLegacyShapeTransform, applyWeaponFilter: false, isAmmoFallback: request.IsAmmoFallback, deferWeaponFilterLog: false);
                }
            }
            else
            {
                ExtractMeshPart(part, isBareBodyFallback: false, request.Mode, vfs, skeleton, logger, localSkipped, shapes, useLegacyShapeTransform, applyWeaponFilter: false, isAmmoFallback: false, deferWeaponFilterLog: false);
            }
        }

        if (request.Mode == RenderMode.FullSet && request.BareBodyFallbackParts is { Count: > 0 })
        {
            foreach (var part in request.BareBodyFallbackParts)
            {
                ExtractMeshPart(part, isBareBodyFallback: true, request.Mode, vfs, skeleton, logger, localSkipped, shapes, useLegacyShapeTransform, applyWeaponFilter: false, isAmmoFallback: false, deferWeaponFilterLog: false);
            }
        }

        return shapes;
    }

    public readonly record struct BoneDistanceStats(float Median, float P90, float Max, int CheckedVertices);

    public static BoneDistanceStats ComputePerVertexBoneDistanceStats(
        Vector3[] positions,
        IReadOnlyList<int[]?> vertexBones,
        IReadOnlyList<Vector3> boneWorldPositions)
    {
        if (positions.Length == 0 || boneWorldPositions.Count == 0 || vertexBones.Count != positions.Length)
        {
            return new BoneDistanceStats(0f, 0f, 0f, 0);
        }

        var dists = new List<float>(positions.Length);
        var maxDist = 0f;
        for (var i = 0; i < positions.Length; i++)
        {
            var p = positions[i];
            if (!float.IsFinite(p.X) || !float.IsFinite(p.Y) || !float.IsFinite(p.Z)) continue;
            var bones = vertexBones[i];
            if (bones is null || bones.Length == 0) continue;

            var minD = float.MaxValue;
            for (var b = 0; b < bones.Length; b++)
            {
                var bi = bones[b];
                if ((uint)bi >= (uint)boneWorldPositions.Count) continue;
                var d = Vector3.Distance(p, boneWorldPositions[bi]);
                if (d < minD) minD = d;
            }
            if (minD < float.MaxValue)
            {
                dists.Add(minD);
                if (minD > maxDist) maxDist = minD;
            }
        }

        if (dists.Count == 0) return new BoneDistanceStats(0f, 0f, 0f, 0);
        dists.Sort();
        var median = dists[dists.Count / 2];
        var p90 = dists[Math.Min(dists.Count - 1, (int)(dists.Count * 0.90f))];
        return new BoneDistanceStats(median, p90, maxDist, dists.Count);
    }

    private static void ExtractMeshPart(
        ResolvedMeshPart part,
        bool isBareBodyFallback,
        RenderMode mode,
        VirtualFileIndex vfs,
        SkeletonPose? skeleton,
        AppLogger? logger,
        List<SkippedShapeEntry> localSkipped,
        List<ExtractedShape> output,
        bool useLegacyShapeTransform,
        bool applyWeaponFilter,
        bool isAmmoFallback,
        bool deferWeaponFilterLog)
    {
        byte[] nifBytes;
        if (part.WinningMesh.OriginKind == AssetOriginKind.LooseFile && File.Exists(part.WinningMesh.PhysicalPath))
        {
            try
            {
                nifBytes = DragonbornsLedger.Core.IO.FileReadRetry.ReadAllBytes(part.WinningMesh.PhysicalPath);
            }
            catch
            {
                return;
            }
        }
        else if (!vfs.TryReadAllBytes(part.WinningMesh.RelativePath, out nifBytes, out _))
        {
            return;
        }

        void RecordSkip(string shapeName, string rule, string detail)
        {
            var entry = new SkippedShapeEntry(part.WinningMesh.RelativePath, shapeName, rule, detail);
            localSkipped.Add(entry);
            if (!deferWeaponFilterLog)
            {
                logger?.LogSkippedShape(entry.MeshPath, entry.ShapeName, entry.Rule, entry.Detail);
            }
        }

        // Load with NiflySharp for block hierarchy, shaders, alpha properties, and unskinned geometry;
        // also parse raw blocks for SSE v100 NiSkinPartition / BSDynamicTriShape fast exact extraction.
        var nif = new NifFile();
        using (var ms = new MemoryStream(nifBytes, writable: false))
        {
            if (nif.Load(ms) != 0 || !nif.Valid)
            {
                RecordSkip("<file>", "InvalidNif", "NifFile failed validation");
                return;
            }
        }

        var rawBlocks = ParseRawBlocks(nifBytes);
        var localNodeWorld = SkeletonPoseLoader.BuildNodeWorldMap(nif);
        var nifShapes = nif.GetShapes().ToArray();
        var resolvedShapeMap = new Dictionary<string, ResolvedShapeAssets>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < part.Shapes.Count; i++)
        {
            resolvedShapeMap.TryAdd(part.Shapes[i].ShapeName, part.Shapes[i]);
        }

        for (var sIdx = 0; sIdx < nifShapes.Length; sIdx++)
        {
            var shape = nifShapes[sIdx];
            var shapeName = shape.Name?.String ?? $"Shape_{sIdx}";

            // 1) Hidden flag check (NiAVObject flags bit 0 = Hidden)
            uint avFlags = 0u;
            if (rawBlocks is not null &&
                nif.GetBlockIndex(shape, out var shBlockIdx) &&
                shBlockIdx >= 0 && shBlockIdx < rawBlocks.Value.Blocks.Count)
            {
                var sb = rawBlocks.Value.GetSpan(shBlockIdx);
                if (sb.Length >= 20)
                {
                    var ne = BinaryPrimitives.ReadInt32LittleEndian(sb.Slice(4, 4));
                    var flOff = 8 + Math.Max(0, ne) * 4 + 4;
                    if (flOff + 4 <= sb.Length)
                    {
                        avFlags = BinaryPrimitives.ReadUInt32LittleEndian(sb.Slice(flOff, 4));
                    }
                }
            }
            if ((avFlags & 0x0001u) != 0)
            {
                RecordSkip(shapeName, "HiddenFlag", $"NiAVObject flags=0x{avFlags:X}");
                continue;
            }

            if (applyWeaponFilter)
            {
                var weaponSkipRule = GetWeaponShapeSkipReason(shapeName, isAmmoFallback);
                if (weaponSkipRule is not null)
                {
                    RecordSkip(shapeName, weaponSkipRule, $"Filtered weapon helper shape '{shapeName}'");
                    continue;
                }
            }

            // 2) Shader check (BSLightingShaderProperty or BSEffectShaderProperty)
            var shaderObj = nif.GetShader(shape);
            var lighting = shaderObj as BSLightingShaderProperty;
            var effect = shaderObj as BSEffectShaderProperty;

            if (lighting is null && effect is null)
            {
                RecordSkip(shapeName, "NoShader", "Shape has neither BSLightingShaderProperty nor BSEffectShaderProperty");
                continue;
            }

            resolvedShapeMap.TryGetValue(shapeName, out var preResolved);
            if (preResolved is null && sIdx < part.Shapes.Count)
            {
                preResolved = part.Shapes[sIdx];
            }

            ResolvedAsset? diffuseAsset = null;
            ResolvedAsset? normalAsset = null;
            ResolvedAsset? rmaosOrMaskAsset = null;
            ResolvedAsset? glowAsset = null;

            ShapeMaterialKind matKind;
            var isModelSpaceNormal = false;
            var isEnvMap = false;
            var envScale = 1f;
            var emissiveColor = Vector3.Zero;
            var emissiveMult = 0f;
            var specStrength = 1f;

            if (effect is not null)
            {
                var srcTexPath = NifTextureScanner.NormalizeTextureSlotPath(effect.SourceTexture?.Content);
                diffuseAsset = srcTexPath.Length > 0 ? vfs.Resolve(srcTexPath) : null;
                if (diffuseAsset is null)
                {
                    RecordSkip(shapeName, "NoTexture", "BSEffectShaderProperty has no resolvable SourceTexture");
                    continue;
                }

                matKind = ShapeMaterialKind.EffectGlow;
                var bc = effect.BaseColor;
                emissiveColor = new Vector3(bc.R, bc.G, bc.B);
                emissiveMult = Math.Max(0.25f, effect.BaseColorScale * Math.Clamp(bc.A, 0.15f, 1f));
            }
            else
            {
                // BSLightingShaderProperty
                var l = lighting!;
                var slots = preResolved?.ResolvedTextureSlots;
                diffuseAsset = slots is { Count: > 0 } ? slots[0] : null;
                normalAsset = slots is { Count: > 1 } ? slots[1] : null;
                glowAsset = slots is { Count: > 2 } ? slots[2] : null;
                rmaosOrMaskAsset = slots is { Count: > 5 } ? slots[5] : null;

                if (diffuseAsset is null)
                {
                    // Fallback straight to NiflySharp texture set if name differed
                    if (nif.GetBlock(l.TextureSetRef) is BSShaderTextureSet ts && ts.Textures.Count > 0)
                    {
                        var p0 = NifTextureScanner.NormalizeTextureSlotPath(ts.Textures[0]?.Content);
                        if (p0.Length > 0) diffuseAsset = vfs.Resolve(p0);
                        if (ts.Textures.Count > 1)
                        {
                            var p1 = NifTextureScanner.NormalizeTextureSlotPath(ts.Textures[1]?.Content);
                            if (p1.Length > 0) normalAsset = vfs.Resolve(p1);
                        }
                        if (ts.Textures.Count > 2)
                        {
                            var p2 = NifTextureScanner.NormalizeTextureSlotPath(ts.Textures[2]?.Content);
                            if (p2.Length > 0) glowAsset = vfs.Resolve(p2);
                        }
                        if (ts.Textures.Count > 5)
                        {
                            var p5 = NifTextureScanner.NormalizeTextureSlotPath(ts.Textures[5]?.Content);
                            if (p5.Length > 0) rmaosOrMaskAsset = vfs.Resolve(p5);
                        }
                    }
                }

                if (diffuseAsset is null)
                {
                    RecordSkip(shapeName, "NoTexture", "BSLightingShaderProperty has no resolvable diffuse texture");
                    continue;
                }

                var shaderType = preResolved?.ShaderType ?? (uint)l.ShaderType_SK_FO4;
                var sf1 = preResolved?.ShaderFlags1 ?? (uint)l.ShaderFlags_SSPF1;
                var sf2 = preResolved?.ShaderFlags2 ?? (uint)l.ShaderFlags2;
                isModelSpaceNormal = (sf1 & 0x00001000u) != 0 ||
                    (normalAsset?.RelativePath.EndsWith("_msn.dds", StringComparison.OrdinalIgnoreCase) ?? false);

                var isCharacterSkinTex =
                    diffuseAsset.RelativePath.StartsWith("textures\\actors\\character\\", StringComparison.OrdinalIgnoreCase) &&
                    !diffuseAsset.RelativePath.Contains("\\eyes\\", StringComparison.OrdinalIgnoreCase) &&
                    !diffuseAsset.RelativePath.Contains("\\brow", StringComparison.OrdinalIgnoreCase) &&
                    !diffuseAsset.RelativePath.Contains("\\hair", StringComparison.OrdinalIgnoreCase);

                var isSkin = shaderType is 5u ||
                    (shaderType is 1u && isCharacterSkinTex) ||
                    isCharacterSkinTex;

                // General embedded-body-skin rule:
                // In single-piece renders, skip character body skin shapes embedded inside armor NIFs.
                if (mode == RenderMode.SinglePiece && isSkin && shape.HasSkinInstance)
                {
                    RecordSkip(shapeName, "EmbeddedBodySkin", $"ShaderType={shaderType}, Tex={diffuseAsset.RelativePath}");
                    continue;
                }

                // In full-set fallback NakedTorso, if an armor piece is worn on other slots while torso is bare we keep NakedTorso;
                // if NakedTorso is only used for limbs? No, NakedTorso is only added when Body slot itself is uncovered!

                var isPbr = !isSkin &&
                    rmaosOrMaskAsset is not null &&
                    (diffuseAsset.RelativePath.Contains("\\pbr\\", StringComparison.OrdinalIgnoreCase) ||
                     rmaosOrMaskAsset.RelativePath.Contains("\\pbr\\", StringComparison.OrdinalIgnoreCase) ||
                     rmaosOrMaskAsset.RelativePath.EndsWith("_rmaos.dds", StringComparison.OrdinalIgnoreCase) ||
                     (sf2 & 0x00800000u) != 0);

                matKind = isSkin
                    ? ShapeMaterialKind.Skin
                    : (isPbr ? ShapeMaterialKind.Pbr : ShapeMaterialKind.Classic);

                isEnvMap = !isPbr && !isSkin && (shaderType == 1u || (sf1 & 0x00000080u) != 0);
                envScale = Math.Clamp(l.EnvironmentMapScale, 0f, 3f);
                specStrength = Math.Clamp(l.SpecularStrength, 0f, 4f);

                var hasGlowFlag = !isSkin && shaderType != 11u && (shaderType == 2u || (sf2 & 0x00000040u) != 0);
                if (hasGlowFlag)
                {
                    var ec = l.EmissiveColor;
                    emissiveColor = new Vector3(ec.R, ec.G, ec.B);
                    emissiveMult = l.EmissiveMultiple;
                    if (emissiveMult <= 0.001f || (emissiveColor.X + emissiveColor.Y + emissiveColor.Z) <= 0.005f)
                    {
                        glowAsset = null;
                    }
                }
                else
                {
                    glowAsset = null;
                }
            }

            // 3) Alpha property check (SSE BSTriShape uses AlphaPropertyRef; legacy NiTriShape uses Properties/AlphaPropertyRef)
            NiAlphaProperty? alphaProp = null;
            if (shape.AlphaPropertyRef is not null)
            {
                alphaProp = nif.GetBlock(shape.AlphaPropertyRef) as NiAlphaProperty;
            }
            if (alphaProp is null)
            {
                try { alphaProp = nif.GetPropertyOfType<NiAlphaProperty>(shape); } catch { }
            }
            var alphaThreshold = -1;
            var isAlphaBlended = matKind == ShapeMaterialKind.EffectGlow;
            if (alphaProp is not null)
            {
                ushort aFlags = 0;
                if (rawBlocks is not null &&
                    nif.GetBlockIndex(alphaProp, out var alIdx) &&
                    alIdx >= 0 && alIdx < rawBlocks.Value.Blocks.Count)
                {
                    var alData = rawBlocks.Value.GetSpan(alIdx);
                    if (alData.Length >= 15)
                    {
                        var alNe = BinaryPrimitives.ReadInt32LittleEndian(alData.Slice(4, 4));
                        var alOff = 8 + Math.Max(0, alNe) * 4 + 4;
                        if (alOff + 3 <= alData.Length)
                        {
                            aFlags = BinaryPrimitives.ReadUInt16LittleEndian(alData.Slice(alOff, 2));
                        }
                    }
                }

                if ((aFlags & 0x0200) != 0)
                {
                    alphaThreshold = alphaProp.Threshold;
                }
                else if ((aFlags & 0x0001) != 0 && lighting is not null && lighting.Alpha < 0.98f)
                {
                    isAlphaBlended = true;
                }
            }

            // 4) Extract vertices, UVs, vertex colors, and triangles (with proper bone skinning for skinned shapes)
            if (!TryExtractGeometry(nif, shape, rawBlocks, skeleton, localNodeWorld, useLegacyShapeTransform, out var positions, out var uvs, out var vCols, out var tris, out _, out _) ||
                positions.Length == 0 || tris.Length < 3)
            {
                RecordSkip(shapeName, "EmptyGeometry", "Shape contained no renderable triangles");
                continue;
            }

            output.Add(new ExtractedShape(
                part.WinningMesh.RelativePath,
                shapeName,
                positions,
                uvs,
                vCols,
                tris,
                matKind,
                isModelSpaceNormal,
                isEnvMap,
                envScale,
                alphaThreshold,
                isAlphaBlended,
                emissiveColor,
                emissiveMult,
                specStrength,
                diffuseAsset,
                normalAsset,
                rmaosOrMaskAsset,
                glowAsset));
        }
    }

    private static bool TryExtractGeometry(
        NifFile nif,
        INiShape shape,
        RawNifBlocks? rawBlocks,
        SkeletonPose? skeleton,
        Dictionary<string, Matrix4x4>? localNodeWorld,
        bool useLegacyShapeTransform,
        out Vector3[] positions,
        out Vector2[] uvs,
        out Vector4[]? vertexColors,
        out int[] triangles,
        out List<Vector3> usedBonePositions,
        out int[]?[]? vertexBones)
    {
        positions = Array.Empty<Vector3>();
        uvs = Array.Empty<Vector2>();
        vertexColors = null;
        triangles = Array.Empty<int>();
        usedBonePositions = new List<Vector3>();
        vertexBones = null;

        var isSkinned = shape.HasSkinInstance;

        // Build per-bone final skinning matrices: M_final[b] = M_skinToBone[b] * M_boneWorld[b]
        // (NO shape NiAVObject transform applied on top of skinned vertices!)
        Matrix4x4[]? boneSkinMatrices = null;
        if (isSkinned)
        {
            boneSkinMatrices = BuildBoneSkinMatrices(nif, shape, rawBlocks, skeleton, localNodeWorld, usedBonePositions);
        }

        // First try SSE NiSkinPartition direct extraction when skinned
        if (nif.GetBlockIndex(shape, out var blockIdx) &&
            rawBlocks is not null &&
            blockIdx >= 0 && blockIdx < rawBlocks.Value.Blocks.Count)
        {
            var bType = rawBlocks.Value.Blocks[blockIdx].Type;
            var bBytes = rawBlocks.Value.GetSpan(blockIdx);
            if (isSkinned && bType is "BSTriShape" or "BSDynamicTriShape" or "BSSubIndexTriShape")
            {
                if (TryExtractSseSkinnedPartition(bType, bBytes, rawBlocks.Value, boneSkinMatrices, useLegacyShapeTransform, out positions, out uvs, out vertexColors, out triangles, out vertexBones))
                {
                    return true;
                }
            }
        }

        // Otherwise extract from NiflySharp INiShape (handles unskinned BSTriShape, NiTriShape, FO4 v130, etc.)
        List<Vector3>? rawVerts = null;
        IList<NiflySharp.Structs.TexCoord>? rawUvs = null;
        IList<NiflySharp.Structs.Color4>? rawColors = null;
        var rawTris = shape.Triangles;

        if (shape is BSTriShape bst)
        {
            rawVerts = bst.VertexPositions;
            rawUvs = bst.UVs;
            rawColors = bst.VertexColors;
        }

        if ((rawVerts is null || rawVerts.Count == 0) && shape.DataRef is not null)
        {
            if (nif.GetBlock(shape.DataRef) is NiTriBasedGeomData geomData)
            {
                rawVerts = geomData.Vertices;
                rawUvs = geomData.UVSets;
                rawColors = geomData.VertexColors;
            }
        }

        if (rawVerts is null || rawVerts.Count == 0 || rawTris is null || rawTris.Count == 0)
        {
            return false;
        }

        var vCount = rawVerts.Count;
        positions = new Vector3[vCount];

        if (isSkinned && !useLegacyShapeTransform && boneSkinMatrices is { Length: > 0 } &&
            TrySkinVerticesFromSkinData(nif, shape, rawBlocks, rawVerts, boneSkinMatrices, positions, out vertexBones))
        {
            // Skinned via NiSkinData per-bone vertex weights (no shape transform added).
        }
        else
        {
            // Unskinned / ground / shield models (or legacy audit mode)
            var mat = BuildTransformMatrix(nif, shape, includeParents: !isSkinned);
            for (var i = 0; i < vCount; i++)
            {
                positions[i] = Vector3.Transform(rawVerts[i], mat);
            }
            if (isSkinned && boneSkinMatrices is { Length: > 0 })
            {
                // Populate per-vertex influencing bone list for legacy audit comparison.
                TrySkinVerticesFromSkinData(nif, shape, rawBlocks, rawVerts, boneSkinMatrices, new Vector3[vCount], out vertexBones);
            }
        }

        uvs = new Vector2[vCount];
        if (rawUvs is not null && rawUvs.Count >= vCount)
        {
            for (var i = 0; i < vCount; i++)
            {
                uvs[i] = new Vector2(rawUvs[i].U, rawUvs[i].V);
            }
        }

        if (rawColors is not null && rawColors.Count >= vCount)
        {
            vertexColors = new Vector4[vCount];
            for (var i = 0; i < vCount; i++)
            {
                var c = rawColors[i];
                vertexColors[i] = new Vector4(c.R, c.G, c.B, c.A);
            }
        }

        triangles = new int[rawTris.Count * 3];
        var validT = 0;
        for (var i = 0; i < rawTris.Count; i++)
        {
            var t = rawTris[i];
            if (t.V1 < vCount && t.V2 < vCount && t.V3 < vCount)
            {
                triangles[validT++] = t.V1;
                triangles[validT++] = t.V2;
                triangles[validT++] = t.V3;
            }
        }
        if (validT < triangles.Length)
        {
            Array.Resize(ref triangles, validT);
        }

        return validT >= 3;
    }

    private static Matrix4x4 BuildTransformMatrix(NifFile nif, INiObject obj, bool includeParents)
    {
        var chain = new List<NiAVObject>();
        if (obj is NiAVObject selfAv)
        {
            chain.Add(selfAv);
        }

        if (includeParents)
        {
            var parent = nif.GetParentNode(obj);
            var guard = 0;
            while (parent is not null && guard++ < 32)
            {
                chain.Add(parent);
                parent = nif.GetParentNode(parent);
            }
        }

        var result = Matrix4x4.Identity;
        for (var i = 0; i < chain.Count; i++)
        {
            var av = chain[i];
            var r = av.Rotation;
            var s = av.Scale;
            var t = av.Translation;
            // NiflySharp Matrix33 is row-major (P_out = R * P * scale + T -> in System.Numerics row-vector v * M, M uses R^T * scale!)
            var local = new Matrix4x4(
                r.M11 * s, r.M21 * s, r.M31 * s, 0f,
                r.M12 * s, r.M22 * s, r.M32 * s, 0f,
                r.M13 * s, r.M23 * s, r.M33 * s, 0f,
                t.X,       t.Y,       t.Z,       1f);
            result = result * local;
        }

        return result;
    }

    private readonly record struct RawNifBlocks(byte[] Source, IReadOnlyList<(string Type, int Offset, int Length)> Blocks)
    {
        public ReadOnlySpan<byte> GetSpan(int index)
        {
            var entry = Blocks[index];
            return Source.AsSpan(entry.Offset, entry.Length);
        }
    }

    private static RawNifBlocks? ParseRawBlocks(byte[] d)
    {
        try
        {
            var span = d.AsSpan();
            var nl = span.IndexOf((byte)'\n');
            if (nl < 0) return null;
            var o = nl + 1;
            var uv = BinaryPrimitives.ReadUInt32LittleEndian(span.Slice(o + 5, 4));
            var nb = (int)BinaryPrimitives.ReadUInt32LittleEndian(span.Slice(o + 9, 4));
            o += 13;
            if (uv >= 11)
            {
                var sv = BinaryPrimitives.ReadUInt32LittleEndian(span.Slice(o, 4));
                o += 4;
                for (var i = 0; i < 3 + (sv >= 130 ? 1 : 0); i++)
                {
                    o += 1 + d[o];
                }
            }
            int nt = BinaryPrimitives.ReadUInt16LittleEndian(span.Slice(o, 2));
            o += 2;
            var types = new string[nt];
            for (var i = 0; i < nt; i++)
            {
                var l = (int)BinaryPrimitives.ReadUInt32LittleEndian(span.Slice(o, 4));
                types[i] = Encoding.UTF8.GetString(d, o + 4, l);
                o += 4 + l;
            }
            var ti = new ushort[nb];
            for (var i = 0; i < nb; i++) { ti[i] = (ushort)(BinaryPrimitives.ReadUInt16LittleEndian(span.Slice(o, 2)) & 0x7FFF); o += 2; }
            var sz = new int[nb];
            for (var i = 0; i < nb; i++) { sz[i] = (int)BinaryPrimitives.ReadUInt32LittleEndian(span.Slice(o, 4)); o += 4; }
            var ns = (int)BinaryPrimitives.ReadUInt32LittleEndian(span.Slice(o, 4));
            o += 8;
            for (var i = 0; i < ns; i++)
            {
                var l = (int)BinaryPrimitives.ReadUInt32LittleEndian(span.Slice(o, 4));
                o += 4 + l;
            }
            var ng = (int)BinaryPrimitives.ReadUInt32LittleEndian(span.Slice(o, 4));
            o += 4 + 4 * ng;
            // Store zero-copy slices into the original NIF buffer instead of cloning every block into its own byte[].
            var list = new List<(string, int, int)>(nb);
            for (var i = 0; i < nb; i++)
            {
                if (o < 0 || o + sz[i] > d.Length) return null;
                list.Add((types[ti[i]], o, sz[i]));
                o += sz[i];
            }
            return new RawNifBlocks(d, list);
        }
        catch
        {
            return null;
        }
    }

    private static bool TryGetSkinDataBlock(
        NifFile nif,
        INiShape shape,
        RawNifBlocks? rawBlocks,
        out ReadOnlySpan<byte> skinInstBytes,
        out ReadOnlySpan<byte> skinDataBytes)
    {
        skinInstBytes = default;
        skinDataBytes = default;
        if (rawBlocks is null || shape.SkinInstanceRef is null) return false;
        if (!nif.GetBlockIndex(shape, out var shIdx) || shIdx < 0 || shIdx >= rawBlocks.Value.Blocks.Count) return false;

        // Read SkinInstanceRef from the raw shape block or via NifFile lookup
        var shSkinRef = -1;
        var shObj = nif.GetBlock(shape.SkinInstanceRef);
        if (shObj is null || !nif.GetBlockIndex(shObj, out shSkinRef)) return false;
        if (shSkinRef < 0 || shSkinRef >= rawBlocks.Value.Blocks.Count) return false;

        var instType = rawBlocks.Value.Blocks[shSkinRef].Type;
        if (instType is not ("NiSkinInstance" or "BSDismemberSkinInstance")) return false;

        skinInstBytes = rawBlocks.Value.GetSpan(shSkinRef);
        if (skinInstBytes.Length < 16) return false;

        var dataRef = BinaryPrimitives.ReadInt32LittleEndian(skinInstBytes.Slice(0, 4));
        if (dataRef < 0 || dataRef >= rawBlocks.Value.Blocks.Count) return false;
        if (rawBlocks.Value.Blocks[dataRef].Type != "NiSkinData") return false;

        skinDataBytes = rawBlocks.Value.GetSpan(dataRef);
        return skinDataBytes.Length >= 57;
    }

    private static Matrix4x4[]? BuildBoneSkinMatrices(
        NifFile nif,
        INiShape shape,
        RawNifBlocks? rawBlocks,
        SkeletonPose? skeleton,
        Dictionary<string, Matrix4x4>? localNodeWorld,
        List<Vector3> usedBonePositions)
    {
        if (!TryGetSkinDataBlock(nif, shape, rawBlocks, out var instBytes, out var dataBytes)) return null;

        var instBoneCount = BinaryPrimitives.ReadInt32LittleEndian(instBytes.Slice(12, 4));
        var dataBoneCount = BinaryPrimitives.ReadInt32LittleEndian(dataBytes.Slice(52, 4));
        var hasWeights = dataBytes[56] != 0;
        var count = Math.Min(instBoneCount, dataBoneCount);
        if (count <= 0 || 16 + count * 4 > instBytes.Length) return null;

        var result = new Matrix4x4[count];
        Span<float> m9 = stackalloc float[9];
        var dOff = 57;

        for (var b = 0; b < count; b++)
        {
            if (dOff + 70 > dataBytes.Length) return null;
            for (var i = 0; i < 9; i++) m9[i] = BinaryPrimitives.ReadSingleLittleEndian(dataBytes.Slice(dOff + i * 4, 4));
            var tx = BinaryPrimitives.ReadSingleLittleEndian(dataBytes.Slice(dOff + 36, 4));
            var ty = BinaryPrimitives.ReadSingleLittleEndian(dataBytes.Slice(dOff + 40, 4));
            var tz = BinaryPrimitives.ReadSingleLittleEndian(dataBytes.Slice(dOff + 44, 4));
            var sc = BinaryPrimitives.ReadSingleLittleEndian(dataBytes.Slice(dOff + 48, 4));
            var skinToBone = SkeletonPoseLoader.ToRowVectorMatrix(m9, tx, ty, tz, sc);
            dOff += 52 + 16; // MatTransform + BoundingSphere

            var numVerts = BinaryPrimitives.ReadUInt16LittleEndian(dataBytes.Slice(dOff, 2));
            dOff += 2 + (hasWeights ? numVerts * 6 : 0);

            var boneBlockIdx = BinaryPrimitives.ReadInt32LittleEndian(instBytes.Slice(16 + b * 4, 4));
            var boneWorld = Matrix4x4.Identity;
            if (boneBlockIdx >= 0 && boneBlockIdx < nif.Blocks.Count && nif.Blocks[boneBlockIdx] is NiAVObject boneNode)
            {
                var boneName = boneNode.Name?.String ?? string.Empty;
                if (boneName.Length > 0 && skeleton is not null && skeleton.TryGetBoneWorld(boneName, out var skelWorld))
                {
                    boneWorld = skelWorld;
                }
                else if (boneName.Length > 0 && localNodeWorld is not null && localNodeWorld.TryGetValue(boneName, out var localWorld))
                {
                    boneWorld = localWorld;
                }
                else
                {
                    boneWorld = SkeletonPoseLoader.ToRowVectorMatrix(boneNode);
                }
            }

            usedBonePositions.Add(boneWorld.Translation);
            result[b] = skinToBone * boneWorld;
        }

        return result;
    }

    private static bool TrySkinVerticesFromSkinData(
        NifFile nif,
        INiShape shape,
        RawNifBlocks? rawBlocks,
        IList<Vector3> rawVerts,
        Matrix4x4[] boneSkinMatrices,
        Vector3[] outPositions,
        out int[]?[] vertexBones)
    {
        var n = rawVerts.Count;
        var boneLists = new List<int>?[n];
        vertexBones = new int[]?[n];
        if (!TryGetSkinDataBlock(nif, shape, rawBlocks, out _, out var dataBytes)) return false;
        var hasWeights = dataBytes[56] != 0;
        if (!hasWeights) return false;

        var dataBoneCount = BinaryPrimitives.ReadInt32LittleEndian(dataBytes.Slice(52, 4));
        var boneCount = Math.Min(dataBoneCount, boneSkinMatrices.Length);

        var weightSums = new float[n];
        Array.Clear(outPositions, 0, n);
        var anyWeight = false;
        var dOff = 57;

        for (var b = 0; b < boneCount; b++)
        {
            if (dOff + 70 > dataBytes.Length) break;
            dOff += 52 + 16; // MatTransform + BoundingSphere
            var numVerts = BinaryPrimitives.ReadUInt16LittleEndian(dataBytes.Slice(dOff, 2));
            dOff += 2;
            var mat = boneSkinMatrices[b];
            for (var i = 0; i < numVerts && dOff + 6 <= dataBytes.Length; i++, dOff += 6)
            {
                var vIdx = BinaryPrimitives.ReadUInt16LittleEndian(dataBytes.Slice(dOff, 2));
                var w = BinaryPrimitives.ReadSingleLittleEndian(dataBytes.Slice(dOff + 2, 4));
                if (vIdx < n && w > 0.01f)
                {
                    (boneLists[vIdx] ??= new List<int>(4)).Add(b);
                }
                if (vIdx < n && w > 1e-5f)
                {
                    outPositions[vIdx] += Vector3.Transform(rawVerts[vIdx], mat) * w;
                    weightSums[vIdx] += w;
                    anyWeight = true;
                }
            }
        }

        for (var v = 0; v < n; v++)
        {
            if (boneLists[v] is { Count: > 0 } bl) vertexBones[v] = bl.ToArray();
        }
        if (!anyWeight) return false;
        for (var v = 0; v < n; v++)
        {
            outPositions[v] = weightSums[v] > 1e-5f ? (outPositions[v] / weightSums[v]) : rawVerts[v];
        }
        return true;
    }

    private static bool TryExtractSseSkinnedPartition(
        string blockType,
        ReadOnlySpan<byte> span,
        RawNifBlocks raw,
        Matrix4x4[]? boneSkinMatrices,
        bool useLegacyShapeTransform,
        out Vector3[] positions,
        out Vector2[] uvs,
        out Vector4[]? vertexColors,
        out int[] triangles,
        out int[]?[]? vertexBones)
    {
        positions = Array.Empty<Vector3>();
        uvs = Array.Empty<Vector2>();
        vertexColors = null;
        triangles = Array.Empty<int>();
        vertexBones = null;

        if (span.Length < 96) return false;
        var ne = BinaryPrimitives.ReadInt32LittleEndian(span.Slice(4, 4));
        var o = 8 + 4 * ne + 8;
        if (o + 84 > span.Length) return false;

        Span<float> tr = stackalloc float[13];
        for (var i = 0; i < 13; i++)
        {
            tr[i] = BinaryPrimitives.ReadSingleLittleEndian(span.Slice(o + i * 4, 4));
        }

        var skinRef = BinaryPrimitives.ReadInt32LittleEndian(span.Slice(o + 72, 4));
        if (skinRef < 0 || skinRef >= raw.Blocks.Count) return false;
        var skinBytes = raw.GetSpan(skinRef);
        if (skinBytes.Length < 8) return false;
        var partRef = BinaryPrimitives.ReadInt32LittleEndian(skinBytes.Slice(4, 4));
        if (partRef < 0 || partRef >= raw.Blocks.Count || raw.Blocks[partRef].Type != "NiSkinPartition")
        {
            return false;
        }

        var q = raw.GetSpan(partRef);
        if (q.Length < 20) return false;
        var numParts = BinaryPrimitives.ReadInt32LittleEndian(q[..4]);
        var dataSize = BinaryPrimitives.ReadInt32LittleEndian(q.Slice(4, 4));
        var vertSize = BinaryPrimitives.ReadInt32LittleEndian(q.Slice(8, 4));
        var desc = BinaryPrimitives.ReadUInt64LittleEndian(q.Slice(12, 8));
        if (vertSize <= 0 || dataSize <= 0 || 20 + dataSize > q.Length) return false;

        var n = dataSize / vertSize;
        var uvOff = (int)((desc >> 8) & 0xFu) * 4;
        var vfFlags = (uint)(desc >> 44);
        var hasVertColors = (vfFlags & 0x20u) != 0;
        var hasSkinned = (vfFlags & 0x40u) != 0;
        var vcOff = (int)((desc >> 24) & 0xFu) * 4;
        var skinOff = (int)((desc >> 28) & 0xFu) * 4;
        var vBuf = q.Slice(20, dataSize);

        var rawPositions = new Vector3[n];
        positions = new Vector3[n];
        uvs = new Vector2[n];
        vertexBones = new int[]?[n];
        if (hasVertColors)
        {
            vertexColors = new Vector4[n];
        }

        var isDyn = blockType == "BSDynamicTriShape" && span.Length >= 16 * n;
        var dynStart = span.Length - 16 * n;

        var scale = tr[12];
        for (var k = 0; k < n; k++)
        {
            var vo = k * vertSize;
            float px, py, pz;
            if (isDyn)
            {
                var dOff = dynStart + k * 16;
                px = BinaryPrimitives.ReadSingleLittleEndian(span.Slice(dOff, 4));
                py = BinaryPrimitives.ReadSingleLittleEndian(span.Slice(dOff + 4, 4));
                pz = BinaryPrimitives.ReadSingleLittleEndian(span.Slice(dOff + 8, 4));
            }
            else
            {
                px = BinaryPrimitives.ReadSingleLittleEndian(vBuf.Slice(vo, 4));
                py = BinaryPrimitives.ReadSingleLittleEndian(vBuf.Slice(vo + 4, 4));
                pz = BinaryPrimitives.ReadSingleLittleEndian(vBuf.Slice(vo + 8, 4));
            }

            rawPositions[k] = new Vector3(px, py, pz);

            if (useLegacyShapeTransform)
            {
                var rx = (tr[3] * px + tr[4] * py + tr[5] * pz) * scale + tr[0];
                var ry = (tr[6] * px + tr[7] * py + tr[8] * pz) * scale + tr[1];
                var rz = (tr[9] * px + tr[10] * py + tr[11] * pz) * scale + tr[2];
                positions[k] = new Vector3(rx, ry, rz);
            }

            if (vo + uvOff + 4 <= vBuf.Length)
            {
                var hu = BinaryPrimitives.ReadHalfLittleEndian(vBuf.Slice(vo + uvOff, 2));
                var hv = BinaryPrimitives.ReadHalfLittleEndian(vBuf.Slice(vo + uvOff + 2, 2));
                uvs[k] = new Vector2((float)hu, (float)hv);
            }

            if (hasVertColors && vertexColors is not null && vo + vcOff + 4 <= vBuf.Length)
            {
                vertexColors[k] = new Vector4(
                    vBuf[vo + vcOff] * (1f / 255f),
                    vBuf[vo + vcOff + 1] * (1f / 255f),
                    vBuf[vo + vcOff + 2] * (1f / 255f),
                    vBuf[vo + vcOff + 3] * (1f / 255f));
            }
        }

        // Map triangles AND collect per-vertex influencing bone indices for accurate vertex skinning and outlier audits.
        var po = 20 + dataSize;
        var triList = new List<int>(n * 3);
        var skinnedDone = new bool[n];
        Span<int> tmpBones = stackalloc int[4];
        for (var p = 0; p < numParts; p++)
        {
            if (po + 10 > q.Length) break;
            int nv = BinaryPrimitives.ReadUInt16LittleEndian(q.Slice(po, 2));
            int ntr = BinaryPrimitives.ReadUInt16LittleEndian(q.Slice(po + 2, 2));
            int nbn = BinaryPrimitives.ReadUInt16LittleEndian(q.Slice(po + 4, 2));
            int nst = BinaryPrimitives.ReadUInt16LittleEndian(q.Slice(po + 6, 2));
            int nw = BinaryPrimitives.ReadUInt16LittleEndian(q.Slice(po + 8, 2));

            po += 10 + 2 * nbn;
            if (po >= q.Length) break;
            if (q[po++] != 0) po += 2 * nv;
            if (po >= q.Length) break;
            if (q[po++] != 0) po += nv * nw * 4;
            po += 2 * nst;
            if (po >= q.Length) break;
            if (q[po++] != 0)
            {
                if (nst > 0) return false; // strips fallback to NiflySharp
                po += 6 * ntr;
            }
            if (po >= q.Length) break;
            if (q[po++] != 0) po += nv * nw;
            po += 2 + 8; // factor/unk + vertexDesc (8 bytes)
            if (po + 6 * ntr > q.Length) break;

            for (var t = 0; t < ntr * 3; t++)
            {
                int idx = BinaryPrimitives.ReadUInt16LittleEndian(q.Slice(po + t * 2, 2));
                var vIdx = idx < n ? idx : 0;
                triList.Add(vIdx);

                if (!skinnedDone[vIdx])
                {
                    skinnedDone[vIdx] = true;
                    if (hasSkinned && boneSkinMatrices is { Length: > 0 } && skinOff + 12 <= vertSize)
                    {
                        var vo = vIdx * vertSize + skinOff;
                        var pRaw = rawPositions[vIdx];
                        var acc = Vector3.Zero;
                        var wSum = 0f;
                        var bCount = 0;
                        for (var k = 0; k < 4; k++)
                        {
                            var w = (float)BinaryPrimitives.ReadHalfLittleEndian(vBuf.Slice(vo + k * 2, 2));
                            // In Skyrim SE NiSkinPartition, vertex-buffer bone indices are global NiSkinInstance bone indices.
                            var globalBone = vBuf[vo + 8 + k];
                            if (w > 0.01f && globalBone < boneSkinMatrices.Length)
                            {
                                tmpBones[bCount++] = globalBone;
                            }
                            if (w > 1e-5f && globalBone < boneSkinMatrices.Length)
                            {
                                acc += Vector3.Transform(pRaw, boneSkinMatrices[globalBone]) * w;
                                wSum += w;
                            }
                        }
                        if (bCount > 0) vertexBones[vIdx] = tmpBones[..bCount].ToArray();
                        if (!useLegacyShapeTransform)
                        {
                            positions[vIdx] = wSum > 1e-5f ? (acc / wSum) : pRaw;
                        }
                    }
                    else if (!useLegacyShapeTransform)
                    {
                        positions[vIdx] = rawPositions[vIdx];
                    }
                }
            }
            po += 6 * ntr;
        }

        if (!useLegacyShapeTransform)
        {
            for (var i = 0; i < n; i++)
            {
                if (!skinnedDone[i]) positions[i] = rawPositions[i];
            }
        }

        triangles = triList.ToArray();
        return triangles.Length >= 3;
    }
}
