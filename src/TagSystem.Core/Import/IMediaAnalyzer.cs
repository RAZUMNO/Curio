using TagSystem.Core.Hashing;
using TagSystem.Core.Thumbs;

namespace TagSystem.Core.Import;

public enum DecodeState { Ok, Unsupported, Quarantined }

/// <summary>Per-library analysis limits: pixels per frame, pixels across all frames of an animation, pHash low-detail floor.</summary>
public sealed record AnalysisLimits(long PixelLimit, long AnimationWorkCap, double LowDetailFloor);

/// <summary>
/// Result of analysing one image or video. A null <see cref="PixelHash"/> or <see cref="PHash"/> with <see cref="State"/> Ok
/// means "no such hash" (unhashable sample format, over a limit); it is not an error. <see cref="DurationMs"/> and
/// <see cref="HasAudio"/> are set for videos only; a video never has a pixel hash. <see cref="Thumb"/> is the
/// <see cref="ThumbKind.T256"/> made from the same read as the pHash (the automatic frame for a video); null when that read
/// did not run. <see cref="Busy"/>: the analysis did not run because no render capacity freed in time (an SVG waiting behind
/// renders that ran past their timeout); <see cref="State"/> is then <see cref="DecodeState.Unsupported"/> for now, and the
/// file should be analysed again later (the import pipeline sets the library's <c>reanalysis_due</c> flag, plan Task 6b).
/// </summary>
public sealed record ImageAnalysis(int? Width, int? Height, int? FrameCount, Hash256? PixelHash, string? PixelHashDecoder,
    ulong? PHash, bool LowDetail, DecodeState State, long? DurationMs = null, bool? HasAudio = null, EncodedThumb? Thumb = null,
    bool Busy = false);

public interface IMediaAnalyzer
{
    /// <summary>
    /// What the analyzer can read (engines, versions, optional readers, rules), as one string that changes whenever it may
    /// read a file it could not before. The background re-analysis of <c>unsupported</c> files (plan Task 6b) runs when it
    /// differs from the one stored after the last full pass.
    /// </summary>
    string Capability { get; }

    Task<ImageAnalysis> AnalyzeImageAsync(string path, string sniffedExt, AnalysisLimits limits, CancellationToken ct);

    /// <summary>
    /// Probes a video, then takes the pHash from its automatic frame (spec §7.2). A video that cannot be probed, or whose
    /// frame cannot be had, is <see cref="DecodeState.Unsupported"/> (keeping whatever the probe learned). That includes
    /// every video while ffmpeg is missing or changed; <c>unsupported</c> files are re-analysed in the background when the
    /// analyzer can read more (plan Task 6b).
    /// </summary>
    Task<ImageAnalysis> AnalyzeVideoAsync(string path, AnalysisLimits limits, CancellationToken ct);

    /// <summary>
    /// Renders an SVG from memory at a fixed size and takes the pHash and the <c>t256</c> from that render (spec §7.6); no
    /// pixel hash. A file that cannot be rendered (too big, refused by the pre-scan, broken, too slow, over the decode memory
    /// budget) is <see cref="DecodeState.Unsupported"/>; one that found no free render slot in time is unsupported with
    /// <see cref="ImageAnalysis.Busy"/> set.
    /// <para>The first call in a process may first wait for the font warm-up (one untimed text render that builds the font
    /// cache, capped at 2 minutes; ts-ahp.31) before its own render clock starts, and the caller keeps whatever it holds
    /// meanwhile (the import pipeline: a CPU slot). The App starts the warm-up in the background at library open, so imports
    /// do not stall on it.</para>
    /// </summary>
    Task<ImageAnalysis> AnalyzeVectorAsync(string path, AnalysisLimits limits, CancellationToken ct);
}

/// <summary>Poison-file marker (spec §9.3): written before native decoding, cleared on dispose.</summary>
public interface IDecodeMarker
{
    IDisposable Enter(string key);
}
