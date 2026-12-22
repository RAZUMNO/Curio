using System.Diagnostics;
using NetVips;
using Curio.Core.Import;

namespace Curio.Media.Imaging;

/// <summary>
/// Renders an SVG from memory (spec §7.6): libvips' <c>svgload_buffer</c> (librsvg), never the file-path loader, so the SVG
/// has no base URI and librsvg loads no other file (<see cref="VipsSetup.SvgRendering"/>). One render, longest side
/// <see cref="RenderSide"/> px whatever the SVG's own size, transparency flattened onto white, feeds the pHash and every
/// thumbnail. No pixel hash: the picture depends on the render size and the installed fonts. The only way in for production
/// code is the guarded render (<see cref="RenderGuardedAsync{T}"/>), which <see cref="MediaAnalyzer"/> and
/// <see cref="ThumbnailMaker"/> use.
/// <para>Pre-scan (user decision 2026-12-19, "Pre-scan, then draw in app"): before any native call, <see cref="SvgPreScan"/>
/// refuses the SVG shapes measured to take librsvg far past the timeout or the memory budget (any internal DTD subset, deep
/// nesting, long text runs, too many elements, filters or uses, malformed XML) and every <c>data:</c> reference that is not
/// a picture within the pixel limit (<see cref="SvgReferences"/>); the file is then unsupported. The scan runs in
/// time linear in the file and stops at <see cref="SvgScanLimits.MaxScanTime"/> (the file is then unsupported too). The scan
/// narrows the risk; it does not remove it: a file it lets through can still run long or, at worst, run the process out of
/// memory.</para>
/// <para>Fonts: every render first waits for the process' font warm-up (<see cref="SvgFontWarmUp"/>), one untimed text
/// render that builds fontconfig's cache on a machine that has none yet, so the first SVGs with text are not abandoned at
/// the timeout while the cache is built (ts-ahp.31).</para>
/// <para>Time: the render runs on its own thread, and the caller stops waiting after the timeout (<see cref="Timeout"/>);
/// the file is then unsupported. The render is abandoned, not stopped: libvips cannot interrupt librsvg (its kill flag is
/// looked at between tiles, and librsvg draws the whole picture in one call; measured with libvips 8.18.8 and librsvg 2.63,
/// a kill set at 0.3 s took effect when the 20 s render ended), so an abandoned render keeps running in native code until
/// librsvg is done. Until then it keeps its gate lease and its quarantine marker, so its memory stays counted and a crash it
/// causes still quarantines the file, and it holds one of <see cref="Slots"/>, so at most that many cores are ever busy with
/// SVG renders.</para>
/// <para>Memory: parsing builds librsvg's tree, which takes far more than the file (<see cref="EstimateBytes"/>). The bytes
/// of an SVG waiting for its gate lease are read but not counted by the gate; at most <see cref="Slots"/> such buffers (each
/// at most <see cref="MaxBytes"/>) exist at once, since the slot is taken before the file is read.</para>
/// </summary>
public static class SvgRenderer
{
    /// <summary>Larger SVG files are unsupported without being read.</summary>
    public const long MaxBytes = 64L << 20;

    /// <summary>The longest side of the one render every pHash and thumbnail of an SVG comes from.</summary>
    public const int RenderSide = 1024;

    /// <summary>How long a render (parse and draw) is waited for before it is abandoned and the file is unsupported.</summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    /// <summary>
    /// SVG renders that may be in native code at once, abandoned ones included (<see cref="SharedSlots"/>). A render that
    /// finds none free within its timeout is busy (<see cref="Guarded{T}.Busy"/>): renders end within the timeout unless
    /// abandoned, so only renders that ran past it keep others waiting.
    /// </summary>
    internal static readonly int Slots = Math.Max(2, Environment.ProcessorCount / 2);

    /// <summary>The process' render slots; tests give the analyzer and the thumbnail maker their own.</summary>
    internal static SemaphoreSlim SharedSlots { get; } = new(Slots, Slots);

