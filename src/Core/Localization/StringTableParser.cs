using System.Buffers.Binary;
using System.Text;

namespace DragonbornsLedger.Core.Localization;

public enum SkyrimStringsKind
{
    Strings,
    DlStrings,
    IlStrings
}

public static class StringTableParser
{
    static StringTableParser()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    public static Dictionary<uint, string> Parse(ReadOnlySpan<byte> data, SkyrimStringsKind kind)
    {
        var result = new Dictionary<uint, string>();
        if (data.Length < 8)
        {
            return result;
        }

        var count = BinaryPrimitives.ReadUInt32LittleEndian(data[..4]);
        var dirEnd = 8 + (int)count * 8;
        if (dirEnd > data.Length || dirEnd < 8)
        {
            return result;
        }

        var dataBlock = data[dirEnd..];
        for (var i = 0; i < count; i++)
        {
            var entryOffset = 8 + i * 8;
            var id = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(entryOffset, 4));
            var relOffset = (int)BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(entryOffset + 4, 4));
            if (relOffset < 0 || relOffset >= dataBlock.Length)
            {
                continue;
            }

            if (kind == SkyrimStringsKind.Strings)
            {
                var slice = dataBlock[relOffset..];
                var nul = slice.IndexOf((byte)0);
                var strBytes = nul >= 0 ? slice[..nul] : slice;
                result[id] = DecodeSkyrimBytes(strBytes);
            }
            else
            {
                if (relOffset + 4 > dataBlock.Length)
                {
                    continue;
                }

                var len = (int)BinaryPrimitives.ReadUInt32LittleEndian(dataBlock.Slice(relOffset, 4));
                if (len <= 0)
                {
                    result[id] = string.Empty;
                    continue;
                }

                var available = Math.Min(len, dataBlock.Length - (relOffset + 4));
                if (available <= 0)
                {
                    result[id] = string.Empty;
                    continue;
                }

                var slice = dataBlock.Slice(relOffset + 4, available);
                if (slice[^1] == 0)
                {
                    slice = slice[..^1];
                }
                else
                {
                    var nul = slice.IndexOf((byte)0);
                    if (nul >= 0)
                    {
                        slice = slice[..nul];
                    }
                }

                result[id] = DecodeSkyrimBytes(slice);
            }
        }

        return result;
    }

    private static string DecodeSkyrimBytes(ReadOnlySpan<byte> bytes)
    {
        if (bytes.IsEmpty)
        {
            return string.Empty;
        }

        try
        {
            var utf8Strict = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
            return utf8Strict.GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            return Encoding.GetEncoding(1252).GetString(bytes);
        }
    }
}
