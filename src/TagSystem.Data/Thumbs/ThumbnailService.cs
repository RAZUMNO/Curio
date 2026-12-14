using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using TagSystem.Core.Import;
using TagSystem.Core.Jobs;
using TagSystem.Core.Thumbs;
using TagSystem.Data.Library;
using TagSystem.Data.Repositories;
using TagSystem.Data.Sql;

namespace TagSystem.Data.Thumbs;

/// <summary>
/// Thumbnails of library files (spec §7.1): served from <see cref="LibrarySession.Thumbs"/> while their source key
/// (<see cref="ThumbSpec.SourceKey"/>: the bytes, the chosen thumbnail time, the generator version) is current, otherwise
/// rendered from the stored file (or its copy in the Trash) and stored. Concurrent requests for one thumbnail share one
/// render, which is cancelled only when every request waiting for it is. After a <c>t768</c> is stored the cache is evicted
/// down to <see cref="Core.Library.LibrarySettings.ThumbCacheCapBytes"/>. Call it from worker threads: it reads the
/// databases synchronously.
/// </summary>
public sealed class ThumbnailService
{
    /// <summary>The job type <see cref="AsRebuildHandler"/> is registered under ("Rebuild thumbnails", ST-M1-11).</summary>
    public const string RebuildJobType = "thumbs_rebuild";

    /// <summary>
    /// <c>settings</c> row with the rebuild's resume point, <c>&lt;job id&gt;:&lt;last file id done&gt;</c>. Tied to the job
    /// id, so a new rebuild never continues an older one that stopped.
    /// </summary>
    internal const string RebuildProgressKey = "thumbs_rebuild_after";

    private readonly LibrarySession _s;
    private readonly IThumbnailMaker _maker;
    private readonly Dictionary<(long FileId, ThumbKind Kind, string Key), Render> _renders = [];