    /// <summary>One RGBA canvas of the render: 1,024 x 1,024 x 4 bytes.</summary>
    private const long Canvas = (long)RenderSide * RenderSide * 4;

    /// <summary>The outcome of a guarded render: the value, or null with <see cref="Busy"/> telling "no slot now" from "cannot render".</summary>
    internal readonly record struct Guarded<T>(T? Value, bool Busy) where T : class;

    /// <summary>
    /// Renders <paramref name="svg"/> with its longest side <paramref name="longestSide"/> px, flattened onto white (3 bands,
    /// 8-bit sRGB, in memory), for tests only: no gate, no marker and no slot. Null when it cannot be rendered: over
    /// <see cref="MaxBytes"/>, refused by the pre-scan under <paramref name="limits"/> (the default caps when null), broken,
    /// zero-sized, or not done within <paramref name="timeout"/> (the render is then abandoned, see the class remarks). Like
    /// the guarded render, it waits for the process' font warm-up (<see cref="SvgFontWarmUp.Shared"/>) before its clock starts.
    /// </summary>
    internal static Image? Render(byte[] svg, int longestSide, TimeSpan timeout, SvgScanLimits? limits = null)
    {
        ArgumentNullException.ThrowIfNull(svg);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(longestSide);
        if (svg.Length > MaxBytes || SvgPreScan.Scan(svg, limits ?? SvgScanLimits.Default, CancellationToken.None).Refusal is not null)
        {
            return null;
        }

        SvgFontWarmUp.Shared.WhenReady(new DecodeMemoryGate(), new SemaphoreSlim(1, 1)).GetAwaiter().GetResult();
        var job = RenderJob.Start(svg, longestSide, "", hold: null, slots: null);
        if (!job.Done.Task.Wait(timeout) && job.TryAbandon())
        {
            return null;
        }

        using var rendering = job.Take();
        return rendering?.Detach();
    }

