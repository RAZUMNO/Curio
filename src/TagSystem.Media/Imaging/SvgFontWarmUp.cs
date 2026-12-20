using System.Diagnostics;

namespace TagSystem.Media.Imaging;

/// <summary>
/// Makes the font machinery warm before the first timed SVG render of the process (ts-ahp.31). The first text layout
/// builds fontconfig's font cache when the machine has none yet: the bundled libvips (NetVips.Native 8.18.8: librsvg,
/// pango, fontconfig, all in one DLL on Windows) scans <c>C:\Windows\Fonts</c> and the user's font folder with its built-in
/// configuration and writes the cache under <c>%LOCALAPPDATA%\fontconfig\cache</c>. On a fresh Windows runner that took
/// longer than <see cref="SvgRenderer.Timeout"/>, so the first SVG with text was abandoned and stored unsupported.
/// <para>So every guarded render first waits for one tiny text render (<see cref="TextSvg"/>) that has no render timeout,
/// only a long <see cref="Cap"/>; the render's own clock (its slot wait and its timeout) starts after that. The warm-up runs
/// once per process, started by the first caller (or by the App at library open, <see cref="MediaAnalyzer.WarmUpSvgFontsAsync"/>)
/// and shared by everyone else. It takes a render slot and a gate lease like any render (from the caller that started it),
/// but no quarantine marker: the SVG is the app's own, not a user's file. A warm-up that renders nothing, finds no slot or
/// lease within the cap, or runs past it is traced, and renders go ahead (a warm-up past its cap is abandoned like a render
/// past its timeout and keeps its slot and lease until librsvg returns). Every outcome is traced with its duration.</para>
/// </summary>
internal sealed class SvgFontWarmUp
{
    /// <summary>How long renders wait for the warm-up at most: building the font cache of a machine with many fonts.</summary>
    public static readonly TimeSpan Cap = TimeSpan.FromMinutes(2);

    /// <summary>One line of text in the default font: the first layout loads fontconfig's configuration and cache.</summary>
    public static readonly byte[] TextSvg =
        "<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"40\" height=\"10\"><text x=\"0\" y=\"9\" font-size=\"9\">Ag 1</text></svg>"u8.ToArray();

    /// <summary>The process' warm-up, the one production renders wait for.</summary>
    public static SvgFontWarmUp Shared { get; } = new("font warm-up", Cap, TextSvg);

    private readonly TimeSpan _cap;
    private readonly byte[] _svg;
    private readonly Lock _lock = new();
    private Task<Result>? _ready;

    /// <param name="name">Names the warm-up in its trace lines.</param>
    /// <param name="cap">How long renders wait for it at most.</param>
    /// <param name="svg">What it renders.</param>
    internal SvgFontWarmUp(string name, TimeSpan cap, byte[] svg) => (Name, _cap, _svg) = (name, cap, svg);

    public string Name { get; }

    /// <summary>Test seam: called with the render when the cap fires, just before the warm-up abandons it.</summary>
    internal Action<SvgRenderer.RenderJob>? CapFired { get; init; }

    /// <summary>How the warm-up ended: <see cref="Ready"/> when the SVG rendered within the cap, and how long it took.</summary>
    public readonly record struct Result(bool Ready, TimeSpan Elapsed);

    /// <summary>
    /// The warm-up, started by the first call with that caller's <paramref name="gate"/> and <paramref name="slots"/> (later
    /// callers share it and their arguments are not used). Completes when the SVG has rendered, rendered nothing, or the cap
    /// has passed; never faults and is never cancelled (callers stop waiting with <see cref="Task.WaitAsync(CancellationToken)"/>).
    /// </summary>
    public Task<Result> WhenReady(DecodeMemoryGate gate, SemaphoreSlim slots)
    {
        ArgumentNullException.ThrowIfNull(gate);
        ArgumentNullException.ThrowIfNull(slots);
        lock (_lock)
        {
            return _ready ??= Task.Run(() => RunAsync(gate, slots));
        }
    }

    private async Task<Result> RunAsync(DecodeMemoryGate gate, SemaphoreSlim slots)
    {
        var clock = Stopwatch.StartNew();
        using var cap = new CancellationTokenSource(_cap);
        var slotHeld = false;   // until the render thread owns it
        SvgRenderer.Hold? hold = null;
        try
        {
            await slots.WaitAsync(cap.Token).ConfigureAwait(false);
            slotHeld = true;
            var peak = Math.Min(SvgRenderer.EstimateBytes(_svg, SvgPreScan.Scan(_svg, SvgScanLimits.None, cap.Token)), gate.BudgetBytes);
            hold = new SvgRenderer.Hold(await gate.EnterAsync(peak, cap.Token).ConfigureAwait(false));
            var job = SvgRenderer.RenderJob.Start(_svg, SvgRenderer.RenderSide, Name, hold, slots);
            slotHeld = false;
            var rest = _cap - clock.Elapsed;
            if (!await job.WaitOrAbandonAsync(rest > TimeSpan.Zero ? rest : TimeSpan.Zero, CancellationToken.None, CapFired).ConfigureAwait(false))
            {
                hold = null;   // the render thread releases it when it ends
                return Traced(false, clock, s => $"SVG: {Name} still running after {s:0.0} s (its cap is {_cap.TotalSeconds:0.#} s); renders go ahead (it runs on until librsvg returns)");
            }

            using var rendering = job.Take();
            return rendering is null
                ? Traced(false, clock, s => $"SVG: {Name} rendered nothing after {s:0.0} s; renders go ahead")
                : Traced(true, clock, s => $"SVG: {Name} done in {s:0.0} s");
        }
        catch (OperationCanceledException)
        {
            return Traced(false, clock, s => $"SVG: {Name} found no free render slot or gate lease after {s:0.0} s (its cap is {_cap.TotalSeconds:0.#} s); renders go ahead");
        }
        catch (Exception e)
        {
            return Traced(false, clock, s => $"SVG: {Name} failed after {s:0.0} s; renders go ahead: {e}");
        }
        finally
        {
            try
            {
                hold?.Dispose();
            }
            finally
            {
                if (slotHeld)
                {
                    slots.Release();
                }
            }
        }
    }

    /// <summary>Traces how the warm-up ended; <paramref name="line"/> gets the seconds it took.</summary>
    private static Result Traced(bool ready, Stopwatch clock, Func<double, string> line)
    {
        var elapsed = clock.Elapsed;
        if (ready)
        {
            Trace.TraceInformation(line(elapsed.TotalSeconds));
        }
        else
        {
            Trace.TraceWarning(line(elapsed.TotalSeconds));
        }

        return new Result(ready, elapsed);
    }
}
