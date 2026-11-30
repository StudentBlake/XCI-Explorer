using Xunit;
using static XciExplorer.XciExplorer;

// The rename action turns container metadata into the file name layout most
// Switch tools expect: "Name [title id][display version].ext". The name comes
// from the game itself, so characters a Windows file name cannot hold have to
// go, and a container without a usable name still has to end up with a file
// name.
public class MetadataNameTests
{
    [Theory]
    [InlineData("Great Game", "01009BB00AD62800", 65536, ".xci", "Great Game [01009BB00AD62800][v65536].xci")]
    [InlineData("Patch Set", "0100000000000800", 131072, ".nsp", "Patch Set [0100000000000800][v131072].nsp")]
    [InlineData("DLC", "0100FF0000000001", 1, ".nsz", "DLC [0100FF0000000001][v1].nsz")]
    public void BuildsTheConventionalName(string title, string titleId, int version, string extension, string expected)
    {
        Assert.Equal(expected, BuildMetadataFileName(title, titleId, version, extension));
    }

    [Fact]
    public void ReplacesCharactersAFileNameCannotHold()
    {
        Assert.Equal("What_ A Name_Here [01009BB00AD62800][v0].xci",
            BuildMetadataFileName("What? A Name/Here", "01009BB00AD62800", 0, ".xci"));
    }

    [Fact]
    public void FallsBackToTheTitleIdWithoutAName()
    {
        Assert.Equal("01009BB00AD62800 [01009BB00AD62800][v0].nsz",
            BuildMetadataFileName("   ", "01009BB00AD62800", 0, ".nsz"));
    }
}
