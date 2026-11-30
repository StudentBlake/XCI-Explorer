using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace XciExplorer.Crypto;

/// <summary>
/// RomFS (Read-only Memory File System) image. The layout follows hactool's
/// <c>romfs_hdr_t</c>: a 0x50 byte header followed by hash tables, metadata
/// tables and the file data. Directory and file entries are linked by byte
/// offsets into their metadata table.
/// </summary>
public sealed class RomfsFile : IDisposable
{
    private const uint Empty = 0xFFFFFFFF;
    private const int HeaderSize = 0x50;
    private const int DirEntrySize = 24;
    private const int FileEntrySize = 32;

    public class Entry
    {
        public string Path { get; set; } = "";
        public long Offset { get; set; }   // offset of the file data inside the parsed buffer
        public long Size { get; set; }
    }

    public List<Entry> Entries { get; } = new();

    private sealed class DirEntry
    {
        public uint Sibling;
        public uint Child;
        public uint File;
        public string Name = "";
    }

    private sealed class FileEntry
    {
        public uint Sibling;
        public ulong Offset;
        public ulong Size;
        public string Name = "";
    }

    /// <param name="data">Buffer holding the ROMFS image.</param>
    /// <param name="offset">Offset of the ROMFS image inside <paramref name="data"/>.</param>
    /// <param name="length">Length of the ROMFS image, or -1 for the rest of the buffer.</param>
    public static RomfsFile Parse(byte[] data, int offset = 0, int length = -1)
    {
        ArgumentNullException.ThrowIfNull(data);
        if (length < 0) length = data.Length - offset;
        if (offset < 0 || length < HeaderSize || offset + length > data.Length)
            throw new InvalidDataException("ROMFS image too small.");

        ulong headerSize = ReadUInt64(data, offset);
        ulong dirMetaOffset = ReadUInt64(data, offset + 0x18);
        ulong dirMetaSize = ReadUInt64(data, offset + 0x20);
        ulong fileMetaOffset = ReadUInt64(data, offset + 0x38);
        ulong fileMetaSize = ReadUInt64(data, offset + 0x40);
        ulong dataOffset = ReadUInt64(data, offset + 0x48);

        if (headerSize != HeaderSize) throw new InvalidDataException($"Unsupported ROMFS header size 0x{headerSize:X}.");
        if (dirMetaOffset + dirMetaSize > (ulong)length || fileMetaOffset + fileMetaSize > (ulong)length || dataOffset > (ulong)length)
            throw new InvalidDataException("ROMFS metadata extends beyond image.");

        var directories = ParseDirectories(data, offset + (int)dirMetaOffset, (int)dirMetaSize);
        var files = ParseFiles(data, offset + (int)fileMetaOffset, (int)fileMetaSize);

        var romfs = new RomfsFile();
        VisitDir(romfs, directories, files, 0, "", dataOffset, (ulong)offset);
        return romfs;
    }

    private static Dictionary<int, DirEntry> ParseDirectories(byte[] data, int tableStart, int tableSize)
    {
        var entries = new Dictionary<int, DirEntry>();
        int pos = tableStart;
        int end = tableStart + tableSize;

        while (pos + DirEntrySize <= end)
        {
            int entryOffset = pos - tableStart;
            uint sibling = ReadUInt32(data, pos + 4);
            uint child = ReadUInt32(data, pos + 8);
            uint file = ReadUInt32(data, pos + 12);
            uint nameSize = ReadUInt32(data, pos + 20);
            pos += DirEntrySize;
            if (nameSize > end - pos) break;

            entries[entryOffset] = new DirEntry
            {
                Sibling = sibling,
                Child = child,
                File = file,
                Name = ReadName(data, pos, nameSize)
            };
            pos += (int)nameSize;
        }

        return entries;
    }

    private static Dictionary<int, FileEntry> ParseFiles(byte[] data, int tableStart, int tableSize)
    {
        var entries = new Dictionary<int, FileEntry>();
        int pos = tableStart;
        int end = tableStart + tableSize;

        while (pos + FileEntrySize <= end)
        {
            int entryOffset = pos - tableStart;
            uint sibling = ReadUInt32(data, pos + 4);
            ulong fileOffset = ReadUInt64(data, pos + 8);
            ulong size = ReadUInt64(data, pos + 16);
            uint nameSize = ReadUInt32(data, pos + 28);
            pos += FileEntrySize;
            if (nameSize > end - pos) break;

            entries[entryOffset] = new FileEntry
            {
                Sibling = sibling,
                Offset = fileOffset,
                Size = size,
                Name = ReadName(data, pos, nameSize)
            };
            pos += (int)nameSize;
        }

        return entries;
    }

    // The name size includes the terminating null byte.
    private static string ReadName(byte[] data, int offset, uint nameSize)
    {
        if (nameSize == 0) return "";
        int length = (int)nameSize;
        if (length > 0 && data[offset + length - 1] == 0) length--;
        return Encoding.UTF8.GetString(data, offset, length);
    }

    private static void VisitDir(RomfsFile romfs, Dictionary<int, DirEntry> directories, Dictionary<int, FileEntry> files,
        int dirOffset, string parentPath, ulong dataOffset, ulong baseOffset)
    {
        if (!directories.TryGetValue(dirOffset, out DirEntry? entry)) return;

        string path = entry.Name.Length == 0
            ? parentPath
            : parentPath.Length == 0 ? entry.Name : parentPath + "/" + entry.Name;

        if (entry.File != Empty)
        {
            uint fileOffset = entry.File;
            while (fileOffset != Empty)
            {
                if (!files.TryGetValue((int)fileOffset, out FileEntry? file)) break;
                romfs.Entries.Add(new Entry
                {
                    Path = path.Length == 0 ? file.Name : path + "/" + file.Name,
                    Offset = (long)(baseOffset + dataOffset + file.Offset),
                    Size = (long)file.Size
                });
                fileOffset = file.Sibling;
            }
        }

        if (entry.Child != Empty)
            VisitDir(romfs, directories, files, (int)entry.Child, path, dataOffset, baseOffset);
        if (entry.Sibling != Empty)
            VisitDir(romfs, directories, files, (int)entry.Sibling, parentPath, dataOffset, baseOffset);
    }

    private static uint ReadUInt32(byte[] data, int off) => BitConverter.ToUInt32(data, off);
    private static ulong ReadUInt64(byte[] data, int off) => BitConverter.ToUInt64(data, off);

    public byte[] ReadEntry(Entry entry, byte[] data)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(data);
        if (entry.Offset < 0 || entry.Size < 0 || entry.Offset + entry.Size > data.Length)
            throw new InvalidDataException("ROMFS entry extends beyond image.");
        byte[] buf = new byte[entry.Size];
        Array.Copy(data, entry.Offset, buf, 0, entry.Size);
        return buf;
    }

    public void Dispose() { }
}
