using System.Buffers.Binary;
using System.Text;

namespace DragonbornsLedger.Core.Assets;

public sealed record NifShapeTextureInfo(
    string ShapeName,
    int BlockIndex,
    string BlockType,
    bool HasLightingShader,
    uint ShaderType,
    uint ShaderFlags1,
    uint ShaderFlags2,
    IReadOnlyList<string> TextureSlots);

public static class NifTextureScanner
{
    static NifTextureScanner()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    public static IReadOnlyList<NifShapeTextureInfo> ScanShapes(ReadOnlySpan<byte> data)
    {
        var results = new List<NifShapeTextureInfo>();
        var nl = data.IndexOf((byte)'\n');
        if (nl < 0 || nl + 18 >= data.Length)
        {
            return results;
        }

        var latin1 = Encoding.GetEncoding(1252);
        var headerText = latin1.GetString(data[..nl]);
        if (!headerText.Contains("Gamebryo", StringComparison.OrdinalIgnoreCase) &&
            !headerText.Contains("NetImmerse", StringComparison.OrdinalIgnoreCase))
        {
            return results;
        }

        var o = nl + 1;
        var version = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(o, 4));
        var endian = data[o + 4];
        if (endian == 0 || version < 0x14000000u)
        {
            return results;
        }

        var userVer = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(o + 5, 4));
        var numBlocks = (int)BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(o + 9, 4));
        if (numBlocks <= 0 || numBlocks > 100000)
        {
            return results;
        }
        o += 13;

        uint bsVersion = 0;
        if (userVer >= 11)
        {
            bsVersion = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(o, 4));
            o += 4;
            var strCount = bsVersion >= 130 ? 4 : 3;
            for (var i = 0; i < strCount; i++)
            {
                if (o >= data.Length) return results;
                int sLen = data[o];
                o += 1 + sLen;
            }
            if (userVer >= 12 && bsVersion < 130)
            {
                // Older FO3/Skyrim LE v83 still has 3 export strings only, no extra bytes before numBlockTypes.
            }
        }

        if (o + 2 > data.Length) return results;
        int numTypes = BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(o, 2));
        o += 2;

        var blockTypes = new string[numTypes];
        for (var i = 0; i < numTypes; i++)
        {
            if (o + 4 > data.Length) return results;
            var len = (int)BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(o, 4));
            o += 4;
            if (len < 0 || o + len > data.Length) return results;
            blockTypes[i] = Encoding.UTF8.GetString(data.Slice(o, len));
            o += len;
        }

        if (o + numBlocks * 6 > data.Length) return results;
        var typeIndices = new ushort[numBlocks];
        for (var i = 0; i < numBlocks; i++)
        {
            typeIndices[i] = (ushort)(BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(o, 2)) & 0x7FFFu);
            o += 2;
        }

        var blockSizes = new int[numBlocks];
        for (var i = 0; i < numBlocks; i++)
        {
            blockSizes[i] = (int)BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(o, 4));
            o += 4;
        }

        if (o + 8 > data.Length) return results;
        var numStrings = (int)BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(o, 4));
        o += 8;

        var strings = new string[Math.Max(0, numStrings)];
        for (var i = 0; i < numStrings; i++)
        {
            if (o + 4 > data.Length) return results;
            var len = (int)BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(o, 4));
            o += 4;
            if (len < 0 || o + len > data.Length) return results;
            strings[i] = latin1.GetString(data.Slice(o, len));
            o += len;
        }

        if (o + 4 > data.Length) return results;
        var numGroups = (int)BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(o, 4));
        o += 4 + 4 * numGroups;

        var blockOffsets = new int[numBlocks];
        for (var i = 0; i < numBlocks; i++)
        {
            blockOffsets[i] = o;
            o += blockSizes[i];
            if (o > data.Length)
            {
                return results;
            }
        }

        string GetStr(int idx) => idx >= 0 && idx < strings.Length ? strings[idx] : string.Empty;
        string GetType(int bIdx) => bIdx >= 0 && bIdx < numBlocks && typeIndices[bIdx] < blockTypes.Length
            ? blockTypes[typeIndices[bIdx]]
            : string.Empty;

        for (var bIdx = 0; bIdx < numBlocks; bIdx++)
        {
            var bType = GetType(bIdx);
            var block = data.Slice(blockOffsets[bIdx], blockSizes[bIdx]);

            if (bType is "BSTriShape" or "BSDynamicTriShape" or "BSSubIndexTriShape" or "BSMeshLODTriShape")
            {
                if (block.Length < 96) continue;
                var nameIdx = BinaryPrimitives.ReadInt32LittleEndian(block[..4]);
                var numExtra = BinaryPrimitives.ReadInt32LittleEndian(block.Slice(4, 4));
                if (numExtra < 0 || numExtra > 1024) continue;
                var avOff = 8 + 4 * numExtra + 8; // controller (4) + flags (4)
                if (avOff + 84 > block.Length) continue;
                // Transform is 13 floats (52 bytes) + collision ref (4) + bounding sphere (16) = 72 bytes
                var shaderRef = BinaryPrimitives.ReadInt32LittleEndian(block.Slice(avOff + 76, 4));
                results.Add(ReadShaderForShape(GetStr(nameIdx), bIdx, bType, shaderRef, data, blockOffsets, blockSizes, GetType, latin1));
            }
            else if (bType is "NiTriShape" or "NiTriStrips")
            {
                if (block.Length < 88) continue;
                var nameIdx = BinaryPrimitives.ReadInt32LittleEndian(block[..4]);
                var numExtra = BinaryPrimitives.ReadInt32LittleEndian(block.Slice(4, 4));
                if (numExtra < 0 || numExtra > 1024) continue;
                var propCountOff = 8 + 4 * numExtra + 8 + 52 + 4; // controller(4)+flags(4)+transform(52)+collision(4)
                // In Skyrim bsVersion >= 83, NiAVObject has flags(uint32), transform(52), collision(4), then NiGeometry has boundingSphere or properties depending on bsVersion.
                var shaderRef = -1;
                if (bsVersion >= 83 && propCountOff + 20 <= block.Length)
                {
                    // Skyrim LE NiTriShape: flags is uint32, transform(52), velocity? No: collision(4), dataRef(4), skinRef(4), hasShader/shaderProps: actually in BSStreamHeader >= 83 NiGeometry has ShaderPropertyRef & AlphaPropertyRef at the end!
                    var sRef = BinaryPrimitives.ReadInt32LittleEndian(block.Slice(block.Length - 8, 4));
                    if (GetType(sRef) == "BSLightingShaderProperty")
                    {
                        shaderRef = sRef;
                    }
                }
                results.Add(ReadShaderForShape(GetStr(nameIdx), bIdx, bType, shaderRef, data, blockOffsets, blockSizes, GetType, latin1));
            }
        }

        return results;
    }

    private static NifShapeTextureInfo ReadShaderForShape(
        string shapeName,
        int blockIdx,
        string blockType,
        int shaderRef,
        ReadOnlySpan<byte> data,
        int[] blockOffsets,
        int[] blockSizes,
        Func<int, string> getType,
        Encoding latin1)
    {
        if (shaderRef < 0 || getType(shaderRef) != "BSLightingShaderProperty")
        {
            return new NifShapeTextureInfo(shapeName, blockIdx, blockType, false, 0, 0, 0, Array.Empty<string>());
        }

        var sh = data.Slice(blockOffsets[shaderRef], blockSizes[shaderRef]);
        if (sh.Length < 32)
        {
            return new NifShapeTextureInfo(shapeName, blockIdx, blockType, true, 0, 0, 0, Array.Empty<string>());
        }

        // BSLightingShaderProperty:
        // uint32 SkyrimShaderType (at offset 0), then NiObjectNET: Name(int32), NumExtraData(uint32), ExtraData[...], Controller(int32)
        // then ShaderFlags1(uint32), ShaderFlags2(uint32), UVOffset(8), UVScale(8), TextureSetRef(int32)
        var shaderType = BinaryPrimitives.ReadUInt32LittleEndian(sh[..4]);
        var numExtra = BinaryPrimitives.ReadInt32LittleEndian(sh.Slice(8, 4));
        var flagsOff = 12 + Math.Max(0, numExtra) * 4 + 4;
        uint sf1 = 0, sf2 = 0;
        var texSetRef = -1;
        if (flagsOff + 28 <= sh.Length)
        {
            sf1 = BinaryPrimitives.ReadUInt32LittleEndian(sh.Slice(flagsOff, 4));
            sf2 = BinaryPrimitives.ReadUInt32LittleEndian(sh.Slice(flagsOff + 4, 4));
            texSetRef = BinaryPrimitives.ReadInt32LittleEndian(sh.Slice(flagsOff + 24, 4));
        }

        var slots = new List<string>();
        if (texSetRef >= 0 && getType(texSetRef) == "BSShaderTextureSet")
        {
            var ts = data.Slice(blockOffsets[texSetRef], blockSizes[texSetRef]);
            if (ts.Length >= 4)
            {
                var count = BinaryPrimitives.ReadInt32LittleEndian(ts[..4]);
                var p = 4;
                for (var i = 0; i < count && i < 16 && p + 4 <= ts.Length; i++)
                {
                    var len = BinaryPrimitives.ReadInt32LittleEndian(ts.Slice(p, 4));
                    p += 4;
                    if (len < 0 || p + len > ts.Length) break;
                    slots.Add(latin1.GetString(ts.Slice(p, len)));
                    p += len;
                }
            }
        }

        return new NifShapeTextureInfo(shapeName, blockIdx, blockType, true, shaderType, sf1, sf2, slots);
    }

    public static string NormalizeTextureSlotPath(string? rawSlotPath)
    {
        if (string.IsNullOrWhiteSpace(rawSlotPath))
        {
            return string.Empty;
        }

        var norm = Vfs.VirtualFileIndex.NormalizeRelativePath(rawSlotPath);
        if (norm.Length == 0)
        {
            return string.Empty;
        }

        if (!norm.StartsWith("textures\\", StringComparison.OrdinalIgnoreCase))
        {
            norm = "textures\\" + norm;
        }

        return norm;
    }

    public static string NormalizeMeshPath(string? rawMeshPath)
    {
        if (string.IsNullOrWhiteSpace(rawMeshPath))
        {
            return string.Empty;
        }

        var norm = Vfs.VirtualFileIndex.NormalizeRelativePath(rawMeshPath);
        if (norm.Length == 0)
        {
            return string.Empty;
        }

        if (!norm.StartsWith("meshes\\", StringComparison.OrdinalIgnoreCase))
        {
            norm = "meshes\\" + norm;
        }

        return norm;
    }
}
