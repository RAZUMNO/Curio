using System.Diagnostics;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Curio.Core.Import;
using Curio.Core.Jobs;
using Curio.Core.Thumbs;
using Curio.Data.Library;
using Curio.Data.Repositories;
using Curio.Data.Sql;

namespace Curio.Data.Thumbs;

/// <summary>
/// What a thumbnail can be chosen from: a video's <paramref name="DurationMs"/>, or an animation's frames with their
/// delays as stored (<paramref name="DelaysMs"/>, null when only the first frame can be shown).
/// <paramref name="ThumbTimeMs"/> is the chosen time, null when automatic.
/// </summary>
public sealed record ThumbChoice(bool IsAnimation, long? DurationMs, IReadOnlyList<int>? DelaysMs, long? ThumbTimeMs);

/// <summary>How <see cref="ThumbnailService.MakeLoopAsync"/> ended.</summary>
public enum LoopResult
{
    /// <summary>The file has a current preview loop.</summary>
    Made,
    /// <summary>The file makes no loop (gone, unreadable, a still, or ffmpeg failed or timed out on it); nothing is recorded.</summary>
    NoLoop,
    /// <summary>The file's loop needs ffmpeg, which is missing or changed.</summary>
    NoFfmpeg,
    /// <summary>The cache is nearly at its cap: the loop is made when it is asked for, not pushing others out ahead of time.</summary>
    CacheFull,
}

/// <summary>
/// Thumbnails of library files (spec §7.1): served from <see cref="LibrarySession.Thumbs"/> while their source key
/// (<see cref="ThumbSpec.SourceKey"/>: the bytes, the chosen thumbnail time, the generator version) is current, otherwise
/// rendered from the stored file (or its copy in the Trash) and stored. Concurrent requests for one thumbnail share one
/// render, which is cancelled only when every request waiting for it is. When a stored <c>t768</c> takes the cache over
/// <see cref="Core.Library.LibrarySettings.ThumbCacheCapBytes"/>, it is evicted a little below it
/// (<see cref="EvictionMargin"/>). Call it from worker threads: it reads the databases synchronously.
/// </summary>
public sealed class ThumbnailService : IAsyncDisposable, IFileReaders
{
    /// <summary>The job type <see cref="AsRebuildHandler"/> is registered under ("Rebuild thumbnails", ST-M1-11).</summary>
    public const string RebuildJobType = "thumbs_rebuild";

    private readonly LibrarySession _s;
    private readonly IThumbnailMaker _maker;
    private readonly IPreviewLoopMaker? _loops;
    private readonly Dictionary<(long FileId, ThumbKind Kind, string Key), Render> _renders = [];
    private readonly Dictionary<Task, Reader> _running = [];   // every read of a file not yet ended, also one whose waiters all left
    private readonly Dictionary<long, Held> _held = [];        // files being moved: no new read of them starts
    private volatile bool _disposed;

