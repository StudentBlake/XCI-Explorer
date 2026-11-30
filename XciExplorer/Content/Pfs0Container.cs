using System.Buffers.Binary;
using System.IO;
using System.Text;

using System;
using System.Collections.Generic;
namespace XciExplorer.Content;

/// <summary>
/// A PFS0 container (the format used by NSP files) that is read directly from
/// a stream. Only the header, the file table and the string table are read up
/// front; file contents stay on disk until they are requested.
/// </summary>
public sealed class Pfs0Container
{
    /// <summary>A file inside the container.</summary>
    public sealed record Entry(string Name, long Offset, long Size);

    private const int HeaderSize = 16;
    private const int FileEntrySize = 24;

    // A corrupt or hostile header must not make the parser allocate a table of
    // arbitrary size; retail containers stay far below both limits.
    private const int MaxFileCount = 1_000_000;
    private const int MaxStringTable = 64 * 1024 * 1024;

    /// <summary>
    /// Offset, relative to the position the image was parsed from, where the
    /// file data of the container begins.
    /// </summary>
    public long DataStart { get; }

    private Pfs0Container(long dataStart, List<Entry> entries)
    {
        DataStart = dataStart;
        Entries = entries;
    }

    /// <summary>All files in the container, in table order.</summary>
    public IReadOnlyList<Entry> Entries { get; }

    /// <summary>Parses the container header and file table from <paramref name="source"/>.</summary>
    public static Pfs0Container Parse(Stream source)
    {
        ArgumentNullException.ThrowIfNull(source);

        Span<byte> header = stackalloc byte[HeaderSize];
        source.ReadExactly(header);
        if (!header[..4].SequenceEqual("PFS0"u8))
            throw new InvalidDataException("Not a PFS0 image.");

        int fileCount = BinaryPrimitives.ReadInt32LittleEndian(header[4..8]);
        int stringTableSize = BinaryPrimitives.ReadInt32LittleEndian(header[8..12]);
        if (fileCount is < 0 or > MaxFileCount || stringTableSize is < 0 or > MaxStringTable)
            throw new InvalidDataException("PFS0 header is invalid.");

        long tableStart = HeaderSize + (long)fileCount * FileEntrySize;
        long dataStart = tableStart + stringTableSize;

        byte[] fileTable = new byte[(long)fileCount * FileEntrySize];
        source.ReadExactly(fileTable);

        byte[] stringTable = new byte[stringTableSize];
        source.ReadExactly(stringTable);

        var entries = new List<Entry>(fileCount);
        for (int i = 0; i < fileCount; i++)
        {
            ReadOnlySpan<byte> raw = fileTable.AsSpan(i * FileEntrySize, FileEntrySize);
            long offset = BinaryPrimitives.ReadInt64LittleEndian(raw);
            long size = BinaryPrimitives.ReadInt64LittleEndian(raw[8..]);
            int namePointer = BinaryPrimitives.ReadInt32LittleEndian(raw[16..]);

            if (offset < 0 || size < 0 || namePointer < 0 || namePointer >= stringTableSize)
                throw new InvalidDataException("PFS0 entry is out of range.");

            int end = namePointer;
            while (end < stringTableSize && stringTable[end] != 0) end++;
            string name = Encoding.UTF8.GetString(stringTable, namePointer, end - namePointer);

            entries.Add(new Entry(name, dataStart + offset, size));
        }

        return new Pfs0Container(dataStart, entries);
    }

    /// <summary>Reads the content of a single file from the container stream.</summary>
    public byte[] ReadEntry(Stream source, Entry entry)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(entry);

        if (entry.Offset < DataStart || entry.Size < 0)
            throw new InvalidDataException("PFS0 entry is out of range.");

        byte[] buffer = new byte[entry.Size];
        source.Position = entry.Offset;
        source.ReadExactly(buffer);
        return buffer;
    }
}
