using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Xunit;
using XciExplorer.Crypto;

// ============================================================================
// NCA DECRYPTION TESTS
// ============================================================================
// These tests open real NCA images out of the local sample cartridges with the
// key set resolved by TestPaths.
//
// A decrypted section is only usable once the file system image inside it is
// found: a PFS0 section starts with a hash table and a RomFS section with the
// upper IVFC levels, so the bytes at the section offset are never the image
// itself. The tests therefore assert on the image located through the section
// superblock, which is what the application reads.
//
// NCAs that need a title key, or a master key this key set does not carry, are
// skipped; the assertions only require that at least one image was readable.
// ============================================================================

public class NcaTests
{
    // The local dumps, but only when a key set that can read them is present.
    private static string? SamplesDir => Samples.Dir;

    [Fact]
    public void NcaFile_DecryptSection_LocatesFileSystemOfSectionZero()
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
                    NcaHeader.SectionEntry section = nca.Header.Sections[0];
                    if (!section.IsPresent) continue;

                    byte[] decrypted = nca.DecryptSection(0);
                    Assert.Equal(section.SizeBytes, decrypted.LongLength);

                    var (data, offset, length) = nca.GetSectionFileSystem(0);
                    Assert.Equal(decrypted.LongLength, data.LongLength);
                    Assert.InRange(offset, 0, data.LongLength - 1);
                    Assert.InRange(length, 1, data.LongLength - offset);
                    inspected++;
                }
                catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException or CryptographicException)
                {
                    continue;
                }
            }
        }

        Assert.True(inspected > 0, "No cartridge NCA section could be decrypted and located");
    }
}
