using System;
using System.Buffers.Binary;
using System.IO;

namespace XciExplorer.Crypto;

/// <summary>
/// Hierarchical Integrity File Container (IVFC) header, as used by RomFS sections.
/// Layout follows hactool's <c>ivfc_hdr_t</c>: a 0xE0 byte header holding six
/// integrity levels, each describing where its data lives inside the container.
/// </summary>
public sealed class IvfcHeader
{
    public const int HeaderSize = 0xE0;
    public const int LevelCount = 6;

    public sealed class Level
    {
        /// <summary>Offset of the level data inside the container.</summary>
        public long Offset { get; init; }

        /// <summary>Size of the level data inside the container.</summary>
        public long Size { get; init; }

        /// <summary>Base-2 logarithm of the hash block size of this level.</summary>
        public int BlockSizeExponent { get; init; }

        public int BlockSize => 1 << BlockSizeExponent;
    }

    public uint Id { get; init; }
    public uint MasterHashSize { get; init; }
    public uint LevelTotal { get; init; }
    public byte[] MasterHash { get; init; } = Array.Empty<byte>();
    public Level[] Levels { get; } = new Level[LevelCount];

    public static bool IsIvfc(ReadOnlySpan<byte> data) =>
        data.Length >= 4 && data[0] == (byte)'I' && data[1] == (byte)'V' && data[2] == (byte)'F' && data[3] == (byte)'C';

    public static IvfcHeader Parse(ReadOnlySpan<byte> data)
    {
        if (!IsIvfc(data)) throw new InvalidDataException("Not an IVFC header.");
        if (data.Length < HeaderSize) throw new InvalidDataException("IVFC header is truncated.");

        var header = new IvfcHeader
        {
            Id = BinaryPrimitives.ReadUInt32LittleEndian(data[4..]),
            MasterHashSize = BinaryPrimitives.ReadUInt32LittleEndian(data[8..]),
            LevelTotal = BinaryPrimitives.ReadUInt32LittleEndian(data[12..]),
            MasterHash = data.Slice(0xC0, 0x20).ToArray()
        };

        for (int i = 0; i < LevelCount; i++)
        {
            int offset = 0x10 + i * 0x18;
            header.Levels[i] = new Level
            {
                Offset = BinaryPrimitives.ReadInt64LittleEndian(data[offset..]),
                Size = BinaryPrimitives.ReadInt64LittleEndian(data[(offset + 8)..]),
                BlockSizeExponent = BinaryPrimitives.ReadInt32LittleEndian(data[(offset + 16)..])
            };
        }

        return header;
    }

    /// <summary>
    /// The deepest level holds the actual file system (RomFS); the levels above it
    /// only carry integrity hashes of the level below.
    /// </summary>
    public Level FileSystemLevel => Levels[LevelCount - 1];
}