    /// <summary>
    /// The render under the analysis' rules (spec §9.3), shared by <see cref="MediaAnalyzer"/> and <see cref="ThumbnailMaker"/>,
    /// in this order, never holding the marker while waiting:
    /// <list type="number">
    /// <item>the font warm-up (<paramref name="warmUp"/>, started with <paramref name="gate"/> and <paramref name="slots"/> if no
    /// one has started it yet), waited for holding nothing and with no timeout of its own (the warm-up has its cap), so the
    /// render's clock starts only after it;</item>
    /// <item>a slot of <paramref name="slots"/>, waited for at most <paramref name="timeout"/>; none: busy, nothing read;</item>
    /// <item><paramref name="read"/> gives the bytes (null: unsupported);</item>
    /// <item>the pre-scan under <paramref name="limits"/> on the caller's thread, still holding the slot (refused, or over its
    /// <see cref="SvgScanLimits.MaxScanTime"/>: unsupported, no native call; <paramref name="ct"/> cancels it);</item>
    /// <item>one <see cref="DecodeMemoryGate"/> lease weighted by <see cref="EstimateBytes"/> (over the gate's whole budget:
    /// unsupported);</item>
    /// <item>the marker for <paramref name="markerKey"/>, and the render on its own thread, waited for at most
    /// <paramref name="timeout"/> (past it: abandoned, unsupported);</item>
    /// <item><paramref name="use"/> on the caller's thread with the render, still under the lease and the marker.</item>
    /// </list>
    /// The render thread gives the slot back when native code returns. An abandoned render keeps the slot, the marker and the
    /// lease until then, and releases them itself; cancellation while it runs abandons it the same way, then throws. The
    /// marker is released before the lease, and the lease (and the slot) even when releasing the marker throws.
    /// </summary>
    internal static async Task<Guarded<T>> RenderGuardedAsync<T>(Func<byte[]?> read, string markerKey, DecodeMemoryGate gate, IDecodeMarker marker,
        SemaphoreSlim slots, TimeSpan timeout, SvgScanLimits limits, SvgFontWarmUp warmUp, Func<SvgRendering, T?> use, CancellationToken ct) where T : class
    {
        ArgumentNullException.ThrowIfNull(warmUp);
        ct.ThrowIfCancellationRequested();
        await warmUp.WhenReady(gate, slots).WaitAsync(ct).ConfigureAwait(false);
        if (!await slots.WaitAsync(timeout, ct).ConfigureAwait(false))
        {
            Trace.TraceWarning($"SVG: no render slot freed within {timeout.TotalSeconds:0.#} s for '{markerKey}' (renders past their timeout are still running); analysed again later");
            return new Guarded<T>(null, Busy: true);
        }

        var slotHeld = true;   // until the render thread owns it
        Hold? hold = null;
        try
        {
            if (read() is not { } svg || svg.Length > MaxBytes)
            {
                return default;
            }

            var scan = SvgPreScan.Scan(svg, limits, ct);
            if (scan.Refusal is { } refusal)
            {
                Trace.TraceWarning($"SVG: '{markerKey}' is not rendered: the pre-scan refused it ({refusal})");
                return default;
            }

            var peak = EstimateBytes(svg, scan);
            if (peak > gate.BudgetBytes)
            {
                return default;
            }

            hold = new Hold(await gate.EnterAsync(peak, ct).ConfigureAwait(false));
            hold.Marker = marker.Enter(markerKey);
            var job = RenderJob.Start(svg, RenderSide, markerKey, hold, slots);
            slotHeld = false;

            if (!await job.WaitOrAbandonAsync(timeout, ct).ConfigureAwait(false))
            {
                hold = null;   // the render thread releases it when it ends
                ct.ThrowIfCancellationRequested();
                Trace.TraceWarning($"SVG: '{markerKey}' did not render within {timeout.TotalSeconds:0.#} s; abandoned (it runs on until librsvg returns)");
                return default;
            }

            using var rendering = job.Take();
            ct.ThrowIfCancellationRequested();
            return new Guarded<T>(rendering is null ? null : use(rendering), Busy: false);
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

    /// <summary>The guarded render of bytes already in memory (<see cref="RenderGuardedAsync{T}(Func{byte[]?}, string, DecodeMemoryGate, IDecodeMarker, SemaphoreSlim, TimeSpan, SvgScanLimits, SvgFontWarmUp, Func{SvgRendering, T?}, CancellationToken)"/>).</summary>
    internal static Task<Guarded<T>> RenderGuardedAsync<T>(byte[] svg, string markerKey, DecodeMemoryGate gate, IDecodeMarker marker,
        SemaphoreSlim slots, TimeSpan timeout, SvgScanLimits limits, SvgFontWarmUp warmUp, Func<SvgRendering, T?> use, CancellationToken ct) where T : class =>
        RenderGuardedAsync(() => svg, markerKey, gate, marker, slots, timeout, limits, warmUp, use, ct);

    /// <summary>
    /// The file's bytes when it is at most <see cref="MaxBytes"/> long, else null (nothing is read); null too when it cannot
    /// be read.
    /// </summary>
    internal static byte[]? ReadCapped(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1, FileOptions.SequentialScan);
            if (stream.Length > MaxBytes)
            {
                return null;
            }

            var bytes = new byte[stream.Length];
            stream.ReadExactly(bytes);
            return stream.ReadByte() < 0 ? bytes : null;   // grown since: not what was measured
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning($"SVG: cannot read '{path}': {e.Message}");
            return null;
        }
    }

