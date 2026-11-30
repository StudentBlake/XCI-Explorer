using System;
using System.IO;
using System.Linq;
using System.Text;
using Xunit;
using XciExplorer;
using XciExplorer.Content;
using XciExplorer.Crypto;

// ============================================================================
// PARSING UNIT TESTS
// ============================================================================
// These tests verify file format parsing (PFS0, CNMT, NACP) using synthetic data.
//
// WHAT WORKS (verified by these tests):
//   - Pfs0File.Parse: Parses PFS0 header, entries, string table
//   - Pfs0File.ReadEntry: Extracts file data from PFS0 image
//   - CnmtContent.Parse: Parses the CNMT record (title id, type, version) and its
//     content records (NCA id, size, type)
//   - Nacp.Parse: Parses NACP language entries (Title, Author) and display data (Version, ProductCode)
//
// WHAT NEEDS VERIFICATION (integration tests):
//   - Parsing real PFS0/CNMT/NACP data from decrypted NCA sections
//   - Icon extraction from decrypted sections
// ============================================================================

public class Pfs0Tests
{
    [Fact]
    public void Parse_ValidPfs0_ReturnsEntries()
    {
        // Arrange: Build a minimal PFS0 image with 2 files
        // PFS0 header: 16 bytes
        // Entry: 24 bytes each (offset 8, size 8, name_ptr 4, reserved 4)
        // String table: null-terminated strings
        // File data: aligned after string table

        string name1 = "file1.txt";
        string name2 = "file2.bin";
        byte[] nameBytes1 = Encoding.UTF8.GetBytes(name1);
        byte[] nameBytes2 = Encoding.UTF8.GetBytes(name2);

        int fileCount = 2;
        int stringTableSize = nameBytes1.Length + 1 + nameBytes2.Length + 1;
        int tableStart = 16 + 24 * fileCount;
        int dataStart = tableStart + stringTableSize;

        byte[] pfs0 = new byte[dataStart + 100]; // 100 bytes of file data

        // Header
        pfs0[0] = (byte)'P'; pfs0[1] = (byte)'F'; pfs0[2] = (byte)'S'; pfs0[3] = (byte)'0';
        BitConverter.GetBytes(fileCount).CopyTo(pfs0, 4);
        BitConverter.GetBytes(stringTableSize).CopyTo(pfs0, 8);
        // reserved at 12 = 0

        // Entry 1: offset=0 (relative to dataStart), size=50, name_ptr=0
        BitConverter.GetBytes((long)0).CopyTo(pfs0, 16);
        BitConverter.GetBytes((long)50).CopyTo(pfs0, 24);
        BitConverter.GetBytes(0).CopyTo(pfs0, 32); // name_ptr into string table
        // reserved at 36 = 0

        // Entry 2: offset=50 (relative to dataStart), size=50, name_ptr=nameBytes1.Length+1
        int namePtr2 = nameBytes1.Length + 1;
        BitConverter.GetBytes((long)50).CopyTo(pfs0, 40);
        BitConverter.GetBytes((long)50).CopyTo(pfs0, 48);
        BitConverter.GetBytes(namePtr2).CopyTo(pfs0, 56);
        // reserved at 60 = 0

        // String table
        nameBytes1.CopyTo(pfs0, tableStart);
        pfs0[tableStart + nameBytes1.Length] = 0; // null terminator
        nameBytes2.CopyTo(pfs0, tableStart + nameBytes1.Length + 1);
        pfs0[tableStart + nameBytes1.Length + 1 + nameBytes2.Length] = 0;

        // File data
        for (int i = 0; i < 100; i++) pfs0[dataStart + i] = (byte)i;

        // Act
        var parsed = Pfs0File.Parse(pfs0);

        // Assert
        Assert.Equal(2, parsed.Entries.Count);
        Assert.Equal("file1.txt", parsed.Entries[0].Name);
        Assert.Equal(dataStart, parsed.Entries[0].Offset);
        Assert.Equal(50, parsed.Entries[0].Size);
        Assert.Equal("file2.bin", parsed.Entries[1].Name);
        Assert.Equal(dataStart + 50, parsed.Entries[1].Offset);
        Assert.Equal(50, parsed.Entries[1].Size);

        // Read entry data
        byte[] data1 = parsed.ReadEntry(parsed.Entries[0], pfs0);
        Assert.Equal(50, data1.Length);
        for (int i = 0; i < 50; i++) Assert.Equal((byte)i, data1[i]);
    }

    [Fact]
    public void Parse_InvalidMagic_Throws()
    {
        // Arrange
        byte[] bad = new byte[16];
        bad[0] = (byte)'X'; bad[1] = (byte)'X'; bad[2] = (byte)'X'; bad[3] = (byte)'X';

        // Act & Assert
        Assert.Throws<InvalidDataException>(() => Pfs0File.Parse(bad));
    }

    [Fact]
    public void Parse_TooSmall_Throws()
    {
        // Arrange
        byte[] tooSmall = new byte[8];

        // Act & Assert
        Assert.Throws<InvalidDataException>(() => Pfs0File.Parse(tooSmall));
    }
}

