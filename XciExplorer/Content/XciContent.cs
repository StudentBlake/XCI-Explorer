using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using XciExplorer.Crypto;

namespace XciExplorer.Content;

/// <summary>A partition of a game card: its root table entry and the entries of the partition image.</summary>
public sealed record XciPartition(string Name, Hfs0Container.Entry Header, IReadOnlyList<Hfs0Container.Entry> Contents);

/// <summary>
/// A game card image. The header, the root HFS0 partition table and the tables
/// of the logo, normal, secure and update partitions are read from the file, and
/// the title metadata is resolved from the content metadata NCAs of the secure
/// partition. Entry data stays on disk; only the NCAs that carry metadata are
/// decrypted into memory.
/// </summary>
public sealed class XciContent : IContentSource
{
    /// <summary>Absolute offset and size of the game card certificate in the header.</summary>
    public const long CertificateOffset = 0x7000;
    public const int CertificateSize = 512;

    private const int HeaderSize = 0xF000;
    private const int MagicOffset = 0x100;
    private const int CapacityIdOffset = 0x10D;
    private const int UsedSectorsOffset = 0x118;
    private const int PartitionOffsetOffset = 0x130;
    private const int PartitionSizeOffset = 0x138;

    // The section table of a program NCA starts here.
    private const long SectionTableOffset = 0x8000;
    // Content metadata NCAs are small; a larger image is not one of them.
    private const long MaxMetadataSize = 0x4E20000;

    private readonly FileStream _stream;
    private readonly string _path;
    private readonly Dictionary<string, ContentFile> _filesByName;
    private readonly List<TitleEntry> _titles = new();
    private readonly Hfs0Container _root;
    private NcaFile? _controlNca;

    private XciContent(FileStream stream, string path, Hfs0Container root, byte capacityId, long usedSize)
    {
        _stream = stream;
        _path = path;
        _root = root;
        CapacityId = capacityId;
        UsedSize = usedSize;

        Partitions = ReadPartitions();
        List<ContentFile> files = BuildFiles(out ContentFile? bootFile, out IReadOnlyList<ContentFile> bootSections);
        Files = files;
        BootFile = bootFile;
        BootSections = bootSections;

        _filesByName = new Dictionary<string, ContentFile>(StringComparer.OrdinalIgnoreCase);
        foreach (ContentFile file in Files)
        {
            _filesByName.TryAdd(file.Name, file);
        }

        LoadTitles();
    }

    /// <inheritdoc/>
    public string Kind => "XCI";

    /// <inheritdoc/>
    public IReadOnlyList<ContentFile> Files { get; }

    /// <inheritdoc/>
    public IReadOnlyList<TitleMetadata> Titles => _titles.Select(t => t.Metadata).ToArray();

    /// <inheritdoc/>
    public NcaFile? ControlNca => _controlNca ??= ResolveControlNca();

    /// <summary>Metadata of the primary title.</summary>
    public TitleMetadata? Metadata => PrimaryTitle?.Metadata;

    /// <summary>Capacity identifier of the card, as stored in its header.</summary>
    public byte CapacityId { get; }

    /// <summary>Number of bytes the card reports as used; the size a trim truncates to.</summary>
    public long UsedSize { get; }

    /// <summary>All partitions of the card, in table order.</summary>
    public IReadOnlyList<XciPartition> Partitions { get; }

    /// <summary>The section table blob of the largest program NCA, when it has one.</summary>
    public ContentFile? BootFile { get; }

    /// <summary>The files inside that section table.</summary>
    public IReadOnlyList<ContentFile> BootSections { get; }

    /// <summary>Opens a game card image.</summary>
    /// <exception cref="InvalidDataException">The file is not a game card.</exception>
    public static XciContent Open(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);

