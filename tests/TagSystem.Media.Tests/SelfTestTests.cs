using TagSystem.Media.Imaging;

namespace TagSystem.Media.Tests;

public class SelfTestTests
{
    [Fact]
    public void Self_test_hashes_the_sample_png_deterministically()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "fixtures", "aot-sample.png");
        var first = SelfTest.Run(path);
        var second = SelfTest.Run(path);
        Assert.Matches("^[0-9a-f]{64}$", first);
        Assert.Equal(first, second);
    }

    [Fact]
    public void Libvips_version_is_reported()
    {
        VipsSetup.EnsureInitialized();
        Assert.StartsWith("8.", VipsSetup.LibvipsVersion);
    }
}
