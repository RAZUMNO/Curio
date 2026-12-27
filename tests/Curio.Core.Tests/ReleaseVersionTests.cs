using Curio.Core.Updates;

namespace Curio.Core.Tests;

public class ReleaseVersionTests
{
    [Theory]
    [InlineData("0.1.0", true)]
    [InlineData("10.20.30", true)]
    [InlineData("65535.0.65535", true)]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("1.2", false)]
    [InlineData("1.2.3.4", false)]
    [InlineData("1..3", false)]
    [InlineData("v1.2.3", false)]
    [InlineData("1.2.3-beta", false)]
    [InlineData("01.2.3", false)]
    [InlineData("1.2.00", false)]
    [InlineData("1.2.70000", false)]
    [InlineData("1.2.+3", false)]
    [InlineData(" 1.2.3", false)]
    [InlineData("1.2.3\n", false)]
    [InlineData("1.2.3\0", false)]                  // .NET's own number parsing lets a trailing null through
    [InlineData("\u0661.2.3", false)]               // an Arabic digit
    public void Only_plain_versions_are_read(string? text, bool good) =>
        Assert.Equal(good, ReleaseVersion.Parse(text) is not null);

    [Fact]
    public void A_version_is_written_as_it_is_read()
    {
        var version = ReleaseVersion.Parse("10.0.65535")!;

        Assert.Equal(new Version(10, 0, 65535), version);
        Assert.Equal("10.0.65535", ReleaseVersion.Text(version));
    }
}
