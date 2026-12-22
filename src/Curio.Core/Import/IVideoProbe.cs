namespace Curio.Core.Import;

/// <summary>
/// What ffprobe reports about a video (spec §7.2). <see cref="Width"/> and <see cref="Height"/> are as displayed: swapped
/// when the display matrix (or an old <c>rotate</c> tag) turns the picture by 90 or 270 degrees.
/// <see cref="FrameCount"/> is null when the container does not record it (ffprobe does not count frames: too slow).
/// </summary>
public sealed record VideoInfo(long? DurationMs, int? Width, int? Height, bool HasAudio, int? FrameCount, string? VideoCodec);

/// <summary>
/// Reads videos out of process (the bundled ffprobe and ffmpeg). Null means the file is unreadable, the tool timed out or
/// crashed, or the tools are not available (missing or changed): a null is not always a verdict on the file.
/// </summary>
public interface IVideoProbe
{
    Task<VideoInfo?> ProbeAsync(string path, CancellationToken ct);

    /// <summary>One frame at <paramref name="atMs"/> as PNG bytes, fitted within <paramref name="maxSide"/> px (never upscaled).</summary>
    Task<byte[]?> GrabFramePngAsync(string path, long atMs, int maxSide, CancellationToken ct);

    /// <summary>
    /// The frame at exactly <paramref name="atMs"/> for a time the user is choosing: null when there is none there, where
    /// <see cref="GrabFramePngAsync"/> may fall back to the first frame.
    /// </summary>
    Task<byte[]?> GrabExactFramePngAsync(string path, long atMs, int maxSide, CancellationToken ct) =>
        GrabFramePngAsync(path, atMs, maxSide, ct);
}

public static class VideoFrames
{
    /// <summary>The automatic thumbnail frame (spec §7.2): 10% of the duration; 0 (the first frame) when unknown or under 1 s.</summary>
    public static long AutomaticFrameMs(long? durationMs) => durationMs is >= 1000 ? durationMs.Value / 10 : 0;
}
