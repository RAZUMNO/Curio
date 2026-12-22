using System.Text.Json;
using Curio.Core.Jobs;

namespace Curio.Data.Thumbs;

/// <summary>
/// The <c>preview_loop</c> job: makes the grid preview loop of one imported animation or video in the background. It belongs
/// to no import batch. Its outcome is null when the file has a loop now, else <see cref="NoLoop"/>, <see cref="NoFfmpeg"/> or <see cref="CacheFull"/>
/// (the job still ends Done; a loop that is missing is made again when it is asked for).
/// </summary>
public static class PreviewLoopJob
{
    public const string JobType = "preview_loop";

    /// <summary>Below imports and thumbnail rebuilds (both 0).</summary>
    public const int Priority = -10;

    public const string NoLoop = "no_loop";

    public const string NoFfmpeg = "no_ffmpeg";

    public const string CacheFull = "cache_full";

    public static JobHandler Handler(ThumbnailService thumbs)
    {
        ArgumentNullException.ThrowIfNull(thumbs);
        return async (job, _, ct) =>
        {
            var payload = JsonSerializer.Deserialize(job.Payload, JobJson.Default.PreviewLoopPayload)
                          ?? throw new InvalidDataException($"Preview loop job {job.Id} has no payload.");
            return await thumbs.MakeLoopAsync(payload.FileId, ct).ConfigureAwait(false) switch
            {
                LoopResult.NoLoop => NoLoop,
                LoopResult.NoFfmpeg => NoFfmpeg,
                LoopResult.CacheFull => CacheFull,
                _ => null,
            };
        };
    }

    public static string Payload(long fileId) =>
        JsonSerializer.Serialize(new PreviewLoopPayload(fileId), JobJson.Default.PreviewLoopPayload);
}
