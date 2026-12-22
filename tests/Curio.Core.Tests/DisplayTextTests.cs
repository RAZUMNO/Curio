using Curio.Core.Text;

namespace Curio.Core.Tests;

public class DisplayTextTests
{
    [Theory]
    // C0, DEL and C1: first, middle, last of each range.
    [InlineData(0x00)]
    [InlineData(0x0A)]
    [InlineData(0x1F)]
    [InlineData(0x7F)]
    [InlineData(0x80)]
    [InlineData(0x90)]
    [InlineData(0x9F)]
    // Bidi embeddings and overrides, isolates and marks.
    [InlineData(0x202A)]
    [InlineData(0x202C)]
    [InlineData(0x202E)]
    [InlineData(0x2066)]
    [InlineData(0x2067)]
    [InlineData(0x2069)]
    [InlineData(0x200E)]
    [InlineData(0x200F)]
    [InlineData(0x061C)]
    // Line and paragraph separators would break the layout.
    [InlineData(0x2028)]
    [InlineData(0x2029)]
    public void Strips_control_and_direction_characters(int code) =>
        Assert.Equal("ab.png", DisplayText.SanitizeName($"a{(char)code}b.png"));

    [Theory]
    [InlineData(0x20)]
    [InlineData(0xA0)]
    [InlineData(0x200D)]
    [InlineData(0x2010)]
    [InlineData(0x202F)]
    [InlineData(0x2065)]
    [InlineData(0x206A)]
    public void Keeps_the_neighbours_of_the_stripped_ranges(int code)
    {
        var name = $"a{(char)code}b";
        Assert.Equal(name, DisplayText.SanitizeName(name));
    }

    [Fact]
    public void Keeps_surrogate_pairs_and_other_scripts() =>
        Assert.Equal("猫 😀 קובץ.png", DisplayText.SanitizeName("猫 😀 \u200Fקובץ.png"));

    [Fact]
    public void Only_controls_becomes_empty() => Assert.Equal("", DisplayText.SanitizeName("\u202E\u0001\u2066\u200F"));

    [Theory]
    [InlineData(".hidden", ".hidden", "")]
    [InlineData("a.b.c", "a.b", "c")]
    [InlineData("noext", "noext", "")]
    [InlineData("trailing.", "trailing", "")]
    [InlineData("photo.JPG", "photo", "JPG")]
    [InlineData("", "", "")]
    public void Split_name_cases(string name, string stem, string extension) =>
        Assert.Equal((stem, extension), DisplayText.SplitName(name));
}
