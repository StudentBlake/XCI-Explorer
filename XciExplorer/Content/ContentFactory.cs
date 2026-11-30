using System.IO;

using System;
namespace XciExplorer.Content;

/// <summary>Detects the kind of a game container and opens it.</summary>
public static class ContentFactory
{
    private const int NczMarkerOffset = 0x4000;

    /// <summary>Container kinds the application can open.</summary>
    public enum ContainerKind
    {
        Unknown,
        Xci,
        Nsp,
        Nsz,
    }

    /// <summary>Detects the container kind of a file.</summary>
    public static ContainerKind Detect(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);

        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        Span<byte> magic = stackalloc byte[4];
        stream.ReadExactly(magic);
        if (magic.SequenceEqual("PFS0"u8)) return ContainerKind.Nsp;

        stream.Position = 0x100;
        stream.ReadExactly(magic);
        if (magic.SequenceEqual("HEAD"u8)) return ContainerKind.Xci;

        if (stream.Length > NczMarkerOffset + 8)
        {
            stream.Position = NczMarkerOffset;
            Span<byte> marker = stackalloc byte[8];
            stream.ReadExactly(marker);
            if (marker.SequenceEqual("NCZSECTN"u8)) return ContainerKind.Nsz;
        }

        return ContainerKind.Unknown;
    }

    /// <summary>Opens a game card, NSP or NSZ container.</summary>
    /// <exception cref="InvalidDataException">The file is not a supported container.</exception>
    public static IContentSource Open(string path)
    {
        return Detect(path) switch
        {
            ContainerKind.Nsp => NspContent.Open(path),
            ContainerKind.Xci => XciContent.Open(path),
            ContainerKind.Nsz => NszContent.Open(path),
            _ => throw new InvalidDataException("Unsupported container format."),
        };
    }
}
