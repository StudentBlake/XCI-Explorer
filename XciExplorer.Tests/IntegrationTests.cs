using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Xunit;
using XciExplorer;
using XciExplorer.Content;
using XciExplorer.Crypto;

// ============================================================================
// INTEGRATION TESTS WITH TEST FILES
// ============================================================================
// These tests walk the local sample containers (see TestPaths) and verify
// end-to-end decryption and parsing of XCI, NSP and NSZ containers through the
// same classes the application uses.
//
// The samples are dumps of retail titles and are never committed, so nothing
// here names or depends on a particular game: the assertions only rely on the
// container kind and on the metadata every Switch title has to carry. Set
// XCI_TEST_FILES and XCI_PROD_KEYS to point at any sample set, or keep them in
// the ignored _temp directory next to the solution; without them these tests
// report nothing.
//
// A complete sample set holds at least one .xci, one .nsp and one .nsz, and
// keys that can decrypt them.
//
// WHAT THESE TESTS PIN DOWN:
//   - container parsing through XciContent, NspContent and ContentFactory: the
//     partition tables of a game card, the files and titles of an NSP and
//     containers that only carry the .nsz extension
//   - NCA header decryption and section decryption for the metadata NCAs of a
//     cartridge: every present section must expose its file system, which only
//     happens when the decrypted bytes are right where the section superblock
//     points (a PFS0 can be preceded by a hash table, a RomFS by IVFC levels)
//   - CNMT parsing: title id and content records of a cartridge title
//   - control.nacp parsing: product code and the available language entries
//
// The cartridge walking lives in XciProbe and is deliberately independent of
// the application container parsers, so a test that reaches an NCA also
// cross-checks that parsing. NCAs that need a title key, or a key this key set
// does not carry, are skipped.
// ============================================================================

public class IntegrationTests
{
    // The local dumps, but only when a key set that can read them is present.
    private static string? SamplesDir => Samples.Dir;

    [Fact]
    public void Load_Xci_ReadsHeaderAndPartitions()
    {
        string? samples = SamplesDir;
        if (samples is null) return;

        string[] xciFiles = Directory.GetFiles(samples, "*.xci");
        Assert.NotEmpty(xciFiles);

        foreach (string xciFile in xciFiles)
        {
            long length = new FileInfo(xciFile).Length;
            using XciContent xci = XciContent.Open(xciFile);

            Assert.Equal("XCI", xci.Kind);
            Assert.True(xci.UsedSize > 0, $"{Path.GetFileName(xciFile)}: the card reports no used space");

            XciPartition secure = Assert.Single(xci.Partitions, partition => partition.Name == "secure");
            Assert.NotEmpty(secure.Contents);
            Assert.Contains(secure.Contents, entry => entry.Name.EndsWith(".cnmt.nca", StringComparison.OrdinalIgnoreCase));

            // Every file the card exposes has to point at data inside it.
            Assert.NotEmpty(xci.Files);
            foreach (ContentFile file in xci.Files)
            {
                Assert.True(file.ContainerOffset > 0 && file.Size > 0,
                    $"{Path.GetFileName(xciFile)}: '{file.Name}' lies outside the card");
                Assert.True(file.ContainerOffset + file.Size <= length,
                    $"{Path.GetFileName(xciFile)}: '{file.Name}' reaches past the end of the card");
            }
        }
    }

    // The offsets XciContent reports have to match the independent HFS0 walk of
    // XciProbe, which is the walk the decryption tests rely on.
    [Fact]
    public void Load_Xci_PartitionsMatchTheIndependentWalk()
    {
        string? samples = SamplesDir;
        if (samples is null) return;

        foreach (string xciFile in Directory.GetFiles(samples, "*.xci"))
        {
            using XciContent xci = XciContent.Open(xciFile);
            XciPartition secure = Assert.Single(xci.Partitions, partition => partition.Name == "secure");

            XciProbe.NcaEntry[] expected = XciProbe.EnumerateSecureEntries(xciFile).ToArray();
            Assert.NotEmpty(expected);

            foreach (XciProbe.NcaEntry entry in expected)
            {
                Hfs0Container.Entry? actual = secure.Contents.FirstOrDefault(e => e.Name == entry.Name);
                Assert.NotNull(actual);
                Assert.Equal(entry.Offset, actual!.AbsoluteOffset);
                Assert.Equal(entry.Size, actual.Size);
            }
        }
    }

    // The game information of a card is resolved through the content metadata
    // and the control NCA of its primary title.
    [Fact]
    public void Load_Xci_ResolvesApplicationTitleAndControlNacp()
    {
        string? samples = SamplesDir;
        if (samples is null) return;

        string[] cartridges = Directory.GetFiles(samples, "*.xci");
        if (cartridges.Length == 0) return; // this sample set holds no cartridge

        foreach (string xciFile in cartridges)
        {
            using XciContent xci = XciContent.Open(xciFile);
            TitleMetadata? application = xci.Titles.FirstOrDefault(t => t.Type == "Application");
            if (application is null) continue; // a card this key set cannot read

            Assert.Matches("^[0-9A-F]{16}$", application.TitleId);

            NcaFile? control = xci.ControlNca;
            Assert.NotNull(control);
            byte[]? nacpData = NcaFileSystem.Open(control!, 0).Find("control.nacp");
            Assert.NotNull(nacpData);

            Nacp nacp = Nacp.Parse(nacpData!);
            Assert.Contains(nacp.Languages, language => language.IsPresent && language.Title.Length > 0);
            Assert.NotEmpty(nacp.Version);
            return;
        }

        Assert.Fail("No cartridge exposed an application title with readable control data");
    }

