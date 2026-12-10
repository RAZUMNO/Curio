using TagSystem.Core.Import;
using TagSystem.Media.Files;

namespace TagSystem.Media.Tests;

public class FileTypeSnifferTests
{
    private static byte[] B(params int[] bytes) => bytes.Select(b => (byte)b).Concat(new byte[64]).Take(64).ToArray();
    private static byte[] A(string ascii, int offset = 0) => new byte[offset].Concat(System.Text.Encoding.ASCII.GetBytes(ascii)).Concat(new byte[64]).Take(64).ToArray();

    // The name is the test case's identity: rows whose heads look alike in xunit's truncated display must still differ.
    [Theory]
    [MemberData(nameof(Cases))]
    public void Sniffs(string name, byte[] head, string? ext, MediaKind? kind)
    {
        Assert.False(string.IsNullOrWhiteSpace(name), "every sniffer case needs a label");
        var t = new FileTypeSniffer().Sniff(head);
        Assert.Equal(ext, t?.Ext);
        if (kind is not null) Assert.Equal(kind, t!.Kind);
    }

    public static TheoryData<string, byte[], string?, MediaKind?> Cases() => new()
    {
        { "jpeg jfif", B(0xFF, 0xD8, 0xFF, 0xE0), "jpg", MediaKind.Image },
        { "png signature", B(0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A), "png", MediaKind.Image },
        { "gif89a", A("GIF89a"), "gif", MediaKind.Image },
        { "webp riff", A("RIFF\0\0\0\0WEBPVP8 "), "webp", MediaKind.Image },
        { "avi riff", A("RIFF\0\0\0\0AVI "), "avi", MediaKind.Video },
        { "avif brand at offset 4", A("ftypavif", 4), "avif", MediaKind.Image },
        { "heic brand at offset 4", A("ftypheic", 4), "heic", MediaKind.Image },
        { "mp4 isom brand at offset 4", A("ftypisom", 4), "mp4", MediaKind.Video },
        { "mov qt brand at offset 4", A("ftypqt  ", 4), "mov", MediaKind.Video },
        { "mkv ebml header", B(0x1A, 0x45, 0xDF, 0xA3), "mkv", MediaKind.Video },
        { "webm ebml doctype", Concat(B(0x1A, 0x45, 0xDF, 0xA3), "B\u0082\u0084webm"), "webm", MediaKind.Video },
        { "jxl container", B(0, 0, 0, 0x0C, 0x4A, 0x58, 0x4C, 0x20), "jxl", MediaKind.Image },
        { "tiff big-endian", B(0x4D, 0x4D, 0x00, 0x2A), "tiff", MediaKind.Image },
        { "gif87a", A("GIF87a"), "gif", MediaKind.Image },
        { "jxl codestream", B(0xFF, 0x0A), "jxl", MediaKind.Image },
        { "tiff little-endian", B(0x49, 0x49, 0x2A, 0x00), "tiff", MediaKind.Image },
        { "bmp dib 40", Bmp(40), "bmp", MediaKind.Image },
        { "bmp dib 124", Bmp(124), "bmp", MediaKind.Image },
        { "bmw text is not bmp", A("BMW is a car maker"), null, null },
        { "bmp dib 41 unknown header", Bmp(41), null, null },
        { "tiff little-endian bigtiff", B(0x49, 0x49, 0x2B, 0x00), "tiff", MediaKind.Image },
        { "tiff big-endian bigtiff", B(0x4D, 0x4D, 0x00, 0x2B), "tiff", MediaKind.Image },
        { "plain text", A("hello world"), null, null },
        { "svg bare root", U("<svg xmlns=\"http://www.w3.org/2000/svg\"/>"), "svg", MediaKind.Vector },
        { "svg with bom, xml prolog, comment and doctype", U("﻿<?xml version=\"1.0\"?>\n<!-- made by hand -->\n<!DOCTYPE svg PUBLIC \"-//W3C//DTD SVG 1.1//EN\" \"x\">\n<svg width=\"1\">"), "svg", MediaKind.Vector },
        { "xml html with svg child", U("<?xml version=\"1.0\"?><html><svg/></html>"), null, null },
        { "svgfoo element", U("<svgfoo/>"), null, null },
        { "comment containing svg", U("<!--><svg>--><html><body>hi</body></html>"), null, null },
        { "processing instruction containing svg", U("<?><svg>?><html><body>hi</body></html>"), null, null },
        { "html doctype then svg", U("<!DOCTYPE html><svg xmlns=\"http://www.w3.org/2000/svg\"/>"), null, null },
        { "svg doctype with entity subset", U("<!DOCTYPE svg PUBLIC \"-//W3C//DTD SVG 1.1//EN\" \"x\" [ <!ENTITY ns_extend \"http://ns.adobe.com/Extensibility/1.0/\"> ]>\n<svg xmlns=\"http://www.w3.org/2000/svg\">"), "svg", MediaKind.Vector },
        { "svg doctype only", U("<!DOCTYPE svg><svg/>"), "svg", MediaKind.Vector },
        { "svg doctype subset never closed", U("<!DOCTYPE svg [ <!ENTITY a \"b\">  <svg/>"), null, null },
        { "ftyp avif mif1 brand", Ftyp(0x20, "mif1", "avif"), "avif", MediaKind.Image },
        { "ftyp heic mif1 brand", Ftyp(0x20, "mif1", "heic"), "heic", MediaKind.Image },
        { "ftyp avis msf1 brand", Ftyp(0x20, "msf1", "avis"), "avif", MediaKind.Image },
        { "ftyp miaf then avif", Ftyp(0x20, "mif1", "miaf", "avif"), "avif", MediaKind.Image },
        { "ftyp size 0x14 mif1 no compatible brands", Ftyp(0x14, "mif1"), null, null },
        { "ftyp avif before heic", Ftyp(0x20, "avif", "heic"), "avif", MediaKind.Image },
        { "ftyp heic before avif", Ftyp(0x20, "heic", "avif"), "heic", MediaKind.Image },
        { "ftyp crx is not an image", Ftyp(0x20, "crx ", "isom"), null, null },
        { "ftyp M4A is not mp4", Ftyp(0x20, "M4A ", "isom"), null, null },
        { "ftyp hevc major brand", Ftyp(0x20, "hevc"), "heic", MediaKind.Image },
        { "ftyp mp42 then isom", Ftyp(0x20, "mp42", "isom"), "mp4", MediaKind.Video },
        { "ftyp 3gp5 major brand", Ftyp(0x20, "3gp5"), "mp4", MediaKind.Video },
        { "ftyp qt major brand", Ftyp(0x20, "qt  "), "mov", MediaKind.Video },
        { "ftyp size zero isom", Ftyp(0, "isom"), "mp4", MediaKind.Video },
        { "ftyp size zero mif1 avif", Ftyp(0, "mif1", "avif"), "avif", MediaKind.Image },
        { "ftyp size 0xFFFFFFFF mif1 heic", Ftyp(0xFFFFFFFFu, "mif1", "heic"), "heic", MediaKind.Image },
        { "ftyp size 0x40 mif1 heic", Ftyp(0x40, "mif1", "heic"), "heic", MediaKind.Image },
        { "ftyp size 0x40 mif1 no compatible brands", Ftyp(0x40, "mif1"), null, null },
        { "ftyp size 8 isom", Ftyp(8, "isom"), null, null },
        { "mkv webm doctype", Mkv("webm"), "webm", MediaKind.Video },
        { "mkv matroska doctype", Mkv("matroska"), "mkv", MediaKind.Video },
        { "mkv matroska with later webm text", MkvWithLaterWebm(), "mkv", MediaKind.Video },
    };

