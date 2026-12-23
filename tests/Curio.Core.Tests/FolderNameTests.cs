using Curio.Core.Folders;

namespace Curio.Core.Tests;

public class FolderNameTests
{
    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\u202E\u0001")]
    [InlineData("a/b")]
    [InlineData("/")]
    public void Clean_refuses(string typed) => Assert.Null(FolderName.Clean(typed));

    [Fact]
    public void Clean_refuses_more_than_200_units()
    {
        Assert.Equal(new string('a', 200), FolderName.Clean(new string('a', 200)));
        Assert.Null(FolderName.Clean(new string('a', 201)));
    }

    [Theory]
    [InlineData("  Fate  ", "Fate")]
    [InlineData("ex\u202Ee\r\n", "exe")]
    [InlineData("a\\b: \"c\" (d)", "a\\b: \"c\" (d)")]
    public void Clean_keeps_the_name_as_typed(string typed, string expected) => Assert.Equal(expected, FolderName.Clean(typed));

    [Fact]
    public void FromDisk_never_fails()
    {
        Assert.Equal("Fate", FolderName.FromDisk(" Fate "));
        Assert.Equal("a_b", FolderName.FromDisk("a/b"));
        Assert.Equal(FolderName.Fallback, FolderName.FromDisk(""));
        Assert.Equal(FolderName.Fallback, FolderName.FromDisk("  "));
        Assert.Equal(FolderName.Fallback, FolderName.FromDisk("\u202E\u200F\u2066"));
        Assert.Equal(new string('a', 200), FolderName.FromDisk(new string('a', 300)));
        // The pair would straddle the cut: it goes as a whole.
        Assert.Equal(new string('a', 199), FolderName.FromDisk(new string('a', 199) + "😀tail"));
        Assert.Equal(new string('a', 198) + "😀", FolderName.FromDisk(new string('a', 198) + "😀tail"));
        // A blank left at the end by the cut goes too.
        Assert.Equal(new string('a', 199), FolderName.FromDisk(new string('a', 199) + " b"));
        Assert.Equal("x\uFFFD", FolderName.FromDisk("x\uDC00"));
    }

    [Theory]
    [InlineData("Fate")]
    [InlineData("FATE")]
    [InlineData("\uFF26\uFF41\uFF54\uFF45")]
    [InlineData("  fate ")]
    public void Key_ignores_case_and_width(string name) => Assert.Equal("fate", FolderName.Key(name));

    [Fact]
    public void Key_never_throws_on_broken_text()
    {
        // Not theory data: an attribute cannot hold half a pair.
        Assert.Equal("a\uFFFDb", FolderName.Clean("a\uD800b"));
        Assert.Equal("a\uFFFD", FolderName.Key("A\uD800"));
        Assert.Equal("\uFFFD", FolderName.Key("\uFFFE"));
    }

    [Fact]
    public void A_full_width_slash_stays_one_name()
    {
        Assert.Equal("a\uFF0Fb", FolderName.FromDisk("a\uFF0Fb"));
        Assert.Equal("a/b", FolderName.Key("a\uFF0Fb"));
    }

    [Theory]
    [InlineData("\u200B")]
    [InlineData("\u2060\uFEFF")]
    [InlineData("\u3164 \u115F")]
    [InlineData("\u200D\u200C")]
    [InlineData("\uFE0F\u2800\u034F")]
    public void A_name_with_nothing_to_see_is_no_name(string name)
    {
        Assert.Null(FolderName.Clean(name));
        Assert.Equal(FolderName.Fallback, FolderName.FromDisk(name));
    }

    [Theory]
    [InlineData("Fa\u200Bte")]
    [InlineData("\uFEFFFate\u2060")]
    [InlineData("Fate\u200C\u200D")]
    public void Key_ignores_zero_width_characters(string name) => Assert.Equal("fate", FolderName.Key(name));

    [Theory]
    [InlineData("\U0001F468\u200D\U0001F469")]
    [InlineData("\U0001F3F3\uFE0F\u200D\U0001F308")]
    [InlineData("\U0001F469\U0001F3FD\u200D\U0001F4BB")]
    public void Key_keeps_the_joiner_of_an_emoji_sequence(string name)
    {
        Assert.Contains('\u200D', FolderName.Key(name));
        Assert.Equal(name, FolderName.Clean(name));
    }
}
