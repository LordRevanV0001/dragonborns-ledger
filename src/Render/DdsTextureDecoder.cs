using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.IO;
using System.Runtime.CompilerServices;
using BCnEncoder.Decoder;
using BCnEncoder.Shared;
using BCnEncoder.Shared.ImageFiles;

namespace DragonbornsLedger.Render;

public sealed class DecodedTexture
{
    public int Width { get; }
    public int Height { get; }
    public byte[] Rgba { get; }

    public DecodedTexture(int width, int height, byte[] rgba)
    {
        Width = width;
        Height = height;
        Rgba = rgba;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void SampleBilinear(float u, float v, out float r, out float g, out float b, out float a)
    {
        if (!float.IsFinite(u)) u = 0f;
        if (!float.IsFinite(v)) v = 0f;

        var uf = u - MathF.Floor(u);
        var vf = v - MathF.Floor(v);

        var x = uf * Width - 0.5f;
        var y = vf * Height - 0.5f;

        var x0 = (int)MathF.Floor(x);
        var y0 = (int)MathF.Floor(y);
        var fx = x - x0;
        var fy = y - y0;

        var w = Width;
        var h = Height;
        var xa = ((x0 % w) + w) % w;
        var xb = xa + 1 < w ? xa + 1 : 0;
        var ya = ((y0 % h) + h) % h;
        var yb = ya + 1 < h ? ya + 1 : 0;

        var i00 = (ya * w + xa) * 4;
        var i10 = (ya * w + xb) * 4;
        var i01 = (yb * w + xa) * 4;
        var i11 = (yb * w + xb) * 4;

        var w00 = (1f - fx) * (1f - fy) * (1f / 255f);
        var w10 = fx * (1f - fy) * (1f / 255f);
        var w01 = (1f - fx) * fy * (1f / 255f);
        var w11 = fx * fy * (1f / 255f);

        var d = Rgba;
        r = d[i00] * w00 + d[i10] * w10 + d[i01] * w01 + d[i11] * w11;
        g = d[i00 + 1] * w00 + d[i10 + 1] * w10 + d[i01 + 1] * w01 + d[i11 + 1] * w11;
        b = d[i00 + 2] * w00 + d[i10 + 2] * w10 + d[i01 + 2] * w01 + d[i11 + 2] * w11;
        a = d[i00 + 3] * w00 + d[i10 + 3] * w10 + d[i01 + 3] * w01 + d[i11 + 3] * w11;
    }
}

public sealed class DdsTextureDecoder
{
    private readonly int _maxCachedTextures;
    private readonly ConcurrentDictionary<string, DecodedTexture> _cache = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentQueue<string> _fifo = new();

    public DdsTextureDecoder(int maxCachedTextures = 16)
    {
        _maxCachedTextures = Math.Max(4, maxCachedTextures);
    }

    public void ClearCache()
    {
        _cache.Clear();
        while (_fifo.TryDequeue(out _)) { }
    }

    public void RetainOnly(IReadOnlySet<string> keepKeys)
    {
        foreach (var k in _cache.Keys.ToArray())
        {
            if (!keepKeys.Contains(k))
            {
                _cache.TryRemove(k, out _);
            }
        }
    }

