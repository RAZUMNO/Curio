using System.Diagnostics;
using TagSystem.Media.Imaging;
using TagSystem.TestSupport;

namespace TagSystem.Media.Tests;

// ts-ahp.31: on a machine with no font cache yet (Windows CI), the first text layout builds fontconfig's cache, which took
// longer than the 10 s render timeout. So a render waits for one untimed warm-up render per process before its own clock
// starts. Every test here uses its own warm-up; the shared one ran once, before any test (SvgFontWarmUpFixture).
public sealed class SvgFontWarmUpTests
{
    static SvgFontWarmUpTests() => VipsSetup.EnsureInitialized();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static SvgFontWarmUp WarmUp(byte[] svg, TimeSpan? cap = null) => new($"warm-up-{Guid.NewGuid():N}", cap ?? TimeSpan.FromSeconds(60), svg);

    // The trace line names the warm-up and gives the measured time right after the outcome ("done in 2.5 s").
    private static bool TracedWithDuration(CapturingTraceListener trace, SvgFontWarmUp warmUp, SvgFontWarmUp.Result result, string outcome) =>
        trace.Lines.Any(l => l.Contains(warmUp.Name, StringComparison.Ordinal) && l.Contains($"{outcome} {result.Elapsed.TotalSeconds:0.0} s", StringComparison.Ordinal));

    private static Task<SvgRenderer.Guarded<string>> Render(SvgFontWarmUp warmUp, SemaphoreSlim slots, TimeSpan timeout, Func<SvgRenderer.SvgRendering, string?>? use = null,
        DecodeMemoryGate? gate = null, CancellationToken? ct = null) =>
        SvgRenderer.RenderGuardedAsync(() => SvgFiles.HalfRed(10, 10), "k.svg", gate ?? new DecodeMemoryGate(), new RecordingMarker(), slots, timeout,
            SvgScanLimits.Default, warmUp, use ?? (r => $"{r.Width}x{r.Height}"), ct ?? Ct);

    private static async Task<bool> GateIsFree(DecodeMemoryGate gate, TimeSpan wait)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var all = gate.EnterAsync(gate.BudgetBytes, cts.Token);
        if (!all.IsCompleted) cts.CancelAfter(wait);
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

    private static async Task Until(Func<bool> condition, TimeSpan within)
    {
        var sw = Stopwatch.StartNew();
        while (!condition() && sw.Elapsed < within) await Task.Delay(5, Ct);
        Assert.True(condition(), $"not within {within}");
    }

    [Fact]
    public async Task The_warm_up_runs_once_and_concurrent_callers_share_it()
    {
        using var trace = CapturingTraceListener.Attach();
        var warmUp = WarmUp(SvgFontWarmUp.TextSvg);
        var gate = new DecodeMemoryGate();
        var slots = new SemaphoreSlim(2, 2);

        var calls = new Task<SvgFontWarmUp.Result>[8];
        Parallel.For(0, calls.Length, i => calls[i] = warmUp.WhenReady(gate, slots));
        var result = await calls[0].WaitAsync(TimeSpan.FromSeconds(120), Ct);

        Assert.All(calls, c => Assert.Same(calls[0], c));
        Assert.Same(calls[0], warmUp.WhenReady(new DecodeMemoryGate(), new SemaphoreSlim(1, 1)));
        Assert.True(result.Ready, $"{result}");
        Assert.Single(trace.Lines, l => l.Contains(warmUp.Name, StringComparison.Ordinal));
        Assert.Contains(trace.Lines, l => l.Contains(warmUp.Name, StringComparison.Ordinal) && l.Contains($"{result.Elapsed.TotalSeconds:0.0} s", StringComparison.Ordinal));
        Assert.Equal(2, slots.CurrentCount);
        Assert.True(await GateIsFree(gate, TimeSpan.Zero));
    }

    // "Like any render": the warm-up holds a render slot and a gate lease while librsvg runs, and gives both back.
    [Fact]
    public async Task The_warm_up_takes_a_slot_and_a_gate_lease_and_gives_both_back()
    {
        var warmUp = WarmUp(SvgFiles.Slow());
        var gate = new DecodeMemoryGate();
        var slots = new SemaphoreSlim(1, 1);

        var ready = warmUp.WhenReady(gate, slots);
        // The slot comes first, the lease after the pre-scan: wait until the gate is held too.
        var sw = Stopwatch.StartNew();
        while (await GateIsFree(gate, TimeSpan.Zero) && sw.Elapsed < TimeSpan.FromSeconds(30)) await Task.Delay(5, Ct);
        Assert.Equal(0, slots.CurrentCount);
        Assert.False(await GateIsFree(gate, TimeSpan.Zero));
        Assert.False(ready.IsCompleted);

        Assert.True((await ready.WaitAsync(TimeSpan.FromSeconds(120), Ct)).Ready);
        Assert.Equal(1, slots.CurrentCount);
        Assert.True(await GateIsFree(gate, TimeSpan.Zero));
    }

