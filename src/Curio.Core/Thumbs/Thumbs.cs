using Curio.Core.Hashing;
using Curio.Core.Import;

namespace Curio.Core.Thumbs;

/// <summary>The thumbnails kept per file (spec §7.1): the grid's small one, the inspector's large one, the grid preview loop.</summary>
public enum ThumbKind { T256, T768, Loop }

/// <summary>
/// An encoded thumbnail: WebP (animated for <see cref="ThumbKind.Loop"/>), 8-bit sRGB, no metadata.
/// <para>Record equality compares <see cref="Data"/> by reference, not by content: compare thumbnails by their bytes
/// (<c>a.Data.AsSpan().SequenceEqual(b.Data)</c>).</para>
/// </summary>
public sealed record EncodedThumb(byte[] Data, int Width, int Height);

public static class ThumbSpec
{
    /// <summary>Longest side of <see cref="ThumbKind.T256"/>.</summary>
    public const int SmallSide = 256;

    /// <summary>Longest side of <see cref="ThumbKind.T768"/>.</summary>
    public const int LargeSide = 768;

    public const int WebpQuality = 80;

    /// <summary>Bumped when the way thumbnails are made changes, so stored ones are made again.</summary>
    public const int GeneratorVersion = 1;

    /// <summary>
    /// What a stored thumbnail was made from: the file's bytes, the chosen thumbnail time (spec §7.2, <c>files.thumb_time_ms</c>;
    /// -1 for the automatic frame) and <see cref="GeneratorVersion"/>. A stored thumbnail whose key differs is stale.
    /// </summary>
    public static string SourceKey(Hash256 sha256, long? thumbTimeMs) => $"{sha256.ToHex()}:{thumbTimeMs ?? -1}:{GeneratorVersion}";
}

public interface IThumbnailMaker
{
    /// <summary>
    /// Renders <paramref name="path"/> fit within <paramref name="maxSide"/> x <paramref name="maxSide"/> (never upscaled,
    /// orientation applied): a still, the frame of an animation on screen at <paramref name="atMs"/> (the first when null),
    /// or a video's frame at <paramref name="atMs"/> (the automatic frame when null). Null when the file cannot be rendered.
    /// </summary>
    Task<EncodedThumb?> MakeAsync(string path, FileType type, int maxSide, long? atMs, CancellationToken ct);

    /// <summary>
    /// As <see cref="MakeAsync"/> for a time the user is choosing: null when a video has no frame at <paramref name="atMs"/>,
    /// where <see cref="MakeAsync"/> may show the first one.
    /// </summary>
    Task<EncodedThumb?> MakePreviewAsync(string path, FileType type, int maxSide, long atMs, CancellationToken ct) =>
        MakeAsync(path, type, maxSide, atMs, ct);

    /// <summary>
    /// The delays (as stored) of the frames of an animation that <see cref="MakeAsync"/> can show, in order; null for
    /// anything else.
    /// </summary>
    Task<IReadOnlyList<int>?> ReadFrameDelaysAsync(string path, FileType type, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<int>?>(null);
}

public interface IPreviewLoopMaker
{
    /// <summary>
    /// Makes the grid preview loop of an animation or a video (spec §7.3): an animated WebP that repeats for ever, fit within
    /// <see cref="ThumbSpec.SmallSide"/> x <see cref="ThumbSpec.SmallSide"/>, about 10 frames a second.
    /// <paramref name="frameCount"/> and <paramref name="durationMs"/> are what the library stored for the file. Null when
    /// the file cannot make a loop; only cancellation throws.
    /// </summary>
    Task<EncodedThumb?> MakeAsync(string path, FileType type, int? frameCount, long? durationMs, CancellationToken ct);

    /// <summary>True when this file's loop needs ffmpeg (a video, an APNG) and there is none to run.</summary>
    bool LacksDecoder(string path, FileType type);
}