    public DecodedTexture? DecodeOrGetCached(
        string cacheKey,
        Func<long, int, byte[]?> readRangeLoose,
        Func<byte[]?> readAllFallback,
        int targetMinDimension = 1024,
        int maxDimensionCap = 1024)
    {
        if (_cache.TryGetValue(cacheKey, out var hit))
        {
            return hit;
        }

        DecodedTexture? decoded = null;

        // Fast zero-clone streaming path for loose files: read ONLY 148-byte header, then ONLY the target mip bytes!
        var header = readRangeLoose(0, 148);
        if (header is { Length: >= 128 } && TryParseDdsHeader(header, out var info))
        {
            PickTargetMip(info, targetMinDimension, maxDimensionCap, out var mipOffset, out var mipLen, out var mw, out var mh);
            if (info.Compression is { } fmt)
            {
                var mipData = readRangeLoose(mipOffset, mipLen);
                if (mipData is { Length: >= 1 })
                {
                    decoded = DecodeSingleBcMip(mipData, mw, mh, fmt, maxDimensionCap);
                }
            }
            else if (info.IsUncompressedRgb && info.RgbBitCount is 24 or 32)
            {
                var mipData = readRangeLoose(mipOffset, mipLen);
                if (mipData is { Length: >= 1 })
                {
                    decoded = DecodeUncompressedMip(mipData, mw, mh, info.RgbBitCount, info.RMask == 0x00FF0000u, maxDimensionCap);
                }
            }
        }

        // BSA or unsupported header fallback: read once and slice target mip WITHOUT cloning whole buffer!
        if (decoded is null)
        {
            var raw = readAllFallback();
            if (raw is null || raw.Length < 128) return null;
            decoded = DecodeDds(raw, targetMinDimension, maxDimensionCap);
        }

        if (decoded is null) return null;

        if (_cache.TryAdd(cacheKey, decoded))
        {
            _fifo.Enqueue(cacheKey);
            while (_cache.Count > _maxCachedTextures && _fifo.TryDequeue(out var evict))
            {
                _cache.TryRemove(evict, out _);
            }
        }

        return decoded;
    }

    public static DecodedTexture? DecodeDds(byte[] rawBytes, int targetMinDimension = 1024, int maxDimensionCap = 1024)
    {
        if (rawBytes.Length < 128 || !TryParseDdsHeader(rawBytes, out var info))
        {
            return null;
        }

        // Direct single-mip slice (NO rawBytes.Clone(), NO DdsFile.Load duplicating all mips!)
        PickTargetMip(info, targetMinDimension, maxDimensionCap, out var mipOffset, out var mipLen, out var mw, out var mh);
        if (mipOffset >= 0 && mipOffset + mipLen <= rawBytes.Length)
        {
            if (info.Compression is { } fmt)
            {
                var slice = rawBytes.AsSpan(mipOffset, mipLen);
                var direct = DecodeSingleBcMip(slice, mw, mh, fmt, maxDimensionCap);
                if (direct is not null) return direct;
            }
            else if (info.IsUncompressedRgb && info.RgbBitCount is 24 or 32)
            {
                var slice = rawBytes.AsSpan(mipOffset, mipLen);
                var direct = DecodeUncompressedMip(slice, mw, mh, info.RgbBitCount, info.RMask == 0x00FF0000u, maxDimensionCap);
                if (direct is not null) return direct;
            }
        }

        // Final fallback for exotic/legacy DDS formats
        try
        {
            using var ms = new MemoryStream(rawBytes, writable: false);
            var dds = DdsFile.Load(ms);
            if (dds.Faces.Count == 0 || dds.Faces[0].MipMaps.Length == 0) return null;
            var decoder = new BcDecoder();
            var format = decoder.GetFormat(dds);
            var mips = dds.Faces[0].MipMaps;
            var chosenIdx = 0;
            for (var i = 0; i < mips.Length; i++)
            {
                if (Math.Max(mips[i].Width, mips[i].Height) >= targetMinDimension) chosenIdx = i;
            }
            var mip = mips[chosenIdx];
            return DecodeSingleBcMip(mip.Data, (int)mip.Width, (int)mip.Height, format, maxDimensionCap);
        }
        catch
        {
            return null;
        }
    }

    private readonly record struct DdsHeaderInfo(
        int Width,
        int Height,
        int MipMapCount,
        int HeaderSize,
        CompressionFormat? Compression,
        int BlockBytes,
        bool IsUncompressedRgb,
        int RgbBitCount,
        uint RMask);

