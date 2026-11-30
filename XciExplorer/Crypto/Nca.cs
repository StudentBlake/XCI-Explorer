using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using XTSSharp;

namespace XciExplorer.Crypto;

/// <summary>
/// Nintendo Content Archive header. Field layout follows hactool's nca_header_t.
/// </summary>
public sealed class NcaHeader
{
    public string Magic { get; set; } = "";
    public byte Distribution;
    public byte ContentType;
    public byte CryptoType;   // keyblob field 1
    public byte KaekInd;      // key area key index
    public ulong NcaSize;
    public ulong TitleId;
    public byte SdkRevision;
    public byte SdkMicro;
    public byte SdkMinor;
    public byte SdkMajor;
    public byte CryptoType2;  // keyblob field 2
    public byte FixedKeyGeneration;
    public byte[] RightsId = new byte[16];
    public bool HasRightsId => RightsId.Any(b => b != 0);

    public class SectionEntry
    {
        public uint StartSector;
        public uint EndSector;
        public long OffsetBytes => StartSector * 0x200L;
        public long SizeBytes => (EndSector - StartSector) * 0x200L;
        public bool IsPresent => StartSector != 0;
    }

    public class SectionHeader
    {
        public byte PartitionType; // 0 = ROMFS, 1 = PFS0
        public byte FsType;        // 2 = PFS0, 3 = ROMFS
        public byte CryptType;     // 1 = none, 2 = XTS, 3 = CTR, 4 = BKTR
        public byte[] SectionCtr = new byte[8];

        // PFS0 superblock (valid when FsType == 2). The PFS0 image does not
        // necessarily start at the section offset: it can be preceded by a hash
        // table, so its position is given by the superblock.
        public uint Pfs0BlockSize;
        public long Pfs0HashTableOffset;
        public long Pfs0HashTableSize;
        public long Pfs0Offset;
        public long Pfs0Size;

        // RomFS superblock (valid when FsType == 3). The RomFS image is located
        // through the IVFC levels.
        public IvfcHeader? Ivfc;
    }

    public SectionEntry[] Sections = new SectionEntry[4];
    public byte[][] EncryptedKeys = new byte[4][]; // key area, one 16-byte key per section
    public SectionHeader[] SectionHeaders = new SectionHeader[4];

    public string SdkVersion => $"{SdkMajor}.{SdkMinor}.{SdkMicro}.{SdkRevision}";

    public string TitleIdHex => TitleId.ToString("x16");

    // hactool: crypto_type = max(crypto_type, crypto_type2), then decremented unless 0.
    public int AdjustedCryptoType
    {
        get
        {
            int type = CryptoType;
            if (CryptoType2 > type) type = CryptoType2;
            if (type != 0) type--;
            return type;
        }
    }
}

/// <summary>
/// A decrypted-view NCA image. Mirrors hactool's nca.c decryption model:
/// the header is protected by the XCI header key (XTS), the key area by the
/// key area encryption key (ECB) and the sections either by the key area
/// (XTS/CTR) or, for titlekey NCAs, by the title key (CTR).
/// </summary>
public sealed class NcaFile : IDisposable
{
    private const int HeaderSize = 0xC00;
    private const int FsHeaderOffset = 0x400;
    private const int FsHeaderSize = 0x200;
    private const int KeyAreaOffset = 0x300;

    private static readonly byte[] Nca0EncryptedKeysHash =
    {
        0x9A, 0xBB, 0xD2, 0x11, 0x86, 0x00, 0x21, 0x9D, 0x7A, 0xDC, 0x5B, 0x43, 0x95,
        0xF8, 0x4E, 0xFD, 0xFF, 0x6B, 0x25, 0xEF, 0x9F, 0x96, 0x85, 0x28, 0x18, 0x9E,
        0x76, 0xB0, 0x92, 0xF0, 0x6A, 0xCB
    };

    public NcaHeader Header { get; }

    /// <summary>Decrypted header bytes (0xC00), matching the on-disk header layout.</summary>
    public byte[] HeaderBytes { get; }

    // Entire NCA image (file offset 0 = NCA start).
    private readonly byte[] _raw;
    private readonly byte[][] _decryptedKeys = new byte[4][];
    private bool _missingTitleKey;

    private NcaFile(byte[] raw, NcaHeader header, byte[] headerBytes)
    {
        _raw = raw;
        Header = header;
        HeaderBytes = headerBytes;
    }

