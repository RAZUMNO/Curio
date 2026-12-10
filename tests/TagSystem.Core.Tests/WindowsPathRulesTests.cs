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
    [InlineData("console.png", true)]
    [InlineData("ok name.jpg", true)]
    public void File_name_validity(string name, bool valid) => Assert.Equal(valid, WindowsPathRules.IsValidFileName(name));

    [Fact]
    public void Display_sanitizing_strips_bidi_and_controls()
    {
        Assert.Equal("photogpj.exe", WindowsPathRules.SanitizeForDisplay("photo‮gpj.exe"));
        Assert.Equal("ab", WindowsPathRules.SanitizeForDisplay("a\u0007⁦b⁩"));
        Assert.Equal("ab", WindowsPathRules.SanitizeForDisplay("a‎‏\u0085b"));
    }
}