    private static bool TryParseDdsHeader(ReadOnlySpan<byte> h, out DdsHeaderInfo info)
    {
        info = default;
        if (h.Length < 128 || h[0] != (byte)'D' || h[1] != (byte)'D' || h[2] != (byte)'S' || h[3] != (byte)' ')
            return false;

        var height = BinaryPrimitives.ReadInt32LittleEndian(h.Slice(12, 4));
        var width = BinaryPrimitives.ReadInt32LittleEndian(h.Slice(16, 4));
        var mipCount = Math.Max(1, BinaryPrimitives.ReadInt32LittleEndian(h.Slice(28, 4)));
        var pfFlags = BinaryPrimitives.ReadUInt32LittleEndian(h.Slice(80, 4));
        var fourCc = BinaryPrimitives.ReadUInt32LittleEndian(h.Slice(84, 4));
        var rgbBitCount = BinaryPrimitives.ReadInt32LittleEndian(h.Slice(88, 4));
        var rMask = BinaryPrimitives.ReadUInt32LittleEndian(h.Slice(92, 4));

        if (width <= 0 || height <= 0) return false;

        CompressionFormat? fmt = null;
        var blockBytes = 0;
        var headerSize = 128;
        var isUncompressed = false;
        var bits = rgbBitCount;

        if ((pfFlags & 0x04u) != 0) // DDPF_FOURCC
        {
            if (fourCc == 0x31545844u) { fmt = CompressionFormat.Bc1WithAlpha; blockBytes = 8; }      // DXT1
            else if (fourCc == 0x33545844u) { fmt = CompressionFormat.Bc2; blockBytes = 16; }         // DXT3
            else if (fourCc == 0x35545844u) { fmt = CompressionFormat.Bc3; blockBytes = 16; }         // DXT5
            else if (fourCc == 0x31495441u || fourCc == 0x55344342u) { fmt = CompressionFormat.Bc4; blockBytes = 8; }  // ATI1 / BC4U
            else if (fourCc == 0x32495441u || fourCc == 0x55354342u) { fmt = CompressionFormat.Bc5; blockBytes = 16; } // ATI2 / BC5U
            else if (fourCc == 0x30315844u && h.Length >= 148) // DX10
            {
                headerSize = 148;
                var dxgi = BinaryPrimitives.ReadUInt32LittleEndian(h.Slice(128, 4));
                switch (dxgi)
                {
                    case 71: case 72: fmt = CompressionFormat.Bc1WithAlpha; blockBytes = 8; break; // BC1
                    case 74: case 75: fmt = CompressionFormat.Bc2; blockBytes = 16; break;         // BC2
                    case 77: case 78: fmt = CompressionFormat.Bc3; blockBytes = 16; break;         // BC3
                    case 80: fmt = CompressionFormat.Bc4; blockBytes = 8; break;                   // BC4
                    case 83: fmt = CompressionFormat.Bc5; blockBytes = 16; break;                  // BC5
                    case 98: case 99: fmt = CompressionFormat.Bc7; blockBytes = 16; break;         // BC7
                    case 28: case 29: case 87: case 90: case 91: case 93:
                        isUncompressed = true;
                        bits = 32;
                        if (dxgi is 87 or 90 or 91 or 93) rMask = 0x00FF0000u;
                        break;
                    default:
                        return false;
                }
            }
            else
            {
                return false;
            }
        }
        else if ((pfFlags & 0x40u) != 0 && rgbBitCount is 24 or 32)
        {
            isUncompressed = true;
        }
        else
        {
            return false;
        }

        info = new DdsHeaderInfo(width, height, mipCount, headerSize, fmt, blockBytes, isUncompressed, bits, rMask);
        return true;
    }

    private static void PickTargetMip(
        DdsHeaderInfo info,
        int targetMinDimension,
        int maxDimensionCap,
        out int offset,
        out int length,
        out int mipW,
        out int mipH)
    {
        var chosenIdx = 0;
        var w = info.Width;
        var h = info.Height;
        for (var i = 0; i < info.MipMapCount; i++)
        {
            var maxSide = Math.Max(w, h);
            if (maxSide >= targetMinDimension) chosenIdx = i;
            if (maxSide <= maxDimensionCap && w >= 4 && h >= 4 && chosenIdx == 0 && Math.Max(info.Width, info.Height) > maxDimensionCap)
                chosenIdx = i;
            if (w == 1 && h == 1) break;
            w = Math.Max(1, w >> 1);
            h = Math.Max(1, h >> 1);
        }

        offset = info.HeaderSize;
        w = info.Width;
        h = info.Height;
        length = 0;
        mipW = w;
        mipH = h;

        for (var i = 0; i <= chosenIdx; i++)
        {
            var sz = info.Compression is not null
                ? Math.Max(1, (w + 3) >> 2) * Math.Max(1, (h + 3) >> 2) * info.BlockBytes
                : w * h * (info.RgbBitCount / 8);
            if (i == chosenIdx)
            {
                length = sz;
                mipW = w;
                mipH = h;
            }
            else
            {
                offset += sz;
                w = Math.Max(1, w >> 1);
                h = Math.Max(1, h >> 1);
            }
        }
    }

