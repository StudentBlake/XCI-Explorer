using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
namespace XciExplorer.Content;

/// <summary>
/// Content metadata (CNMT) of a title: the title id, version and the list of
/// content records that point at the NCAs of the title.
/// </summary>
public sealed class CnmtContent
{
    /// <summary>Type of a content record.</summary>
    public enum ContentType : byte
    {
        Meta = 0,
        Program = 1,
        Data = 2,
        Control = 3,
        HtmlDocument = 4,
        LegalInformation = 5,
        DeltaFragment = 6,
    }

    /// <summary>Type of the title itself.</summary>
    public enum TitleKind : byte
    {
        SystemProgram = 1,
        SystemData = 2,
        SystemUpdate = 3,
        FirmwarePackageA = 4,
        FirmwarePackageB = 5,
        Application = 0x80,
        Update = 0x81,
        AddOnContent = 0x82,
        Delta = 0x83,
    }

    /// <summary>A single content record.</summary>
    public sealed record Content(byte[] NcaId, long Size, ContentType Type)
    {
        /// <summary>NCA id as lower case hex digits, the way the file names use it.</summary>
        public string NcaIdHex => Convert.ToHexString(NcaId).ToLowerInvariant();
    }

    private const int HeaderSize = 0x20;
    private const int ContentRecordSize = 0x38;

    private CnmtContent(ulong titleId, int titleVersion, TitleKind titleType, List<Content> contents)
    {
        TitleId = titleId;
        TitleVersion = titleVersion;
        TitleType = titleType;
        Contents = contents;
    }

    /// <summary>Title id of the content.</summary>
    public ulong TitleId { get; }

    /// <summary>Version of the content.</summary>
    public int TitleVersion { get; }

    /// <summary>Type of the title.</summary>
    public TitleKind TitleType { get; }

    /// <summary>All content records of the title.</summary>
    public IReadOnlyList<Content> Contents { get; }

    /// <summary>Parses the CNMT record of a content metadata NCA section.</summary>
    public static CnmtContent Parse(byte[] data)
    {
        ArgumentNullException.ThrowIfNull(data);
        if (data.Length < HeaderSize)
            throw new InvalidDataException("CNMT record is too small.");

        ulong titleId = BinaryPrimitives.ReadUInt64LittleEndian(data);
        int titleVersion = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(8));
        var titleType = (TitleKind)data[12];
        int contentOffset = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(14));
        int contentCount = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(16));

        var contents = new List<Content>(contentCount);
        for (int i = 0; i < contentCount; i++)
        {
            // The offset is relative to the start of the header, the records
            // follow the 0x20 byte header.
            int offset = HeaderSize + contentOffset + i * ContentRecordSize;
            if (offset + ContentRecordSize > data.Length)
                throw new InvalidDataException("CNMT content record is out of range.");

            ReadOnlySpan<byte> raw = data.AsSpan(offset, ContentRecordSize);
            // The NCA id is a big endian UUID and stored in display order.
            byte[] ncaId = raw.Slice(32, 16).ToArray();
            long size = BinaryPrimitives.ReadUInt32LittleEndian(raw[48..]);
            size += (long)BinaryPrimitives.ReadUInt16LittleEndian(raw[52..]) << 16;
            var type = (ContentType)raw[54];

            contents.Add(new Content(ncaId, size, type));
        }

        return new CnmtContent(titleId, titleVersion, titleType, contents);
    }
}

/// <summary>Converts content metadata into the title information the user interface shows.</summary>
internal static class CnmtTitle
{
    /// <summary>
    /// Title metadata of a CNMT record together with the name of the NCA that
    /// holds its control data, as the container names it.
    /// </summary>
    public static TitleEntry ToTitle(this CnmtContent cnmt)
    {
        TitleMetadata metadata = new()
        {
            TitleId = cnmt.TitleId.ToString("X16"),
            Version = cnmt.TitleVersion,
            Type = cnmt.TitleType switch
            {
                CnmtContent.TitleKind.Application => "Application",
                CnmtContent.TitleKind.Update => "Patch",
                CnmtContent.TitleKind.AddOnContent => "AddOnContent",
                _ => "Application",
            },
        };

        CnmtContent.Content? control = cnmt.Contents.FirstOrDefault(c =>
            c.Type is CnmtContent.ContentType.Control or CnmtContent.ContentType.Data);

        return new TitleEntry(metadata, control is null ? null : $"{control.NcaIdHex}.nca");
    }
}