    /// <summary>
    /// Estimated peak memory of one render of an SVG the pre-scan passed, from measurements with librsvg 2.63 and libvips
    /// 8.18.8 (peak resident memory at 1,024 px): 100k <c>&lt;rect&gt;</c> elements (5.6 MB) took 210 MB, 200k 466 MB, 500k
    /// empty <c>&lt;g/&gt;</c> (1.9 MB) 637 MB, one path of 1M segments (8.4 MB) 207 MB; 32 filter primitives whose results
    /// one merge keeps 186 MB (4.1 MiB each); one text run of 4,000 characters 25 MB over an empty render, 100,000 characters
    /// in short runs 14 MB. So: 2 KiB for every element (measured 1.3 to 2.1 KiB each) plus 32 bytes for every byte of the
    /// file (attribute and path data: measured up to 25), 5 MiB for every filter primitive, 8 KiB for every character of the
    /// longest text run plus 256 bytes for every text character, plus four canvases (librsvg's surface, libvips' copy, the
    /// flattened image, the render in memory) and 64 MiB for the intermediate surfaces librsvg pushes for group opacity,
    /// masks and filters (16 canvases; 64 nested masks measured 18 MB); and 12 bytes for every pixel of every embedded
    /// picture (decoded and held as a surface: 8,000 x 8,000 measured 737 MB in all, 16,000 x 16,000 2.8 GB). A render that runs out of memory anyway crashes the
    /// process, and the marker then quarantines the file.
    /// </summary>
    internal static long EstimateBytes(ReadOnlySpan<byte> svg, SvgScan scan)
    {
        ArgumentNullException.ThrowIfNull(scan);
        return 4 * Canvas + (64L << 20)
               + scan.Elements * 2048 + (long)svg.Length * 32
               + scan.FilterPrimitives * (5L << 20)
               + scan.LongestTextRun * 8192L + scan.TextChars * 256
               + Math.Min(scan.ImagePixels, long.MaxValue / 24) * 12;
    }

    /// <summary>A render: the flattened image (longest side the size asked for) and the SVG's own size (libvips' header at scale 1).</summary>
    internal sealed class SvgRendering(Image image, int width, int height) : IDisposable
    {
        public Image Image { get; private set; } = image;
        public int Width { get; } = width;
        public int Height { get; } = height;

        /// <summary>Hands the image to the caller, who disposes it.</summary>
        public Image Detach()
        {
            var image = Image;
            Image = null!;
            return image;
        }

        public void Dispose() => Image?.Dispose();
    }

    /// <summary>
    /// The marker (once entered) and the gate lease of a render, released in that order, once; the lease is released even
    /// when releasing the marker throws (deleting a marker file can fail on Windows), and that exception then propagates.
    /// </summary>
    internal sealed class Hold(IDisposable lease) : IDisposable
    {
        public IDisposable? Marker { get; set; }

        public void Dispose()
        {
            try
            {
                Marker?.Dispose();
            }
            finally
            {
                lease.Dispose();
            }
        }
    }

    /// <summary>
    /// One render on its own thread, which holds a slot (taken by the caller) and gives it back when native code returns.
    /// Whoever moves the job out of <see cref="Running"/> first owns the outcome: the thread when it finishes in time (the
    /// caller then <see cref="Take"/>s the render), the caller when it abandons it (<see cref="TryAbandon"/>); a thread that
    /// ends after being abandoned disposes the render and the hold itself, and traces anything that throws there instead of
    /// ending the process.
    /// </summary>
    internal sealed class RenderJob
    {
        private const int Running = 0, Finished = 1, Abandoned = 2;

        private readonly byte[] _svg;
        private readonly int _longestSide;
        private readonly string _key;
        private readonly Hold? _hold;
        private readonly SemaphoreSlim? _slots;
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private int _state;
        private SvgRendering? _result;

        private RenderJob(byte[] svg, int longestSide, string key, Hold? hold, SemaphoreSlim? slots) =>
            (_svg, _longestSide, _key, _hold, _slots) = (svg, longestSide, key, hold, slots);