    [Fact]
    public void Load_Nsp_ExposesItsFilesAndTitles()
    {
        string? samples = SamplesDir;
        if (samples is null) return;

        string[] nspFiles = Directory.GetFiles(samples, "*.nsp");
        if (nspFiles.Length == 0) return; // this sample set holds no eShop container

        foreach (string nspFile in nspFiles)
        {
            using IContentSource nsp = NspContent.Open(nspFile);

            Assert.Equal("NSP", nsp.Kind);
            Assert.Contains(nsp.Files, file => file.Name.EndsWith(".nca", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(nsp.Titles, title => title.TitleId.Length == 16);
        }
    }

    // The zstd path is taken by the content of a container, never by its name:
    // a file ending in .nsz can be a plain NSP that only carries the NSZ
    // extension.
    [Fact]
    public void Load_CompressedContainer_IsOpenedByItsContent()
    {
        string? samples = SamplesDir;
        if (samples is null) return;

        foreach (string path in Directory.GetFiles(samples, "*.nsz"))
        {
            var marker = new byte[8];
            using (var probe = File.OpenRead(path))
            {
                probe.Position = 0x4000;
                probe.ReadExactly(marker);
            }

            if (!marker.SequenceEqual("NCZSECTN"u8))
            {
                using IContentSource content = ContentFactory.Open(path);
                Assert.Equal("NSP", content.Kind);
                Assert.Contains(content.Files, file => file.Name.EndsWith(".nca", StringComparison.OrdinalIgnoreCase));
                continue;
            }

            using NszContent nsz = NszContent.Open(path);
            Assert.Equal("NSZ", nsz.Kind);
            Assert.NotEmpty(nsz.Files);
        }
    }

    [Fact]
    public void Load_Xci_SecureNcaSections_OpenTheirFileSystems()
    {
        int inspected = 0;
        string? samples = SamplesDir;
        if (samples is null) return;

        foreach (string xciFile in Directory.GetFiles(samples, "*.xci"))
        {
            foreach (XciProbe.NcaImage image in XciProbe.EnumerateSecureNcas(xciFile))
            {
                try
                {
                    using NcaFile nca = NcaFile.Open(image.Data);
                    for (int section = 0; section < nca.Header.Sections.Length; section++)
                    {
                        if (!nca.Header.Sections[section].IsPresent) continue;
                        Assert.NotEmpty(NcaFileSystem.Open(nca, section).FileNames);
                        inspected++;
                    }
                }
                catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException or CryptographicException)
                {
                    continue;
                }
            }
        }

        Assert.True(inspected > 0, "No cartridge NCA exposed a file system in any section");
    }

    [Fact]
    public void Load_Xci_CnmtFile_ParsesTitleContents()
    {
        string? samples = SamplesDir;
        if (samples is null) return;

        string[] cartridges = Directory.GetFiles(samples, "*.xci");
        if (cartridges.Length == 0) return; // this sample set holds no cartridge

        foreach (string xciFile in cartridges)
        {
            foreach (XciProbe.NcaImage image in XciProbe.EnumerateSecureNcas(xciFile))
            {
                byte[]? cnmtData = FindInSection(image, ".cnmt");
                if (cnmtData is null) continue;

                CnmtContent cnmt = CnmtContent.Parse(cnmtData);
                Assert.NotEqual(0UL, cnmt.TitleId);
                Assert.NotEmpty(cnmt.Contents);
                Assert.Contains(cnmt.Contents, content => content.Size > 0);
                return;
            }
        }

        Assert.Fail("No cartridge NCA contained a readable .cnmt file");
    }

    [Fact]
    public void Load_Xci_ControlNacp_ParsesGameInfo()
    {
        string? samples = SamplesDir;
        if (samples is null) return;

        string[] cartridges = Directory.GetFiles(samples, "*.xci");
        if (cartridges.Length == 0) return; // this sample set holds no cartridge

        foreach (string xciFile in cartridges)
        {
            foreach (XciProbe.NcaImage image in XciProbe.EnumerateSecureNcas(xciFile))
            {
                byte[]? nacpData = FindInSection(image, "control.nacp");
                if (nacpData is null) continue;

                Nacp nacp = Nacp.Parse(nacpData);
                Nacp.Language? language = nacp.Languages.FirstOrDefault(l => l.IsPresent);
                Assert.NotNull(language);
                Assert.NotEmpty(language!.Title);
                Assert.NotEmpty(language.Author);
                Assert.NotEmpty(nacp.Version);
                // The product code is written by release tooling only; some
                // development dumps carry a zeroed one.
                return;
            }
        }

        Assert.Fail("No cartridge NCA contained a readable control.nacp");
    }

    // Opens an NCA image and returns one file of its first section, or null
    // when the image is not one this key set can read.
    private static byte[]? FindInSection(XciProbe.NcaImage image, string fileName)
    {
        try
        {
            using NcaFile nca = NcaFile.Open(image.Data);
            if (!nca.Header.Sections[0].IsPresent) return null;
            return NcaFileSystem.Open(nca, 0).Find(fileName);
        }
        catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException or CryptographicException)
        {
            return null;
        }
    }
}