    public static NcaFile Open(byte[] ncaData)
    {
        if (ncaData == null) throw new ArgumentNullException(nameof(ncaData));
        if (ncaData.Length < HeaderSize) throw new InvalidDataException("NCA image is smaller than the header.");

        Keys.EnsureLoaded();

        byte[] headerBuffer = new byte[HeaderSize];
        Array.Copy(ncaData, 0, headerBuffer, 0, HeaderSize);

        string? magic = GetMagic(headerBuffer);
        bool plaintext = magic is "NCA2" or "NCA3" && IsZeroRange(headerBuffer, 0x340, 0xC0);
        bool isNca0 = false;

        if (!plaintext)
        {
            byte[]? headerKey = Keys.ParseHex(Keys.HeaderKey);
            if (headerKey is null || headerKey.Length != 32)
                throw new InvalidDataException("header_key is missing or malformed in the key file.");

            byte[] decrypted = XtsDecryptBlock(headerBuffer, headerKey[..16], headerKey[16..], 0);
            string? decryptedMagic = GetMagic(decrypted);
            if (decryptedMagic == "NCA3")
            {
                Array.Copy(decrypted, headerBuffer, HeaderSize);
            }
            else if (decryptedMagic == "NCA2")
            {
                // hactool decrypts the first 0x400 bytes and then each filesystem
                // header separately (both with sector 0 as the tweak base).
                byte[] head = XtsDecryptBlock(headerBuffer.AsSpan(0, 0x400).ToArray(), headerKey[..16], headerKey[16..], 0);
                Array.Copy(head, headerBuffer, 0x400);
                for (int i = 0; i < 4; i++)
                {
                    int fsOff = FsHeaderOffset + i * FsHeaderSize;
                    byte[] fs = XtsDecryptBlock(headerBuffer.AsSpan(fsOff, FsHeaderSize).ToArray(), headerKey[..16], headerKey[16..], 0);
                    Array.Copy(fs, 0, headerBuffer, fsOff, FsHeaderSize);
                }
            }
            else if (decryptedMagic == "NCA0")
            {
                Array.Copy(decrypted, headerBuffer, HeaderSize);
                isNca0 = true;
            }
            else
            {
                throw new InvalidDataException($"Invalid NCA magic: {decryptedMagic ?? "(none)"}. Are the keys correct?");
            }
        }

        NcaHeader header = ParseHeader(headerBuffer);
        NcaFile nca = new(ncaData, header, headerBuffer);

        if (isNca0 || header.Magic == "NCA0")
        {
            // NCA0: key area is plaintext if it matches the known hash, otherwise
            // encrypted with the key area key.
            byte[]? firstKeys = header.EncryptedKeys[0];
            if (firstKeys != null && firstKeys.Length >= 32 && Sha256(firstKeys, 0, 32).SequenceEqual(Nca0EncryptedKeysHash))
            {
                for (int i = 0; i < 4; i++) nca._decryptedKeys[i] = header.EncryptedKeys[i];
            }
            else
            {
                byte[]? kaek = Keys.KeyAreaKey(header.AdjustedCryptoType, header.KaekInd);
                if (kaek != null)
                {
                    for (int i = 0; i < 4; i++)
                    {
                        if (header.EncryptedKeys[i] != null)
                            nca._decryptedKeys[i] = AesEcb.DecryptBlock(kaek, header.EncryptedKeys[i]);
                    }
                }
            }
        }
        else
        {
            byte[]? kaek = Keys.KeyAreaKey(header.AdjustedCryptoType, header.KaekInd);
            if (kaek == null) throw new InvalidDataException("NCA key area key is missing from the key file.");
            for (int i = 0; i < 4; i++)
            {
                if (header.EncryptedKeys[i] != null)
                    nca._decryptedKeys[i] = AesEcb.DecryptBlock(kaek, header.EncryptedKeys[i]);
            }
        }

        // Titlekey crypto: the title key replaces the key area for all sections.
        if (header.HasRightsId)
        {
            byte[]? titleKey = Keys.TitleKey(header.RightsId, header.AdjustedCryptoType);
            if (titleKey != null)
            {
                for (int i = 0; i < 4; i++) nca._decryptedKeys[i] = (byte[])titleKey.Clone();
            }
            else
            {
                // Without the title key the sections cannot be decrypted; the key
                // area keys would silently produce garbage.
                nca._missingTitleKey = true;
            }
        }

        return nca;
    }

