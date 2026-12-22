using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using NetVips;
using Curio.Media.Imaging;

namespace Curio.Media.Tests;

/// <summary>
/// <c>data:</c> references (final review K-1): librsvg loads them without a base URI, so a nested SVG, a style sheet or an
/// XInclude behind one would skip every cap of the pre-scan, and an embedded picture would not be weighed. Each form is shown
/// to be real (libvips' own render of it, with no pre-scan, draws it) and to be refused.
/// </summary>
public sealed class SvgDataUriTests
{
    static SvgDataUriTests() => VipsSetup.EnsureInitialized();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const string Ns = "xmlns=\"http://www.w3.org/2000/svg\" xmlns:xlink=\"http://www.w3.org/1999/xlink\" xmlns:xi=\"http://www.w3.org/2001/XInclude\"";

    private static byte[] Svg(string body, string before = "") =>
        Encoding.UTF8.GetBytes($"{before}<svg {Ns} width=\"64\" height=\"64\">{body}</svg>");

    private static string B64(string s) => Convert.ToBase64String(Encoding.UTF8.GetBytes(s));

    /// <summary>A nested document that paints the whole picture red.</summary>
    private const string RedDoc = "<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"64\" height=\"64\"><rect width=\"64\" height=\"64\" fill=\"red\"/></svg>";

    private static readonly string Nested = "data:image/svg+xml;base64," + B64(RedDoc);

    private static readonly string Gradient = "data:image/svg+xml;base64," + B64(
        "<svg xmlns=\"http://www.w3.org/2000/svg\"><linearGradient id=\"g\"><stop stop-color=\"red\"/></linearGradient></svg>");

    private static readonly string Sheet = "data:text/css;base64," + B64("rect{fill:red}");

    private const string Black = "<rect width=\"64\" height=\"64\"/>";

    private static string Image_(string href, string attribute = "href") =>
        $"<image {attribute}=\"{href}\" width=\"64\" height=\"64\"/>";

    private static string Xml(string s) => System.Security.SecurityElement.Escape(s);

    private static double[] Unscanned(byte[] svg)
    {
        using var img = NetVips.Image.SvgloadBuffer(svg);
        // The reddest pixel: glyphs need not cover the middle.
        var best = img.Getpoint(32, 32);
        for (var y = 0; y < img.Height; y += 2)
        {
            for (var x = 0; x < img.Width; x += 2)
            {
                var p = img.Getpoint(x, y);
                if (p[0] - p[1] + p[3] > best[0] - best[1] + best[3]) best = p;
            }
        }

        return best;
    }

    private static string? Refusal(byte[] svg) => SvgPreScan.Scan(svg, SvgScanLimits.Default, Ct).Refusal;