    public ThumbnailService(LibrarySession session, IThumbnailMaker maker)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(maker);
        _s = session;
        _maker = maker;
        CapBytes = () => _s.Settings.ThumbCacheCapBytes;
    }

    /// <summary>The cache cap, read after every cached put (tests replace it).</summary>
    internal Func<long> CapBytes { get; init; }

    /// <summary>Files per rebuild slice; the resume point is saved after each.</summary>
    internal int RebuildSlice { get; init; } = 200;

    /// <summary>
    /// The file's thumbnail of this kind, or null when there is none: no such file (purged), a decode state other than
    /// <c>ok</c> (unsupported or quarantined), its bytes gone, or a file the maker cannot render. <see cref="ThumbKind.Loop"/>
    /// is only served from the store (preview loops are made by their own job).
    /// </summary>
    public async Task<EncodedThumb?> GetAsync(long fileId, ThumbKind kind, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        ThumbSource? src;
        using (var c = _s.Db.OpenReader()) src = FilesRepository.GetThumbSource(c, null, fileId);
        if (src is null || src.DecodeState != DecodeState.Ok) return null;

        // A loop plays the whole clip, so the chosen thumbnail time does not make it stale.
        var key = ThumbSpec.SourceKey(src.Sha256, kind == ThumbKind.Loop ? null : src.ThumbTimeMs);
        if (_s.Thumbs.Get(fileId, kind) is { } row && row.SourceKey == key)
        {
            if (kind != ThumbKind.T256) _s.Thumbs.Touch(fileId, kind);   // t256 is never evicted
            return new EncodedThumb(row.Data, row.Width, row.Height);
        }

        if (kind == ThumbKind.Loop) return null;
        return await JoinRenderAsync((fileId, kind, key), src, ct).ConfigureAwait(false);
    }

    /// <summary>Renders a staged file (the Import review peek) in memory; nothing is stored.</summary>
    public Task<EncodedThumb?> RenderStagedAsync(string stagedPath, FileType type, int maxSide, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(stagedPath);
        ArgumentNullException.ThrowIfNull(type);
        return _maker.MakeAsync(stagedPath, type, maxSide, null, ct);
    }

    /// <summary>
    /// Drops the file's <c>t256</c> and <c>t768</c> after its thumbnail time changed ("Make a thumbnail"); the next request
    /// renders them at the new time. The preview loop stays.
    /// </summary>
    public Task InvalidateAsync(long fileId) => _s.Thumbs.DeleteAsync(fileId, [ThumbKind.T256, ThumbKind.T768]);

    /// <summary>
    /// The <c>thumbs_rebuild</c> job (payload <see cref="ThumbRebuildPayload"/>): a fresh run clears <c>thumbs.db</c>, then
    /// every file (live and trashed) gets its <c>t256</c> again, in id order, a slice at a time. Progress is files done of
    /// those there were at the start. After each slice the last id is saved (<see cref="RebuildProgressKey"/>), so the
    /// same job resumes there after a restart without clearing again.
    /// </summary>
    public JobHandler AsRebuildHandler() => async (job, progress, ct) =>
    {
        var payload = JsonSerializer.Deserialize(job.Payload, JobJson.Default.ThumbRebuildPayload)
                      ?? throw new InvalidDataException($"Thumbnail rebuild job {job.Id} has no payload.");
        long after, total, done;
        using (var c = _s.Db.OpenReader())
        {
            after = ResumePoint(SettingsRepository.Read(c, null, RebuildProgressKey), job.Id) ?? payload.AfterId;
            total = Count(c, "SELECT count(*) FROM files", 0);
            done = Count(c, "SELECT count(*) FROM files WHERE id <= $after", after);
        }

        if (after == 0) await _s.Thumbs.ClearAsync().ConfigureAwait(false);
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var ids = new List<long>(RebuildSlice);
            using (var c = _s.Db.OpenReader())
            using (var cmd = c.Cmd("SELECT id FROM files WHERE id > $after ORDER BY id LIMIT $n").P("$after", after).P("$n", RebuildSlice))
            using (var r = cmd.ExecuteReader())
            {
                while (r.Read()) ids.Add(r.GetInt64(0));
            }

            if (ids.Count == 0) break;
            foreach (var id in ids) await GetAsync(id, ThumbKind.T256, ct).ConfigureAwait(false);
            after = ids[^1];
            done += ids.Count;
            var resume = string.Create(CultureInfo.InvariantCulture, $"{job.Id}:{after}");
            await _s.Db.Writer.RunAsync((c, tx) =>
            {
                SettingsRepository.Put(c, tx, RebuildProgressKey, resume);
                return 0;
            }, CancellationToken.None).ConfigureAwait(false);
            progress.Report(total == 0 ? 1 : Math.Min(1.0, (double)done / total));
        }

        await _s.Db.Writer.RunAsync((c, tx) =>
        {
            SettingsRepository.Remove(c, tx, RebuildProgressKey);
            return 0;
        }, CancellationToken.None).ConfigureAwait(false);
        progress.Report(1);
        return null;
    };

    private static long Count(SqliteConnection c, string sql, long after)
    {
        using var cmd = c.Cmd(sql).P("$after", after);
        return (long)cmd.ExecuteScalar()!;
    }

    /// <summary>The last file id done by job <paramref name="jobId"/>, from the saved resume point; null when it is another job's.</summary>
    private static long? ResumePoint(string? saved, long jobId)
    {
        if (saved is null) return null;
        var colon = saved.IndexOf(':', StringComparison.Ordinal);
        if (colon < 0) return null;
        var inv = CultureInfo.InvariantCulture;
        return long.TryParse(saved.AsSpan(0, colon), NumberStyles.Integer, inv, out var id) && id == jobId
               && long.TryParse(saved.AsSpan(colon + 1), NumberStyles.Integer, inv, out var last)
            ? last
            : null;
    }

    private async Task<EncodedThumb?> JoinRenderAsync((long FileId, ThumbKind Kind, string Key) id, ThumbSource src, CancellationToken ct)
    {
        Render render;
        lock (_renders)
        {
            if (!_renders.TryGetValue(id, out render!))
            {
                render = new Render();
                _renders[id] = render;
                var r = render;
                r.Task = Task.Run(() => RenderAsync(id, src, r.Cts.Token), CancellationToken.None);
                _ = r.Task.ContinueWith(_ =>
                {
                    lock (_renders)
                    {
                        if (_renders.TryGetValue(id, out var current) && current == r) _renders.Remove(id);
                        r.Cts.Dispose();
                    }
                }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            }

            render.Waiters++;
        }

        try
        {
            return await render.Task.WaitAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            lock (_renders)
            {
                // The last waiter gone: nobody wants this render any more. A later request starts a new one.
                if (--render.Waiters == 0 && !render.Task.IsCompleted)
                {
                    render.Cts.Cancel();
                    if (_renders.TryGetValue(id, out var current) && current == render) _renders.Remove(id);
                }
            }
        }
    }

    private async Task<EncodedThumb?> RenderAsync((long FileId, ThumbKind Kind, string Key) id, ThumbSource src, CancellationToken ct)
    {
        // A trash or restore commits before it moves the file, so the other place is tried too.
        var layout = _s.Layout;
        var stored = layout.StoredPath(src.Sha256, src.Ext);
        var trashed = layout.TrashPath(src.Sha256, src.Ext);
        var (first, second) = src.Status == "trashed" ? (trashed, stored) : (stored, trashed);
        var path = _s.Files.Exists(first) ? first : _s.Files.Exists(second) ? second : null;
        if (path is null) return null;

        var side = id.Kind == ThumbKind.T256 ? ThumbSpec.SmallSide : ThumbSpec.LargeSide;
        var thumb = await _maker.MakeAsync(path, TypeOf(src), side, src.ThumbTimeMs, ct).ConfigureAwait(false);
        if (thumb is null) return null;
        try
        {
            await _s.Thumbs.PutAsync(id.FileId, id.Kind, thumb, id.Key).ConfigureAwait(false);
            if (id.Kind != ThumbKind.T256 && _s.Thumbs.CachedBytes > CapBytes())
                await _s.Thumbs.EvictToCapAsync(CapBytes()).ConfigureAwait(false);
        }
        catch (Exception e) when (e is SqliteException or ObjectDisposedException or IOException)
        {
            // thumbs.db is a cache: the thumbnail is still shown, and made again next time.
            Trace.TraceWarning($"Thumbnails: could not store the {id.Kind} of file {id.FileId}: {e.Message}");
        }

        return thumb;
    }

    /// <summary>The media kind as the sniffer named it, from the stored MIME type.</summary>
    private static FileType TypeOf(ThumbSource src)
    {
        var kind = src.Mime == "image/svg+xml" ? MediaKind.Vector
            : src.Mime.StartsWith("video/", StringComparison.Ordinal) ? MediaKind.Video
            : src.Mime.StartsWith("image/", StringComparison.Ordinal) ? MediaKind.Image
            : MediaKind.Other;
        return new FileType(src.Mime, src.Ext, kind);
    }

    private sealed class Render
    {
        public CancellationTokenSource Cts { get; } = new();
        public Task<EncodedThumb?> Task { get; set; } = null!;
        public int Waiters { get; set; }
    }
}