    private static byte[] Bmp(uint dib)
    {
        var h = new byte[64];
        h[0] = (byte)'B'; h[1] = (byte)'M';
        BitConverter.GetBytes(dib).CopyTo(h, 14);
        return h;
    }

    private static byte[] Ftyp(uint size, string major, params string[] compat)
    {
        var h = new byte[64];
        new[] { (byte)(size >> 24), (byte)(size >> 16), (byte)(size >> 8), (byte)size }.CopyTo(h, 0);
        System.Text.Encoding.ASCII.GetBytes("ftyp" + major + "\0\0\0\0" + string.Concat(compat)).CopyTo(h, 4);
        return h;
    }

    private static byte[] Mkv(string docType)
    {
        var h = new byte[64];
        new byte[] { 0x1A, 0x45, 0xDF, 0xA3, 0x9F, 0x42, 0x86, 0x81, 0x01, 0x42, 0x82, (byte)(0x80 | docType.Length) }.CopyTo(h, 0);
        System.Text.Encoding.ASCII.GetBytes(docType).CopyTo(h, 12);
        return h;
    }

    private static byte[] MkvWithLaterWebm()
    {
        var h = new byte[512];
        Mkv("matroska").CopyTo(h, 0);
        System.Text.Encoding.ASCII.GetBytes("title webm").CopyTo(h, 300);
        return h;
    }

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
        byte[] largeSize = [0, 0, 0, 1, (byte)'f', (byte)'t', (byte)'y', (byte)'p', 0, 0, 0, 0, 0, 0, 0, 0x20, (byte)'i', (byte)'s', (byte)'o', (byte)'m'];
        Assert.Equal("mp4", sniffer.Sniff(largeSize)?.Ext);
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
        Assert.Null(sniffer.Sniff(U("<!DOCTYPE svg [ <!ENTITY a \"b\">")));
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
