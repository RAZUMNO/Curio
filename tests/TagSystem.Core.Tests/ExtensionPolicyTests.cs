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
    [InlineData(null, "a.exe.", "bin")]
    [InlineData(null, "a.exe ", "bin")]
    [InlineData(null, "a.exe::$DATA", "bin")]
    [InlineData(null, "a.\uFF45\uFF58\uFF45", "bin")]
    [InlineData(null, "a.\u212Ash", "bin")]
    [InlineData("exe", "a.png", "bin")]
    [InlineData("JPG", "a.bin", "jpg")]
    [InlineData("../x", "a.png", "bin")]
    [InlineData("", "a.png", "png")]
    [InlineData(null, "a.msu", "bin")]
    [InlineData(null, "a.appx", "bin")]
    [InlineData(null, "a.msixbundle", "bin")]
    [InlineData(null, "a.iso", "bin")]
    [InlineData(null, "a.vhdx", "bin")]
    [InlineData(null, "a.theme", "bin")]
    [InlineData(null, "a.cer", "bin")]
    [InlineData(null, "a.wsb", "bin")]
    [InlineData(null, "a.rdp", "bin")]
    [InlineData(null, "a.pyw", "bin")]
    public void Storage_extension(string? sniffed, string arrival, string expected)
        => Assert.Equal(expected, ExtensionPolicy.ForStorage(sniffed, arrival));

    [Theory]
    [InlineData("msu")]
    [InlineData("appx")]
    [InlineData("msixbundle")]
    [InlineData("iso")]
    [InlineData("vhdx")]
    [InlineData("theme")]
    [InlineData("cer")]
    [InlineData("wsb")]
    [InlineData("rdp")]
    [InlineData("pyw")]
    [InlineData("EXE")]
    [InlineData("settingcontent-ms")]
    [InlineData("searchconnector-ms")]
    [InlineData("appcontent-ms")]
    [InlineData("printerexport")]
    public void Dangerous_extensions(string ext) => Assert.True(ExtensionPolicy.IsDangerous(ext));

    [Theory]
    [InlineData("png")]
    [InlineData("txt")]
    [InlineData("bin")]
    public void Harmless_extensions(string ext) => Assert.False(ExtensionPolicy.IsDangerous(ext));
}
