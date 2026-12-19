using System.Diagnostics;
using System.Text;
using NetVips;
using TagSystem.Core.Import;
using TagSystem.Media.Imaging;

namespace TagSystem.Media.Tests;

public sealed class SvgRendererTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("ts-svg-").FullName;
    public void Dispose() => Directory.Delete(_dir, true);

    static SvgRendererTests() => VipsSetup.EnsureInitialized();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Image Rendered(byte[] svg, int side = SvgRenderer.RenderSide)
    {
        var img = SvgRenderer.Render(svg, side, SvgRenderer.Timeout);
        Assert.NotNull(img);
        return img;
    }

    private static double[] Pixel(Image img, int x, int y) => img.Getpoint(x, y);

    [Theory]
    [InlineData(200, 100, 1024, 512)]
    [InlineData(30, 60, 512, 1024)]
    [InlineData(16, 16, 1024, 1024)]   // a vector is drawn at the render size, small or not
    public void Renders_longest_side_1024_on_white(int width, int height, int expectedW, int expectedH)
    {
        using var img = Rendered(SvgFiles.HalfRed(width, height));

        Assert.Equal((expectedW, expectedH), (img.Width, img.Height));
        Assert.Equal((3, Enums.BandFormat.Uchar, Enums.Interpretation.Srgb), (img.Bands, img.Format, img.Interpretation));
        Assert.Equal([255.0, 0, 0], Pixel(img, 1, expectedH / 2));                         // the red half
        Assert.Equal([255.0, 255, 255], Pixel(img, expectedW - 2, expectedH / 2));         // transparency on white
    }

    [Fact]
    public void Renders_at_the_longest_side_asked_for()
    {
        using var img = Rendered(SvgFiles.HalfRed(200, 100), 256);
        Assert.Equal((256, 128), (img.Width, img.Height));
    }

    [Fact]
    public void Broken_or_empty_svg_renders_nothing()
    {
        Assert.Null(SvgRenderer.Render("<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"10\""u8.ToArray(), 1024, SvgRenderer.Timeout));
        Assert.Null(SvgRenderer.Render("<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"0\" height=\"0\"/>"u8.ToArray(), 1024, SvgRenderer.Timeout));
        Assert.Null(SvgRenderer.Render("not an svg at all"u8.ToArray(), 1024, SvgRenderer.Timeout));
    }

    // The control: the same <image> markup with a data: URI is drawn, so the white renders below are not a markup mistake.
    [Fact]
    public void Data_uri_image_is_drawn()
    {
        using var img = Rendered(SvgFiles.WithImages(SvgFiles.RedPngDataUri()));
        Assert.Equal([255.0, 0, 0], Pixel(img, 512, 512));
    }

    // Spec §7.6: rendered from memory, the SVG has no base URI, so librsvg resolves no relative reference: neither to the
    // folder the SVG came from nor to the process' current directory.
    [Fact]
    public void External_image_is_not_loaded()
    {
        var png = SvgFiles.RedPng(Path.Combine(_dir, "beside.png"));
        var svg = SvgFiles.WithImages("beside.png", Path.GetRelativePath(Environment.CurrentDirectory, png).Replace('\\', '/'));
        var path = SvgFiles.Save(svg, _dir, "a.svg");

        using var with = Rendered(File.ReadAllBytes(path));
        var withPixels = with.WriteToMemory<byte>();
        File.Delete(png);
        using var without = Rendered(File.ReadAllBytes(path));

        Assert.Equal(255.0, with.Min());   // all white: no red anywhere
        Assert.Equal(withPixels, without.WriteToMemory<byte>());
    }

    [Fact]
    public void Absolute_file_uri_is_not_loaded()
    {
        var png = SvgFiles.RedPng(Path.Combine(_dir, "abs.png"));

        using var img = Rendered(SvgFiles.WithImages(new Uri(png).AbsoluteUri, png));

        Assert.Equal(255.0, img.Min());
    }

    // librsvg loads XInclude and external entities only through a base URI too: the secret's text is not drawn (the
    // render equals the one whose include is missing) and the external entity is refused.
    [Fact]
    public void Xinclude_and_external_entities_are_not_loaded()
    {
        var secret = Path.Combine(_dir, "secret.txt");
        File.WriteAllText(secret, "SECRET SECRET SECRET");
        string Include(string target) =>
            "<svg xmlns=\"http://www.w3.org/2000/svg\" xmlns:xi=\"http://www.w3.org/2001/XInclude\" width=\"200\" height=\"20\">"
            + $"<text x=\"0\" y=\"15\"><xi:include href=\"{new Uri(target).AbsoluteUri}\" parse=\"text\"><xi:fallback>-</xi:fallback></xi:include></text></svg>";

        using var included = Rendered(Encoding.UTF8.GetBytes(Include(secret)));
        using var missing = Rendered(Encoding.UTF8.GetBytes(Include(Path.Combine(_dir, "missing.txt"))));
        Assert.Equal(missing.WriteToMemory<byte>(), included.WriteToMemory<byte>());

        var entity = $"<?xml version=\"1.0\"?><!DOCTYPE svg [<!ENTITY x SYSTEM \"{new Uri(secret).AbsoluteUri}\">]>"
                     + "<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"200\" height=\"20\"><text x=\"0\" y=\"15\">&x;</text></svg>";
        Assert.Null(SvgRenderer.Render(Encoding.UTF8.GetBytes(entity), 1024, SvgRenderer.Timeout));
    }

    // libvips' kill flag is only looked at between tiles, and librsvg draws the whole 1,024 px picture in one call
    // (measured: a kill set at 0.3 s took effect after the 20 s render), so the render runs on its own thread and is
    // abandoned at the timeout. (The brief named a 100k-element SVG; one that heavy keeps a core busy for hours after it is
    // abandoned, so the test uses one that ends within seconds.)
    [Fact]
    public void Slow_render_is_killed()
    {
        var sw = Stopwatch.StartNew();
        var img = SvgRenderer.Render(SvgFiles.Slow(), 1024, TimeSpan.FromMilliseconds(50));

        Assert.Null(img);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(5), $"took {sw.Elapsed}");
    }

    // An abandoned render still runs in native code: its gate lease and its quarantine marker stay held until it ends, so
    // the memory it takes stays counted and a crash it causes still quarantines the file.
    [Fact]
    public async Task Abandoned_render_keeps_its_gate_lease_and_marker_until_it_ends()
    {
        var gate = new DecodeMemoryGate();
        var marker = new CountingMarker();
        var svg = SvgFiles.Slow();

        var r = await SvgRenderer.RenderGuardedAsync(svg, "slow.svg", gate, marker, TimeSpan.FromMilliseconds(50), _ => "rendered", Ct);

        Assert.Null(r);
        Assert.Equal(1, marker.Open);
        var other = gate.EnterAsync(gate.BudgetBytes - SvgRenderer.EstimateBytes(svg) + 1, Ct);
        Assert.False(other.IsCompleted);
        using var granted = await other.WaitAsync(TimeSpan.FromSeconds(120), Ct);
        Assert.Equal(0, marker.Open);
        Assert.Equal(1, marker.Entered);
    }

    [Fact]
    public async Task Render_holds_the_lease_and_the_marker_while_it_runs_and_releases_both()
    {
        var gate = new DecodeMemoryGate();
        var marker = new CountingMarker();
        var svg = SvgFiles.HalfRed(200, 100);
        (int Open, bool GateFull)? seen = null;

        var r = await SvgRenderer.RenderGuardedAsync(svg, "k", gate, marker, SvgRenderer.Timeout, rendering =>
        {
            var probe = gate.EnterAsync(gate.BudgetBytes - SvgRenderer.EstimateBytes(svg) + 1, CancellationToken.None);
            seen = (marker.Open, !probe.IsCompleted);
            _ = probe.ContinueWith(t => t.Result.Dispose(), TaskScheduler.Default);
            return $"{rendering.Width}x{rendering.Height} {rendering.Image.Width}x{rendering.Image.Height}";
        }, Ct);

        Assert.Equal("200x100 1024x512", r);
        Assert.Equal((1, true), seen);
        Assert.Equal(0, marker.Open);
        using var all = await gate.EnterAsync(gate.BudgetBytes, Ct).WaitAsync(TimeSpan.FromSeconds(30), Ct);
    }

    [Fact]
    public async Task Over_the_gate_budget_nothing_runs()
    {
        var svg = SvgFiles.HalfRed(200, 100);
        var gate = new DecodeMemoryGate(SvgRenderer.EstimateBytes(svg) - 1);
        var marker = new CountingMarker();

        var r = await SvgRenderer.RenderGuardedAsync(svg, "k", gate, marker, SvgRenderer.Timeout, _ => "rendered", Ct);

        Assert.Null(r);
        Assert.Equal(0, marker.Entered);
    }

    [Fact]
    public void Over_size_cap_is_unsupported()
    {
        var sw = Stopwatch.StartNew();
        Assert.Null(SvgRenderer.Render(new byte[SvgRenderer.MaxBytes + 1], 1024, SvgRenderer.Timeout));
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(5));

        var big = Path.Combine(_dir, "big.svg");
        using (var f = File.Create(big))
        {
            f.SetLength(SvgRenderer.MaxBytes + 1);
        }

        Assert.Null(SvgRenderer.ReadCapped(big));
        var small = SvgFiles.Save(SvgFiles.HalfRed(4, 4), _dir, "small.svg");
        Assert.Equal(File.ReadAllBytes(small), SvgRenderer.ReadCapped(small));
    }

    // Measured with librsvg 2.63 (libvips 8.18.8), peak resident memory of one render at 1,024 px: 100k <rect> elements
    // (5.6 MB) 210 MB, 300k (16.8 MB) 619 MB, 500k empty <g/> (1.9 MB) 637 MB, one path of 1M segments (8.4 MB) 207 MB.
    // The lease weighs at least that, and a 100k-element SVG still fits the default 1 GiB budget.
    [Theory]
    [InlineData("rect", 100_000, 210)]
    [InlineData("rect", 300_000, 619)]
    [InlineData("g", 500_000, 637)]
    [InlineData("path", 1_000_000, 207)]
    public void Estimate_covers_the_measured_peak(string kind, int count, long measuredMiB)
    {
        var svg = kind switch
        {
            "rect" => SvgFiles.ManyElements(count),
            "g" => Encoding.UTF8.GetBytes("<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"10\" height=\"10\">"
                                          + string.Concat(Enumerable.Repeat("<g/>", count)) + "</svg>"),
            _ => Encoding.UTF8.GetBytes("<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"1000\" height=\"1000\"><path d=\"M0 0"
                                        + string.Concat(Enumerable.Range(0, count).Select(i => $" L{i % 997} {i % 991}")) + "\"/></svg>"),
        };

        Assert.True(SvgRenderer.EstimateBytes(svg) >= measuredMiB << 20, $"{SvgRenderer.EstimateBytes(svg) >> 20} MiB");
        if (count == 100_000)
        {
            Assert.True(SvgRenderer.EstimateBytes(svg) <= new DecodeMemoryGate().BudgetBytes);
        }
    }

    // libxml2 lets entities expand a document up to 5 times its size: a document that declares entities weighs 5 times more.
    [Fact]
    public void Entities_multiply_the_estimate()
    {
        var body = string.Concat(Enumerable.Repeat("<rect width=\"1\" height=\"1\"/>", 1000));
        var plain = Encoding.UTF8.GetBytes($"<svg xmlns=\"http://www.w3.org/2000/svg\">{body}</svg>");
        var declared = Encoding.UTF8.GetBytes($"<!DOCTYPE svg [<!ENTITY a \"b\">]><svg xmlns=\"http://www.w3.org/2000/svg\">{body}</svg>");

        var fixedPart = SvgRenderer.EstimateBytes("<svg/>"u8);
        Assert.True(SvgRenderer.EstimateBytes(declared) - fixedPart >= 5 * (SvgRenderer.EstimateBytes(plain) - fixedPart));
    }

    /// <summary>A thread-safe marker that counts: the abandoned render leaves it on its own thread.</summary>
    private sealed class CountingMarker : IDecodeMarker
    {
        private int _entered, _exited;
        public int Entered => Volatile.Read(ref _entered);
        public int Open => Volatile.Read(ref _entered) - Volatile.Read(ref _exited);

        public IDisposable Enter(string key)
        {
            Interlocked.Increment(ref _entered);
            return new Exit(this);
        }

        private sealed class Exit(CountingMarker owner) : IDisposable
        {
            private int _done;

            public void Dispose()
            {
                if (Interlocked.Exchange(ref _done, 1) == 0) Interlocked.Increment(ref owner._exited);
            }
        }
    }
}
