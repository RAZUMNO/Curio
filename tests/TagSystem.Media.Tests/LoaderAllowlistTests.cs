using NetVips;
using TagSystem.Media.Imaging;

namespace TagSystem.Media.Tests;

public sealed class LoaderAllowlistTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("ts-allow-").FullName;
    private const string Svg = "<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"8\" height=\"8\"><rect width=\"8\" height=\"8\" fill=\"red\"/></svg>";

    public LoaderAllowlistTests() => VipsSetup.EnsureInitialized();

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Theory]
    [InlineData("a.csv", "1,2\n3,4\n")]
    [InlineData("a.svg", Svg)]
    public void Blocked_readers_refuse_files(string name, string content)
    {
        var path = Path.Combine(_dir, name);
        File.WriteAllText(path, content);
        Assert.Throws<VipsException>(() => { using var _ = Image.NewFromFile(path); });
    }

    [Fact]
    public void Vips_native_format_is_refused()
    {
        var path = Path.Combine(_dir, "a.vips");
        File.WriteAllBytes(path, [0x08, 0xF2, 0xA6, 0xB6, 0, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0]);
        Assert.Throws<VipsException>(() => { using var _ = Image.NewFromFile(path); });
    }

    [Fact]
    public void Svg_from_memory_is_allowed()
    {
        using var img = Image.NewFromBuffer(System.Text.Encoding.UTF8.GetBytes(Svg));
        Assert.Equal(8, img.Width);
    }

    [Theory]
    [InlineData("jpg", "jpegload", true)]
    [InlineData("heic", "heifload", true)]
    [InlineData("png", "tiffload", false)]
    [InlineData("bmp", "magickload", false)]
    public void Loader_must_match_the_sniffed_type(string ext, string loader, bool expected)
        => Assert.Equal(expected, VipsSetup.LoaderMatches(ext, loader));
}
