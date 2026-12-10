using TagSystem.Core.Hashing;

namespace TagSystem.Core.Import;

public enum DecodeState { Ok, Unsupported, Quarantined }

/// <summary>Per-library analysis limits: pixels per frame, pixels across all frames of an animation, pHash low-detail floor.</summary>
public sealed record AnalysisLimits(long PixelLimit, long AnimationWorkCap, double LowDetailFloor);

/// <summary>
/// Result of analysing one image. A null <see cref="PixelHash"/> or <see cref="PHash"/> with <see cref="State"/> Ok
/// means "no such hash" (unhashable sample format, over a limit); it is not an error.
/// </summary>
public sealed record ImageAnalysis(int? Width, int? Height, int? FrameCount, Hash256? PixelHash, string? PixelHashDecoder,
    ulong? PHash, bool LowDetail, DecodeState State);

public interface IMediaAnalyzer
{
    Task<ImageAnalysis> AnalyzeImageAsync(string path, string sniffedExt, AnalysisLimits limits, CancellationToken ct);
}

/// <summary>Poison-file marker (spec §9.3): written before native decoding, cleared on dispose.</summary>
public interface IDecodeMarker
{
    IDisposable Enter(string key);
}
