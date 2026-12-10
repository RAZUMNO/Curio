using TagSystem.Core.Import;
using TagSystem.Media.Files;

namespace TagSystem.Media.Tests;

public class FileTypeSnifferTests
{
    private static byte[] B(params int[] bytes) => bytes.Select(b => (byte)b).Concat(new byte[64]).Take(64).ToArray();
    private static byte[] A(string ascii, int offset = 0) => new byte[offset].Concat(System.Text.Encoding.ASCII.GetBytes(ascii)).Concat(new byte[64]).Take(64).ToArray();

    [Theory]
    [MemberData(nameof(Cases))]
    public void Sniffs(byte[] head, string? ext, MediaKind? kind)
    {
        var t = new FileTypeSniffer().Sniff(head);
        Assert.Equal(ext, t?.Ext);
        if (kind is not null) Assert.Equal(kind, t!.Kind);
    }

    public static TheoryData<byte[], string?, MediaKind?> Cases() => new()
    {
        { B(0xFF, 0xD8, 0xFF, 0xE0), "jpg", MediaKind.Image },
        { B(0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A), "png", MediaKind.Image },
        { A("GIF89a"), "gif", MediaKind.Image },
        { A("RIFF\0\0\0\0WEBPVP8 "), "webp", MediaKind.Image },
        { A("RIFF\0\0\0\0AVI "), "avi", MediaKind.Video },
        { A("ftypavif", 4), "avif", MediaKind.Image },
        { A("ftypheic", 4), "heic", MediaKind.Image },
        { A("ftypisom", 4), "mp4", MediaKind.Video },
        { A("ftypqt  ", 4), "mov", MediaKind.Video },
        { B(0x1A, 0x45, 0xDF, 0xA3), "mkv", MediaKind.Video },
        { Concat(B(0x1A, 0x45, 0xDF, 0xA3), "\u0042\u0082\u0084webm"), "webm", MediaKind.Video },
        { B(0, 0, 0, 0x0C, 0x4A, 0x58, 0x4C, 0x20), "jxl", MediaKind.Image },
        { B(0x4D, 0x4D, 0x00, 0x2A), "tiff", MediaKind.Image },
        { A("GIF87a"), "gif", MediaKind.Image },
        { B(0xFF, 0x0A), "jxl", MediaKind.Image },
        { B(0x49, 0x49, 0x2A, 0x00), "tiff", MediaKind.Image },
        { A("BM"), "bmp", MediaKind.Image },
        { A("hello world"), null, null },
        { U("<svg xmlns=\"http://www.w3.org/2000/svg\"/>"), "svg", MediaKind.Vector },
        { U("\uFEFF<?xml version=\"1.0\"?>\n<!-- made by hand -->\n<!DOCTYPE svg PUBLIC \"-//W3C//DTD SVG 1.1//EN\" \"x\">\n<svg width=\"1\">"), "svg", MediaKind.Vector },
        { U("<?xml version=\"1.0\"?><html><svg/></html>"), null, null },
        { U("<svgfoo/>"), null, null },
    };

    private static byte[] Concat(byte[] head, string ascii) =>
        head.Take(4).Concat(System.Text.Encoding.Latin1.GetBytes(ascii)).Concat(new byte[64]).Take(64).ToArray();

    [Fact]
    public void Empty_and_short_buffers_return_null_or_a_type_without_throwing()
    {
        var sniffer = new FileTypeSniffer();
        Assert.Null(sniffer.Sniff([]));
        Assert.Null(sniffer.Sniff([0x89]));
        Assert.Null(sniffer.Sniff("ftyp"u8));
        Assert.Null(sniffer.Sniff("RIFF"u8));
        Assert.Null(sniffer.Sniff("<svg"u8));
        Assert.Null(sniffer.Sniff("<?xml"u8));
        Assert.Null(sniffer.Sniff("<!--"u8));
        Assert.Null(sniffer.Sniff("<!DOCTYPE"u8));
    }

    [Fact]
    public void Truncated_ftyp_box_is_not_a_type()
    {
        Assert.Null(new FileTypeSniffer().Sniff([0, 0, 0, 0x18, (byte)'f', (byte)'t', (byte)'y', (byte)'p', (byte)'a']));
    }

    [Fact]
    public void Huge_box_size_and_garbage_never_throw()
    {
        var sniffer = new FileTypeSniffer();
        byte[] huge = [0xFF, 0xFF, 0xFF, 0xFF, (byte)'f', (byte)'t', (byte)'y', (byte)'p', (byte)'i', (byte)'s', (byte)'o', (byte)'m'];
        Assert.Equal("mp4", sniffer.Sniff(huge)?.Ext);
        var rng = new Random(7);
        for (var i = 0; i < 2000; i++)
        {
            var buf = new byte[rng.Next(0, 80)];
            rng.NextBytes(buf);
            _ = sniffer.Sniff(buf);
        }
    }

    [Fact]
    public void Svg_with_unterminated_prolog_is_null()
    {
        var sniffer = new FileTypeSniffer();
        Assert.Null(sniffer.Sniff(U("<?xml version=\"1.0\"")));
        Assert.Null(sniffer.Sniff(U("<!-- never closed <svg>")));
        Assert.Null(sniffer.Sniff(U("<!DOCTYPE svg [ <svg>")));
    }

    [Fact]
    public void Every_image_extension_is_accepted_by_its_natural_loader()
    {
        // bmp is sniffed but has no loader in VipsSetup.AllowedLoaders, so import reports it unsupported.
        var samples = new (byte[] Head, string Loader)[]
        {
            (B(0xFF, 0xD8, 0xFF, 0xE0), "jpegload_source"), (B(0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A), "pngload_source"),
            (A("GIF89a"), "gifload_source"), (A("RIFF\0\0\0\0WEBPVP8 "), "webpload_source"), (B(0x49, 0x49, 0x2A, 0x00), "tiffload_source"),
            (A("ftypavif", 4), "heifload_source"), (A("ftypheic", 4), "heifload_source"), (B(0xFF, 0x0A), "jxlload_source"),
            (U("<svg/>"), "svgload_buffer"),
        };
        var sniffer = new FileTypeSniffer();
        foreach (var (head, loader) in samples)
        {
            var t = sniffer.Sniff(head);
            Assert.NotNull(t);
            Assert.True(TagSystem.Media.Imaging.VipsSetup.LoaderMatches(t.Ext, loader), t.Ext);
        }
    }

    private static byte[] U(string text) => System.Text.Encoding.UTF8.GetBytes(text);
}
