using OpenEDMW.Launcher.Core;

namespace OpenEDMW.Launcher.Tests;

public class SemanticVersionTests
{
    [Theory]
    [InlineData("v1.2.3", 1, 2, 3, "")]
    [InlineData("1.2.3", 1, 2, 3, "")]
    [InlineData("V2.0", 2, 0, 0, "")]
    [InlineData("3", 3, 0, 0, "")]
    [InlineData("1.0.0-beta.2", 1, 0, 0, "beta.2")]
    [InlineData("1.0.0-rc.1+build.5", 1, 0, 0, "rc.1")]
    [InlineData(" v0.1.0+abc123 ", 0, 1, 0, "")]
    public void Parses(string text, int major, int minor, int patch, string preRelease)
    {
        Assert.True(SemanticVersion.TryParse(text, out SemanticVersion version));
        Assert.Equal(new SemanticVersion(major, minor, patch, preRelease), version);
        Assert.Equal(preRelease, version.PreRelease);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("latest")]
    [InlineData("1.2.3.4")]
    [InlineData("1..2")]
    [InlineData("1.2.x")]
    [InlineData("1.2.3-")]
    [InlineData("-1.0.0")]
    [InlineData("nightly-2026")]
    public void RejectsInvalid(string? text) => Assert.False(SemanticVersion.TryParse(text, out _));

    [Fact]
    public void OrdersLikeSemVer()
    {
        string[] ordered =
        [
            "0.9.9", "1.0.0-alpha", "1.0.0-alpha.1", "1.0.0-alpha.beta", "1.0.0-beta", "1.0.0-beta.2",
            "1.0.0-beta.11", "1.0.0-rc.1", "1.0.0", "1.0.1", "1.2.0", "1.10.0", "2.0.0",
        ];

        for (int i = 0; i < ordered.Length - 1; i++)
        {
            SemanticVersion low = SemanticVersion.Parse(ordered[i]);
            SemanticVersion high = SemanticVersion.Parse(ordered[i + 1]);
            Assert.True(low < high, $"{low} should sort below {high}");
            Assert.True(high > low);
        }
    }

    [Fact]
    public void BuildMetadataDoesNotAffectEquality() =>
        Assert.Equal(SemanticVersion.Parse("1.2.3+a"), SemanticVersion.Parse("v1.2.3+b"));
}