    public static TheoryData<string, byte[]> Loaded()
    {
        var encoded = "data:image/svg+xml," + Uri.EscapeDataString(RedDoc);
        var data = new TheoryData<string, byte[]>
        {
            { "image href", Svg(Image_(Nested)) },
            { "image xlink:href", Svg(Image_(Nested, "xlink:href")) },
            { "image path (Illustrator's alias)", Svg(Image_(Nested, "path")) },
            { "percent-encoded payload", Svg(Image_(encoded)) },
            { "mixed case", Svg(Image_("DaTa:Image/SVG+XML;BASE64," + B64(RedDoc))) },
            { "no media type", Svg(Image_("data:;base64," + B64(RedDoc))) },
            { "no media type, no base64", Svg(Image_("data:," + Uri.EscapeDataString(RedDoc))) },
            { "octet-stream", Svg(Image_("data:application/octet-stream;base64," + B64(RedDoc))) },
            { "leading spaces", Svg(Image_("  \n " + Nested)) },
            { "tab inside the scheme", Svg(Image_("d&#9;ata" + Nested[4..])) },
            { "entity-encoded scheme", Svg(Image_("&#x64;&#97;ta&#58;" + Nested[5..])) },
            { "spaces inside the base64", Svg(Image_(Nested.Insert(Nested.Length - 8, "  \n  "))) },
            { "feImage", Svg($"<filter id=\"f\" x=\"0\" y=\"0\" width=\"1\" height=\"1\"><feImage href=\"{Nested}\"/></filter><rect width=\"64\" height=\"64\" filter=\"url(#f)\"/>") },
            { "gradient href", Svg($"<linearGradient id=\"h\" href=\"{Gradient}#g\"/><rect width=\"64\" height=\"64\" fill=\"url(#h)\"/>") },
            { "fill attribute", Svg($"<rect width=\"64\" height=\"64\" fill=\"url({Gradient}#g)\"/>") },
            { "fill attribute, quoted url", Svg($"<rect width=\"64\" height=\"64\" fill=\"url(&quot;{Gradient}#g&quot;)\"/>") },
            { "style attribute", Svg($"<rect width=\"64\" height=\"64\" style=\"fill: URL( '{Gradient}#g' )\"/>") },
            { "style element", Svg($"<style>rect {{ fill: url(\"{Gradient}#g\") }}</style>{Black}") },
            { "CSS escapes", Svg($"<style>rect {{ fill: u\\72l(\\64 ata\\3a {Gradient[5..]}#g) }}</style>{Black}") },
            { "CSS escapes in a presentation attribute", Svg($"<rect width=\"64\" height=\"64\" fill=\"url('\\64\\61ta:{Gradient[5..]}#g')\"/>") },
            { "@import string", Svg($"<style>@import \"{Sheet}\";</style>{Black}") },
            { "@import url", Svg($"<style>@import url({Sheet});</style>{Black}") },
            { "@import escaped keyword and comment", Svg($"<style>@\\69mport/**/'{Sheet}';</style>{Black}") },
            { "@import split by CDATA", Svg($"<style>@import \"da<![CDATA[ta:{Sheet[5..]}\";]]></style>{Black}") },
            { "@import split by a child of style", Svg($"<style>@import \"da<g>ignored</g>ta:{Sheet[5..]}\";</style>{Black}") },
            { "@import split by a nested style", Svg($"<style>@import \"da<style> </style>ta:{Sheet[5..]}\";</style>{Black}") },
            { "svg style inside a foreign element named style", Svg($"<f:style xmlns:f=\"urn:x\"><style>@import \"{Sheet}\";</style></f:style>{Black}") },
            { "xml-stylesheet", Svg(Black, $"<?xml-stylesheet type=\"text/css\" href=\"{Sheet}\"?>") },
            { "xml-stylesheet with a character reference", Svg(Black, $"<?xml-stylesheet type=\"text/css\" href=\"&#100;ata:{Sheet[5..]}\"?>") },
            { "xi:include", Svg($"<xi:include href=\"data:text/xml;base64,{B64("<rect xmlns=\"http://www.w3.org/2000/svg\" width=\"64\" height=\"64\" fill=\"red\"/>")}\"/>") },
            { "xi:include parse=text", Svg($"<text y=\"48\" font-size=\"40\" fill=\"red\"><xi:include parse=\"text\" href=\"data:text/plain;base64,{B64("MMMM")}\"/></text>") },
        };
        return data;
    }

    [Theory]
    [MemberData(nameof(Loaded))]
    public void A_form_librsvg_loads_is_refused(string form, byte[] svg)
    {
        var pixel = Unscanned(svg);
        Assert.True(pixel[0] > 200 && pixel[1] < 50 && pixel[3] > 200, $"{form}: librsvg did not load it: {string.Join(',', pixel)}");

        Assert.NotNull(Refusal(svg));
        Assert.Null(SvgRenderer.Render(svg, 64, SvgRenderer.Timeout));
    }

    // Refused though librsvg may draw nothing of them: what the scan cannot tell apart from a nested document.
    [Theory]
    [InlineData("data:image/png;base64,PHN2Zy8+")]                      // declared a picture, is not
    [InlineData("data:image/svg+xml;base64,iVBORw0KGgoAAAANSUhEUg==")]   // a picture declared SVG
    [InlineData("data:text/html,<p/>")]
    [InlineData("data:image/png")]                                       // no comma
    [InlineData("data:image/png;base64,@@@@")]
    [InlineData("data:image/avif;base64,AAAAHGZ0eXBhdmlm")]
    public void Anything_but_a_png_jpeg_gif_or_webp_is_refused(string href) =>
        Assert.NotNull(Refusal(Svg(Image_(Xml(href)))));

    [Fact]
    public void An_xinclude_element_is_refused_whatever_it_names() =>
        Assert.Equal(SvgPreScan.XInclude, Refusal(Svg("<xi:include href=\"a.svg\"/>")));

    // ---- embedded pictures: weighed by the size in their header

    private static byte[] Picture(string format, int width, int height)
    {
        using var black = NetVips.Image.Black(width, height, bands: 3);
        using var red = black.NewFromImage(255, 0, 0).Copy(interpretation: Enums.Interpretation.Srgb);
        return red.WriteToBuffer("." + format);
    }

    private static string Uri_(string type, byte[] bytes) => $"data:{type};base64,{Convert.ToBase64String(bytes)}";

    [Theory]
    [InlineData("png", "image/png")]
    [InlineData("jpg", "image/jpeg")]
    [InlineData("jpg", "image/jpg")]
    [InlineData("gif", "image/gif")]
    [InlineData("webp", "image/webp")]
    [InlineData("png", "")]
    [InlineData("jpg", "application/octet-stream")]
    public void An_embedded_photo_is_drawn_and_weighed(string format, string type)
    {
        var picture = Picture(format, 40, 30);
        var svg = Svg(Image_(Uri_(type, picture)) + $"<rect width=\"0\" height=\"0\" style=\"fill:url({Uri_(type, picture)})\"/>");

        var scan = SvgPreScan.Scan(svg, SvgScanLimits.Default, Ct);

        Assert.Null(scan.Refusal);
        Assert.Equal((2, 2 * 40L * 30), (scan.Images, scan.ImagePixels));
        Assert.Equal(SvgRenderer.EstimateBytes(svg, scan with { ImagePixels = 0 }) + 2 * 40L * 30 * 12, SvgRenderer.EstimateBytes(svg, scan));
        using var img = SvgRenderer.Render(svg, 64, SvgRenderer.Timeout);
        Assert.NotNull(img);
        // The bundled librsvg draws PNG and JPEG; a GIF or WebP passes the scan and renders as nothing (measured).
        if (format is "gif" or "webp") return;
        var pixel = img.Getpoint(32, 32);
        Assert.True(pixel[0] > 200 && pixel[1] < 60, string.Join(',', pixel));
    }

    [Fact]
    public void A_percent_encoded_photo_passes()
    {
        var encoded = new StringBuilder("data:image/png,");
        foreach (var b in Picture("png", 8, 8)) encoded.Append(CultureInfo.InvariantCulture, $"%{b:X2}");

        var scan = SvgPreScan.Scan(Svg(Image_(encoded.ToString())), SvgScanLimits.Default, Ct);

        Assert.Equal((null, 64L), (scan.Refusal, scan.ImagePixels));
    }

    // librsvg ignores @font-face, and a font's bytes are neither a picture nor XML: exports with embedded fonts stay readable.
    [Fact]
    public void An_embedded_font_in_a_style_sheet_passes_and_one_as_a_picture_does_not()
    {
        var font = Uri_("font/woff2", [.. "wOF2"u8, 0, 1, 0, 0, 0, 0, 0, 0]);
        Assert.Null(Refusal(Svg($"<style>@font-face {{ font-family: a; src: url({font}) format(\"woff2\") }}</style>{Black}")));
        Assert.Equal(SvgPreScan.DataNotRaster, Refusal(Svg(Image_(font))));
    }

    private static byte[] PngHeader(int width, int height)
    {
        var png = Picture("png", 1, 1);
        BinaryPrimitives.WriteInt32BigEndian(png.AsSpan(16), width);
        BinaryPrimitives.WriteInt32BigEndian(png.AsSpan(20), height);
        return png;
    }

    private static byte[] JpegHeader(int width, int height)
    {
        var jpg = Picture("jpg", 1, 1);
        var sof = jpg.AsSpan().IndexOf([(byte)0xFF, (byte)0xC0]);
        BinaryPrimitives.WriteUInt16BigEndian(jpg.AsSpan(sof + 5), (ushort)height);
        BinaryPrimitives.WriteUInt16BigEndian(jpg.AsSpan(sof + 7), (ushort)width);
        return jpg;
    }

    /// <summary>A GIF whose screen is 1 x 1 and whose one frame is <paramref name="width"/> x <paramref name="height"/>.</summary>
    private static byte[] GifFrame(int width, int height) =>
    [
        .. "GIF89a"u8, 1, 0, 1, 0, 0, 0, 0,
        0x21, 0xF9, 4, 0, 0, 0, 0, 0,
        0x2C, 0, 0, 0, 0, (byte)width, (byte)(width >> 8), (byte)height, (byte)(height >> 8), 0,
        2, 1, 0, 0, 0x3B,
    ];

    /// <summary>A WebP with a 1 x 1 canvas chunk and a lossless picture of <paramref name="width"/> x <paramref name="height"/>.</summary>
    private static byte[] WebpFrame(int width, int height)
    {
        var bits = (uint)(width - 1) | (uint)(height - 1) << 14;
        byte[] vp8l = [0x2F, (byte)bits, (byte)(bits >> 8), (byte)(bits >> 16), (byte)(bits >> 24), 0];
        byte[] body = [.. "WEBPVP8X"u8, 10, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, .. "VP8L"u8, (byte)vp8l.Length, 0, 0, 0, .. vp8l];
        return [.. "RIFF"u8, (byte)body.Length, 0, 0, 0, .. body];
    }

    [Theory]
    [InlineData("png")]
    [InlineData("jpg")]
    [InlineData("gif")]
    [InlineData("webp")]
    public void An_embedded_picture_over_the_pixel_limit_is_refused(string format)
    {
        Func<int, int, byte[]> make = format switch { "png" => PngHeader, "jpg" => JpegHeader, "gif" => GifFrame, _ => WebpFrame };
        var within = Svg(Image_(Uri_("image/" + format, make(1000, 900))));
        var over = Svg(Image_(Uri_("image/" + format, make(16_000, 16_000))));
        var limits = SvgScanLimits.Default with { MaxImagePixels = 1_000_000 };

        Assert.Equal((null, 900_000L), (SvgPreScan.Scan(within, limits, Ct).Refusal, SvgPreScan.Scan(within, limits, Ct).ImagePixels));
        Assert.Equal(SvgPreScan.ImageTooLarge, SvgPreScan.Scan(over, limits, Ct).Refusal);
    }

    [Fact]
    public void The_default_pixel_limit_is_the_librarys()
    {
        Assert.Equal(new Curio.Core.Library.LibrarySettings().PixelLimit, SvgScanLimits.Default.MaxImagePixels);
        Assert.Equal(SvgPreScan.ImageTooLarge, Refusal(Svg(Image_(Uri_("image/png", PngHeader(30_000, 30_000))))));
    }

    [Theory]
    [InlineData("R0lGODlh")]                    // a GIF with no frame
    [InlineData("/9j/2wAA")]                    // a JPEG with no frame header
    [InlineData("iVBORw0KGgo=")]                // a PNG with no IHDR
    [InlineData("UklGRgQAAABXRUJQ")]            // a WebP with no picture
    public void A_picture_whose_size_cannot_be_read_is_refused(string payload) =>
        Assert.Equal(SvgPreScan.DataUnreadable, Refusal(Svg(Image_("data:image/png;base64," + payload))));

    [Fact]
    public void Embedded_pictures_are_capped_in_number()
    {
        var one = Image_(Uri_("image/png", Picture("png", 1, 1)));
        Assert.Null(Refusal(Svg(string.Concat(Enumerable.Repeat(one, SvgPreScan.MaxImages)))));
        Assert.Equal(SvgPreScan.TooManyImages, Refusal(Svg(string.Concat(Enumerable.Repeat(one, SvgPreScan.MaxImages + 1)))));
    }

    // Text that only mentions data: is no reference.
    [Fact]
    public void Data_colon_in_text_and_names_passes()
    {
        var svg = Svg("<desc>data: 5</desc><g data-x=\"data:text\" aria-label=\"Sales data:2020\"><text y=\"20\">metadata: none</text></g>"
                      + "<style>.metadata:hover { fill: red }</style>");
        Assert.Null(Refusal(svg));
    }
}
