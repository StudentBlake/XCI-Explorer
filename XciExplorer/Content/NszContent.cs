using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using XciExplorer.Crypto;

namespace XciExplorer.Content;

/// <summary>
/// An NSZ container. The NSZ file holds a single NCA whose sections are zstd
/// compressed; decompressing reproduces the original NCA image, with every
/// section re-encrypted using the key and counter stored in the NCZ section
/// table. The image is kept in memory, nothing is written to disk.
/// </summary>
public sealed class NszContent : IContentSource
{
    private readonly NcaFileSystem? _fileSystem;

    private NszContent(NcaFile nca, NcaFileSystem? fileSystem)
    {
        Nca = nca;
        _fileSystem = fileSystem;

        if (fileSystem is null)
        {
            Files = Array.Empty<ContentFile>();
            return;
        }

        var files = new ContentFile[fileSystem.Files.Count];
        for (int i = 0; i < files.Length; i++)
        {
            files[i] = new ContentFile
            {
                Name = fileSystem.Files[i].Name,
                Size = fileSystem.Files[i].Size,
            };
        }
        Files = files;
    }

    /// <inheritdoc/>
    public string Kind => "NSZ";

    /// <inheritdoc/>
    public IReadOnlyList<ContentFile> Files { get; }

    /// <inheritdoc/>
    /// <remarks>An NSZ holds a single NCA and no content metadata.</remarks>
    public IReadOnlyList<TitleMetadata> Titles => Array.Empty<TitleMetadata>();

    /// <summary>The decompressed NCA.</summary>
    public NcaFile Nca { get; }

    /// <inheritdoc/>
    public NcaFile? ControlNca => Nca;

    /// <summary>Opens an NSZ file and decompresses the NCA it contains.</summary>
    public static NszContent Open(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);

        using var source = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024, FileOptions.SequentialScan);
        using var image = new MemoryStream();
        Ncz.Decompress(source, image);

        byte[] ncaData = image.ToArray();
        var nca = NcaFile.Open(ncaData);

        NcaFileSystem? fileSystem = null;
        try
        {
            fileSystem = NcaFileSystem.Open(nca, 0);
        }
        catch (InvalidDataException)
        {
            // The section is not a file system (or needs a key that is missing).
            // The NCA header is still usable.
        }
        catch (NotSupportedException)
        {
        }

        return new NszContent(nca, fileSystem);
    }

    /// <inheritdoc/>
    public Stream OpenRead(ContentFile file)
    {
        ArgumentNullException.ThrowIfNull(file);
        if (_fileSystem is null) throw new FileNotFoundException($"'{file.Name}' is not part of the container.", file.Name);
        byte[]? data = _fileSystem.Find(file.Name);
        if (data is null) throw new FileNotFoundException($"'{file.Name}' is not part of the container.", file.Name);
        return new MemoryStream(data, writable: false);
    }

    /// <inheritdoc/>
    public byte[] ReadFile(ContentFile file)
    {
        ArgumentNullException.ThrowIfNull(file);
        if (_fileSystem is null) throw new FileNotFoundException($"'{file.Name}' is not part of the container.", file.Name);
        byte[]? data = _fileSystem.Find(file.Name);
        return data ?? throw new FileNotFoundException($"'{file.Name}' is not part of the container.", file.Name);
    }

    /// <inheritdoc/>
    public void Dispose() => Nca.Dispose();
}
