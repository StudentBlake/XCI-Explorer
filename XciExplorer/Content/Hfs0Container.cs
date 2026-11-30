using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace XciExplorer.Content;

/// <summary>
/// An HFS0 image: the root partition table of a game card and every partition
/// inside it. Only the header, the entry table and the string table are read;
/// the data of an entry stays on disk until it is requested.
/// </summary>
public sealed class Hfs0Container
{
    /// <summary>An entry of an HFS0 image with its data offset in the container file.</summary>
    public sealed record Entry(string Name, long AbsoluteOffset, long Size, long HashedRegionSize, byte[] Hash);

    private const int HeaderSize = 16;
    private const int EntrySize = 64;
    private const int HashSize = 32;
    private const int MaxEntries = 4096;
    private const int MaxStringTable = 0x100000;

    private Hfs0Container(long baseOffset, long dataBase, List<Entry> entries)
    {
        BaseOffset = baseOffset;
        DataBase = dataBase;
        Entries = entries;
    }

    /// <summary>Absolute offset of the HFS0 header.</summary>
    public long BaseOffset { get; }

    /// <summary>Absolute offset the data of the entries starts at.</summary>
    public long DataBase { get; }

    /// <summary>All entries of the image, in table order.</summary>
    public IReadOnlyList<Entry> Entries { get; }

    /// <summary>
    /// Parses the HFS0 image that starts at <paramref name="baseOffset"/>.
    /// A game card stores the data of its root table behind the whole image
    /// instead of behind the tables; that layout is described by
    /// <paramref name="imageSize"/>.
    /// </summary>
    public static Hfs0Container Parse(Stream source, long baseOffset, long? imageSize = null)
    {
        ArgumentNullException.ThrowIfNull(source);

        source.Position = baseOffset;
        Span<byte> header = stackalloc byte[HeaderSize];
        source.ReadExactly(header);
        if (!header[..4].SequenceEqual("HFS0"u8))
            throw new InvalidDataException("Not an HFS0 image.");

        int entryCount = BinaryPrimitives.ReadInt32LittleEndian(header[4..8]);
        int stringTableSize = BinaryPrimitives.ReadInt32LittleEndian(header[8..12]);
        if (entryCount is < 0 or > MaxEntries || stringTableSize is < 0 or > MaxStringTable)
            throw new InvalidDataException("HFS0 header is invalid.");

        long tableSize = (long)entryCount * EntrySize;
        long dataBase = imageSize is null
            ? baseOffset + HeaderSize + tableSize + stringTableSize
            : baseOffset + imageSize.Value;

        byte[] table = new byte[tableSize];
        source.Position = baseOffset + HeaderSize;
        source.ReadExactly(table);

        byte[] stringTable = new byte[stringTableSize];
        source.Position = baseOffset + HeaderSize + tableSize;
        source.ReadExactly(stringTable);

        var entries = new List<Entry>(entryCount);
        for (int i = 0; i < entryCount; i++)
        {
            ReadOnlySpan<byte> raw = table.AsSpan(i * EntrySize, EntrySize);
            long offset = BinaryPrimitives.ReadInt64LittleEndian(raw);
            long size = BinaryPrimitives.ReadInt64LittleEndian(raw[8..]);
            int namePointer = BinaryPrimitives.ReadInt32LittleEndian(raw[16..]);
            int hashedRegionSize = BinaryPrimitives.ReadInt32LittleEndian(raw[20..]);

            // An empty string table means no entry name can be valid either.
            if (size < 0 || offset < 0 || namePointer < 0 || namePointer >= stringTableSize)
                throw new InvalidDataException("HFS0 entry is out of range.");
            if (hashedRegionSize < 0 || hashedRegionSize > size)
                throw new InvalidDataException("HFS0 hashed region is out of range.");

            int end = namePointer;
            while (end < stringTableSize && stringTable[end] != 0) end++;
            string name = Encoding.UTF8.GetString(stringTable, namePointer, end - namePointer);

            entries.Add(new Entry(
                name,
                dataBase + offset,
                size,
                hashedRegionSize,
                raw.Slice(32, HashSize).ToArray()));
        }

        return new Hfs0Container(baseOffset, dataBase, entries);
    }
}
