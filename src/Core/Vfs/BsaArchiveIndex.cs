using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using K4os.Compression.LZ4.Streams;
using DragonbornsLedger.Core.Diagnostics;
using DragonbornsLedger.Core.IO;
using DragonbornsLedger.Core.Sources;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Archives;

namespace DragonbornsLedger.Core.Vfs;

public readonly record struct BsaFilePointer(
    int ArchiveIndex,
    uint DataOffset,
    uint SizeAndFlags,
    uint ArchiveFlags,
    uint Version);

public sealed class BsaArchiveIndex
{
    private readonly IReadOnlyList<ArchiveEntry> _archives;
    private readonly Dictionary<string, BsaFilePointer> _winners = new(StringComparer.OrdinalIgnoreCase);
    private readonly AppLogger? _logger;

    static BsaArchiveIndex()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    public int IndexedFileCount => _winners.Count;

    public BsaArchiveIndex(IReadOnlyList<ArchiveEntry> archives, AppLogger? logger = null, CancellationToken ct = default)
    {
        _archives = archives;
        _logger = logger;

        // Parse archive directory tables in parallel into per-archive local lists,
        // then merge winners strictly in ascending load order so later archives always win.
        var perArchive = new List<(string RelPath, BsaFilePointer Ptr)>?[_archives.Count];
        Parallel.For(0, _archives.Count, new ParallelOptions { CancellationToken = ct }, i =>
        {
            ct.ThrowIfCancellationRequested();
            perArchive[i] = ParseSingleArchiveEntries(_archives[i], i);
        });

        for (var i = 0; i < perArchive.Length; i++)
        {
            ct.ThrowIfCancellationRequested();
            var list = perArchive[i];
            if (list is null) continue;
            for (var j = 0; j < list.Count; j++)
            {
                var item = list[j];
                _winners[item.RelPath] = item.Ptr;
            }
        }
    }

    public bool TryResolve(string normalizedRelativePath, out ArchiveEntry archive, out BsaFilePointer pointer)
    {
        if (_winners.TryGetValue(normalizedRelativePath, out pointer))
        {
            archive = _archives[pointer.ArchiveIndex];
            return true;
        }

        archive = null!;
        return false;
    }

    public IEnumerable<string> EnumerateMatchingPaths(Func<string, bool> predicate)
    {
        foreach (var key in _winners.Keys)
        {
            if (predicate(key))
            {
                yield return key;
            }
        }
    }

    public IReadOnlyList<ArchiveEntry> FindAllProviders(string normalizedRelativePath)
    {
        var matches = new List<ArchiveEntry>();
        for (var i = _archives.Count - 1; i >= 0; i--)
        {
            if (ArchiveContainsFile(_archives[i], normalizedRelativePath))
            {
                matches.Add(_archives[i]);
            }
        }
        return matches;
    }

    public byte[] ExtractBytes(string normalizedRelativePath, BsaFilePointer ptr)
    {
        var archive = _archives[ptr.ArchiveIndex];
        try
        {
            return ExtractDirect(archive.FullPath, ptr);
        }
        catch (Exception)
        {
            // Fallback to Mutagen's Archive reader for any non-standard compression variant.
            return ExtractViaMutagen(archive.FullPath, normalizedRelativePath);
        }
    }

    private List<(string RelPath, BsaFilePointer Ptr)>? ParseSingleArchiveEntries(ArchiveEntry archive, int archiveIndex)
    {
        if (!File.Exists(archive.FullPath))
        {
            return null;
        }

        try
        {
            using var fs = FileReadRetry.OpenReadShared(archive.FullPath);
            Span<byte> header = stackalloc byte[36];
            if (fs.ReadAtLeast(header, 36, throwOnEndOfStream: false) < 36)
            {
                return null;
            }

            if (header[0] != (byte)'B' || header[1] != (byte)'S' || header[2] != (byte)'A' || header[3] != 0)
            {
                return null;
            }

            var version = BinaryPrimitives.ReadUInt32LittleEndian(header.Slice(4, 4));
            var folderOffset = BinaryPrimitives.ReadUInt32LittleEndian(header.Slice(8, 4));
            var archiveFlags = BinaryPrimitives.ReadUInt32LittleEndian(header.Slice(12, 4));
            var folderCount = (int)BinaryPrimitives.ReadUInt32LittleEndian(header.Slice(16, 4));
            var fileCount = (int)BinaryPrimitives.ReadUInt32LittleEndian(header.Slice(20, 4));
            var totalFolderNameLen = (int)BinaryPrimitives.ReadUInt32LittleEndian(header.Slice(24, 4));
            var totalFileNameLen = (int)BinaryPrimitives.ReadUInt32LittleEndian(header.Slice(28, 4));

            if ((archiveFlags & 0x03) != 0x03 || folderCount <= 0 || fileCount <= 0)
            {
                return null;
            }

            var folderRecSize = version >= 105 ? 24 : 16;
            var totalDirectoryBytes =
                folderCount * folderRecSize +
                folderCount + totalFolderNameLen +
                fileCount * 16 +
                totalFileNameLen;

            fs.Position = folderOffset;
            var table = new byte[totalDirectoryBytes];
            var read = fs.ReadAtLeast(table, totalDirectoryBytes, throwOnEndOfStream: false);
            if (read < totalDirectoryBytes)
            {
                return null;
            }

            var latin1 = Encoding.GetEncoding(1252);
            var folderCounts = new int[folderCount];
            var pos = 0;
            for (var f = 0; f < folderCount; f++)
            {
                folderCounts[f] = (int)BinaryPrimitives.ReadUInt32LittleEndian(table.AsSpan(pos + 8, 4));
                pos += folderRecSize;
            }

            var folderNames = new string[folderCount];
            var fileRecords = new (int FolderIdx, uint SizeAndFlags, uint Offset)[fileCount];
            var fileIdx = 0;

            for (var f = 0; f < folderCount; f++)
            {
                var nameLen = table[pos++];
                var rawLen = nameLen > 0 && table[pos + nameLen - 1] == 0 ? nameLen - 1 : nameLen;
                var folderName = rawLen > 0
                    ? VirtualFileIndex.NormalizeRelativePath(latin1.GetString(table, pos, rawLen))
                    : string.Empty;
                folderNames[f] = folderName;
                pos += nameLen;

                var count = folderCounts[f];
                for (var j = 0; j < count; j++)
                {
                    var sizeAndFlags = BinaryPrimitives.ReadUInt32LittleEndian(table.AsSpan(pos + 8, 4));
                    var dataOffset = BinaryPrimitives.ReadUInt32LittleEndian(table.AsSpan(pos + 12, 4));
                    fileRecords[fileIdx++] = (f, sizeAndFlags, dataOffset);
                    pos += 16;
                }
            }

            var entries = new List<(string RelPath, BsaFilePointer Ptr)>(fileIdx);
            for (var i = 0; i < fileIdx; i++)
            {
                var start = pos;
                while (pos < table.Length && table[pos] != 0)
                {
                    pos++;
                }

                var fileName = latin1.GetString(table, start, pos - start);
                if (pos < table.Length && table[pos] == 0)
                {
                    pos++;
                }

                var rec = fileRecords[i];
                var folder = folderNames[rec.FolderIdx];
                var fullRel = string.IsNullOrEmpty(folder)
                    ? VirtualFileIndex.NormalizeRelativePath(fileName)
                    : $"{folder}\\{VirtualFileIndex.NormalizeRelativePath(fileName)}";

                entries.Add((fullRel, new BsaFilePointer(
                    archiveIndex,
                    rec.Offset,
                    rec.SizeAndFlags,
                    archiveFlags,
                    version)));
            }

            return entries;
        }
        catch (Exception ex)
        {
            _logger?.Warn($"Failed to index archive '{archive.FileName}': {ex.Message}");
            return null;
        }
    }

