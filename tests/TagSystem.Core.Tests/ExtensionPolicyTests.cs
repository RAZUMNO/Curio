using TagSystem.Core.Library;

namespace TagSystem.Core.Tests;

public class ExtensionPolicyTests
{
    [Theory]
    [InlineData(null, "a.EXE", "bin")]
    [InlineData(null, "run.ps1", "bin")]
    [InlineData(null, "link.lnk", "bin")]
    [InlineData(null, "x.Tar_GZ!", "bin")]
    [InlineData(null, "noext", "bin")]
    [InlineData(null, "notes.TXT", "txt")]
    [InlineData(null, "toolong.abcdefghijk", "bin")]
    [InlineData("jpg", "a.jpeg", "jpg")]
    [InlineData("png", "evil.exe", "png")]
    public void Storage_extension(string? sniffed, string arrival, string expected)
        => Assert.Equal(expected, ExtensionPolicy.ForStorage(sniffed, arrival));
}
