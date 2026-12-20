using System.Diagnostics;
using System.Text;
using NetVips;
using TagSystem.Core.Import;
using TagSystem.Media.Imaging;
using TagSystem.TestSupport;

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

    private static long Estimate(byte[] svg) => SvgRenderer.EstimateBytes(svg, SvgPreScan.Scan(svg, SvgScanLimits.Default, Ct));

    /// <summary>The guarded render with its own slots (none shared with other tests), the default caps and the timeout.</summary>
    private static Task<SvgRenderer.Guarded<string>> Guarded(byte[] svg, DecodeMemoryGate gate, IDecodeMarker marker, SemaphoreSlim? slots = null,
        TimeSpan? timeout = null, SvgScanLimits? limits = null, Func<SvgRenderer.SvgRendering, string?>? use = null, CancellationToken? ct = null) =>
        SvgRenderer.RenderGuardedAsync(() => svg, "k.svg", gate, marker, slots ?? new SemaphoreSlim(2, 2), timeout ?? SvgRenderer.Timeout,
            limits ?? SvgScanLimits.Default, use ?? (r => $"{r.Width}x{r.Height}"), ct ?? Ct);

    /// <summary>Whether the gate's whole budget can be had at once: no lease is held. Takes and gives back the lease.</summary>
    private static async Task<bool> GateIsFree(DecodeMemoryGate gate, TimeSpan wait)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var all = gate.EnterAsync(gate.BudgetBytes, cts.Token);
        if (!all.IsCompleted) cts.CancelAfter(wait);   // a cancelled wait leaves the gate's queue
        try
        {
            (await all).Dispose();
            return true;
        }
        catch (OperationCanceledException) when (!Ct.IsCancellationRequested)
        {
            return false;
        }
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
        Assert.Equal(SvgPreScan.InternalSubset, SvgPreScan.Scan(Encoding.UTF8.GetBytes(entity), SvgScanLimits.Default, Ct).Refusal);   // never reaches librsvg
    }

    // libvips' kill flag is only looked at between tiles, and librsvg draws the whole 1,024 px picture in one call
    // (measured: a kill set at 0.3 s took effect after the 20 s render), so a render cannot be stopped: the caller stops
    // waiting at the timeout and the render is abandoned, still running in native code until librsvg returns (user
    // decision 2026-12-19). The slow file passes no cap check here (SvgScanLimits.None) and ends within seconds.
    [Fact]
    public void Slow_render_is_abandoned_at_the_timeout()
    {
        var sw = Stopwatch.StartNew();
        var img = SvgRenderer.Render(SvgFiles.Slow(), 1024, TimeSpan.FromMilliseconds(50), SvgScanLimits.None);

        Assert.Null(img);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(5), $"took {sw.Elapsed}");
    }

    // An abandoned render still runs in native code: its gate lease, its quarantine marker and its slot stay held until it
    // ends, so the memory it takes stays counted, a crash it causes still quarantines the file, and at most the slots' count
    // of cores are busy with SVG renders.
    [Fact]
    public async Task Abandoned_render_keeps_its_gate_lease_marker_and_slot_until_it_ends()
    {
        var gate = new DecodeMemoryGate();
        var marker = new CountingMarker();
        var slots = new SemaphoreSlim(1, 1);
        var svg = SvgFiles.Slow();

        var r = await Guarded(svg, gate, marker, slots, TimeSpan.FromMilliseconds(50), SvgScanLimits.None);

        Assert.Equal((null, false), (r.Value, r.Busy));
        Assert.Equal((1, 0), (marker.Open, slots.CurrentCount));
        Assert.False(await GateIsFree(gate, TimeSpan.Zero));
        Assert.True(await GateIsFree(gate, TimeSpan.FromSeconds(120)));
        Assert.Equal((0, 1, 1), (marker.Open, marker.Entered, slots.CurrentCount));
    }

    [Fact]
    public async Task Render_holds_the_lease_and_the_marker_while_it_runs_and_releases_both()
    {
        var gate = new DecodeMemoryGate();
        var marker = new CountingMarker();
        var slots = new SemaphoreSlim(2, 2);
        var svg = SvgFiles.HalfRed(200, 100);
        (int Open, bool GateFull, int Slots)? seen = null;

        var r = await Guarded(svg, gate, marker, slots, use: rendering =>
        {
            var probe = gate.EnterAsync(gate.BudgetBytes - Estimate(svg) + 1, CancellationToken.None);
            seen = (marker.Open, !probe.IsCompleted, slots.CurrentCount);
            _ = probe.ContinueWith(t => t.Result.Dispose(), TaskScheduler.Default);
            return $"{rendering.Width}x{rendering.Height} {rendering.Image.Width}x{rendering.Image.Height}";
        });

        Assert.Equal(("200x100 1024x512", false), (r.Value, r.Busy));
        Assert.Equal((1, true, 2), seen);   // the slot is given back when native code is done, before use() runs
        Assert.Equal((0, 2), (marker.Open, slots.CurrentCount));
        Assert.True(await GateIsFree(gate, TimeSpan.FromSeconds(30)));
    }

    [Fact]
    public async Task Over_the_gate_budget_nothing_runs()
    {
        var svg = SvgFiles.HalfRed(200, 100);
        var gate = new DecodeMemoryGate(Estimate(svg) - 1);
        var marker = new CountingMarker();
        var slots = new SemaphoreSlim(1, 1);

        var r = await Guarded(svg, gate, marker, slots);

        Assert.Equal((null, false), (r.Value, r.Busy));
        Assert.Equal((0, 1), (marker.Entered, slots.CurrentCount));
    }

    // Fix round 1, I2: no slot within the timeout is "busy" (analyse again later), not "cannot render"; nothing was read.
    [Fact]
    public async Task No_free_slot_within_the_timeout_is_busy()
    {
        var gate = new DecodeMemoryGate();
        var marker = new CountingMarker();
        var reads = 0;

        var r = await SvgRenderer.RenderGuardedAsync(() => { reads++; return SvgFiles.HalfRed(10, 10); }, "k.svg", gate, marker,
            new SemaphoreSlim(0, 1), TimeSpan.FromMilliseconds(50), SvgScanLimits.Default, _ => "rendered", Ct);

        Assert.Equal((null, true), (r.Value, r.Busy));
        Assert.Equal((0, 0), (reads, marker.Entered));
    }

    // The slot comes first: an SVG waiting for one has read nothing and holds none of the gate's budget, so it never keeps
    // other decodes waiting.
    [Fact]
    public async Task The_slot_is_taken_before_the_bytes_are_read_and_the_lease_is_taken()
    {
        var gate = new DecodeMemoryGate();
        var marker = new CountingMarker();
        var slots = new SemaphoreSlim(0, 1);
        var reads = 0;

        var pending = SvgRenderer.RenderGuardedAsync(() => { Interlocked.Increment(ref reads); return SvgFiles.HalfRed(10, 10); }, "k.svg", gate,
            marker, slots, TimeSpan.FromSeconds(60), SvgScanLimits.Default, r => $"{r.Width}x{r.Height}", Ct);
        await Task.Delay(100, Ct);

        Assert.False(pending.IsCompleted);
        Assert.Equal(0, Volatile.Read(ref reads));
        Assert.True(await GateIsFree(gate, TimeSpan.Zero));
        slots.Release();
        var r = await pending.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        Assert.Equal(("10x10", false), (r.Value, r.Busy));
        Assert.Equal(1, slots.CurrentCount);
    }

    // Cancelled while librsvg draws: the caller gets the cancellation at once; the render thread keeps the lease, the marker
    // and the slot, and gives all three back when native code returns. (Cancelled while librsvg still parses, the thread
    // skips the drawing and ends at once, so the test cancels once drawing is under way: parsing this file takes
    // milliseconds, drawing it about 2 s.)
    [Fact]
    public async Task Cancelled_while_rendering_the_render_keeps_its_lease_marker_and_slot_until_it_ends()
    {
        var gate = new DecodeMemoryGate();
        var marker = new CountingMarker();
        var slots = new SemaphoreSlim(1, 1);
        using var cts = new CancellationTokenSource();

        var pending = Guarded(SvgFiles.Slow(), gate, marker, slots, TimeSpan.FromSeconds(60), SvgScanLimits.None, ct: cts.Token);
        var sw = Stopwatch.StartNew();
        while (marker.Open == 0 && sw.Elapsed < TimeSpan.FromSeconds(30)) await Task.Delay(5, Ct);
        await Task.Delay(300, Ct);
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending.WaitAsync(TimeSpan.FromSeconds(5), Ct));
        Assert.Equal((1, 0), (marker.Open, slots.CurrentCount));
        Assert.True(await GateIsFree(gate, TimeSpan.FromSeconds(120)));
        Assert.Equal((0, 1), (marker.Open, slots.CurrentCount));
    }

    // Fix round 2 (C1-r2): the pre-scan runs inside the slot and is bounded: over its time budget the file is unsupported
    // (not busy) without native work, and a cancellation that lands while it scans throws (nothing is recorded as
    // unsupported) and gives the slot back.
    [Fact]
    public async Task A_scan_over_its_time_budget_reaches_no_native_code()
    {
        var gate = new DecodeMemoryGate();
        var marker = new CountingMarker();
        var slots = new SemaphoreSlim(1, 1);

        var r = await Guarded(SvgFiles.HalfRed(10, 10), gate, marker, slots, limits: SvgScanLimits.Default with { MaxScanTime = TimeSpan.Zero });

        Assert.Equal((null, false), (r.Value, r.Busy));
        Assert.Equal((0, 1), (marker.Entered, slots.CurrentCount));
        Assert.True(await GateIsFree(gate, TimeSpan.Zero));
    }

    [Fact]
    public async Task Cancelled_while_scanning_throws_and_gives_the_slot_back_without_native_work()
    {
        var gate = new DecodeMemoryGate();
        var marker = new CountingMarker();
        var slots = new SemaphoreSlim(1, 1);
        using var cts = new CancellationTokenSource();
        // A file the scan would refuse: without the cancellation it would come back unsupported, not throw.
        var refused = Encoding.UTF8.GetBytes(Small("<g>"));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => SvgRenderer.RenderGuardedAsync(() =>
        {
            cts.Cancel();   // lands after the slot is taken and the bytes are read, before the scan
            return refused;
        }, "k.svg", gate, marker, slots, SvgRenderer.Timeout, SvgScanLimits.Default, _ => "rendered", cts.Token));

        Assert.Equal((0, 1), (marker.Entered, slots.CurrentCount));
        Assert.True(await GateIsFree(gate, TimeSpan.Zero));
    }

    // Fix round 1, I1: a marker whose release throws (File.Delete can throw on Windows) still lets the gate lease and the
    // slot go.
    [Fact]
    public async Task A_marker_that_throws_on_release_still_releases_the_lease_and_the_slot()
    {
        var gate = new DecodeMemoryGate();
        var slots = new SemaphoreSlim(1, 1);

        await Assert.ThrowsAsync<IOException>(() => Guarded(SvgFiles.HalfRed(10, 10), gate, new ThrowingMarker(), slots));

        Assert.True(await GateIsFree(gate, TimeSpan.Zero));
        Assert.Equal(1, slots.CurrentCount);
    }

    // An abandoned render releases its marker on its own bare thread: a release that throws there is traced and the lease
    // still goes, instead of ending the process.
    [Fact]
    public async Task An_abandoned_render_whose_marker_throws_traces_it_and_releases_the_lease()
    {
        using var trace = CapturingTraceListener.Attach();
        var gate = new DecodeMemoryGate();
        var marker = new ThrowingMarker();

        var r = await SvgRenderer.RenderGuardedAsync(() => SvgFiles.Slow(), marker.Key, gate, marker, new SemaphoreSlim(1, 1),
            TimeSpan.FromMilliseconds(50), SvgScanLimits.None, _ => "rendered", Ct);

        Assert.Null(r.Value);
        Assert.True(await GateIsFree(gate, TimeSpan.FromSeconds(120)));
        var sw = Stopwatch.StartNew();
        bool Released(string l) => l.Contains(marker.Key, StringComparison.Ordinal) && l.Contains("releasing", StringComparison.Ordinal);
        while (!trace.Lines.Any(Released) && sw.Elapsed < TimeSpan.FromSeconds(10)) await Task.Delay(10, Ct);
        Assert.Contains(trace.Lines, Released);
    }

    // Fix round 1, C1: a file the pre-scan refuses is unsupported (not busy) without any native call: no slot kept, no
    // lease, no marker. One case per rule, with small caps; the same files just under the caps render.
    public static TheoryData<string, string, string> Refusals => new()
    {
        { SvgPreScan.InternalSubset, "<!DOCTYPE svg [<!ENTITY a \"b\">]><svg xmlns=\"http://www.w3.org/2000/svg\" width=\"10\" height=\"10\"><rect width=\"5\" height=\"5\"/></svg>",
            "<!DOCTYPE svg PUBLIC \"-//W3C//DTD SVG 1.1//EN\" \"svg11[1].dtd\"><svg xmlns=\"http://www.w3.org/2000/svg\" width=\"10\" height=\"10\"><rect width=\"5\" height=\"5\"/></svg>" },
        { SvgPreScan.UncheckedEncoding, "<?xml version=\"1.0\" encoding=\"windows-1252\"?>" + Small("<rect width=\"5\" height=\"5\"/>"),
            "<?xml version=\"1.0\" encoding=\"ISO-8859-1\"?>" + Small("<rect width=\"5\" height=\"5\"/>") },
        { SvgPreScan.WhitespaceRun, Small("<rect width=\"5\" height=\"5\"" + new string(' ', SvgPreScan.MaxWhitespaceRun + 1) + "/>"),
            Small("<rect width=\"5\" height=\"5\"" + new string(' ', SvgPreScan.MaxWhitespaceRun) + "/>") },
        { SvgPreScan.Attributes, Small("<rect width=\"5\" height=\"5\"" + string.Concat(Enumerable.Range(0, SvgPreScan.MaxAttributes - 1).Select(i => $" a{i}=\"\"")) + "/>"),
            Small("<rect width=\"5\" height=\"5\"" + string.Concat(Enumerable.Range(0, SvgPreScan.MaxAttributes - 2).Select(i => $" a{i}=\"\"")) + "/>") },
        { SvgPreScan.Undecodable, "<?xml version=\"1.0\" encoding=\"US-ASCII\"?>" + Small("<desc>\u00e9</desc>"), Small("<desc>\u00e9</desc>") },
        { SvgPreScan.ReferenceTooLong, Small("<desc>&#" + new string('0', SvgPreScan.MaxReferenceLength - 2) + "65;</desc>"),
            Small("<desc>&#" + new string('0', SvgPreScan.MaxReferenceLength - 3) + "65;</desc>") },
        { SvgPreScan.Malformed, Small("<g>"), Small("<g/>") },
        { SvgPreScan.Depth, Small("<g><g><g><g/></g></g></g>"), Small("<g><g><g/></g></g>") },
        { SvgPreScan.Elements, Small(string.Concat(Enumerable.Repeat("<rect/>", 8))), Small(string.Concat(Enumerable.Repeat("<rect/>", 7))) },
        { SvgPreScan.UseDrawn, Small("<defs><rect id=\"r\" width=\"5\" height=\"5\"/></defs><use href=\"#r\"/><use href=\"#r\"/><use href=\"#r\"/>"),
            Small("<defs><rect id=\"r\" width=\"5\" height=\"5\"/></defs><use href=\"#r\"/><use href=\"#r\"/>") },
        { SvgPreScan.UseCycle, Small("<g id=\"a\"><use href=\"#a\"/></g>"), Small("<g id=\"a\"/><use href=\"#a\"/>") },
        { SvgPreScan.TextRun, Small("<text y=\"9\">0123456789x</text>"), Small("<text y=\"9\">0123456789</text>") },
        { SvgPreScan.TextChars, Small("<text y=\"9\">01234</text><text>56789</text><text>x</text>"), Small("<text y=\"9\">01234</text><text>56789</text>") },
        { SvgPreScan.FilterPrimitives, Small("<filter id=\"f\"><feOffset/><feOffset/><feOffset/></filter>"), Small("<filter id=\"f\"><feOffset/><feOffset/></filter>") },
        { SvgPreScan.FilterWork, Small("<filter id=\"f\"><feOffset/></filter>" + string.Concat(Enumerable.Repeat("<rect width=\"5\" height=\"5\" filter=\"url(#f)\"/>", 3))),
            Small("<filter id=\"f\"><feOffset/></filter>" + string.Concat(Enumerable.Repeat("<rect width=\"5\" height=\"5\" filter=\"url(#f)\"/>", 2))) },
    };

    private static string Small(string body) => $"<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"10\" height=\"10\">{body}</svg>";

    private static readonly SvgScanLimits SmallCaps = new(MaxDepth: 4, MaxElements: 8, MaxUseDrawn: 2, MaxTextRun: 10, MaxTextChars: 10,
        MaxTextWork: 1_000, MaxFilterPrimitives: 2, MaxFilterWork: 2, MaxPredictedSeconds: 5);

    [Theory]
    [MemberData(nameof(Refusals))]
    public async Task A_refused_svg_reaches_no_native_code_and_one_just_under_the_cap_renders(string rule, string over, string under)
    {
        Assert.Equal(rule, SvgPreScan.Scan(Encoding.UTF8.GetBytes(over), SmallCaps, Ct).Refusal);
        var gate = new DecodeMemoryGate();
        var marker = new CountingMarker();
        var slots = new SemaphoreSlim(1, 1);

        var refused = await Guarded(Encoding.UTF8.GetBytes(over), gate, marker, slots, limits: SmallCaps);
        Assert.Equal((null, false), (refused.Value, refused.Busy));
        Assert.Equal((0, 1), (marker.Entered, slots.CurrentCount));
        Assert.True(await GateIsFree(gate, TimeSpan.Zero));

        var rendered = await Guarded(Encoding.UTF8.GetBytes(under), gate, marker, slots, limits: SmallCaps);
        Assert.Equal(("10x10", false), (rendered.Value, rendered.Busy));
    }

    // The two worst cases round 0 measured (one <text> of 5M characters ran 16 GB out; one of 100k took over 100 s) are
    // refused before any native call, under the default caps.
    [Theory]
    [InlineData(5_000_000)]
    [InlineData(100_000)]
    public async Task Measured_worst_text_cases_reach_no_native_code(int chars)
    {
        var marker = new CountingMarker();
        var svg = Encoding.UTF8.GetBytes(Small($"<text x=\"0\" y=\"9\">{new string('x', chars)}</text>"));

        var r = await Guarded(svg, new DecodeMemoryGate(), marker);

        Assert.Equal((null, false), (r.Value, r.Busy));
        Assert.Equal(0, marker.Entered);
        Assert.Null(SvgRenderer.Render(svg, 1024, SvgRenderer.Timeout));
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
    // (5.6 MB) 210 MB, 200k 466 MB, 100k uses of one rect 232 MB, one path of 1M segments (8.4 MB) 207 MB; 32 filter
    // primitives kept for one merge 186 MB; one text run of 2,000 characters 57 MB; 100,000 characters in short runs 59 MB.
    // The lease weighs at least that, and a 100k-element SVG still fits the default 1 GiB budget.
    [Theory]
    [InlineData("rect", 100_000, 210)]
    [InlineData("rect", 199_999, 466)]
    [InlineData("use", 100_000, 232)]
    [InlineData("path", 1_000_000, 207)]
    [InlineData("filter", 31, 186)]
    [InlineData("run", 2_000, 57)]
    [InlineData("text", 5_000, 59)]
    public void Estimate_covers_the_measured_peak(string kind, int count, long measuredMiB)
    {
        var svg = kind switch
        {
            "rect" => SvgFiles.ManyElements(count),
            "use" => Encoding.UTF8.GetBytes(Small("<defs><rect id=\"r\" width=\"5\" height=\"5\"/></defs>"
                                                  + string.Concat(Enumerable.Range(0, count).Select(i => $"<use href=\"#r\" x=\"{i % 1000}\" y=\"{i / 1000 % 1000}\"/>")))),
            "filter" => Encoding.UTF8.GetBytes(Small("<filter id=\"f\" x=\"-1\" y=\"-1\" width=\"3\" height=\"3\">"
                                                     + string.Concat(Enumerable.Range(0, count).Select(i => $"<feOffset dx=\"{i % 7}\" result=\"r{i}\"/>"))
                                                     + "<feMerge>" + string.Concat(Enumerable.Range(0, count).Select(i => $"<feMergeNode in=\"r{i}\"/>"))
                                                     + "</feMerge></filter><rect width=\"10\" height=\"10\" filter=\"url(#f)\"/>")),
            "run" => Encoding.UTF8.GetBytes(Small($"<text>{new string('x', count)}</text>")),
            "text" => Encoding.UTF8.GetBytes(Small(string.Concat(Enumerable.Repeat("<text>lorem ipsum dolor si</text>", count)))),
            _ => Encoding.UTF8.GetBytes("<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"1000\" height=\"1000\"><path d=\"M0 0"
                                        + string.Concat(Enumerable.Range(0, count).Select(i => $" L{i % 997} {i % 991}")) + "\"/></svg>"),
        };

        var scan = SvgPreScan.Scan(svg, SvgScanLimits.Default, Ct);
        Assert.Null(scan.Refusal);
        var estimate = SvgRenderer.EstimateBytes(svg, scan);
        Assert.True(estimate >= measuredMiB << 20, $"{estimate >> 20} MiB");
        if (count == 100_000 && kind == "rect")
        {
            Assert.True(estimate <= new DecodeMemoryGate().BudgetBytes);
        }
    }

    // Text weighs the estimate: every character, and the longest run (librsvg shapes a run as one piece).
    [Fact]
    public void Text_characters_weigh_the_estimate()
    {
        var none = Encoding.UTF8.GetBytes(Small("<text>a</text>"));
        var one = Encoding.UTF8.GetBytes(Small($"<text>{new string('x', 2_000)}</text>"));
        var many = Encoding.UTF8.GetBytes(Small(string.Concat(Enumerable.Repeat("<text>0123456789</text>", 200))));

        Assert.True(Estimate(one) - Estimate(none) >= 2_000L * 8 * 1024);
        Assert.True(Estimate(many) - Estimate(none) >= 2_000L * 256 + 200L * 2048);
    }

    /// <summary>A marker whose release throws, as a <c>File.Delete</c> of the marker file can on Windows.</summary>
    private sealed class ThrowingMarker : IDecodeMarker
    {
        public string Key { get; } = $"throwing-{Guid.NewGuid():N}.svg";

        public IDisposable Enter(string key) => new Exit();

        private sealed class Exit : IDisposable
        {
            public void Dispose() => throw new IOException("The process cannot access the file because it is being used by another process.");
        }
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
