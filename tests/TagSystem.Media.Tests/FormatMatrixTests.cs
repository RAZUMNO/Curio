using TagSystem.Media.Imaging;

namespace TagSystem.Media.Tests;

public class FormatMatrixTests(ITestOutputHelper output)
{
    private static readonly string[] Required = ["sample.jpg", "sample.png", "sample.gif", "sample.webp", "sample.tif"];

    [Fact]
    public void Required_formats_decode_and_the_rest_is_reported()
    {
        var dir = Path.Combine(AppContext.BaseDirectory, "fixtures", "formats");
        var results = SelfTest.Formats(dir);
        foreach (var r in results)
        {
            output.WriteLine(r.ToLine());
        }

        Assert.Equal(9, results.Count);
        foreach (var name in Required)
        {
            Assert.True(results.Single(r => r.File == name).Decodes, name);
        }
    }

    [Fact]
    public void Result_line_format()
    {
        Assert.Equal("a.png: ok pngload", new FormatResult("a.png", true, "pngload", null).ToLine());
        Assert.Equal("a.bmp: unsupported nope", new FormatResult("a.bmp", false, null, "nope").ToLine());
    }
}
