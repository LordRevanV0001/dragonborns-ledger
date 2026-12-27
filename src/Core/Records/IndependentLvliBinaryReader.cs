using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using DragonbornsLedger.Core.IO;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;

namespace DragonbornsLedger.Core.Records;

/// <summary>
/// Independent raw binary Skyrim SE plugin reader for LVLI records only (does not use Mutagen's LVLI parser).
/// Used to cross-verify Mutagen catalog reads field-by-field.
/// </summary>
public static class IndependentLvliBinaryReader
{
    public sealed record BinaryLvliRecord(
        FormKey FormKey,
        string EditorId,
        string PluginName,
        byte Flags,
        byte ChanceNone,
        IReadOnlyList<RawLvliEntry> Entries);

    public static Dictionary<FormKey, BinaryLvliRecord> ReadPluginLvlis(string pluginPath, string pluginFileName)
    {
        var bytes = FileReadRetry.ReadAllBytes(pluginPath);
        var span = bytes.AsSpan();
        var result = new Dictionary<FormKey, BinaryLvliRecord>();
        var selfModKey = ModKey.FromFileName(pluginFileName);
        var masters = new List<ModKey>();

        var pos = 0;
        if (span.Length < 24 || !IsSig(span, 0, "TES4"))
        {
            return result;
        }

        // Parse TES4 header to get MAST list
        var tes4Size = (int)BinaryPrimitives.ReadUInt32LittleEndian(span.Slice(4, 4));
        var tes4End = 24 + tes4Size;
        var sp = 24;
        while (sp + 6 <= tes4End && tes4End <= span.Length)
        {
            var sub = Encoding.ASCII.GetString(span.Slice(sp, 4));
            var subLen = BinaryPrimitives.ReadUInt16LittleEndian(span.Slice(sp + 4, 2));
            sp += 6;
            if (sp + subLen > tes4End) break;
            if (sub == "MAST")
            {
                var name = ReadNullTermAscii(span.Slice(sp, subLen));
                if (ModKey.TryFromNameAndExtension(name, out var mk))
                {
                    masters.Add(mk);
                }
            }
            sp += subLen;
        }

        pos = tes4End;
        ScanGroups(span, pos, span.Length, masters, selfModKey, pluginFileName, result);
        return result;
    }

    private static void ScanGroups(
        ReadOnlySpan<byte> span,
        int start,
        int end,
        List<ModKey> masters,
        ModKey selfModKey,
        string pluginFileName,
        Dictionary<FormKey, BinaryLvliRecord> output)
    {
        var pos = start;
        while (pos + 24 <= end)
        {
            var sig = Encoding.ASCII.GetString(span.Slice(pos, 4));
            var dataSize = (int)BinaryPrimitives.ReadUInt32LittleEndian(span.Slice(pos + 4, 4));
            if (sig == "GRUP")
            {
                if (dataSize < 24 || pos + dataSize > end) break;
                var label = Encoding.ASCII.GetString(span.Slice(pos + 8, 4));
                var groupType = BinaryPrimitives.ReadInt32LittleEndian(span.Slice(pos + 12, 4));
                if (groupType == 0 && label == "LVLI")
                {
                    ScanGroups(span, pos + 24, pos + dataSize, masters, selfModKey, pluginFileName, output);
                }
                pos += dataSize;
                continue;
            }

            var recEnd = pos + 24 + dataSize;
            if (recEnd > end || dataSize < 0) break;

            if (sig == "LVLI")
            {
                var recFlags = BinaryPrimitives.ReadUInt32LittleEndian(span.Slice(pos + 8, 4));
                var rawFormId = BinaryPrimitives.ReadUInt32LittleEndian(span.Slice(pos + 12, 4));
                var formKey = ResolveFormKey(rawFormId, masters, selfModKey);
                var payload = span.Slice(pos + 24, dataSize);

                if ((recFlags & 0x00000020u) != 0)
                {
                    // Deleted record
                    output.Remove(formKey);
                }
                else
                {
                    byte[]? decomp = null;
                    ReadOnlySpan<byte> subSpan = payload;
                    if ((recFlags & 0x00040000u) != 0 && payload.Length >= 4)
                    {
                        var uncompSize = (int)BinaryPrimitives.ReadUInt32LittleEndian(payload[..4]);
                        decomp = new byte[uncompSize];
                        using var ms = new MemoryStream(payload[4..].ToArray());
                        using var zlib = new ZLibStream(ms, CompressionMode.Decompress);
                        zlib.ReadExactly(decomp);
                        subSpan = decomp;
                    }

                    output[formKey] = ParseLvliSubrecords(formKey, pluginFileName, subSpan, masters, selfModKey);
                }
            }

            pos = recEnd;
        }
    }

    private static BinaryLvliRecord ParseLvliSubrecords(
        FormKey formKey,
        string pluginFileName,
        ReadOnlySpan<byte> data,
        List<ModKey> masters,
        ModKey selfModKey)
    {
        var edid = string.Empty;
        byte chanceNone = 0;
        byte flags = 0;
        var entries = new List<RawLvliEntry>();

        var p = 0;
        while (p + 6 <= data.Length)
        {
            var sig = Encoding.ASCII.GetString(data.Slice(p, 4));
            var len = BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(p + 4, 2));
            p += 6;
            if (p + len > data.Length) break;
            var body = data.Slice(p, len);
            p += len;

            switch (sig)
            {
                case "EDID":
                    edid = ReadNullTermAscii(body);
                    break;
                case "LVLD" when body.Length >= 1:
                    chanceNone = body[0];
                    break;
                case "LVLF" when body.Length >= 1:
                    flags = body[0];
                    break;
                case "LVLO" when body.Length >= 12:
                    var level = BinaryPrimitives.ReadInt16LittleEndian(body.Slice(0, 2));
                    var rawRef = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(4, 4));
                    var count = BinaryPrimitives.ReadInt16LittleEndian(body.Slice(8, 2));
                    var refKey = ResolveFormKey(rawRef, masters, selfModKey);
                    entries.Add(new RawLvliEntry(level, count, refKey));
                    break;
            }
        }

        return new BinaryLvliRecord(formKey, edid, pluginFileName, flags, chanceNone, entries);
    }

    private static FormKey ResolveFormKey(uint rawFormId, List<ModKey> masters, ModKey selfModKey)
    {
        var modIndex = (int)(rawFormId >> 24);
        var localId = rawFormId & 0x00FFFFFFu;
        var modKey = modIndex < masters.Count ? masters[modIndex] : selfModKey;
        return new FormKey(modKey, localId);
    }

    private static bool IsSig(ReadOnlySpan<byte> span, int offset, string sig)
        => span[offset] == sig[0] && span[offset + 1] == sig[1] && span[offset + 2] == sig[2] && span[offset + 3] == sig[3];

    private static string ReadNullTermAscii(ReadOnlySpan<byte> bytes)
    {
        var nul = bytes.IndexOf((byte)0);
        var slice = nul >= 0 ? bytes[..nul] : bytes;
        return Encoding.UTF8.GetString(slice);
    }
}