        /// <summary>Completed when the thread has finished, whether or not anything rendered.</summary>
        public TaskCompletionSource Done { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public static RenderJob Start(byte[] svg, int longestSide, string key, Hold? hold, SemaphoreSlim? slots)
        {
            var job = new RenderJob(svg, longestSide, key, hold, slots);
            // Its own thread, not the pool's: an abandoned render may keep it for a long time. librsvg recurses into nested
            // elements, so the stack is sized like a native thread's rather than .NET's 1.5 MB default.
            new Thread(job.Run, maxStackSize: 8 << 20) { IsBackground = true, Name = "SVG render" }.Start();
            return job;
        }

        /// <summary>The render, or null when nothing rendered. Only once the thread has finished and was not abandoned.</summary>
        public SvgRendering? Take() => Volatile.Read(ref _state) == Finished ? _result : null;

        /// <summary>Gives the render up; false when the thread has already finished (its render is then the caller's).</summary>
        public bool TryAbandon() => Interlocked.CompareExchange(ref _state, Abandoned, Running) == Running;

        /// <summary>
        /// Waits at most <paramref name="timeout"/> for the thread, and abandons the job if it is still running then, or when
        /// <paramref name="ct"/> is cancelled first (the caller checks <paramref name="ct"/>; nothing is thrown). True when the
        /// thread finished, in time or just as the wait ended: its render (<see cref="Take"/>) and the hold are then the
        /// caller's to dispose. False when the job was abandoned: the thread now owns the hold and the render, and releases
        /// them, and its slot, when native code returns. <paramref name="beforeAbandon"/> is a test seam, called when the wait
        /// has ended unfinished, just before the job is abandoned.
        /// </summary>
        public async Task<bool> WaitOrAbandonAsync(TimeSpan timeout, CancellationToken ct, Action<RenderJob>? beforeAbandon = null)
        {
            try
            {
                await Done.Task.WaitAsync(timeout, ct).ConfigureAwait(false);
                return true;
            }
            catch (Exception e) when (e is TimeoutException or OperationCanceledException)
            {
                beforeAbandon?.Invoke(this);
                return !TryAbandon();
            }
        }

        private void Run()
        {
            SvgRendering? result = null;
            try
            {
                result = RenderNow();
            }
            catch (VipsException e)
            {
                Trace.TraceWarning($"SVG: cannot render '{_key}': {e.Message.Trim()}");
            }
            catch (Exception e)
            {
                // An exception left on this thread would end the process: the render is only unsupported.
                Trace.TraceError($"SVG: the render of '{_key}' failed: {e}");
            }
            finally
            {
                _slots?.Release();
            }

            _result = result;
            if (Interlocked.CompareExchange(ref _state, Finished, Running) == Abandoned)
            {
                try
                {
                    result?.Dispose();
                    _hold?.Dispose();
                    Trace.TraceWarning($"SVG: the abandoned render of '{_key}' ended after {_clock.Elapsed.TotalSeconds:0.#} s");
                }
                catch (Exception e)
                {
                    Trace.TraceError($"SVG: the abandoned render of '{_key}' ended, but releasing its marker or render failed: {e}");
                }
            }

            Done.TrySetResult();
        }

        private SvgRendering? RenderNow()
        {
            VipsSetup.EnsureInitialized();
            if (!VipsSetup.SvgRendering)
            {
                return null;
            }

            int width, height;
            using (var header = Image.SvgloadBuffer(_svg, failOn: Enums.FailOn.Error))
            {
                (width, height) = (header.Width, header.Height);
            }

            // Parsing alone ran past the timeout: drawing would only waste more time.
            if (Volatile.Read(ref _state) == Abandoned)
            {
                return null;
            }

            var scale = (double)_longestSide / Math.Max(width, height);
            using var lazy = Image.SvgloadBuffer(_svg, scale: scale, unlimited: false, failOn: Enums.FailOn.Error);
            using var flat = lazy.HasAlpha() ? lazy.Flatten(background: [255, 255, 255]) : lazy.Copy();
            return new SvgRendering(flat.CopyMemory(), width, height);
        }
    }
}
