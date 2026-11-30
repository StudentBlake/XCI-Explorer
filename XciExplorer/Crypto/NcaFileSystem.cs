using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace XciExplorer.Crypto;

/// <summary>
/// The file system of a decrypted NCA section. Depending on the section type the
/// image is either a PFS0 container or a RomFS image; both are located through
/// the section superblock of the NCA header.
/// </summary>
public sealed class NcaFileSystem
{
    private readonly byte[] _data;
    private readonly Pfs0File? _pfs0;
    private readonly RomfsFile? _romfs;

    private NcaFileSystem(byte[] data, Pfs0File? pfs0, RomfsFile? romfs)
    {
        _data = data;
        _pfs0 = pfs0;
        _romfs = romfs;
    }

    /// <summary>Decrypts a section and opens the file system it contains.</summary>
    public static NcaFileSystem Open(NcaFile nca, int sectionIndex)
    {
        ArgumentNullException.ThrowIfNull(nca);

        var (data, offset, length) = nca.GetSectionFileSystem(sectionIndex);

        if (length >= 4 && Encoding.ASCII.GetString(data, offset, 4) == "PFS0")
            return new NcaFileSystem(data, Pfs0File.Parse(data, offset, length), null);

        return new NcaFileSystem(data, null, RomfsFile.Parse(data, offset, length));
    }

    public bool IsPfs0 => _pfs0 is not null;

    /// <summary>All files in the file system with their sizes.</summary>
    public IReadOnlyList<(string Name, long Size)> Files
    {
        get
        {
            if (_pfs0 is not null)
            {
                var files = new (string, long)[_pfs0.Entries.Count];
                for (int i = 0; i < files.Length; i++) files[i] = (_pfs0.Entries[i].Name, _pfs0.Entries[i].Size);
                return files;
            }

            if (_romfs is not null)
            {
                var files = new (string, long)[_romfs.Entries.Count];
                for (int i = 0; i < files.Length; i++) files[i] = (_romfs.Entries[i].Path, _romfs.Entries[i].Size);
                return files;
            }

            return Array.Empty<(string, long)>();
        }
    }

    /// <summary>Paths of all files in the file system.</summary>
    public IReadOnlyList<string> FileNames
    {
        get
        {
            if (_pfs0 is not null)
            {
                var names = new string[_pfs0.Entries.Count];
                for (int i = 0; i < names.Length; i++) names[i] = _pfs0.Entries[i].Name;
                return names;
            }

            if (_romfs is not null)
            {
                var names = new string[_romfs.Entries.Count];
                for (int i = 0; i < names.Length; i++) names[i] = _romfs.Entries[i].Path;
                return names;
            }

            return Array.Empty<string>();
        }
    }

    /// <summary>
    /// Finds a file by name. The name can be exact ("control.nacp"), a path
    /// suffix ("romfs/icon.dat") or a suffix such as ".cnmt" which matches every
    /// file name ending with it.
    /// </summary>
    public byte[]? Find(string fileName)
    {
        if (_pfs0 is not null)
        {
            Pfs0File.Entry? entry = null;
            foreach (Pfs0File.Entry candidate in _pfs0.Entries)
            {
                if (Matches(candidate.Name, fileName)) { entry = candidate; break; }
            }
            return entry is null ? null : _pfs0.ReadEntry(entry, _data);
        }

        if (_romfs is not null)
        {
            RomfsFile.Entry? entry = null;
            foreach (RomfsFile.Entry candidate in _romfs.Entries)
            {
                if (Matches(candidate.Path, fileName)) { entry = candidate; break; }
            }
            return entry is null ? null : _romfs.ReadEntry(entry, _data);
        }

        return null;
    }

    private static bool Matches(string candidate, string search)
    {
        if (candidate.Equals(search, StringComparison.OrdinalIgnoreCase)) return true;

        string fileName = candidate;
        int slash = candidate.LastIndexOf('/');
        if (slash >= 0) fileName = candidate[(slash + 1)..];

        if (fileName.Equals(search, StringComparison.OrdinalIgnoreCase)) return true;

        // Suffix searches such as ".cnmt" match "<hash>.cnmt".
        return search.StartsWith('.') && fileName.EndsWith(search, StringComparison.OrdinalIgnoreCase);
    }
}
