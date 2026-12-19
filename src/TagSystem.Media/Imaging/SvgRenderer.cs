using System.Diagnostics;
using NetVips;
using TagSystem.Core.Import;

namespace TagSystem.Media.Imaging;

/// <summary>
/// Renders an SVG from memory (spec §7.6): libvips' <c>svgload_buffer</c> (librsvg), never the file-path loader, so the SVG
/// has no base URI and librsvg loads no other file (<see cref="VipsSetup.SvgRendering"/>). One render, longest side
/// <see cref="RenderSide"/> px whatever the SVG's own size, transparency flattened onto white, feeds the pHash and every
/// thumbnail. No pixel hash: the picture depends on the render size and the installed fonts.
/// <para>Time: the render runs on its own thread, and the caller stops waiting after the timeout (<see cref="Timeout"/>);
/// the file is then unsupported. libvips cannot interrupt librsvg: its kill flag is looked at between tiles, and librsvg
/// draws the whole picture in one call (measured with libvips 8.18.8 and librsvg 2.63: a kill set at 0.3 s took effect when
/// the 20 s render ended). So an abandoned render keeps running in native code until librsvg is done. Until then it keeps
/// its gate lease and its quarantine marker (<see cref="RenderGuardedAsync{T}"/>), so its memory stays counted and a crash
/// it causes still quarantines the file, and it holds one of <see cref="Slots"/>, so at most that many cores are ever busy
/// with SVG renders.</para>
/// <para>Memory: parsing builds librsvg's tree, which takes far more than the file (<see cref="EstimateBytes"/>).</para>
/// </summary>
public static class SvgRenderer
{
    /// <summary>Larger SVG files are unsupported without being read.</summary>
    public const long MaxBytes = 64L << 20;

    /// <summary>The longest side of the one render every pHash and thumbnail of an SVG comes from.</summary>
    public const int RenderSide = 1024;

    /// <summary>How long a render (parse and draw) may take before it is abandoned and the file is unsupported.</summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    /// <summary>
    /// SVG renders that may be in native code at once, abandoned ones included. A render that finds none free within its
    /// timeout gives up (null): renders end within the timeout unless abandoned, so only renders that ran past it keep
    /// others waiting.
    /// </summary>
    internal static readonly int Slots = Math.Max(2, Environment.ProcessorCount / 2);

    private static readonly SemaphoreSlim SlotGate = new(Slots, Slots);

    /// <summary>One RGBA canvas of the render: 1,024 x 1,024 x 4 bytes.</summary>
    private const long Canvas = (long)RenderSide * RenderSide * 4;

    /// <summary>libxml2 lets entity references expand a document to at most 5 times its size (its default amplification limit).</summary>
    private const int EntityAmplification = 5;

    /// <summary>
    /// Renders <paramref name="svg"/> with its longest side <paramref name="longestSide"/> px, flattened onto white (3 bands,
    /// 8-bit sRGB, in memory). Null when it cannot be rendered: over <see cref="MaxBytes"/>, not an SVG, broken, zero-sized,
    /// or not done within <paramref name="timeout"/> (the render is then abandoned, see the class remarks). Takes no gate
    /// and no marker: the analysis and the thumbnails go through <see cref="RenderGuardedAsync{T}"/>.
    /// </summary>
    public static Image? Render(byte[] svg, int longestSide, TimeSpan timeout)
    {
        ArgumentNullException.ThrowIfNull(svg);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(longestSide);
        if (svg.Length > MaxBytes || !SlotGate.Wait(timeout))
        {
            return null;
        }

        var job = RenderJob.Start(svg, longestSide, hold: null);
        if (!job.Done.Task.Wait(timeout) && job.TryAbandon())
        {
            return null;
        }

        using var rendering = job.Take();
        return rendering?.Detach();
    }

