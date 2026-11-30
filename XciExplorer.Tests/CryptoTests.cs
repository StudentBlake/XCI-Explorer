using System;
using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using XTSSharp;
using Xunit;
using XciExplorer.Crypto;

// ============================================================================
// UNIT TESTS FOR CRYPTOGRAPHIC PRIMITIVES
// ============================================================================
// These tests verify the low-level crypto primitives used by NCA decryption.
//
// WHAT WORKS (verified by these tests):
//   - AesEcb.EncryptBlock / DecryptBlock: AES-128 ECB encrypt/decrypt round-trip
//   - AesCtr: AES-CTR encrypt/decrypt round-trip with counter increment
//
// WHAT NEEDS VERIFICATION (integration tests in IntegrationTests.cs):
//   - AesCtr counter layout matches hactool (section_ctr reversed + LE offset)
//   - XTS decryption of NCA headers
//   - Key area key derivation from prod.keys
// ============================================================================

public class AesEcbTests
{
    [Fact]
    public void EncryptBlock_ThenDecryptBlock_ReturnsOriginal()
    {
        // Arrange: AES-128 key (16 bytes) and a 16-byte block
        byte[] key = new byte[16];
        for (int i = 0; i < 16; i++) key[i] = (byte)i;
        byte[] block = new byte[16];
        for (int i = 0; i < 16; i++) block[i] = (byte)(0xFF - i);

        // Act
        byte[] encrypted = AesEcb.EncryptBlock(key, block);
        byte[] decrypted = AesEcb.DecryptBlock(key, encrypted);

        // Assert
        Assert.Equal(block, decrypted);
    }

    [Fact]
    public void EncryptBlock_DifferentKeys_ProduceDifferentOutput()
    {
        // Arrange
        byte[] block = new byte[16];
        byte[] key1 = new byte[16];
        byte[] key2 = new byte[16];
        key2[0] = 0x01; // differ by one byte

        // Act
        byte[] enc1 = AesEcb.EncryptBlock(key1, block);
        byte[] enc2 = AesEcb.EncryptBlock(key2, block);

        // Assert
        Assert.NotEqual(enc1, enc2);
    }

    [Fact]
    public void EncryptBlock_InvalidBlockLength_Throws()
    {
        // Arrange
        byte[] key = new byte[16];
        byte[] block = new byte[8]; // wrong size

        // Act & Assert
        Assert.Throws<ArgumentException>(() => AesEcb.EncryptBlock(key, block));
        Assert.Throws<ArgumentException>(() => AesEcb.DecryptBlock(key, block));
    }
}

public class AesCtrTests
{
    [Fact]
    public void Crypt_ThenCryptAgain_ReturnsOriginal()
    {
        // Arrange: 16-byte key, counter, and test data
        byte[] key = new byte[16];
        for (int i = 0; i < 16; i++) key[i] = (byte)(i * 3);
        byte[] sectionCtr = new byte[8] { 0x01, 0x23, 0x45, 0x67, 0x89, 0xAB, 0xCD, 0xEF };
        long sectionStartOffset = 0x3000; // typical NCA section offset

        byte[] data = new byte[100];
        for (int i = 0; i < data.Length; i++) data[i] = (byte)(i % 256);
        byte[] original = data.ToArray();

        // Act: encrypt
        var ctr1 = new AesCtr(key);
        ctr1.SetCounter(sectionCtr, sectionStartOffset);
        ctr1.Crypt(data, 0, data.Length);

        // Act: decrypt (CTR is symmetric - same operation)
        var ctr2 = new AesCtr(key);
        ctr2.SetCounter(sectionCtr, sectionStartOffset);
        ctr2.Crypt(data, 0, data.Length);

        // Assert: round-trip returns original
        Assert.Equal(original, data);
    }

    [Fact]
    public void SetCounter_DifferentSectionCtr_ProducesDifferentKeystream()
    {
        // Arrange
        byte[] key = new byte[16];
        byte[] data1 = new byte[16];
        byte[] data2 = new byte[16];

        var ctr1 = new AesCtr(key);
        ctr1.SetCounter(new byte[8] { 0, 0, 0, 0, 0, 0, 0, 0 }, 0x1000);
        ctr1.Crypt(data1, 0, 16);

        var ctr2 = new AesCtr(key);
        ctr2.SetCounter(new byte[8] { 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF }, 0x1000);
        ctr2.Crypt(data2, 0, 16);

        // Assert: different sectionCtr → different output
        Assert.NotEqual(data1, data2);
    }

