using TagSystem.Core.Files;

namespace TagSystem.Core.Tests;

public class WindowsPathRulesTests
{
    [Theory]
    [InlineData("CON", false)]
    [InlineData("con.txt", false)]
    [InlineData("COM1.png", false)]
    [InlineData("LPT9", false)]
    [InlineData("a.", false)]
    [InlineData("a ", false)]
    [InlineData("a:b", false)]
    [InlineData("a\u0001b", false)]
    [InlineData("a|b", false)]
    [InlineData("", false)]
    [InlineData("COM\u00B9.png", false)]
    [InlineData("lpt\u00B3", false)]
    [InlineData("COM0", false)]
    [InlineData("nul.tar.gz", false)]
    [InlineData("CON .txt", false)]
    [InlineData("conin$", false)]
    [InlineData("CONOUT$.log", false)]
    [InlineData("a<b", false)]
    [InlineData("a>b", false)]
    [InlineData("a\"b", false)]
    [InlineData("a/b", false)]
    [InlineData("a\\b", false)]
    [InlineData("a?b", false)]
    [InlineData("a*b", false)]
    [InlineData("console.png", true)]
    [InlineData("ok name.jpg", true)]
    public void File_name_validity(string name, bool valid) => Assert.Equal(valid, WindowsPathRules.IsValidFileName(name));

    [Fact]
    public void File_name_length_limit_is_255()
    {
        Assert.True(WindowsPathRules.IsValidFileName(new string('a', 255)));
        Assert.False(WindowsPathRules.IsValidFileName(new string('a', 256)));
    }

    [Fact]
    public void Display_sanitizing_strips_bidi_and_controls()
    {
        Assert.Equal("photogpj.exe", WindowsPathRules.SanitizeForDisplay("photo\u202Egpj.exe"));
        Assert.Equal("ab", WindowsPathRules.SanitizeForDisplay("a\u0007\u2066b\u2069"));
        Assert.Equal("ab", WindowsPathRules.SanitizeForDisplay("a\u200E\u200F\u0085b"));
    }
}