    // Decrypts an entire section into a new buffer. Plaintext for CRYPT_NONE sections.
    public byte[] DecryptSection(int index)
    {
        if (index < 0 || index >= 4) throw new ArgumentOutOfRangeException(nameof(index));
        var entry = Header.Sections[index];
        if (!entry.IsPresent) return Array.Empty<byte>();

        byte cryptType = Header.SectionHeaders[index]?.CryptType ?? 0;
        long offset = entry.OffsetBytes;
        long size = entry.SizeBytes;
        if (offset < 0 || size < 0 || offset + size > _raw.Length) throw new InvalidDataException("NCA section extends beyond the image.");

        byte[] section = new byte[size];
        Array.Copy(_raw, offset, section, 0, size);

        if (Header.HasRightsId)
        {
            // Titlekey crypto always uses AES-CTR with the title key.
            if (_missingTitleKey)
                throw new InvalidDataException($"The title key for rights id {Convert.ToHexString(Header.RightsId).ToLowerInvariant()} is missing; add it to title.keys.");
            byte[]? titleKey = _decryptedKeys[0];
            if (titleKey == null) throw new InvalidDataException("NCA title key is missing from the key file.");
            DecryptCtr(section, titleKey, Header.SectionHeaders[index].SectionCtr, offset);
            return section;
        }

        switch (cryptType)
        {
            case 1: // CRYPT_NONE - plaintext
                break;
            case 2: // CRYPT_XTS - key area keys 0/1 as an XTS key pair
                {
                    byte[]? key1 = _decryptedKeys[0];
                    byte[]? key2 = _decryptedKeys[1];
                    if (key1 == null || key2 == null) throw new InvalidDataException($"NCA section {index} key is missing from the key file.");
                    byte[] key = new byte[32];
                    Array.Copy(key1, 0, key, 0, 16);
                    Array.Copy(key2, 0, key, 16, 16);
                    byte[] decrypted = XtsDecryptBlock(section, key[..16], key[16..], 0);
                    Array.Copy(decrypted, section, decrypted.Length);
                }
                break;
            case 3: // CRYPT_CTR
            case 4: // CRYPT_BKTR (physical blocks use the same CTR key)
                {
                    byte[]? key = _decryptedKeys[2];
                    if (key == null) throw new InvalidDataException($"NCA section {index} key is missing from the key file.");
                    DecryptCtr(section, key, Header.SectionHeaders[index].SectionCtr, offset);
                }
                break;
            default:
                throw new NotSupportedException($"NCA section {index} crypto type 0x{cryptType:X} is not supported.");
        }

        return section;
    }

    /// <summary>
    /// Decrypts a section and locates its file system inside the decrypted data.
    /// A PFS0 section holds its PFS0 image at the offset given by the superblock
    /// (a hash table may precede it); a RomFS section holds its image at the
    /// deepest IVFC level. Returns the decrypted section together with the
    /// offset and length of the file system image inside it.
    /// </summary>
    public (byte[] Data, int Offset, int Length) GetSectionFileSystem(int index)
    {
        byte[] section = DecryptSection(index);
        var header = Header.SectionHeaders[index];
        if (header is null) return (section, 0, section.Length);

        if (header.FsType == 2) // PFS0
        {
            long offset = header.Pfs0Offset;
            long size = header.Pfs0Size;
            if (offset > 0 && size > 0 && offset + size <= section.Length)
                return (section, (int)offset, (int)size);

            // Fall back to a PFS0 that starts at the section offset.
            if (section.Length >= 4 && Encoding.ASCII.GetString(section, 0, 4) == "PFS0")
                return (section, 0, section.Length);

            throw new InvalidDataException("NCA section PFS0 lies outside the section data.");
        }

        if (header.FsType == 3 && header.Ivfc is not null) // RomFS
        {
            var level = header.Ivfc.FileSystemLevel;
            if (level.Offset >= 0 && level.Size > 0 && level.Offset + level.Size <= section.Length)
                return (section, (int)level.Offset, (int)level.Size);

            throw new InvalidDataException("NCA section RomFS lies outside the section data.");
        }

        return (section, 0, section.Length);
    }

    public void Dispose() { }

    private static void DecryptCtr(byte[] data, byte[] key, byte[] sectionCtr, long sectionOffset)
    {
        var ctr = new AesCtr(key);
        ctr.SetCounter(sectionCtr, sectionOffset);
        ctr.Crypt(data, 0, data.Length);
    }