    [Fact]
    public void SetCounter_DifferentOffset_ProducesDifferentKeystream()
    {
        // Arrange
        byte[] key = new byte[16];
        byte[] data1 = new byte[16];
        byte[] data2 = new byte[16];
        byte[] sectionCtr = new byte[8] { 0, 0, 0, 0, 0, 0, 0, 0 };

        var ctr1 = new AesCtr(key);
        ctr1.SetCounter(sectionCtr, 0x1000);
        ctr1.Crypt(data1, 0, 16);

        var ctr2 = new AesCtr(key);
        ctr2.SetCounter(sectionCtr, 0x2000);
        ctr2.Crypt(data2, 0, 16);

        // Assert: different offset → different keystream (bytes 8-15 of counter)
        Assert.NotEqual(data1, data2);
    }

    [Fact]
    public void Crypt_PartialBlocks_WorksCorrectly()
    {
        // Arrange
        byte[] key = new byte[16];
        byte[] sectionCtr = new byte[8] { 0, 0, 0, 0, 0, 0, 0, 0 };

        // Data that spans multiple 16-byte blocks plus a partial block
        byte[] data = new byte[45];
        for (int i = 0; i < data.Length; i++) data[i] = (byte)(i * 7);
        byte[] original = data.ToArray();

        var ctr1 = new AesCtr(key);
        ctr1.SetCounter(sectionCtr, 0x3000);
        ctr1.Crypt(data, 0, data.Length);

        var ctr2 = new AesCtr(key);
        ctr2.SetCounter(sectionCtr, 0x3000);
        ctr2.Crypt(data, 0, data.Length);

        Assert.Equal(original, data);
    }

    [Fact]
    public void SetCounter_SectionCtrLessThan8Bytes_Throws()
    {
        // Arrange
        byte[] key = new byte[16];
        var ctr = new AesCtr(key);

        // Act & Assert
        Assert.Throws<ArgumentException>(() => ctr.SetCounter(new byte[4], 0x1000));
    }
}

public class XtsTests
{
    // XTS round-trip: encrypt then decrypt with same key and sector returns original
    [Fact]
    public void EncryptThenDecrypt_ReturnsOriginal()
    {
        // Arrange: XTS-128 key (32 bytes = two 16-byte AES keys)
        byte[] key = new byte[32];
        for (int i = 0; i < key.Length; i++) key[i] = (byte)(i * 3 + 1);
        byte[] data = new byte[128];
        for (int i = 0; i < data.Length; i++) data[i] = (byte)(i * 7 + 3);
        byte[] original = data.ToArray();
        ulong sector = 42;

        var xts = XtsAes128.Create(key);
        using var enc = xts.CreateEncryptor();
        using var dec = xts.CreateDecryptor();

        // Act: encrypt
        byte[] encrypted = new byte[data.Length];
        enc.TransformBlock(data, 0, data.Length, encrypted, 0, sector);

        // Act: decrypt
        byte[] decrypted = new byte[data.Length];
        dec.TransformBlock(encrypted, 0, encrypted.Length, decrypted, 0, sector);

        // Assert: round-trip returns original
        Assert.Equal(original, decrypted);
    }

    // XTS: different sectors produce different ciphertext for same plaintext
    [Fact]
    public void DifferentSectors_ProduceDifferentCiphertext()
    {
        // Arrange
        byte[] key = new byte[32];
        byte[] data = new byte[16];
        for (int i = 0; i < data.Length; i++) data[i] = 0x42;

        var xts = XtsAes128.Create(key);
        using var enc = xts.CreateEncryptor();

        // Act
        byte[] ct1 = new byte[16];
        byte[] ct2 = new byte[16];
        enc.TransformBlock(data, 0, 16, ct1, 0, 0);
        enc.TransformBlock(data, 0, 16, ct2, 0, 1);

        // Assert: different sectors → different ciphertext
        Assert.NotEqual(ct1, ct2);
    }

    // XTS: partial block at end works correctly (ciphertext stealing)
    [Fact]
    public void PartialBlock_RoundTrip_ReturnsOriginal()
    {
        // Arrange
        byte[] key = new byte[32];
        byte[] data = new byte[45]; // 2 full blocks + 13 bytes
        for (int i = 0; i < data.Length; i++) data[i] = (byte)(i * 5 + 1);
        byte[] original = data.ToArray();
        ulong sector = 7;

        var xts = XtsAes128.Create(key);
        using var enc = xts.CreateEncryptor();
        using var dec = xts.CreateDecryptor();

        // Act
        byte[] encrypted = new byte[data.Length];
        enc.TransformBlock(data, 0, data.Length, encrypted, 0, sector);
        byte[] decrypted = new byte[data.Length];
        dec.TransformBlock(encrypted, 0, encrypted.Length, decrypted, 0, sector);

        // Assert
        Assert.Equal(original, decrypted);
    }
}

