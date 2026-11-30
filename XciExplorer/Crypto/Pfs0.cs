using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace XciExplorer.Crypto;

/// <summary>
/// PFS0 (Partition File System 0) container. Parses a PFS0 image that may be
/// located at an offset inside a larger buffer, for example inside a decrypted
/// NCA section where the image is preceded by a hash table.
/// </summary>
public sealed class Pfs0File : IDisposable
{
    public class Entry
    {
        public string Name { get; set; } = "";
        public long Offset { get; set; } // absolute offset of the file data inside the parsed buffer
        public long Size { get; set; }
    }

    public List<Entry> Entries { get; } = new();

    /// <param name="data">Buffer holding the PFS0 image.</param>
    /// <param name="offset">Offset of the PFS0 image inside <paramref name="data"/>.</param>
    /// <param name="length">Length of the PFS0 image, or -1 for the rest of the buffer.</param>
    public static Pfs0File Parse(byte[] data, int offset = 0, int length = -1)
    {
        ArgumentNullException.ThrowIfNull(data);
        if (length < 0) length = data.Length - offset;
        if (offset < 0 || length < 16 || offset + length > data.Length)
            throw new InvalidDataException("PFS0 image too small.");
        if (Encoding.ASCII.GetString(data, offset, 4) != "PFS0")
            throw new InvalidDataException("Not a PFS0 image.");

        int fileCount = BitConverter.ToInt32(data, offset + 4);
        int stringTableSize = BitConverter.ToInt32(data, offset + 8);
        if (fileCount < 0 || stringTableSize < 0)
            throw new InvalidDataException("PFS0 header is invalid.");

        int tableStart = 16 + 24 * fileCount;
        int dataStart = tableStart + stringTableSize;
        if (dataStart > length)
            throw new InvalidDataException("PFS0 string table extends beyond image.");

        var pfs0 = new Pfs0File();
        for (int i = 0; i < fileCount; i++)
        {
            int entOff = offset + 16 + 24 * i;
            long fileOffset = BitConverter.ToInt64(data, entOff);
            long size = BitConverter.ToInt64(data, entOff + 8);
            int namePtr = BitConverter.ToInt32(data, entOff + 16);

            // namePtr is an offset into the string table (which starts at tableStart).
            int nameAbs = offset + tableStart + namePtr;
            int stringTableEnd = offset + tableStart + stringTableSize;
            if (namePtr < 0 || nameAbs < offset || nameAbs >= stringTableEnd)
                throw new InvalidDataException("PFS0 entry name is out of range.");

            int end = nameAbs;
            while (end < stringTableEnd && data[end] != 0) end++;
            string name = Encoding.UTF8.GetString(data, nameAbs, end - nameAbs);

            pfs0.Entries.Add(new Entry { Name = name, Offset = offset + dataStart + fileOffset, Size = size });
        }

        return pfs0;
    }

    public byte[] ReadEntry(Entry entry, byte[] data)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(data);
        if (entry.Offset < 0 || entry.Size < 0 || entry.Offset + entry.Size > data.Length)
            throw new InvalidDataException("PFS0 entry extends beyond image.");
        byte[] buf = new byte[entry.Size];
        Array.Copy(data, entry.Offset, buf, 0, entry.Size);
        return buf;
    }

    public void Dispose() { }
}
