using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

/// <summary>
/// Reads the secure partition of an XCI cartridge image. The HFS0 walking here
/// is written on purpose independently of the application parsers, so a test
/// that finds a readable NCA also cross-checks the container parsing of the
/// product code.
/// </summary>
internal static class XciProbe
{
    /// <summary>An NCA of the secure partition: its name and where its data lies.</summary>
    internal sealed record NcaEntry(string Name, long Offset, long Size);

    /// <summary>An NCA image read out of a cartridge.</summary>
    internal sealed record NcaImage(string Name, byte[] Data);

    /// <summary>Images larger than this are skipped; metadata NCAs stay well below it.</summary>
    public const long MaxNcaSize = 64L * 1024 * 1024;

    /// <summary>Every NCA of the secure partition, in table order.</summary>
    public static IEnumerable<NcaEntry> EnumerateSecureEntries(string xciPath)
    {
        using var stream = new FileStream(xciPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        foreach (NcaEntry entry in WalkSecurePartition(stream))
        {
            yield return entry;
        }
    }

    /// <summary>Every NCA of the secure partition that is small enough to decrypt in memory.</summary>
    public static IEnumerable<NcaImage> EnumerateSecureNcas(string xciPath, long maxSize = MaxNcaSize)
    {
        using var stream = new FileStream(xciPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        foreach (NcaEntry entry in WalkSecurePartition(stream))
        {
            if (entry.Size <= 0 || entry.Size > maxSize) continue;
            yield return new NcaImage(entry.Name, ReadRange(stream, entry.Offset, (int)entry.Size));
        }
    }

    private static IEnumerable<NcaEntry> WalkSecurePartition(FileStream stream)
    {
        if (!IsCartridge(stream)) yield break;

        long partitionTable = BitConverter.ToInt64(ReadRange(stream, 0, 0x400), 0x130);
        (int FileCount, int StringTableSize) outer = ReadHfs0Header(stream, partitionTable);
        long partitionData = partitionTable + Hfs0HeaderSize(outer);

        foreach ((long offset, long _, string name) in ReadEntries(stream, partitionTable, outer.FileCount))
        {
            if (name != "secure") continue;

            long partitionStart = partitionData + offset;
            (int FileCount, int StringTableSize) inner = ReadHfs0Header(stream, partitionStart);
            long innerData = partitionStart + Hfs0HeaderSize(inner);

            foreach ((long ncaOffset, long size, string ncaName) in ReadEntries(stream, partitionStart, inner.FileCount))
            {
                yield return new NcaEntry(ncaName, innerData + ncaOffset, size);
            }
        }
    }

    private static bool IsCartridge(FileStream stream) =>
        stream.Length >= 0x400 && Encoding.ASCII.GetString(ReadRange(stream, 0x100, 4)) == "HEAD";

    private static long Hfs0HeaderSize((int FileCount, int StringTableSize) header) =>
        16 + header.FileCount * 64L + header.StringTableSize;

    private static (int FileCount, int StringTableSize) ReadHfs0Header(FileStream stream, long offset)
    {
        byte[] header = ReadRange(stream, offset, 16);
        if (Encoding.ASCII.GetString(header, 0, 4) != "HFS0")
            throw new InvalidDataException($"No HFS0 header at 0x{offset:X}.");
        return (BitConverter.ToInt32(header, 4), BitConverter.ToInt32(header, 8));
    }

    private static IEnumerable<(long Offset, long Size, string Name)> ReadEntries(FileStream stream, long headerOffset, int fileCount)
    {
        long names = headerOffset + 16 + fileCount * 64L;
        for (int i = 0; i < fileCount; i++)
        {
            byte[] entry = ReadRange(stream, headerOffset + 16 + i * 64L, 64);
            yield return (BitConverter.ToInt64(entry, 0), BitConverter.ToInt64(entry, 8), ReadName(stream, names + BitConverter.ToInt32(entry, 16)));
        }
    }

    private static string ReadName(FileStream stream, long offset)
    {
        stream.Position = offset;
        var bytes = new List<byte>(64);
        int value;
        while ((value = stream.ReadByte()) is > 0 and not -1)
            bytes.Add((byte)value);
        return Encoding.ASCII.GetString(bytes.ToArray());
    }

    private static byte[] ReadRange(FileStream stream, long offset, int count)
    {
        stream.Position = offset;
        byte[] buffer = new byte[count];
        int total = 0;
        while (total < count)
        {
            int read = stream.Read(buffer, total, count - total);
            if (read == 0) throw new EndOfStreamException($"Could not read {count} bytes at 0x{offset:X}.");
            total += read;
        }
        return buffer;
    }
}