public class NczTests
{
    private static readonly byte[] SectionKey =
    {
        0x00, 0x11, 0x22, 0x33, 0x44, 0x55, 0x66, 0x77,
        0x88, 0x99, 0xAA, 0xBB, 0xCC, 0xDD, 0xEE, 0xFF,
    };

    private static readonly byte[] SectionCounter =
    {
        0x00, 0x00, 0x00, 0x01, 0x02, 0x03, 0x00, 0x00,
        0, 0, 0, 0, 0, 0, 0, 0,
    };

    [Fact]
    public void Decompress_PlaintextSection_WritesHeaderAndSection()
    {
        // Arrange: a card header plus one uncompressed section
        byte[] ncaHeader = new byte[Ncz.NcaHeaderSize];
        for (int i = 0; i < ncaHeader.Length; i++) ncaHeader[i] = (byte)i;
        byte[] payload = new byte[0x1000];
        new Random(7).NextBytes(payload);

        byte[] container = BuildContainer(ncaHeader, payload, cryptoType: 0, SectionKey, SectionCounter);

        // Act
        using var image = new MemoryStream();
        Ncz.Decompress(new MemoryStream(container), image);

        // Assert
        byte[] bytes = image.ToArray();
        Assert.Equal(Ncz.NcaHeaderSize + payload.Length, bytes.LongLength);
        Assert.Equal(ncaHeader, bytes[..Ncz.NcaHeaderSize]);
        Assert.Equal(payload, bytes[Ncz.NcaHeaderSize..]);
    }

    [Fact]
    public void Decompress_EncryptedSection_ReencryptsWithTheSectionKey()
    {
        byte[] ncaHeader = new byte[Ncz.NcaHeaderSize];
        byte[] payload = new byte[0x400];
        new Random(11).NextBytes(payload);

        byte[] container = BuildContainer(ncaHeader, payload, cryptoType: 3, SectionKey, SectionCounter);

        // Act
        using var image = new MemoryStream();
        Ncz.Decompress(new MemoryStream(container), image);

        // Assert: the section comes back encrypted with its key and the counter
        // of its position inside the NCA image.
        byte[] bytes = image.ToArray();
        byte[] section = bytes[Ncz.NcaHeaderSize..];
        Assert.NotEqual(payload, section);

        var expected = (byte[])payload.Clone();
        var ctr = new AesCtr(SectionKey);
        ctr.SetCounterRaw(SectionCounter, Ncz.NcaHeaderSize);
        ctr.Crypt(expected, 0, expected.Length);
        Assert.Equal(expected, section);
    }

    [Fact]
    public void ReadHeader_WithoutMarker_Throws()
    {
        var data = new byte[Ncz.NcaHeaderSize + 8];

        Assert.Throws<InvalidDataException>(() => Ncz.ReadHeader(new MemoryStream(data)));
    }

    // Builds an NCZ container: the NCA header, the section table and the zstd
    // compressed bytes of a single section, the way a compressed card stores it.
    private static byte[] BuildContainer(byte[] ncaHeader, byte[] payload, long cryptoType, byte[] key, byte[] counter)
    {
        using var container = new MemoryStream();
        container.Write(ncaHeader);
        container.Write("NCZSECTN"u8);
        WriteInt64(container, 1);

        // Section entry: offset, size, crypto type, padding, key, counter.
        WriteInt64(container, Ncz.NcaHeaderSize);
        WriteInt64(container, payload.Length);
        WriteInt64(container, cryptoType);
        container.Write(new byte[8]); // the entry is 0x40 bytes in total
        container.Write(key);
        container.Write(counter);

        using (var compressor = new ZstandardStream(container, CompressionMode.Compress, leaveOpen: true))
        {
            compressor.Write(payload);
        }

        return container.ToArray();
    }

    private static void WriteInt64(Stream stream, long value)
    {
        Span<byte> buffer = stackalloc byte[8];
        BinaryPrimitives.WriteInt64LittleEndian(buffer, value);
        stream.Write(buffer);
    }
}
