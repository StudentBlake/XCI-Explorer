using System;
using System.Collections.Generic;
using System.IO;
namespace XciExplorer.Content;

/// <summary>
/// A file exposed by a game container (game card, NSP or NSZ). The bytes either
/// come from the container file on disk or from a blob that the container keeps
/// in memory; nothing is ever written to a temporary file.
/// </summary>
public sealed class ContentFile
{
    /// <summary>File name as stored in the container.</summary>
    public required string Name { get; init; }

    /// <summary>Size of the file in bytes.</summary>
    public required long Size { get; init; }

    /// <summary>Absolute offset of the file data inside the container file, or -1.</summary>
    public long ContainerOffset { get; init; } = -1;
}

/// <summary>Title level information taken from the content metadata.</summary>
public sealed class TitleMetadata
{
    /// <summary>Title id as 16 upper case hex digits.</summary>
    public required string TitleId { get; init; }

    /// <summary>Version of the title.</summary>
    public required int Version { get; init; }

    /// <summary>One of "Application", "Patch" or "AddOnContent".</summary>
    public required string Type { get; init; }
}

/// <summary>A title of a container together with the NCA that carries its control data.</summary>
internal sealed record TitleEntry(TitleMetadata Metadata, string? ControlNcaName);

/// <summary>
/// Read-only view over a game container. Implementations expose the container's
/// files, the titles it holds and the control NCA that carries the game
/// metadata.
/// </summary>
public interface IContentSource : IDisposable
{
    /// <summary>Container kind, for example "XCI", "NSP" or "NSZ".</summary>
    string Kind { get; }

    /// <summary>All files the container exposes.</summary>
    IReadOnlyList<ContentFile> Files { get; }

    /// <summary>All titles the container holds (base, updates and add-on content).</summary>
    IReadOnlyList<TitleMetadata> Titles { get; }

    /// <summary>Opens a stream over the content of a file.</summary>
    Stream OpenRead(ContentFile file);

    /// <summary>Reads the full content of a file.</summary>
    byte[] ReadFile(ContentFile file);

    /// <summary>The control NCA of the title, when the container carries one.</summary>
    Crypto.NcaFile? ControlNca { get; }
}
