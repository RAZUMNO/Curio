using Curio.Media.Imaging;

namespace Curio.Media.Tests;

public class SelfTestTests
{
    // The PNG is lossless, so a correct decode always gives these values (also pinned in .github/workflows/ci.yml).
    private const string ExpectedMedia =
        "pixel=f8ac24e2effb97abc010297b8678a3cf8e281925db39981278228e3a5b026e67 phash=70e0a3de8319bcb5 t256=4x3 blocked=ok";

    [Fact]
    public async Task Media_self_test_prints_pinned_values()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "fixtures", "aot-sample.png");
        var first = await SelfTest.MediaAsync(path, TestContext.Current.CancellationToken);
        var second = await SelfTest.MediaAsync(path, TestContext.Current.CancellationToken);
        Assert.Equal(ExpectedMedia, first);
        Assert.Equal(first, second);
    }

    [Fact]
    public async Task Media_self_test_fails_on_a_file_the_analyzer_cannot_read()
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, "not a picture");
            await Assert.ThrowsAsync<InvalidOperationException>(() => SelfTest.MediaAsync(path, TestContext.Current.CancellationToken));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Blocked_loaders_are_refused()
    {
        SelfTest.ConfirmBlockedLoaders();
        // The check itself must be able to fail: a readable picture is not "refused".
        var png = Path.Combine(AppContext.BaseDirectory, "fixtures", "aot-sample.png");
        var e = Assert.Throws<InvalidOperationException>(() => SelfTest.RequireRefused("the sample", () => NetVips.Image.NewFromFile(png)));
        Assert.Contains("the sample", e.Message);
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
