using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;

namespace XciExplorer.Crypto;

/// <summary>
/// NSZ compressed NCA (<c>.ncz</c>). The container starts with the plain 0x4000
/// byte NCA header, followed by an <c>NCZSECTN</c> section table and a zstd
/// compressed stream (or an <c>NCZBLOCK</c> block compressed variant).
/// Decompressing reproduces the original NCA image, with every section
/// re-encrypted with the key and counter stored in the section table.
/// </summary>
public static class Ncz
{
    public const int NcaHeaderSize = 0x4000;

    private static ReadOnlySpan<byte> SectionMagic => "NCZSECTN"u8;
    private static ReadOnlySpan<byte> BlockMagic => "NCZBLOCK"u8;

    private const int SectionEntrySize = 0x40;
    private const int ChunkSize = 0x400000;

    public sealed class Section
    {
        /// <summary>Offset of the section inside the decompressed NCA.</summary>
        public long Offset { get; init; }

        public long Size { get; init; }

        /// <summary>3 or 4 for AES-CTR encrypted sections, 0 for plaintext.</summary>
        public long CryptoType { get; init; }

        public byte[] CryptoKey { get; init; } = new byte[16];

        /// <summary>16 byte counter; the first 8 bytes are the counter prefix.</summary>
        public byte[] CryptoCounter { get; init; } = new byte[16];

        public bool IsEncrypted => CryptoType is 3 or 4;
    }

    public sealed class BlockHeader
    {
        public byte Version { get; init; }
        public byte Type { get; init; }
        public byte Unused { get; init; }
        public byte BlockSizeExponent { get; init; }
        public int NumberOfBlocks { get; init; }
        public long DecompressedSize { get; init; }
        public int[] CompressedBlockSizes { get; init; } = Array.Empty<int>();

        public int BlockSize => 1 << BlockSizeExponent;
    }

    public sealed class Header
    {
        public byte[] NcaHeader { get; init; } = new byte[NcaHeaderSize];
        public List<Section> Sections { get; } = new();
        public bool UsesBlockCompression { get; init; }
        public BlockHeader? Block { get; init; }
    }

    /// <summary>Reads the NCZ header and section table; the stream is left at the compressed data.</summary>
    public static Header ReadHeader(Stream source)
    {
        ArgumentNullException.ThrowIfNull(source);

        byte[] ncaHeader = ReadExactly(source, NcaHeaderSize);

        byte[] magic = ReadExactly(source, 8);
        if (!magic.AsSpan().SequenceEqual(SectionMagic))
            throw new InvalidDataException("Not an NCZ container (missing NCZSECTN marker).");

        long sectionCount = ReadInt64(source);
        if (sectionCount < 0 || sectionCount > 1_000_000)
            throw new InvalidDataException("NCZ section count is invalid.");

        var header = new Header { NcaHeader = ncaHeader };
        for (long i = 0; i < sectionCount; i++)
        {
            byte[] entry = ReadExactly(source, SectionEntrySize);
            header.Sections.Add(new Section
            {
                Offset = ReadInt64(entry, 0),
                Size = ReadInt64(entry, 8),
                CryptoType = ReadInt64(entry, 16),
                CryptoKey = entry[32..48],
                CryptoCounter = entry[48..64]
            });
        }

        // The compressed data starts with either the block header or the zstd stream.
        long dataStart = source.Position;
        byte[] marker = ReadExactly(source, 8);
        bool blockCompressed = marker.AsSpan().SequenceEqual(BlockMagic);
        if (!blockCompressed)
        {
            source.Position = dataStart;
            return header;
        }

        byte version = ReadExactly(source, 1)[0];
        byte type = ReadExactly(source, 1)[0];
        byte unused = ReadExactly(source, 1)[0];
        byte blockSizeExponent = ReadExactly(source, 1)[0];
        int numberOfBlocks = (int)ReadUInt32(source);
        long decompressedSize = ReadInt64(source);
        if (numberOfBlocks < 0 || numberOfBlocks > 100_000_000)
            throw new InvalidDataException("NCZ block count is invalid.");

        var sizes = new int[numberOfBlocks];
        for (int i = 0; i < numberOfBlocks; i++) sizes[i] = (int)ReadUInt32(source);

        var block = new BlockHeader
        {
            Version = version,
            Type = type,
            Unused = unused,
            BlockSizeExponent = blockSizeExponent,
            NumberOfBlocks = numberOfBlocks,
            DecompressedSize = decompressedSize,
            CompressedBlockSizes = sizes
        };

        return new Header
        {
            NcaHeader = ncaHeader,
            UsesBlockCompression = true,
            Block = block
        };
    }