    // The render's own clock (its slot wait and its render timeout) starts after the warm-up: with one slot and a timeout
    // far shorter than the warm-up, the render still runs.
    [Fact]
    public async Task A_render_starts_its_timeout_only_after_the_warm_up()
    {
        var warmUp = WarmUp(SvgFiles.Slow());
        var slots = new SemaphoreSlim(1, 1);
        var warmedBeforeRender = false;

        var r = await Render(warmUp, slots, TimeSpan.FromMilliseconds(300), use: rendering =>
        {
            warmedBeforeRender = warmUp.WhenReady(new DecodeMemoryGate(), slots).IsCompleted;
            return $"{rendering.Width}x{rendering.Height}";
        }).WaitAsync(TimeSpan.FromSeconds(120), Ct);

        Assert.Equal(("10x10", false), (r.Value, r.Busy));
        Assert.True(warmedBeforeRender);
        Assert.True((await warmUp.WhenReady(new DecodeMemoryGate(), slots)).Ready);
        Assert.Equal(1, slots.CurrentCount);
    }

    [Fact]
    public async Task A_render_waiting_for_the_warm_up_can_be_cancelled()
    {
        var warmUp = WarmUp(SvgFiles.Slow());
        var slots = new SemaphoreSlim(1, 1);
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));
        var reads = 0;

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => SvgRenderer.RenderGuardedAsync(() => { reads++; return SvgFiles.HalfRed(10, 10); },
            "k.svg", new DecodeMemoryGate(), new RecordingMarker(), slots, SvgRenderer.Timeout, SvgScanLimits.Default, warmUp, r => "rendered", cts.Token)
            .WaitAsync(TimeSpan.FromSeconds(5), Ct));

        Assert.Equal(0, reads);
        await warmUp.WhenReady(new DecodeMemoryGate(), slots).WaitAsync(TimeSpan.FromSeconds(120), Ct);   // it ran on
        Assert.Equal(1, slots.CurrentCount);
    }

    [Fact]
    public async Task A_warm_up_that_renders_nothing_is_traced_and_renders_go_ahead()
    {
        using var trace = CapturingTraceListener.Attach();
        var warmUp = WarmUp("not an svg at all"u8.ToArray());
        var slots = new SemaphoreSlim(1, 1);

        var r = await Render(warmUp, slots, SvgRenderer.Timeout).WaitAsync(TimeSpan.FromSeconds(30), Ct);

        Assert.Equal(("10x10", false), (r.Value, r.Busy));
        Assert.False((await warmUp.WhenReady(new DecodeMemoryGate(), slots)).Ready);
        Assert.Contains(trace.Lines, l => l.Contains(warmUp.Name, StringComparison.Ordinal) && l.Contains("nothing", StringComparison.Ordinal));
        Assert.Equal(1, slots.CurrentCount);
    }

    // Past its cap the warm-up is abandoned like a render past its timeout: renders go ahead, and the warm-up keeps its slot
    // and its lease until librsvg returns.
    [Fact]
    public async Task A_warm_up_past_its_cap_is_traced_and_renders_go_ahead()
    {
        using var trace = CapturingTraceListener.Attach();
        var warmUp = WarmUp(SvgFiles.Slow(), cap: TimeSpan.FromMilliseconds(100));
        var gate = new DecodeMemoryGate();
        var slots = new SemaphoreSlim(2, 2);
        var sw = Stopwatch.StartNew();

        var result = await warmUp.WhenReady(gate, slots).WaitAsync(TimeSpan.FromSeconds(30), Ct);

        Assert.False(result.Ready);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(1.5), $"took {sw.Elapsed}");
        Assert.True(TracedWithDuration(trace, warmUp, result, "still running after"), string.Join("\n", trace.Lines));
        var r = await Render(warmUp, slots, SvgRenderer.Timeout, gate: gate).WaitAsync(TimeSpan.FromSeconds(30), Ct);
        Assert.Equal(("10x10", false), (r.Value, r.Busy));
        Assert.True(await GateIsFree(gate, TimeSpan.FromSeconds(120)));
        await Until(() => slots.CurrentCount == 2, TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task A_warm_up_with_no_free_slot_within_its_cap_does_not_block_renders_forever()
    {
        using var trace = CapturingTraceListener.Attach();
        var warmUp = WarmUp(SvgFontWarmUp.TextSvg, cap: TimeSpan.FromMilliseconds(100));
        var slots = new SemaphoreSlim(0, 1);

        var result = await warmUp.WhenReady(new DecodeMemoryGate(), slots).WaitAsync(TimeSpan.FromSeconds(30), Ct);
        var r = await Render(warmUp, slots, TimeSpan.FromMilliseconds(50)).WaitAsync(TimeSpan.FromSeconds(30), Ct);

        Assert.False(result.Ready);
        Assert.True(TracedWithDuration(trace, warmUp, result, "gate lease after"), string.Join("\n", trace.Lines));
        Assert.Equal((null, true), (r.Value, r.Busy));
        Assert.Equal(0, slots.CurrentCount);
    }

    // The render finishes exactly when the cap fires (the seam lets the job finish before the warm-up tries to abandon it):
    // the render is the warm-up's, so it counts as ready, is disposed, and the slot and the lease come back.
    [Fact]
    public async Task A_warm_up_that_finishes_as_its_cap_fires_is_ready_and_gives_its_slot_and_lease_back()
    {
        using var trace = CapturingTraceListener.Attach();
        var capFired = 0;
        var warmUp = new SvgFontWarmUp($"warm-up-{Guid.NewGuid():N}", TimeSpan.FromMilliseconds(100), SvgFiles.Slow())
        {
            CapFired = job =>
            {
                capFired++;
                job.Done.Task.Wait(TimeSpan.FromSeconds(120));
            },
        };
        var gate = new DecodeMemoryGate();
        var slots = new SemaphoreSlim(1, 1);

        var result = await warmUp.WhenReady(gate, slots).WaitAsync(TimeSpan.FromSeconds(150), Ct);

        Assert.Equal(1, capFired);
        Assert.True(result.Ready, $"{result}; {string.Join("\n", trace.Lines)}");
        Assert.True(TracedWithDuration(trace, warmUp, result, "done in"), string.Join("\n", trace.Lines));
        Assert.DoesNotContain(trace.Lines, l => l.Contains(warmUp.Name, StringComparison.Ordinal)
            && (l.Contains("no free render slot", StringComparison.Ordinal) || l.Contains("abandoned", StringComparison.Ordinal)));
        Assert.Equal(1, slots.CurrentCount);
        Assert.True(await GateIsFree(gate, TimeSpan.Zero));
    }

    // Anything else that goes wrong (here: the slots the first caller passed are already disposed) is traced with its
    // duration, and renders go ahead.
    [Fact]
    public async Task A_warm_up_that_throws_is_traced_and_renders_go_ahead()
    {
        using var trace = CapturingTraceListener.Attach();
        var warmUp = WarmUp(SvgFontWarmUp.TextSvg);
        var disposed = new SemaphoreSlim(1, 1);
        disposed.Dispose();

        var result = await warmUp.WhenReady(new DecodeMemoryGate(), disposed).WaitAsync(TimeSpan.FromSeconds(30), Ct);
        var slots = new SemaphoreSlim(1, 1);
        var r = await Render(warmUp, slots, SvgRenderer.Timeout).WaitAsync(TimeSpan.FromSeconds(30), Ct);

        Assert.False(result.Ready);
        Assert.True(TracedWithDuration(trace, warmUp, result, "failed after"), string.Join("\n", trace.Lines));
        Assert.Contains(trace.Lines, l => l.Contains(warmUp.Name, StringComparison.Ordinal) && l.Contains(nameof(ObjectDisposedException), StringComparison.Ordinal));
        Assert.Equal(("10x10", false), (r.Value, r.Busy));
        Assert.Equal(1, slots.CurrentCount);
    }

    // The real warm-up (the process' shared one, run by SvgFontWarmUpFixture before any test): the text renders within
    // the cap. On a fresh Windows runner this is where the font cache gets built; the message carries how long it took.
    [Fact]
    public async Task The_shared_warm_up_renders_text_within_its_cap()
    {
        var result = await SvgFontWarmUp.Shared.WhenReady(new DecodeMemoryGate(), new SemaphoreSlim(1, 1)).WaitAsync(SvgFontWarmUp.Cap, Ct);

        TestContext.Current.SendDiagnosticMessage($"SVG font warm-up (the first text render of this process): {(result.Ready ? "ready" : "NOT ready")} after {result.Elapsed.TotalSeconds:0.0} s");
        Assert.True(result.Ready, $"{result}");
        Assert.True(result.Elapsed < SvgFontWarmUp.Cap);
    }
}