    /// <param name="loops">Makes the preview loops; with none, only stored loops are served.</param>
    public ThumbnailService(LibrarySession session, IThumbnailMaker maker, IPreviewLoopMaker? loops = null)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(maker);
        _s = session;
        _maker = maker;
        _loops = loops;
        CapBytes = () => _s.Settings.ThumbCacheCapBytes;
        _s.Readers = this;
    }

    /// <summary>How long a trash, restore or purge waits for a cancelled render to let go of its file.</summary>
    internal TimeSpan StopWait { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>The cache cap, read after every cached put (tests replace it).</summary>
    internal Func<long> CapBytes { get; init; }

    /// <summary>Files per rebuild slice; the resume point is saved after each.</summary>
    internal int RebuildSlice { get; init; } = 200;

    /// <summary>
    /// The file's thumbnail of this kind, or null when there is none: no such file (purged), a decode state other than
    /// <c>ok</c> (unsupported or quarantined), its bytes gone, or a file the maker cannot render (for
    /// <see cref="ThumbKind.Loop"/>: a still among them).
    /// </summary>
    public Task<EncodedThumb?> GetAsync(long fileId, ThumbKind kind, CancellationToken ct) => GetAsync(fileId, kind, liveOnly: false, ct);

    /// <summary>
    /// The file's stored thumbnail of this kind, when its source key is current; nothing is rendered. Null when there is
    /// none, or for a file <see cref="GetAsync(long, ThumbKind, CancellationToken)"/> gives none for.
    /// </summary>
    public EncodedThumb? GetStored(long fileId, ThumbKind kind)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return Source(fileId, liveOnly: false) is { } src ? Current(fileId, kind, SourceKey(src, kind)) : null;
    }

    /// <param name="liveOnly">Null for a file in the Trash, instead of rendering it.</param>
    private async Task<EncodedThumb?> GetAsync(long fileId, ThumbKind kind, bool liveOnly, CancellationToken ct)
    {
        while (true)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            ct.ThrowIfCancellationRequested();
            await WhenReleasedAsync(fileId, ct).ConfigureAwait(false);
            var (thumb, stopped) = await TryGetAsync(fileId, kind, liveOnly, ct).ConfigureAwait(false);
            // A trash, restore or purge stopped the render: it is made again, from where the file is then.
            if (thumb is not null || !stopped) return thumb;
        }
    }

    private async Task<(EncodedThumb? Thumb, bool Stopped)> TryGetAsync(long fileId, ThumbKind kind, bool liveOnly, CancellationToken ct)
    {
        if (Source(fileId, liveOnly) is not { } src) return default;
        var key = SourceKey(src, kind);
        if (Current(fileId, kind, key) is { } stored) return (stored, false);
        if ((kind == ThumbKind.Loop && _loops is null) || !_s.FilesRootAvailable) return default;   // stored thumbnails still show
        return await JoinRenderAsync((fileId, kind, key), src, ct).ConfigureAwait(false);
    }

    private ThumbSource? Source(long fileId, bool liveOnly)
    {
        ThumbSource? src;
        using (var c = _s.Db.OpenReader()) src = FilesRepository.GetThumbSource(c, null, fileId);
        return src is null || src.DecodeState != DecodeState.Ok || (liveOnly && src.Status == "trashed") ? null : src;
    }

    // A loop plays the whole clip, so the chosen thumbnail time does not make it stale.
    private static string SourceKey(ThumbSource src, ThumbKind kind) =>
        ThumbSpec.SourceKey(src.Sha256, kind == ThumbKind.Loop ? null : src.ThumbTimeMs);

    private EncodedThumb? Current(long fileId, ThumbKind kind, string key)
    {
        if (ReadStored(fileId, kind) is not { } row || row.SourceKey != key) return null;
        if (kind != ThumbKind.T256) _s.Thumbs.Touch(fileId, kind);   // t256 is never evicted
        return new EncodedThumb(row.Data, row.Width, row.Height);
    }

    /// <summary>
    /// Makes and stores the file's preview loop, when it has no current one (the <c>preview_loop</c> job,
    /// <see cref="PreviewLoopJob"/>), sharing the render with a <see cref="GetAsync"/> for it.
    /// </summary>
    /// <exception cref="PauseQueueException">The files folder is not there.</exception>
    public async Task<LoopResult> MakeLoopAsync(long fileId, CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ct.ThrowIfCancellationRequested();
        if (!_s.FilesRootAvailable) throw new PauseQueueException(LibrarySession.FilesRootUnavailableReason);
        if (_loops is null) return LoopResult.NoLoop;
        ThumbSource? src;
        using (var c = _s.Db.OpenReader()) src = FilesRepository.GetThumbSource(c, null, fileId);
        if (src is null || src.Status == "trashed") return LoopResult.NoLoop;
        var cap = CapBytes();
        if (_s.Thumbs.CachedBytes >= cap - EvictionMargin(cap) && ReadStored(fileId, ThumbKind.Loop)?.SourceKey != ThumbSpec.SourceKey(src.Sha256, null))
            return LoopResult.CacheFull;
        // Before the decode state: without ffmpeg a video is stored unsupported.
        if (Locate(src) is { } path && _loops.LacksDecoder(path, TypeOf(src))) return LoopResult.NoFfmpeg;
        return await GetAsync(fileId, ThumbKind.Loop, liveOnly: true, ct).ConfigureAwait(false) is null ? LoopResult.NoLoop : LoopResult.Made;
    }

    // A trash or restore commits before it moves the file, so the other place is tried too.
    private string? Locate(ThumbSource src)
    {
        var layout = _s.Layout;
        var stored = layout.StoredPath(src.Sha256, src.Ext);
        var trashed = layout.TrashPath(src.Sha256, src.Ext);
        var (first, second) = src.Status == "trashed" ? (trashed, stored) : (stored, trashed);
        return _s.Files.Exists(first) ? first : _s.Files.Exists(second) ? second : null;
    }

    /// <summary>The stored row; a <c>thumbs.db</c> that cannot be read (damaged pages) counts as a miss, so the tile still renders.</summary>
    private ThumbRow? ReadStored(long fileId, ThumbKind kind)
    {
        try
        {
            return _s.Thumbs.Get(fileId, kind);
        }
        catch (SqliteException e)
        {
            Trace.TraceWarning($"Thumbnails: could not read the {kind} of file {fileId} from thumbs.db; it is rendered instead: {e.Message}");
            return null;
        }
    }

    /// <summary>Renders a staged file (the Import review peek) in memory; nothing is stored.</summary>
    public Task<EncodedThumb?> RenderStagedAsync(string stagedPath, FileType type, int maxSide, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(stagedPath);
        ArgumentNullException.ThrowIfNull(type);
        return _s.FilesRootAvailable ? _maker.MakeAsync(stagedPath, type, maxSide, null, ct) : Task.FromResult<EncodedThumb?>(null);
    }

    /// <summary>
    /// After the file's thumbnail time changed: drops its <c>t256</c> and <c>t768</c> and renders the <c>t256</c> again at
    /// the new time; the <c>t768</c> is made when next asked for. The preview loop stays.
    /// </summary>
    public async Task InvalidateAsync(long fileId, CancellationToken ct = default)
    {
        await _s.Thumbs.DeleteAsync(fileId, [ThumbKind.T256, ThumbKind.T768]).ConfigureAwait(false);
        await GetAsync(fileId, ThumbKind.T256, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// "Make a thumbnail": stores the time the file's thumbnail shows (null: automatic) and replaces its stored thumbnails
    /// (<see cref="InvalidateAsync"/>). The pHash, the pixel hash and the preview loop do not change.
    /// </summary>
    /// <exception cref="FilesRootUnavailableException">The files folder is not there; nothing changed.</exception>
    /// <exception cref="LibraryBusyException">A files-root move holds or waits for the library's files; nothing changed.</exception>
    /// <exception cref="FileNotFoundException">The file or its bytes are gone (or it cannot be decoded); nothing changed.</exception>
    public async Task ChooseThumbTimeAsync(long fileId, long? thumbTimeMs, CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ct.ThrowIfCancellationRequested();
        if (!_s.FilesRootAvailable) throw new FilesRootUnavailableException();
        using var gate = _s.Maintenance.TryEnterShared() ?? throw new LibraryBusyException();
        // Before anything changes: replacing thumbnails of bytes that are gone would delete the one that still shows.
        if (Readable(fileId) is null || await FilesRepository.SetThumbTimeAsync(_s.Db, fileId, thumbTimeMs, _s.Clock.NowMs).ConfigureAwait(false) == 0)
            throw new FileNotFoundException($"File {fileId} cannot be read any more.");
        try
        {
            await InvalidateAsync(fileId, ct).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not (OutOfMemoryException or OperationCanceledException))
        {
            // The time is saved. The thumbnails are a cache: a stored one of the old time is stale by its key and is made again.
            Trace.TraceWarning($"Thumbnails: file {fileId} has its new time, but its thumbnail could not be replaced now: {e.Message}");
        }
    }

    /// <summary>
    /// What "Make a thumbnail" offers for the file, or null when its thumbnail cannot be chosen: no such file, a decode
    /// state other than <c>ok</c>, its bytes or the files folder gone, or a move running.
    /// </summary>
    public async Task<ThumbChoice?> GetChoiceAsync(long fileId, CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ct.ThrowIfCancellationRequested();
        if (!_s.FilesRootAvailable) return null;
        using var gate = _s.Maintenance.TryEnterShared();
        if (gate is null || Readable(fileId) is not { } file) return null;
        var (src, path) = file;
        var video = TypeOf(src).Kind == MediaKind.Video;
        var delays = video ? null : await ReadAsync(fileId, t => _maker.ReadFrameDelaysAsync(path, TypeOf(src), t), ct).ConfigureAwait(false);
        return new ThumbChoice(!video, src.DurationMs, delays, src.ThumbTimeMs);
    }

    /// <summary>
    /// The frame at <paramref name="atMs"/> as the thumbnail would show it, at <see cref="ThumbSpec.LargeSide"/>, in memory
    /// only; null when it cannot be rendered now.
    /// </summary>
    public async Task<EncodedThumb?> RenderPreviewAsync(long fileId, long atMs, CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ct.ThrowIfCancellationRequested();
        if (!_s.FilesRootAvailable) return null;
        using var gate = _s.Maintenance.TryEnterShared();   // a move must not find the file open
        if (gate is null || Readable(fileId) is not { } file) return null;
        return await ReadAsync(fileId, t => _maker.MakePreviewAsync(file.Path, TypeOf(file.Source), ThumbSpec.LargeSide, atMs, t), ct)
            .ConfigureAwait(false);
    }

    /// <summary>Runs one read of the file's bytes that a trash, restore or purge can stop; null when one did, or has the file now.</summary>
    private async Task<T?> ReadAsync<T>(long fileId, Func<CancellationToken, Task<T?>> read, CancellationToken ct) where T : class
    {
        var reader = new Reader(fileId, CancellationTokenSource.CreateLinkedTokenSource(ct));
        Task<T?> task;
        lock (_renders)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_held.ContainsKey(fileId)) return null;
            task = Task.Run(() => read(reader.Cts.Token), CancellationToken.None);
            Track(task, reader);
        }

        try
        {
            return await task.ConfigureAwait(false);
        }
        catch (Exception e) when (reader.Stopped && !ct.IsCancellationRequested && e is not OutOfMemoryException)
        {
            return null;
        }
    }

    // Under _renders.
    private void Track(Task task, Reader reader)
    {
        _running.Add(task, reader);
        _ = task.ContinueWith(t =>
        {
            _ = t.Exception;   // observed: a render whose waiters all left may still fail
            lock (_renders)
            {
                _running.Remove(t);
                reader.Cts.Dispose();
            }
        }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    async Task<IDisposable?> IFileReaders.StopAsync(IReadOnlyCollection<long> fileIds)
    {
        var ids = fileIds.ToHashSet();
        var readers = new List<Reader>();
        var tasks = new List<Task>();
        lock (_renders)
        {
            foreach (var id in ids)
            {
                if (!_held.TryGetValue(id, out var held)) _held[id] = held = new Held();
                held.Count++;
            }

            foreach (var (task, reader) in _running)
            {
                if (!ids.Contains(reader.FileId)) continue;
                reader.Stopped = true;
                readers.Add(reader);
                tasks.Add(task);
            }

            foreach (var key in _renders.Keys.Where(k => ids.Contains(k.FileId)).ToList()) _renders.Remove(key);
        }

        var lease = new Lease(this, ids);
        var handedOut = false;
        try
        {
            foreach (var reader in readers) Cancel(reader.Cts);
            try
            {
                await Task.WhenAll(tasks).WaitAsync(StopWait).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                Trace.TraceWarning($"Thumbnails: a render did not stop within {StopWait.TotalSeconds:0.#} s; the file may still be open.");
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                // How a stopped render ended does not matter here, only that it did.
            }

            handedOut = true;
            return lease;
        }
        finally
        {
            // Never handed out: nobody else could let the files be read again.
            if (!handedOut) lease.Dispose();
        }
    }

    private static void Cancel(CancellationTokenSource cts)
    {
        try
        {
            cts.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // It ended meanwhile.
        }
        catch (AggregateException e)
        {
            // A callback on the token threw. The token is cancelled all the same, and the others' callbacks ran.
            Trace.TraceWarning($"Thumbnails: stopping a render: {e.Message}");
        }
    }

    private async Task WhenReleasedAsync(long fileId, CancellationToken ct)
    {
        while (true)
        {
            Task released;
            lock (_renders)
            {
                if (_disposed || !_held.TryGetValue(fileId, out var held)) return;
                released = held.Released.Task;
            }

            await released.WaitAsync(ct).ConfigureAwait(false);
        }
    }

    private void Release(IReadOnlyCollection<long> ids)
    {
        lock (_renders)
        {
            foreach (var id in ids)
            {
                if (!_held.TryGetValue(id, out var held) || --held.Count > 0) continue;
                _held.Remove(id);
                held.Released.TrySetResult();
            }
        }
    }

    private (ThumbSource Source, string Path)? Readable(long fileId)
    {
        ThumbSource? src;
        using (var c = _s.Db.OpenReader()) src = FilesRepository.GetThumbSource(c, null, fileId);
        return src is { DecodeState: DecodeState.Ok } && Locate(src) is { } path ? (src, path) : null;
    }

    /// <summary>
    /// The <c>thumbs_rebuild</c> job (payload <see cref="ThumbRebuildPayload"/>): a fresh run (<c>AfterId</c> 0) clears
    /// <c>thumbs.db</c>, then every file (live and trashed) gets its <c>t256</c> again, in id order, a slice at a time.
    /// Progress is files done of those there were at the start. After each slice the last id is saved in the job's own
    /// payload (<see cref="JobStore.SetPayloadAsync"/>), so the same job resumes there after a restart without clearing
    /// again, and a cancelled or failed job leaves nothing behind outside its row.
    /// </summary>
    public JobHandler AsRebuildHandler() => async (job, progress, ct) =>
    {
        var payload = JsonSerializer.Deserialize(job.Payload, JobJson.Default.ThumbRebuildPayload)
                      ?? throw new InvalidDataException($"Thumbnail rebuild job {job.Id} has no payload.");
        // Clearing first and then rendering nothing would throw away every thumbnail: wait for the files.
        if (!_s.FilesRootAvailable) throw new PauseQueueException(LibrarySession.FilesRootUnavailableReason);
        var jobs = new JobStore(_s.Db, _s.Clock);
        var after = payload.AfterId;
        long total, done;
        using (var c = _s.Db.OpenReader())
        {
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
            foreach (var id in ids)
            {
                // Shared, per file: a files-root move waits for the one being read, and the rebuild then waits for the move
                // (an open file cannot be moved or removed on Windows). Not a queue hold: that would wait for the whole job.
                using var gate = await _s.Maintenance.EnterSharedAsync(ct).ConfigureAwait(false);
                // Asked under the gate, for each file: without its folder a file renders nothing, and must not count as done.
                if (!_s.FilesRootAvailable) throw new PauseQueueException(LibrarySession.FilesRootUnavailableReason);
                await GetAsync(id, ThumbKind.T256, ct).ConfigureAwait(false);
            }
            after = ids[^1];
            done += ids.Count;
            await jobs.SetPayloadAsync(job.Id, JsonSerializer.Serialize(new ThumbRebuildPayload(after), JobJson.Default.ThumbRebuildPayload))
                .ConfigureAwait(false);
            progress.Report(total == 0 ? 1 : Math.Min(1.0, (double)done / total));
        }

        progress.Report(1);
        return null;
    };

    private static long Count(SqliteConnection c, string sql, long after)
    {
        using var cmd = c.Cmd(sql).P("$after", after);
        return (long)cmd.ExecuteScalar()!;
    }

    private async Task<(EncodedThumb? Thumb, bool Stopped)> JoinRenderAsync((long FileId, ThumbKind Kind, string Key) id, ThumbSource src,
        CancellationToken ct)
    {
        Render render;
        lock (_renders)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_held.ContainsKey(id.FileId)) return (null, true);
            if (!_renders.TryGetValue(id, out render!))
            {
                render = new Render(id.FileId);
                _renders[id] = render;
                var r = render;
                r.Task = Task.Run(() => RenderAsync(id, src, r.Cts.Token), CancellationToken.None);
                _ = r.Task.ContinueWith(_ =>
                {
                    lock (_renders)
                    {
                        if (_renders.TryGetValue(id, out var current) && current == r) _renders.Remove(id);
                    }
                }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
                Track(r.Task, r);
            }

            render.Waiters++;
        }

        try
        {
            var thumb = await render.Task.WaitAsync(ct).ConfigureAwait(false);
            return (thumb, render.Stopped);
        }
        catch (Exception e) when (render.Stopped && !ct.IsCancellationRequested && !_disposed && e is not OutOfMemoryException)
        {
            return (null, true);
        }
        finally
        {
            lock (_renders)
            {
                // The last waiter gone: nobody wants this render any more. A later request starts a new one.
                if (--render.Waiters == 0 && !render.Task.IsCompleted)
                {
                    Cancel(render.Cts);
                    if (_renders.TryGetValue(id, out var current) && current == render) _renders.Remove(id);
                }
            }
        }
    }

    private async Task<EncodedThumb?> RenderAsync((long FileId, ThumbKind Kind, string Key) id, ThumbSource src, CancellationToken ct)
    {
        if (Locate(src) is not { } path) return null;

        var side = id.Kind == ThumbKind.T256 ? ThumbSpec.SmallSide : ThumbSpec.LargeSide;
        var thumb = id.Kind == ThumbKind.Loop
            ? await _loops!.MakeAsync(path, TypeOf(src), src.FrameCount, src.DurationMs, ct).ConfigureAwait(false)
            : await _maker.MakeAsync(path, TypeOf(src), side, src.ThumbTimeMs, ct).ConfigureAwait(false);
        if (thumb is null) return null;
        // The thumbnail time may have changed while this rendered: the old picture must not replace the new one.
        if (id.Kind != ThumbKind.Loop && !IsCurrent(id.FileId, id.Key)) return thumb;
        try
        {
            await _s.Thumbs.PutAsync(id.FileId, id.Kind, thumb, id.Key).ConfigureAwait(false);
            var cap = CapBytes();
            if (id.Kind != ThumbKind.T256 && _s.Thumbs.CachedBytes > cap)
                await _s.Thumbs.EvictToCapAsync(cap - EvictionMargin(cap)).ConfigureAwait(false);
        }
        catch (Exception e) when (e is SqliteException or ObjectDisposedException or IOException)
        {
            // thumbs.db is a cache: the thumbnail is still shown, and made again next time.
            Trace.TraceWarning($"Thumbnails: could not store the {id.Kind} of file {id.FileId}: {e.Message}");
        }

        return thumb;
    }

    private bool IsCurrent(long fileId, string key)
    {
        using var c = _s.Db.OpenReader();
        return FilesRepository.GetThumbSource(c, null, fileId) is { } now && ThumbSpec.SourceKey(now.Sha256, now.ThumbTimeMs) == key;
    }

    /// <summary>
    /// Stops the renders still running (their waiters get <see cref="OperationCanceledException"/>) and returns once they ended,
    /// so none writes to <c>thumbs.db</c> after the library closes. Later <see cref="GetAsync"/> calls throw
    /// <see cref="ObjectDisposedException"/>. The host calls it after the callers that load thumbnails have stopped and
    /// before it disposes the <see cref="LibrarySession"/>. Disposing twice is fine.
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        Task[] running;
        lock (_renders)
        {
            _disposed = true;
            running = [.. _running.Keys];
            foreach (var reader in _running.Values.ToList()) Cancel(reader.Cts);
            foreach (var held in _held.Values) held.Released.TrySetResult();   // its waiters find the service disposed
        }

        foreach (var task in running)
        {
            try
            {
                await task.ConfigureAwait(false);
            }
            catch (Exception e)
            {
                // Whatever ended this render (the cancellation, a library that closed under it, or a fault nobody listed, such as
                // a decoder's own exception type): the others must still be waited for, or the session closes under them.
                if (e is not (OperationCanceledException or ObjectDisposedException or SqliteException or IOException))
                    Trace.TraceWarning($"Thumbnails: a render ended in {e.GetType().Name} while closing: {e.Message}");
            }
        }
    }

    /// <summary>
    /// How far below the cap an eviction goes, so the puts that follow do not each run one: a tenth of the cap, at most
    /// 32 MB. The trim at the cap then never frees enough for <see cref="ThumbnailStore.VacuumAfterBytes"/> (64 MB): the
    /// pages it frees are reused by the next thumbnails instead of being moved and given back each time.
    /// </summary>
    internal static long EvictionMargin(long cap) => Math.Min(cap / 10, 32L << 20);

    private static FileType TypeOf(ThumbSource src) => FileType.FromStored(src.Mime, src.Ext);

    /// <summary>One read of a file's bytes, which can be cancelled.</summary>
    private class Reader(long fileId, CancellationTokenSource? cts = null)
    {
        public long FileId => fileId;
        public CancellationTokenSource Cts { get; } = cts ?? new();
        /// <summary>A trash, restore or purge cancelled it.</summary>
        public volatile bool Stopped;
    }

    private sealed class Render(long fileId) : Reader(fileId)
    {
        public Task<EncodedThumb?> Task { get; set; } = null!;
        public int Waiters { get; set; }
    }

    private sealed class Held
    {
        public int Count;
        public TaskCompletionSource Released { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private sealed class Lease(ThumbnailService service, IReadOnlyCollection<long> ids) : IDisposable
    {
        private int _done;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _done, 1) == 0) service.Release(ids);
        }
    }
}