    /// <summary>Decompresses an NCZ container into the original NCA image.</summary>
    public static void Decompress(Stream source, Stream destination)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(destination);

        Header header = ReadHeader(source);
        destination.Write(header.NcaHeader);

        if (header.UsesBlockCompression)
            DecompressBlocks(source, destination, header);
        else
            DecompressStream(source, destination, header);
    }

    private static void DecompressStream(Stream source, Stream destination, Header header)
    {
        using var decompressor = new ZstandardStream(source, CompressionMode.Decompress, leaveOpen: true);
        byte[] buffer = new byte[ChunkSize];

        foreach (Section section in header.Sections)
        {
            // The first section can start inside the NCA header (at 0xC00 in small
            // NCAs); those bytes were written with the header already and are not
            // part of the compressed stream.
            long position = Math.Max(section.Offset, NcaHeaderSize);
            long end = section.Offset + section.Size;
            var ctr = new AesCtr(section.CryptoKey);
            while (position < end)
            {
                int wanted = (int)Math.Min(ChunkSize, end - position);
                int read = ReadUpTo(decompressor, buffer, wanted);
                if (read <= 0) break;

                if (section.IsEncrypted)
                {
                    ctr.SetCounterRaw(section.CryptoCounter, position);
                    ctr.Crypt(buffer, 0, read);
                }

                destination.Write(buffer, 0, read);
                position += read;
            }
        }
    }

    private static void DecompressBlocks(Stream source, Stream destination, Header header)
    {
        BlockHeader block = header.Block ?? throw new InvalidDataException("NCZ block header is missing.");
        byte[] buffer = new byte[block.BlockSize];
        long position = header.Sections.Count > 0 ? Math.Max(header.Sections[0].Offset, NcaHeaderSize) : 0;
        int sectionIndex = 0;

        for (int i = 0; i < block.NumberOfBlocks; i++)
        {
            int compressedSize = block.CompressedBlockSizes[i];
            byte[] compressed = ReadExactly(source, compressedSize);

            byte[] data;
            if (compressed.Length < block.BlockSize)
            {
                data = ZstdDecompress(compressed);
            }
            else
            {
                data = compressed;
            }

            int consumed = 0;
            while (consumed < data.Length)
            {
                if (sectionIndex >= header.Sections.Count)
                    throw new InvalidDataException("NCZ block data exceeds the section table.");

                Section section = header.Sections[sectionIndex];
                long sectionEnd = section.Offset + section.Size;
                if (position >= sectionEnd)
                {
                    sectionIndex++;
                    continue;
                }

                int partSize = (int)Math.Min(data.Length - consumed, sectionEnd - position);
                if (section.IsEncrypted)
                {
                    var ctr = new AesCtr(section.CryptoKey);
                    ctr.SetCounterRaw(section.CryptoCounter, position);
                    ctr.Crypt(data, consumed, partSize);
                }

                destination.Write(data, consumed, partSize);
                consumed += partSize;
                position += partSize;
            }
        }
    }

    private static byte[] ZstdDecompress(byte[] data)
    {
        using var input = new MemoryStream(data, writable: false);
        using var decompressor = new ZstandardStream(input, CompressionMode.Decompress, leaveOpen: true);
        using var output = new MemoryStream();
        decompressor.CopyTo(output);
        return output.ToArray();
    }

    private static int ReadUpTo(Stream source, byte[] buffer, int count)
    {
        int total = 0;
        while (total < count)
        {
            int read = source.Read(buffer, total, count - total);
            if (read <= 0) break;
            total += read;
        }
        return total;
    }

    private static byte[] ReadExactly(Stream source, int count)
    {
        byte[] buffer = new byte[count];
        source.ReadExactly(buffer, 0, count);
        return buffer;
    }

    private static long ReadInt64(Stream source)
    {
        Span<byte> buffer = stackalloc byte[8];
        source.ReadExactly(buffer);
        return BinaryPrimitives.ReadInt64LittleEndian(buffer);
    }

    private static uint ReadUInt32(Stream source)
    {
        Span<byte> buffer = stackalloc byte[4];
        source.ReadExactly(buffer);
        return BinaryPrimitives.ReadUInt32LittleEndian(buffer);
    }

    private static long ReadInt64(byte[] data, int offset) => BinaryPrimitives.ReadInt64LittleEndian(data.AsSpan(offset));
}