    /// <summary>
    /// The render under the analysis' rules (spec §9.3), shared by <see cref="MediaAnalyzer"/> and <see cref="ThumbnailMaker"/>:
    /// one <see cref="DecodeMemoryGate"/> lease weighted by <see cref="EstimateBytes"/> (nothing runs when that is over the
    /// gate's whole budget), then a render slot, then the marker for <paramref name="markerKey"/>, never holding the marker
    /// while waiting. <paramref name="use"/> runs on the caller's thread with the render, still under the lease and the
    /// marker. Null when the SVG cannot be rendered (as <see cref="Render"/>), when no slot frees within
    /// <paramref name="timeout"/>, or when the render is abandoned; an abandoned render releases the marker, then the lease,
    /// when it ends. Cancellation while the render runs abandons it the same way, then throws.
    /// </summary>
    internal static async Task<T?> RenderGuardedAsync<T>(byte[] svg, string markerKey, DecodeMemoryGate gate, IDecodeMarker marker,
        TimeSpan timeout, Func<SvgRendering, T?> use, CancellationToken ct) where T : class
    {
        ct.ThrowIfCancellationRequested();
        var peak = EstimateBytes(svg);
        if (svg.Length > MaxBytes || peak > gate.BudgetBytes)
        {
            return null;
        }

        var lease = await gate.EnterAsync(peak, ct).ConfigureAwait(false);
        var hold = new Hold(lease);
        try
        {
            if (!await SlotGate.WaitAsync(timeout, ct).ConfigureAwait(false))
            {
                Trace.TraceWarning($"SVG: no render slot freed within {timeout.TotalSeconds:0.#} s for '{markerKey}' (renders past their timeout are still running)");
                return null;
            }

            RenderJob job;
            try
            {
                hold.Marker = marker.Enter(markerKey);
                job = RenderJob.Start(svg, RenderSide, hold);
            }
            catch
            {
                SlotGate.Release();   // no render thread to give it back
                throw;
            }

            var finished = true;
            try
            {
                await job.Done.Task.WaitAsync(timeout, ct).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                finished = false;
            }
            catch (OperationCanceledException)
            {
                if (job.TryAbandon())
                {
                    hold = null;   // the render thread releases it when it ends
                }
                else
                {
                    job.Take()?.Dispose();
                }

                throw;
            }

            if (!finished && job.TryAbandon())
            {
                hold = null;
                Trace.TraceWarning($"SVG: '{markerKey}' did not render within {timeout.TotalSeconds:0.#} s; abandoned");
                return null;
            }

            using var rendering = job.Take();
            return rendering is null ? null : use(rendering);
        }
        finally
        {
            hold?.Dispose();
        }
    }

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
    /// Estimated peak memory of one render, from measurements with librsvg 2.63 and libvips 8.18.8 (peak resident memory at
    /// 1,024 px): 100k <c>&lt;rect&gt;</c> elements (5.6 MB) took 210 MB, 300k (16.8 MB) 619 MB, 500k empty <c>&lt;g/&gt;</c>
    /// (1.9 MB) 637 MB, one path of 1M segments (8.4 MB) 207 MB. So: 2 KiB for every element (each <c>&lt;</c> counts
    /// as one: measured 1.3 to 2.1 KiB each) plus 32 bytes for every byte of the file (attribute and path data: measured
    /// up to 25), five times that when the document declares entities (<see cref="EntityAmplification"/>), plus four
    /// canvases (librsvg's surface, libvips' copy, the flattened image, the render in memory) and 64 MiB for the
    /// intermediate surfaces librsvg pushes for group opacity, masks and filters (16 canvases). Not bounded by this
    /// estimate: what deeper nesting of such surfaces, many named filter results or the shaping of very long text take;
    /// a render that runs out of memory crashes the process, and the marker then quarantines the file.
    /// </summary>
    internal static long EstimateBytes(ReadOnlySpan<byte> svg)
    {
        long elements = svg.Count((byte)'<');
        var tree = elements * 2048 + (long)svg.Length * 32;
        if (svg.IndexOf("<!ENTITY"u8) >= 0)
        {
            tree *= EntityAmplification;
        }

        return 4 * Canvas + (64L << 20) + tree;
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

    /// <summary>The marker (once entered) and the gate lease of a render, released in that order, once.</summary>
    private sealed class Hold(IDisposable lease) : IDisposable
    {
        public IDisposable? Marker { get; set; }

        public void Dispose()
        {
            Marker?.Dispose();
            lease.Dispose();
        }
    }

    /// <summary>
    /// One render on its own thread, which holds a slot of <see cref="SlotGate"/> (taken by the caller) and gives it back when
    /// it ends. Whoever moves the job out of <see cref="Running"/> first owns the outcome: the thread when it finishes in
    /// time (the caller then <see cref="Take"/>s the render), the caller when it abandons it (<see cref="TryAbandon"/>); a
    /// thread that ends after being abandoned disposes the render and the hold itself.
    /// </summary>
    private sealed class RenderJob
    {
        private const int Running = 0, Finished = 1, Abandoned = 2;

        private readonly byte[] _svg;
        private readonly int _longestSide;
        private readonly Hold? _hold;
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private int _state;
        private SvgRendering? _result;

        private RenderJob(byte[] svg, int longestSide, Hold? hold) => (_svg, _longestSide, _hold) = (svg, longestSide, hold);

        /// <summary>Completed when the thread has finished, whether or not anything rendered.</summary>
        public TaskCompletionSource Done { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public static RenderJob Start(byte[] svg, int longestSide, Hold? hold)
        {
            var job = new RenderJob(svg, longestSide, hold);
            // Its own thread, not the pool's: an abandoned render may keep it for a long time. librsvg recurses into nested
            // elements, so the stack is sized like a native thread's rather than .NET's 1.5 MB default.
            new Thread(job.Run, maxStackSize: 8 << 20) { IsBackground = true, Name = "SVG render" }.Start();
            return job;
        }

        /// <summary>The render, or null when nothing rendered. Only once the thread has finished and was not abandoned.</summary>
        public SvgRendering? Take() => Volatile.Read(ref _state) == Finished ? _result : null;

        /// <summary>Gives the render up; false when the thread has already finished (its render is then the caller's).</summary>
        public bool TryAbandon() => Interlocked.CompareExchange(ref _state, Abandoned, Running) == Running;

        private void Run()
        {
            SvgRendering? result = null;
            try
            {
                result = RenderNow();
            }
            catch (VipsException e)
            {
                Trace.TraceWarning($"SVG: cannot render: {e.Message.Trim()}");
            }
            catch (Exception e)
            {
                // An exception left on this thread would end the process: the render is only unsupported.
                Trace.TraceError($"SVG: the render failed: {e}");
            }
            finally
            {
                SlotGate.Release();
            }

            _result = result;
            if (Interlocked.CompareExchange(ref _state, Finished, Running) == Abandoned)
            {
                result?.Dispose();
                _hold?.Dispose();
                Trace.TraceWarning($"SVG: an abandoned render ended after {_clock.Elapsed.TotalSeconds:0.#} s");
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
