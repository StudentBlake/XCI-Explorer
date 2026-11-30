using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;
using XciExplorer.Crypto;

namespace XciExplorer.Content;

/// <summary>
/// An NSP container. The file table is read from disk, the content metadata is
/// resolved from the <c>.cnmt.xml</c> files (or the content metadata NCA when
/// the container has none) and the control NCA is decrypted in memory.
/// </summary>
public sealed class NspContent : IContentSource
{
    private readonly FileStream _stream;
    private readonly Pfs0Container _container;
    private readonly Dictionary<string, Pfs0Container.Entry> _entries;
    private readonly List<TitleEntry> _titles = new();
    private readonly string _path;
    private NcaFile? _controlNca;

    private NspContent(FileStream stream, Pfs0Container container, string path)
    {
        _stream = stream;
        _path = path;
        _container = container;
        _entries = new Dictionary<string, Pfs0Container.Entry>(StringComparer.OrdinalIgnoreCase);
        foreach (Pfs0Container.Entry entry in container.Entries)
        {
            _entries.TryAdd(entry.Name, entry);
        }

        Files = container.Entries
            .Select(entry => new ContentFile { Name = entry.Name, Size = entry.Size, ContainerOffset = entry.Offset })
            .ToArray();

        LoadTitles();
    }

    /// <inheritdoc/>
    public string Kind => "NSP";

    /// <inheritdoc/>
    public IReadOnlyList<ContentFile> Files { get; }

    /// <summary>All titles the container holds (base, updates and add-on content).</summary>
    public IReadOnlyList<TitleMetadata> Titles => _titles.Select(t => t.Metadata).ToArray();

    /// <summary>Metadata of the primary title.</summary>
    public TitleMetadata? Metadata => PrimaryTitle?.Metadata;

    /// <inheritdoc/>
    public NcaFile? ControlNca => _controlNca ??= ResolveControlNca();

    /// <summary>Opens an NSP file.</summary>
    public static NspContent Open(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);

        // Delete sharing so browsing a container does not stop the user from
        // moving or deleting it afterwards.
        var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 64 * 1024, FileOptions.SequentialScan);
        try
        {
            Pfs0Container container = Pfs0Container.Parse(stream);
            return new NspContent(stream, container, path);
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
        if (!_entries.TryGetValue(file.Name, out Pfs0Container.Entry? entry))
            throw new FileNotFoundException($"'{file.Name}' is not part of the container.", file.Name);

        // A second handle on the container file avoids disturbing the stream
        // that is used for the metadata lookups.
        var stream = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 64 * 1024, FileOptions.SequentialScan);
        stream.Position = entry.Offset;
        return new BoundedStream(stream, entry.Size);
    }

    /// <inheritdoc/>
    public byte[] ReadFile(ContentFile file)
    {
        ArgumentNullException.ThrowIfNull(file);
        if (_entries.TryGetValue(file.Name, out Pfs0Container.Entry? entry))
        {
            return _container.ReadEntry(_stream, entry);
        }
        throw new FileNotFoundException($"'{file.Name}' is not part of the container.", file.Name);
    }

    /// <inheritdoc/>
    public void Dispose() => _stream.Dispose();

    private TitleEntry? PrimaryTitle =>
        _titles.FirstOrDefault(t => t.Metadata.Type == "Application")
        ?? _titles.FirstOrDefault(t => t.Metadata.Type == "Patch")
        ?? _titles.FirstOrDefault(t => t.Metadata.Type == "AddOnContent");

    private void LoadTitles()
    {
        foreach (Pfs0Container.Entry entry in _container.Entries.Where(e => e.Name.EndsWith(".cnmt.xml", StringComparison.OrdinalIgnoreCase)))
        {
            if (TryLoadMetadataFromXml(entry, out TitleMetadata? metadata, out string? controlNcaName))
            {
                _titles.Add(new TitleEntry(metadata!, controlNcaName));
            }
        }

        if (_titles.Count > 0) return;

        // No metadata xml: fall back to the content metadata NCA.
        foreach (Pfs0Container.Entry entry in _container.Entries.Where(e => e.Name.EndsWith(".cnmt.nca", StringComparison.OrdinalIgnoreCase)))
        {
            TitleEntry? title = LoadMetadataFromNca(entry);
            if (title is not null) _titles.Add(title);
        }
    }

    private NcaFile? ResolveControlNca()
    {
        TitleEntry? title = PrimaryTitle;
        if (title?.ControlNcaName is null) return null;
        return OpenNca(title.ControlNcaName);
    }

    private TitleEntry? LoadMetadataFromNca(Pfs0Container.Entry entry)
    {
        NcaFile? cnmtNca = OpenNca(entry.Name);
        if (cnmtNca is null) return null;

        byte[]? cnmtData;
        try
        {
            cnmtData = NcaFileSystem.Open(cnmtNca, 0).Find(".cnmt");
        }
        catch (Exception e) when (e is InvalidDataException or NotSupportedException or CryptographicException or IOException)
        {
            // A content metadata NCA of a titlekey protected title stays unreadable
            // without that key; the file table of the container is still valid.
            return null;
        }

        if (cnmtData is null) return null;

        CnmtContent cnmt;
        try
        {
            cnmt = CnmtContent.Parse(cnmtData);
        }
        catch (InvalidDataException)
        {
            return null;
        }

        return cnmt.ToTitle();
    }

    private bool TryLoadMetadataFromXml(Pfs0Container.Entry entry, out TitleMetadata? metadata, out string? controlNcaName)
    {
        metadata = null;
        controlNcaName = null;

        byte[] data;
        try
        {
            data = _container.ReadEntry(_stream, entry);
        }
        catch (IOException)
        {
            return false;
        }

        XDocument document;
        try
        {
            document = XDocument.Parse(Encoding.UTF8.GetString(data));
        }
        catch (System.Xml.XmlException)
        {
            return false;
        }

        XElement? root = document.Root;
        if (root is null) return false;

        string? id = root.Element("Id")?.Value;
        string? version = root.Element("Version")?.Value;
        string? type = root.Element("Type")?.Value;
        if (id is null || version is null || type is null) return false;

        metadata = new TitleMetadata
        {
            TitleId = id.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? id[2..].ToUpperInvariant() : id.ToUpperInvariant(),
            Version = int.TryParse(version, out int parsed) ? parsed : 0,
            Type = type,
        };

        bool addOn = string.Equals(type, "AddOnContent", StringComparison.Ordinal);
        foreach (XElement content in root.Descendants("Content"))
        {
            string? contentType = content.Element("Type")?.Value;
            string? contentId = content.Element("Id")?.Value;
            if (contentId is null) continue;

            if (addOn)
            {
                if (string.Equals(contentType, "Meta", StringComparison.Ordinal))
                {
                    controlNcaName = $"{contentId}.cnmt.nca";
                    break;
                }
            }
            else if (string.Equals(contentType, "Control", StringComparison.Ordinal))
            {
                controlNcaName = $"{contentId}.nca";
                break;
            }
        }

        return true;
    }

    private NcaFile? OpenNca(string name)
    {
        if (!_entries.TryGetValue(name, out Pfs0Container.Entry? entry)) return null;

        try
        {
            byte[] data = _container.ReadEntry(_stream, entry);
            return NcaFile.Open(data);
        }
        catch (Exception e) when (e is InvalidDataException or CryptographicException or IOException)
        {
            return null;
        }
    }
}
