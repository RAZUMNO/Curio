using TagSystem.Media.Imaging;

namespace TagSystem.Media.Tests;

public class SelfTestTests
{
    // The PNG is lossless, so a correct decode always gives this hash (also pinned in .github/workflows/ci.yml).
    private const string ExpectedHash = "ed63ac7bf7c5e79ebc1341931facb708d4f06db98e0cde30101c76d2dfefbd1e";

    [Fact]
    public void Self_test_hashes_the_sample_png_deterministically()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "fixtures", "aot-sample.png");
        var first = SelfTest.Run(path);
        var second = SelfTest.Run(path);
        Assert.Equal(ExpectedHash, first);
        Assert.Equal(first, second);
    }

    [Fact]
    public void Libvips_version_is_reported()
    {
        VipsSetup.EnsureInitialized();
        Assert.StartsWith("8.", VipsSetup.LibvipsVersion);
    }

    [Theory]
    [InlineData("unable to load from file /x\r\nVipsForeignLoad: bad\r\n\r\n", "unable to load from file /x | VipsForeignLoad: bad")]
    [InlineData("one\ntwo\n", "one | two")]
    [InlineData("single", "single")]
    public void Error_text_is_one_line_with_the_libvips_reason(string raw, string expected)
        => Assert.Equal(expected, SelfTest.OneLine(raw));

    [Fact]
    public void Unsupported_format_error_is_single_line_and_keeps_the_reason()
    {
        var dir = Path.Combine(AppContext.BaseDirectory, "fixtures", "formats");
        var bmp = SelfTest.Formats(dir).Single(r => r.File == "sample.bmp");
        Assert.False(bmp.Decodes);
        Assert.DoesNotContain('\r', bmp.Error!);
        Assert.DoesNotContain('\n', bmp.Error!);
        Assert.Contains(" | ", bmp.Error!);
    }
}
