using TagSystem.Core.Import;

namespace TagSystem.Core.Tests;

public class DecoderIdsTests
{
    [Fact]
    public void Parses_decoder_ids()
    {
        Assert.True(DecoderIds.TryParse("libvips/8.18.8/jpegload_source", out var engine, out var version, out var loader));
        Assert.Equal(("libvips", "8.18.8", "jpegload_source"), (engine, version, loader));
    }

    [Theory]
    [InlineData("")]
    [InlineData("libvips/8.18.8")]
    [InlineData("libvips//jpegload")]
    [InlineData("/8.18.8/jpegload")]
    [InlineData("libvips/8.18.8/")]
    [InlineData("libvips/8.18.8/jpegload/extra")]
    public void Rejects_malformed_decoder_ids(string id) => Assert.False(DecoderIds.TryParse(id, out _, out _, out _));

    [Theory]
    [InlineData("jpegload_source", true)]
    [InlineData("jpegload", true)]
    [InlineData("heifload", true)]
    [InlineData("jxlload_source", true)]
    [InlineData("webpload_file", true)]
    [InlineData("pngload_source", false)]
    [InlineData("gifload", false)]
    [InlineData("tiffload", false)]
    public void Knows_lossy_loaders(string loader, bool lossy) => Assert.Equal(lossy, DecoderIds.IsLossyLoader(loader));

    // The ffmpeg fallback's decoders (ffmpeg/<version>/<codec_name>, plan Task 5).
    [Theory]
    [InlineData("hevc", true)]
    [InlineData("libjxl", true)]
    [InlineData("jpegxl", true)]
    [InlineData("jpegxl_anim", true)]
    [InlineData("av1", true)]
    [InlineData("libdav1d", true)]
    [InlineData("bmp", false)]
    [InlineData("hevc_extra", false)]
    public void Knows_lossy_ffmpeg_decoders(string codec, bool lossy) => Assert.Equal(lossy, DecoderIds.IsLossyLoader(codec));
}