    private static DecodedTexture? DecodeSingleBcMip(ReadOnlySpan<byte> mipData, int w, int h, CompressionFormat fmt, int maxDimensionCap)
    {
        var decoder = new BcDecoder();
        var colors = decoder.DecodeRaw(mipData.ToArray(), w, h, fmt);
        var rgba = new byte[w * h * 4];
        for (var p = 0; p < colors.Length; p++)
        {
            var c = colors[p];
            var o = p * 4;
            rgba[o] = c.r;
            rgba[o + 1] = c.g;
            rgba[o + 2] = c.b;
            rgba[o + 3] = c.a;
        }
        var tex = new DecodedTexture(w, h, rgba);
        while (Math.Max(tex.Width, tex.Height) > maxDimensionCap && tex.Width >= 8 && tex.Height >= 8)
            tex = DownsampleHalf(tex);
        return tex;
    }

    private static DecodedTexture? DecodeUncompressedMip(ReadOnlySpan<byte> mipData, int w, int h, int bitCount, bool isBgr, int maxDimensionCap)
    {
        var bpp = bitCount / 8;
        if (mipData.Length < w * h * bpp) return null;
        var rgba = new byte[w * h * 4];
        for (var i = 0; i < w * h; i++)
        {
            var s = i * bpp;
            var d = i * 4;
            rgba[d] = isBgr ? mipData[s + 2] : mipData[s];
            rgba[d + 1] = mipData[s + 1];
            rgba[d + 2] = isBgr ? mipData[s] : mipData[s + 2];
            rgba[d + 3] = bpp == 4 ? mipData[s + 3] : (byte)255;
        }
        var tex = new DecodedTexture(w, h, rgba);
        while (Math.Max(tex.Width, tex.Height) > maxDimensionCap && tex.Width >= 8 && tex.Height >= 8)
            tex = DownsampleHalf(tex);
        return tex;
    }

    private static DecodedTexture DownsampleHalf(DecodedTexture src)
    {
        var dw = Math.Max(1, src.Width / 2);
        var dh = Math.Max(1, src.Height / 2);
        var dst = new byte[dw * dh * 4];
        var s = src.Rgba;
        var sw = src.Width;

        for (var y = 0; y < dh; y++)
        {
            var sy0 = y * 2;
            var sy1 = Math.Min(src.Height - 1, sy0 + 1);
            for (var x = 0; x < dw; x++)
            {
                var sx0 = x * 2;
                var sx1 = Math.Min(src.Width - 1, sx0 + 1);
                var i00 = (sy0 * sw + sx0) * 4;
                var i10 = (sy0 * sw + sx1) * 4;
                var i01 = (sy1 * sw + sx0) * 4;
                var i11 = (sy1 * sw + sx1) * 4;
                var o = (y * dw + x) * 4;
                dst[o] = (byte)((s[i00] + s[i10] + s[i01] + s[i11] + 2) >> 2);
                dst[o + 1] = (byte)((s[i00 + 1] + s[i10 + 1] + s[i01 + 1] + s[i11 + 1] + 2) >> 2);
                dst[o + 2] = (byte)((s[i00 + 2] + s[i10 + 2] + s[i01 + 2] + s[i11 + 2] + 2) >> 2);
                dst[o + 3] = (byte)((s[i00 + 3] + s[i10 + 3] + s[i01 + 3] + s[i11 + 3] + 2) >> 2);
            }
        }

        return new DecodedTexture(dw, dh, dst);
    }
}