        // ReadWrite sharing keeps the image browsable while its certificate is
        // being patched through a second handle; delete sharing so a loaded card
        // can still be moved or removed.
        var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 64 * 1024, FileOptions.SequentialScan);
        try
        {
            byte[] header = new byte[HeaderSize];
            stream.ReadExactly(header);
            if (!header.AsSpan(MagicOffset, 4).SequenceEqual("HEAD"u8))
                throw new InvalidDataException("Not a game card image.");

            byte capacityId = header[CapacityIdOffset];
            long usedSectors = BinaryPrimitives.ReadInt64LittleEndian(header.AsSpan(UsedSectorsOffset));
            long partitionOffset = BinaryPrimitives.ReadInt64LittleEndian(header.AsSpan(PartitionOffsetOffset));
            long partitionSize = BinaryPrimitives.ReadInt64LittleEndian(header.AsSpan(PartitionSizeOffset));
            if (partitionOffset < HeaderSize || partitionOffset >= stream.Length)
                throw new InvalidDataException("Game card partition table is out of range.");

            // The used space is what the trim action truncates the file to, so a
            // nonsense sector count has to be rejected here rather than reach
            // SetLength later on.
            if (usedSectors < 0 || usedSectors > stream.Length >> 9)
                throw new InvalidDataException("Game card used space is out of range.");

            Hfs0Container root = Hfs0Container.Parse(stream, partitionOffset, partitionSize);
            return new XciContent(stream, path, root, capacityId, usedSectors * 0x200 + 0x200);
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    /// <inheritdoc/>
    public Stream OpenRead(ContentFile file)
    {
        ArgumentNullException.ThrowIfNull(file);

        // A second handle on the container avoids disturbing the stream that
        // is used for the metadata lookups.
        var stream = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 64 * 1024, FileOptions.SequentialScan);
        stream.Position = file.ContainerOffset;
        return new BoundedStream(stream, file.Size);
    }

    /// <inheritdoc/>
    public byte[] ReadFile(ContentFile file)
    {
        ArgumentNullException.ThrowIfNull(file);

        byte[] data = new byte[file.Size];
        _stream.Position = file.ContainerOffset;
        _stream.ReadExactly(data);
        return data;
    }

    /// <summary>Reads the hashed header region of an entry.</summary>
    public byte[] ReadHashedRegion(Hfs0Container.Entry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);

        var data = new byte[entry.HashedRegionSize];
        if (data.Length == 0) return data;

        _stream.Position = entry.AbsoluteOffset;
        _stream.ReadExactly(data);
        return data;
    }

    /// <summary>Reads the game card certificate stored in the header area.</summary>
    public byte[] ReadCertificate()
    {
        byte[] cert = new byte[CertificateSize];
        _stream.Position = CertificateOffset;
        _stream.ReadExactly(cert);
        return cert;
    }

    /// <summary>Writes a game card certificate into the image on disk.</summary>
    /// <exception cref="ArgumentException"><paramref name="cert"/> is not <see cref="CertificateSize"/> bytes.</exception>
    public void WriteCertificate(byte[] cert)
    {
        ArgumentNullException.ThrowIfNull(cert);
        if (cert.Length != CertificateSize)
            throw new ArgumentException($"A certificate is {CertificateSize} bytes.", nameof(cert));

        using var stream = new FileStream(_path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
        stream.Position = CertificateOffset;
        stream.Write(cert);
    }

    /// <inheritdoc/>
    public void Dispose() => _stream.Dispose();

    private TitleEntry? PrimaryTitle =>
        _titles.FirstOrDefault(t => t.Metadata.Type == "Application")
        ?? _titles.FirstOrDefault(t => t.Metadata.Type == "Patch")
        ?? _titles.FirstOrDefault(t => t.Metadata.Type == "AddOnContent");

    private List<XciPartition> ReadPartitions()
    {
        var partitions = new List<XciPartition>();
        foreach (Hfs0Container.Entry entry in _root.Entries)
        {
            IReadOnlyList<Hfs0Container.Entry> contents;
            try
            {
                contents = Hfs0Container.Parse(_stream, entry.AbsoluteOffset).Entries;
            }
            catch (Exception e) when (e is InvalidDataException or IOException)
            {
                // A partition that holds no readable HFS0 image (an empty
                // update partition, for example) is still listed as a whole.
                contents = Array.Empty<Hfs0Container.Entry>();
            }

            partitions.Add(new XciPartition(entry.Name, entry, contents));
        }

        return partitions;
    }

    private List<ContentFile> BuildFiles(out ContentFile? bootFile, out IReadOnlyList<ContentFile> bootSections)
    {
        var files = new List<ContentFile>();
        foreach (XciPartition partition in Partitions)
        {
            foreach (Hfs0Container.Entry entry in partition.Contents)
            {
                files.Add(new ContentFile
                {
                    Name = entry.Name,
                    Size = entry.Size,
                    ContainerOffset = entry.AbsoluteOffset,
                });
            }
        }

        bootFile = null;
        bootSections = Array.Empty<ContentFile>();

        Hfs0Container.Entry? program = Partitions
            .FirstOrDefault(p => string.Equals(p.Name, "secure", StringComparison.Ordinal))
            ?.Contents
            .Where(e => e.Name.EndsWith(".nca", StringComparison.OrdinalIgnoreCase))
            .MaxBy(e => e.Size);
        if (program is null || program.Size <= SectionTableOffset) return files;

        bool hasLogo = Partitions.Any(p => string.Equals(p.Name, "logo", StringComparison.Ordinal) && p.Contents.Count > 0);

        try
        {
            _stream.Position = program.AbsoluteOffset + SectionTableOffset;
            Pfs0Container sections = Pfs0Container.Parse(_stream);
            if (sections.Entries.Count != 2 && hasLogo) return files;

            long size = sections.DataStart;
            var entries = new List<ContentFile>(sections.Entries.Count);
            foreach (Pfs0Container.Entry entry in sections.Entries)
            {
                size += entry.Size;
                entries.Add(new ContentFile
                {
                    Name = entry.Name,
                    Size = entry.Size,
                    ContainerOffset = program.AbsoluteOffset + SectionTableOffset + entry.Offset,
                });
            }

            bootFile = new ContentFile
            {
                Name = "boot.psf0",
                Size = size,
                ContainerOffset = program.AbsoluteOffset + SectionTableOffset,
            };
            bootSections = entries;
        }
        catch (Exception e) when (e is InvalidDataException or IOException)
        {
            // The largest image is not a program NCA with a section table.
        }

        return files;
    }

    private void LoadTitles()
    {
        IEnumerable<Hfs0Container.Entry> metadataNcas = Partitions
            .FirstOrDefault(p => string.Equals(p.Name, "secure", StringComparison.Ordinal))
            ?.Contents ?? Array.Empty<Hfs0Container.Entry>();

        foreach (Hfs0Container.Entry entry in metadataNcas.Where(e => e.Name.EndsWith(".cnmt.nca", StringComparison.OrdinalIgnoreCase)))
        {
            if (entry.Size > MaxMetadataSize || entry.Size < 0xC00) continue;

            NcaFile? cnmtNca = OpenNca(entry.Name);
            if (cnmtNca is null) continue;

            byte[]? cnmtData;
            try
            {
                cnmtData = NcaFileSystem.Open(cnmtNca, 0).Find(".cnmt");
            }
            catch (Exception e) when (e is InvalidDataException or NotSupportedException or CryptographicException or IOException)
            {
                continue;
            }

            if (cnmtData is null) continue;

            try
            {
                _titles.Add(CnmtContent.Parse(cnmtData).ToTitle());
            }
            catch (InvalidDataException)
            {
            }
        }
    }

    private NcaFile? ResolveControlNca()
    {
        TitleEntry? title = PrimaryTitle;
        return title?.ControlNcaName is null ? null : OpenNca(title.ControlNcaName);
    }

    private NcaFile? OpenNca(string name)
    {
        if (!_filesByName.TryGetValue(name, out ContentFile? file)) return null;

        try
        {
            return NcaFile.Open(ReadFile(file));
        }
        catch (Exception e) when (e is InvalidDataException or CryptographicException or IOException)
        {
            return null;
        }
    }
}
