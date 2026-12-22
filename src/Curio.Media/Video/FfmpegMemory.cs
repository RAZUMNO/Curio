using System.Globalization;

namespace Curio.Media.Video;

/// <summary>
/// What bounds ffmpeg's own decode memory (it runs out of process, so the <see cref="Imaging.DecodeMemoryGate"/> cannot see
/// it): <see cref="Threads"/> decoder threads, and no picture larger than <c>-max_pixels</c>, whatever the file claims or
/// changes to midway.
/// </summary>
internal static class FfmpegMemory
{
    /// <summary>Two: one thread took 32-36 s over an 8K long-GOP grab on the 4-core build machine, past the 20 s timeout (two
    /// took 18-19 s).</summary>
    public const int Threads = 2;

    /// <summary>Full-size pictures ffmpeg may hold at once (decoder references, filter input and output), and one more for
    /// each decoder thread after the first: about 20 bytes a pixel were measured with two.</summary>
    public const int Canvases = 4 + Threads - 1;

    /// <summary>The largest picture a frame grab takes: its canvases fit the decode budget's default.</summary>
    public const long MostGrabPixels = (1L << 30) / (Canvases * 4);

    /// <summary>
    /// The gate weight of a frame grab from a video of this size, or null when no frame is to be taken: the picture is over
    /// <paramref name="pixelLimit"/>, or ffmpeg's canvases are over the budget. An unknown size weighs the most a grab takes.
    /// </summary>
    public static long? GrabBytes(int? width, int? height, long pixelLimit, long budgetBytes)
    {
        if (width is not { } w || height is not { } h || w <= 0 || h <= 0)
        {
            return Math.Min(MostGrabPixels * Canvases * 4, budgetBytes);
        }

        var pixels = (long)w * h;
        return pixels > pixelLimit || pixels > budgetBytes / (Canvases * 4) ? null : CanvasBytes(w, h, 4);
    }

    /// <summary>
    /// What ffmpeg or ffprobe holds itself for each pixel of a still image (final review K-2): measured 8 bytes a pixel for
    /// a decode of 8,000 and 16,000 square JPEG XL, at most that for the probe.
    /// </summary>
    public const int StillBytesPerPixel = 8;

    /// <summary>
    /// The <c>-max_pixels</c> that lets a picture claimed as this size decode: the decoders pad and align a picture (a
    /// 9,000 wide H.264 frame is allocated 9,024 wide).
    /// </summary>
    public static long CapFor(int width, int height) => (width + 128L) * (height + 128L);

    /// <summary>A timeout for a run over <paramref name="pixels"/>: <paramref name="floor"/> and a second more for every full 4 million.</summary>
    public static TimeSpan TimeoutFor(TimeSpan floor, long pixels) => floor + TimeSpan.FromSeconds(Math.Min(pixels, 1L << 31) / 4_000_000);

    /// <summary>The input options; they go before <c>-i</c>.</summary>
    public static string[] InputLimits(long maxPixels) =>
        ["-threads", Threads.ToString(CultureInfo.InvariantCulture), "-max_pixels", maxPixels.ToString(CultureInfo.InvariantCulture)];

    /// <summary>The estimate for a picture of this size at <paramref name="bytesPerPixel"/>.</summary>
    public static long CanvasBytes(int width, int height, int bytesPerPixel) => Canvases * (long)bytesPerPixel * width * height;
}