    private static bool ArchiveContainsFile(ArchiveEntry archive, string normalizedRelativePath)
    {
        if (!File.Exists(archive.FullPath))
        {
            return false;
        }

        try
        {
            var slashIdx = normalizedRelativePath.LastIndexOf('\\');
            var folderPath = slashIdx >= 0 ? normalizedRelativePath[..slashIdx] : string.Empty;
            var fileName = slashIdx >= 0 ? normalizedRelativePath[(slashIdx + 1)..] : normalizedRelativePath;
            var reader = Archive.CreateReader(GameRelease.SkyrimSE, archive.FullPath);
            if (!reader.TryGetFolder(folderPath, out var folder))
            {
                return false;
            }

            return folder.Files.Any(f => Path.GetFileName(f.Path).Equals(fileName, StringComparison.OrdinalIgnoreCase));
        }
        catch
        {
            return false;
        }
    }

    private static byte[] ExtractDirect(string archivePath, BsaFilePointer ptr)
    {
        using var fs = FileReadRetry.OpenReadShared(archivePath);
        fs.Position = ptr.DataOffset;

        var remaining = (int)(ptr.SizeAndFlags & 0x3FFFFFFFu);
        var defaultCompressed = (ptr.ArchiveFlags & 0x04u) != 0;
        var toggleCompressed = (ptr.SizeAndFlags & 0x40000000u) != 0;
        var isCompressed = defaultCompressed ^ toggleCompressed;

        if ((ptr.ArchiveFlags & 0x100u) != 0)
        {
            var bStrLen = fs.ReadByte();
            if (bStrLen < 0)
            {
                throw new EndOfStreamException();
            }
            fs.Position += bStrLen;
            remaining -= 1 + bStrLen;
        }

        if (!isCompressed)
        {
            var raw = new byte[remaining];
            fs.ReadExactly(raw);
            return raw;
        }

        Span<byte> uncompHeader = stackalloc byte[4];
        fs.ReadExactly(uncompHeader);
        var uncompressedSize = (int)BinaryPrimitives.ReadUInt32LittleEndian(uncompHeader);
        remaining -= 4;

        var compressedBytes = new byte[remaining];
        fs.ReadExactly(compressedBytes);

        if (uncompressedSize == 0)
        {
            return Array.Empty<byte>();
        }

        var output = new byte[uncompressedSize];
        using var ms = new MemoryStream(compressedBytes, writable: false);
        if (ptr.Version >= 105)
        {
            using var lz4 = LZ4Stream.Decode(ms);
            lz4.ReadExactly(output);
        }
        else
        {
            using var zlib = new ZLibStream(ms, CompressionMode.Decompress);
            zlib.ReadExactly(output);
        }

        return output;
    }

    private static byte[] ExtractViaMutagen(string archivePath, string normalizedRelativePath)
    {
        var slashIdx = normalizedRelativePath.LastIndexOf('\\');
        var folderPath = slashIdx >= 0 ? normalizedRelativePath[..slashIdx] : string.Empty;
        var fileName = slashIdx >= 0 ? normalizedRelativePath[(slashIdx + 1)..] : normalizedRelativePath;
        var reader = Archive.CreateReader(GameRelease.SkyrimSE, archivePath);
        if (reader.TryGetFolder(folderPath, out var folder))
        {
            var match = folder.Files.FirstOrDefault(
                f => Path.GetFileName(f.Path).Equals(fileName, StringComparison.OrdinalIgnoreCase));
            if (match is not null)
            {
                return match.GetBytes();
            }
        }

        throw new FileNotFoundException($"Entry '{normalizedRelativePath}' not found in '{archivePath}'.");
    }
}
