using System.Globalization;
using System.Text;
using NetVips;
using TagSystem.Media.Imaging;

namespace TagSystem.Media.Tests;

/// <summary>Hand-written SVG documents for the renderer, analysis and thumbnail tests.</summary>
public static class SvgFiles
{
    private const string Open = "<svg xmlns=\"http://www.w3.org/2000/svg\" xmlns:xlink=\"http://www.w3.org/1999/xlink\"";

    /// <summary>A <paramref name="width"/> x <paramref name="height"/> SVG: its left half red, its right half transparent.</summary>
    public static byte[] HalfRed(int width, int height) => Utf8(
        $"{Open} width=\"{width}\" height=\"{height}\"><rect x=\"0\" y=\"0\" width=\"{width / 2}\" height=\"{height}\" fill=\"#ff0000\"/></svg>");

    /// <summary>One flat colour over the whole picture: a low-detail pHash.</summary>
    public static byte[] Flat(int width, int height) => Utf8(
        $"{Open} width=\"{width}\" height=\"{height}\"><rect width=\"{width}\" height=\"{height}\" fill=\"#3366cc\"/></svg>");

    /// <summary>A 16 x 16 grid of cells of pseudo-random grey: plenty of detail.</summary>
    public static byte[] Detailed(int width = 320, int height = 240)
    {
        var sb = new StringBuilder($"{Open} width=\"{width}\" height=\"{height}\" viewBox=\"0 0 16 16\" preserveAspectRatio=\"none\">");
        var seed = 12345u;
        for (var y = 0; y < 16; y++)
        {
            for (var x = 0; x < 16; x++)
            {
                seed = seed * 1103515245 + 12345;
                var v = (seed >> 16) & 0xff;
                sb.Append(CultureInfo.InvariantCulture, $"<rect x=\"{x}\" y=\"{y}\" width=\"1\" height=\"1\" fill=\"#{v:x2}{v:x2}{v:x2}\"/>");
            }
        }

        return Utf8(sb.Append("</svg>").ToString());
    }

    /// <summary>
    /// <paramref name="count"/> rectangles, each through a wide blur and a dilation: about 2 s to render at 1,024 px with
    /// 100 of them on the development container, in one native call that libvips cannot interrupt (measured).
    /// </summary>
    public static byte[] Slow(int count = 100)
    {
        var sb = new StringBuilder($"{Open} width=\"1000\" height=\"1000\"><defs><filter id=\"f\"><feGaussianBlur stdDeviation=\"40\"/>"
                                   + "<feMorphology operator=\"dilate\" radius=\"30\"/></filter></defs>");
        for (var i = 0; i < count; i++)
        {
            sb.Append(CultureInfo.InvariantCulture,
                $"<rect x=\"{i * 37 % 950}\" y=\"{i * 53 % 950}\" width=\"50\" height=\"50\" fill=\"#{i * 2654435761u % 0xffffff:x6}\" filter=\"url(#f)\"/>");
        }

        return Utf8(sb.Append("</svg>").ToString());
    }

    /// <summary>A plain SVG of <paramref name="count"/> small rectangles (no filters: renders in about a second at 100k).</summary>
    public static byte[] ManyElements(int count)
    {
        var sb = new StringBuilder($"{Open} width=\"1000\" height=\"1000\">");
        for (var i = 0; i < count; i++)
        {
            sb.Append(CultureInfo.InvariantCulture, $"<rect x=\"{i % 1000}\" y=\"{i / 100 % 1000}\" width=\"5\" height=\"5\" fill=\"#{i % 0xffffff:x6}\"/>");
        }

        return Utf8(sb.Append("</svg>").ToString());
    }

    /// <summary>
    /// A 64 x 64 SVG on a transparent background whose only content is one full-size <c>&lt;image&gt;</c> per href, written
    /// both as <c>href</c> and as <c>xlink:href</c>. Rendered on white, it stays all white unless an image is loaded.
    /// </summary>
    public static byte[] WithImages(params string[] hrefs)
    {
        var sb = new StringBuilder($"{Open} width=\"64\" height=\"64\">");
        foreach (var href in hrefs)
        {
            var attr = System.Security.SecurityElement.Escape(href);
            sb.Append(CultureInfo.InvariantCulture, $"<image href=\"{attr}\" x=\"0\" y=\"0\" width=\"64\" height=\"64\" preserveAspectRatio=\"none\"/>");
            sb.Append(CultureInfo.InvariantCulture, $"<image xlink:href=\"{attr}\" x=\"0\" y=\"0\" width=\"64\" height=\"64\" preserveAspectRatio=\"none\"/>");
        }

        return Utf8(sb.Append("</svg>").ToString());
    }

    /// <summary>A solid red 16 x 16 PNG at <paramref name="path"/>.</summary>
    public static string RedPng(string path)
    {
        VipsSetup.EnsureInitialized();
        using var black = Image.Black(16, 16);
        using var red = black.NewFromImage(255, 0, 0);
        red.Pngsave(path);
        return path;
    }

    /// <summary>The same red PNG as a <c>data:</c> URI, which librsvg does load: the control for the external-image tests.</summary>
    public static string RedPngDataUri()
    {
        VipsSetup.EnsureInitialized();
        using var black = Image.Black(16, 16);
        using var red = black.NewFromImage(255, 0, 0);
        return "data:image/png;base64," + Convert.ToBase64String(red.PngsaveBuffer());
    }

    public static string Save(byte[] svg, string dir, string name)
    {
        var path = Path.Combine(dir, name);
        File.WriteAllBytes(path, svg);
        return path;
    }

    private static byte[] Utf8(string s) => Encoding.UTF8.GetBytes(s);
}