public class CnmtTests
{
    [Fact]
    public void Cnmt_Parse_ValidRecord_PopulatesTitleAndContents()
    {
        // Arrange: a CNMT record with one metadata block and three content records
        const int TableOffset = 0x20;
        const int ContentCount = 3;
        byte[] cnmt = new byte[0x20 + TableOffset + ContentCount * 0x38];

        BitConverter.TryWriteBytes(cnmt.AsSpan(0), 0x0100ABCD00000002UL);
        BitConverter.TryWriteBytes(cnmt.AsSpan(8), 0x00010000);
        cnmt[12] = 0x80;                                       // regular application
        BitConverter.TryWriteBytes(cnmt.AsSpan(14), (ushort)TableOffset);
        BitConverter.TryWriteBytes(cnmt.AsSpan(16), (ushort)ContentCount);
        BitConverter.TryWriteBytes(cnmt.AsSpan(18), (ushort)1); // metadata count

        for (int i = 0; i < ContentCount; i++)
        {
            int offset = 0x20 + TableOffset + i * 0x38;
            for (int b = 0; b < 32; b++) cnmt[offset + b] = (byte)(b + 1);
            for (int b = 0; b < 16; b++) cnmt[offset + 32 + b] = (byte)(0x11 + b);
            BitConverter.TryWriteBytes(cnmt.AsSpan(offset + 48), 0x1000u);
            BitConverter.TryWriteBytes(cnmt.AsSpan(offset + 52), (ushort)0x0002);
            cnmt[offset + 54] = 0x02;                           // DATA
        }

        // Act
        CnmtContent parsed = CnmtContent.Parse(cnmt);

        // Assert
        Assert.Equal(0x0100ABCD00000002UL, parsed.TitleId);
        Assert.Equal(0x00010000, parsed.TitleVersion);
        Assert.Equal(CnmtContent.TitleKind.Application, parsed.TitleType);
        Assert.Equal(3, parsed.Contents.Count);

        CnmtContent.Content content = parsed.Contents[0];
        Assert.Equal(CnmtContent.ContentType.Data, content.Type);
        Assert.Equal(0x1000 + (0x0002 << 16), content.Size);
        Assert.Equal("1112131415161718191a1b1c1d1e1f20", content.NcaIdHex);
    }

    [Fact]
    public void Cnmt_Parse_TruncatedRecord_Throws()
    {
        byte[] cnmt = new byte[0x20];
        BitConverter.TryWriteBytes(cnmt.AsSpan(16), (ushort)2);

        Assert.Throws<InvalidDataException>(() => CnmtContent.Parse(cnmt));
    }

    [Fact]
    public void Cnmt_ToTitle_NamesTheControlNca()
    {
        byte[] cnmt = new byte[0x20 + 0x38];
        BitConverter.TryWriteBytes(cnmt.AsSpan(0), 0x0100FF0000000001UL);
        cnmt[12] = 0x80;
        BitConverter.TryWriteBytes(cnmt.AsSpan(14), (ushort)0);
        BitConverter.TryWriteBytes(cnmt.AsSpan(16), (ushort)1);
        for (int b = 0; b < 16; b++) cnmt[0x20 + 32 + b] = (byte)(0xa0 + b);
        cnmt[0x20 + 54] = (byte)CnmtContent.ContentType.Control;

        TitleEntry title = CnmtContent.Parse(cnmt).ToTitle();

        Assert.Equal("0100FF0000000001", title.Metadata.TitleId);
        Assert.Equal("Application", title.Metadata.Type);
        Assert.Equal("a0a1a2a3a4a5a6a7a8a9aaabacadaeaf.nca", title.ControlNcaName);
    }
}

public class NacpTests
{
    private static byte[] BuildNacp(string title, string author, string version, string productCode)
    {
        byte[] data = new byte[Nacp.DisplayDataOffset + Nacp.DisplayDataSize];
        Encoding.UTF8.GetBytes(title).CopyTo(data, 0);
        Encoding.UTF8.GetBytes(author).CopyTo(data, 0x200);
        Encoding.UTF8.GetBytes(version).CopyTo(data, Nacp.DisplayDataOffset + 0x60);
        Encoding.UTF8.GetBytes(productCode).CopyTo(data, Nacp.DisplayDataOffset + 0xA8);
        return data;
    }

    [Fact]
    public void Nacp_Parse_ValidNacp_PopulatesFields()
    {
        // Arrange
        byte[] data = BuildNacp("Test Game", "Test Author", "1.0.0", "ABC123");

        // Act
        Nacp nacp = Nacp.Parse(data);

        // Assert
        Assert.Equal("1.0.0", nacp.Version);
        Assert.Equal("ABC123", nacp.ProductCode);
        Assert.Equal(Nacp.LanguageCount, nacp.Languages.Count);
        Assert.True(nacp.Languages[0].IsPresent);
        Assert.Equal("Test Game", nacp.Languages[0].Title);
        Assert.Equal("Test Author", nacp.Languages[0].Author);
        Assert.False(nacp.Languages[1].IsPresent);
        Assert.Equal("", nacp.Languages[1].Title);
    }

    [Fact]
    public void Nacp_Parse_TruncatedData_Throws()
    {
        Assert.Throws<InvalidDataException>(() => Nacp.Parse(new byte[16]));
    }
}
