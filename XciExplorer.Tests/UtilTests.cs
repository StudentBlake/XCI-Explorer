using Xunit;

// The master key table tells the user which prod.keys entry a container needs,
// so the entry name has to stay in step with the key generation stored in an
// NCA header (generation - 1) and the version ranges have to match what
// switchbrew documents. A wrong row sends someone looking for the wrong key.
public class UtilTests
{
    [Theory]
    [InlineData(1, "master_key_00 (1.0.0-2.3.0)")]
    [InlineData(3, "master_key_02 (3.0.1-3.0.2)")]
    [InlineData(8, "master_key_07 (7.0.0-8.0.1)")]
    [InlineData(9, "master_key_08 (8.1.0-8.1.1)")]
    [InlineData(11, "master_key_0A (9.1.0-12.0.3)")]
    [InlineData(12, "master_key_0B (12.1.0)")]
    [InlineData(15, "master_key_0E (15.0.0)")]
    [InlineData(20, "master_key_13 (20.0.0-20.5.0)")]
    [InlineData(23, "master_key_16 (23.0.0-23.5.0)")]
    public void NamesTheKeyAndItsVersions(byte generation, string expected)
    {
        Assert.Equal(expected, XciExplorer.Util.GetMkey(generation));
    }

    [Theory]
    [InlineData((byte)1)]
    [InlineData((byte)13)]
    [InlineData((byte)23)]
    [InlineData((byte)24)]
    [InlineData((byte)40)]
    public void EntryNameIsAlwaysOneBelowTheGeneration(byte generation)
    {
        string expected = $"master_key_{generation - 1:X2} ";
        Assert.StartsWith(expected, XciExplorer.Util.GetMkey(generation));
    }

    [Fact]
    public void NamesGenerationsThisBuildDoesNotKnow()
    {
        Assert.Equal("master_key_1F (newer than this build knows)", XciExplorer.Util.GetMkey(32));
    }

    [Fact]
    public void SaysSoWhenThereIsNoKeyGeneration()
    {
        Assert.Equal("no key generation (content from before 1.0.0)", XciExplorer.Util.GetMkey(0));
    }
}
