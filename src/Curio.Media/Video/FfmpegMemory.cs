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

    /// <summary>The input options; they go before <c>-i</c>.</summary>
    public static string[] InputLimits(long maxPixels) =>
        ["-threads", "1", "-max_pixels", maxPixels.ToString(CultureInfo.InvariantCulture)];

    /// <summary>The estimate for a picture of this size at <paramref name="bytesPerPixel"/>.</summary>
    public static long CanvasBytes(int width, int height, int bytesPerPixel) => Canvases * (long)bytesPerPixel * width * height;
}
