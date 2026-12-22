using System.Globalization;

namespace Curio.Media.Video;

/// <summary>
/// What bounds ffmpeg's own decode memory (it runs out of process, so the <see cref="Imaging.DecodeMemoryGate"/> cannot see
/// it): one decoder thread, and no picture larger than <c>-max_pixels</c>, whatever the file claims or changes to midway.
/// </summary>
internal static class FfmpegMemory
{
    /// <summary>Full-size pictures ffmpeg may hold at once (decoder references, filter input and output).</summary>
    public const int Canvases = 4;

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

    /// <summary>The input options; they go before <c>-i</c>.</summary>
    public static string[] InputLimits(long maxPixels) =>
        ["-threads", "1", "-max_pixels", maxPixels.ToString(CultureInfo.InvariantCulture)];

    /// <summary>The estimate for a picture of this size at <paramref name="bytesPerPixel"/>.</summary>
    public static long CanvasBytes(int width, int height, int bytesPerPixel) => Canvases * (long)bytesPerPixel * width * height;
}