    private static NcaHeader ParseHeader(byte[] header)
    {
        var h = new NcaHeader
        {
            Magic = GetMagic(header) ?? "",
            Distribution = header[0x204],
            ContentType = header[0x205],
            CryptoType = header[0x206],
            KaekInd = header[0x207],
            NcaSize = BitConverter.ToUInt64(header, 0x208),
            TitleId = BitConverter.ToUInt64(header, 0x210),
            SdkRevision = header[0x21C],
            SdkMicro = header[0x21D],
            SdkMinor = header[0x21E],
            SdkMajor = header[0x21F],
            CryptoType2 = header[0x220],
            FixedKeyGeneration = header[0x221],
            RightsId = header[0x230..0x240].ToArray()
        };

        for (int i = 0; i < 4; i++)
        {
            // nca_section_entry_t: media start/end (u32 each) followed by 8 reserved bytes.
            int sectionOff = 0x240 + i * 0x10;
            h.Sections[i] = new NcaHeader.SectionEntry
            {
                StartSector = BitConverter.ToUInt32(header, sectionOff),
                EndSector = BitConverter.ToUInt32(header, sectionOff + 4)
            };
            h.EncryptedKeys[i] = header[(KeyAreaOffset + i * 16)..(KeyAreaOffset + i * 16 + 16)].ToArray();
        }

        for (int i = 0; i < 4; i++)
        {
            int fsOff = FsHeaderOffset + i * FsHeaderSize;
            var sectionHeader = new NcaHeader.SectionHeader
            {
                PartitionType = header[fsOff + 2],
                FsType = header[fsOff + 3],
                CryptType = header[fsOff + 4],
                SectionCtr = header[(fsOff + 0x140)..(fsOff + 0x148)].ToArray()
            };

            if (sectionHeader.FsType == 2) // PFS0 superblock
            {
                sectionHeader.Pfs0BlockSize = BitConverter.ToUInt32(header, fsOff + 0x28);
                sectionHeader.Pfs0HashTableOffset = BitConverter.ToInt64(header, fsOff + 0x30);
                sectionHeader.Pfs0HashTableSize = BitConverter.ToInt64(header, fsOff + 0x38);
                sectionHeader.Pfs0Offset = BitConverter.ToInt64(header, fsOff + 0x40);
                sectionHeader.Pfs0Size = BitConverter.ToInt64(header, fsOff + 0x48);
            }
            else if (sectionHeader.FsType == 3) // RomFS superblock (IVFC)
            {
                try
                {
                    sectionHeader.Ivfc = IvfcHeader.Parse(header.AsSpan(fsOff + 0x08, IvfcHeader.HeaderSize));
                }
                catch (InvalidDataException)
                {
                    sectionHeader.Ivfc = null;
                }
            }

            h.SectionHeaders[i] = sectionHeader;
        }

        return h;
    }

    private static bool IsZeroRange(byte[] data, int offset, int length)
    {
        for (int i = offset; i < offset + length; i++)
        {
            if (data[i] != 0) return false;
        }
        return true;
    }

    private static string? GetMagic(byte[] header)
    {
        if (header.Length < 0x204) return null;
        if (header[0x200] != 0x4E || header[0x201] != 0x43 || header[0x202] != 0x41) return null;
        return Encoding.ASCII.GetString(header, 0x200, 3) + (char)header[0x203];
    }

    // AES-XTS decryption using hactool's Nintendo tweak (sector number in bytes 8-15,
    // little endian) with 0x200 byte data units.
    private static byte[] XtsDecryptBlock(byte[] data, byte[] key1, byte[] key2, ulong startSector)
    {
        Xts xts = XtsAes128.Create(key1, key2);
        using var transform = xts.CreateDecryptor();
        byte[] output = new byte[data.Length];
        const int sectorSize = 512;
        int sectorCount = (data.Length + sectorSize - 1) / sectorSize;
        for (int i = 0; i < sectorCount; i++)
        {
            int sectorOffset = i * sectorSize;
            int count = Math.Min(sectorSize, data.Length - sectorOffset);
            transform.TransformBlock(data, sectorOffset, count, output, sectorOffset, startSector + (ulong)i);
        }
        return output;
    }

    private static byte[] Sha256(byte[] data, int offset, int length)
    {
        using var sha = SHA256.Create();
        return sha.ComputeHash(data, offset, length);
    }
}
