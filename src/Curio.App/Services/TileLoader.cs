using System.Diagnostics;
using Avalonia.Media.Imaging;
using Curio.App.ViewModels;
using Curio.Core.Import;
using Curio.Core.Thumbs;
using Curio.Data.Queries;

namespace Curio.App.Services;

/// <summary>Where tiles come from: the library, or a fake in the tests. Both methods are called on worker threads.</summary>
public interface ITileSource
{
    Task<IReadOnlyList<TileInfo>> GetInfoAsync(IReadOnlyList<long> ids, CancellationToken ct);

    Task<EncodedThumb?> GetThumbAsync(long fileId, ThumbKind kind, CancellationToken ct);
}

/// <summary>
/// Loads what the realized tiles show: their information, in batches collected for one UI frame, and their thumbnails,
/// four at a time, decoded off the UI thread. A tile that is cleared cancels its load and lets go of its bitmap, which
/// stays in the <see cref="ThumbnailMemoryCache"/> until that evicts it. Tiles about to be shown can be prepared
/// (<see cref="PrepareAsync"/>), so that they come in with their pictures. <see cref="CloseAsync"/> empties the cache.
/// Every public member is for the UI thread.
/// </summary>
public sealed class TileLoader
{
    private const int BatchSize = 200;
    private const int SmallLimit = ThumbSpec.SmallSide;
    private const int LargeStep = 128;

    private readonly ITileSource _source;
    private readonly ThumbnailMemoryCache _cache;
    private readonly IUiDispatcher _ui;
    private readonly SemaphoreSlim _slots = new(4);
    private readonly CancellationTokenSource _closing = new();
    private readonly Dictionary<long, Load> _loads = [];
    private readonly List<Load> _pending = [];
    private readonly List<Task> _running = [];
    private readonly Dictionary<long, int> _versions = [];   // of the files whose thumbnail was replaced
    private bool _flushPosted;
    private int _thumbsLoading;   // thumbnail loads started and not ended
    private bool _closed;
    private int _decodeSide;   // 0: T256 as it is stored; else T768 decoded to about this many pixels

    public TileLoader(LibraryHost host, ThumbnailMemoryCache cache, IUiDispatcher ui)
        : this(new LibrarySource(host ?? throw new ArgumentNullException(nameof(host))), cache, ui)
    {
    }

    internal TileLoader(ITileSource source, ThumbnailMemoryCache cache, IUiDispatcher ui)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(cache);
        ArgumentNullException.ThrowIfNull(ui);
        _source = source;
        _cache = cache;
        _ui = ui;
    }

    /// <summary>Bytes of a stored thumbnail and the wanted longest side (0: as stored) to a bitmap, on a worker thread.</summary>
    internal Func<EncodedThumb, int, Bitmap> Decode { get; set; } = DecodeBitmap;

    /// <summary>
    /// A tile's side on screen in device pixels: T256 up to 256, T768 above. A change that matters reloads what the
    /// realized tiles show; each keeps its picture until the new one is there. What was decoded stays cached (the cap
    /// evicts it), so that a size that goes back and forth costs nothing.
    /// </summary>
    public int TilePixelSize
    {
        set
        {
            var side = value <= SmallLimit ? 0 : (value + LargeStep - 1) / LargeStep * LargeStep;
            if (side == _decodeSide || _closed) return;
            _decodeSide = side;
            foreach (var load in _loads.Values)
            {
                load.Cancel.Cancel();
                load.Cancel = new CancellationTokenSource();
                StartThumb(load);
            }
        }
    }

    /// <summary>Asks again for the thumbnails of the realized tiles that show none (the files folder is back).</summary>
    public void Reload()
    {
        if (_closed) return;
        foreach (var load in _loads.Values)
        {
            if (load.Tile.Thumbnail is not null) continue;
            load.Cancel.Cancel();
            load.Cancel = new CancellationTokenSource();
            StartThumb(load);
        }
    }

    /// <summary>
    /// The file has a new thumbnail: a load of the old one is dropped, and the tile that shows it keeps its picture until
    /// the new one is there.
    /// </summary>
    public void Refresh(long fileId)
    {
        if (_closed) return;
        _versions[fileId] = _versions.GetValueOrDefault(fileId) + 1;
        if (!_loads.TryGetValue(fileId, out var load)) return;
        load.Cancel.Cancel();
        load.Cancel = new CancellationTokenSource();
        StartThumb(load);
    }

    /// <summary>True while still thumbnails load; preview loops wait for them.</summary>
    internal bool IsLoadingThumbnails => Volatile.Read(ref _thumbsLoading) > 0;

    /// <summary>True while the still thumbnail of this realized tile loads.</summary>
    internal bool IsLoadingThumbnail(FileTile tile) =>
        _loads.TryGetValue(tile.Id, out var load) && Volatile.Read(ref load.Reading) > 0;

    /// <summary>Tiles that are realized now (tests).</summary>
    internal int LoadedCount => _loads.Count;

    /// <summary>A container now shows <paramref name="tile"/>.</summary>
    public void Realized(FileTile tile)
    {
        ArgumentNullException.ThrowIfNull(tile);
        if (_closed) return;
        if (_loads.TryGetValue(tile.Id, out var load))
        {
            if (ReferenceEquals(load.Tile, tile))
            {
                load.Containers++;
                return;
            }

            Drop(load);
        }

        load = new Load(tile);
        _loads[tile.Id] = load;
        // A tile shown before (a reading in place recycles every container) takes its picture back from the memory cache in
        // the same pass, so no frame shows a placeholder. Its information is still asked for again.
        if (tile.Info is { State: DecodeState.Ok } && _cache.TryGet(Key(tile.Id)) is { } remembered) Show(load, Key(tile.Id), remembered);
        _pending.Add(load);
        if (_flushPosted) return;
        _flushPosted = true;
        _ui.Post(Flush);
    }

    /// <summary>
    /// Reads what tiles that are about to be realized need: their information is set on them and their thumbnails go to the
    /// memory cache, where <see cref="Realized"/> finds them in the same pass. Completes when that is done or
    /// <paramref name="ct"/> is cancelled; what arrived by then stays. Never throws. Call it on the UI thread.
    /// </summary>
    internal Task PrepareAsync(IReadOnlyList<FileTile> tiles, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(tiles);
        if (_closed) return Task.CompletedTask;
        (FileTile Tile, ThumbCacheKey Key, TileInfo? Info)[] wanted =
        [
            .. tiles.Select(t => (Tile: t, Key: Key(t.Id), t.Info))
                // TryGet also marks a picture as used: what is shown now is the last to make room for what is new.
                .Where(w => w.Info is null || (w.Info.State == DecodeState.Ok && _cache.TryGet(w.Key) is null)),
        ];
        var task = PrepareCoreAsync(wanted, _decodeSide, ct);
        Track(task);
        return task;
    }

    private async Task PrepareCoreAsync((FileTile Tile, ThumbCacheKey Key, TileInfo? Info)[] wanted, int side, CancellationToken ct)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _closing.Token);
        var token = linked.Token;
        long[] unknown = [.. wanted.Where(w => w.Info is null).Select(w => w.Tile.Id)];
        Dictionary<long, TileInfo> read = [];
        if (unknown.Length > 0)
        {
            try
            {
                var infos = await Task.Run(() => _source.GetInfoAsync(unknown, token), token).ConfigureAwait(false);
                read = infos.ToDictionary(i => i.Id);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                return;
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                Trace.TraceWarning($"Grid: the information of {unknown.Length} tiles could not be read: {e.Message}");
            }

            _ui.Post(() =>
            {
                foreach (var (tile, _, _) in wanted)
                {
                    if (_closed || tile.Info is not null || !read.TryGetValue(tile.Id, out var info)) continue;
                    tile.Info = info;
                    tile.Badge = TileBadges.For(info);
                }
            });
        }

        await Task.WhenAll(wanted
            .Where(w => (w.Info ?? read.GetValueOrDefault(w.Tile.Id))?.State == DecodeState.Ok)
            .Select(w => PrepareThumbAsync(w.Key, side, token))).ConfigureAwait(false);
    }

    private async Task PrepareThumbAsync(ThumbCacheKey key, int side, CancellationToken ct)
    {
        Interlocked.Increment(ref _thumbsLoading);
        try
        {
            if (await ReadThumbAsync(key, side, ct).ConfigureAwait(false) is not { } bitmap) return;
            _ui.Post(() =>
            {
                if (_closed) bitmap.Dispose();
                else _cache.Add(key, bitmap);
            });
        }
        finally
        {
            Interlocked.Decrement(ref _thumbsLoading);
        }
    }

    /// <summary>A container stopped showing <paramref name="tile"/>.</summary>
    public void Cleared(FileTile tile)
    {
        ArgumentNullException.ThrowIfNull(tile);
        if (!_loads.TryGetValue(tile.Id, out var load) || !ReferenceEquals(load.Tile, tile) || --load.Containers > 0) return;
        Drop(load);
    }

    /// <summary>The library is closing: nothing loads any more, the cache is emptied; completes when the running loads ended.</summary>
    public Task CloseAsync()
    {
        if (!_closed)
        {
            _closed = true;
            _closing.Cancel();
            foreach (var load in _loads.Values.ToArray()) Drop(load);
            _pending.Clear();
            _cache.Clear();
        }

        return IdleAsync();
    }

    /// <summary>Completes when the loads running now ended (their results may still be posted).</summary>
    internal Task IdleAsync() => Task.WhenAll(_running.ToArray());

    private void Drop(Load load)
    {
        _loads.Remove(load.Tile.Id);
        load.Cancel.Cancel();
        Release(load);
    }

    // The tile stops drawing its bitmap before the cache may dispose it.
    private void Release(Load load)
    {
        load.Tile.Thumbnail = null;
        if (load.Pinned is { } key) _cache.Unpin(key);
        load.Pinned = null;
    }

    private bool Current(Load load) => !_closed && _loads.TryGetValue(load.Tile.Id, out var current) && current == load;

    private void Track(Task task)
    {
        _running.RemoveAll(t => t.IsCompleted);
        _running.Add(task);
    }

    private void Flush()
    {
        _flushPosted = false;
        if (_closed) return;
        Load[] wanted = [.. _pending.Where(Current)];
        _pending.Clear();
        foreach (var batch in wanted.Chunk(BatchSize)) Track(LoadInfoAsync(batch));
    }

    // Never throws.
    private async Task LoadInfoAsync(Load[] batch)
    {
        var ct = _closing.Token;
        long[] ids = [.. batch.Select(l => l.Tile.Id)];
        IReadOnlyList<TileInfo> infos;
        try
        {
            infos = await Task.Run(() => _source.GetInfoAsync(ids, ct), ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Trace.TraceWarning($"Grid: the information of {ids.Length} tiles could not be read: {e.Message}");
            return;
        }

        _ui.Post(() => Apply(batch, infos));
    }

    private void Apply(Load[] batch, IReadOnlyList<TileInfo> infos)
    {
        var byId = infos.ToDictionary(i => i.Id);
        foreach (var load in batch)
        {
            if (!Current(load) || !byId.TryGetValue(load.Tile.Id, out var info)) continue;
            load.Tile.Info = info;
            load.Tile.Badge = TileBadges.For(info);
            if (info.State != DecodeState.Ok) Release(load);   // no picture, whatever it showed from before
            StartThumb(load);
        }
    }

    private void StartThumb(Load load)
    {
        if (_closed || load.Tile.Info is not { State: DecodeState.Ok }) return;
        var key = Key(load.Tile.Id);
        if (_cache.TryGet(key) is { } cached) Show(load, key, cached);
        else
        {
            Interlocked.Increment(ref _thumbsLoading);
            Interlocked.Increment(ref load.Reading);
            Track(LoadThumbAsync(load, key, _decodeSide, load.Cancel.Token));
        }
    }

    private ThumbCacheKey Key(long fileId) =>
        new(fileId, _decodeSide == 0 ? ThumbKind.T256 : ThumbKind.T768, _decodeSide, _versions.GetValueOrDefault(fileId));

    // Never throws.
    private async Task LoadThumbAsync(Load load, ThumbCacheKey key, int side, CancellationToken ct)
    {
        try
        {
            await LoadThumbCoreAsync(load, key, side, ct).ConfigureAwait(false);
        }
        finally
        {
            Interlocked.Decrement(ref _thumbsLoading);
            Interlocked.Decrement(ref load.Reading);
        }
    }

    private async Task LoadThumbCoreAsync(Load load, ThumbCacheKey key, int side, CancellationToken ct)
    {
        if (await ReadThumbAsync(key, side, ct).ConfigureAwait(false) is not { } bitmap) return;
        _ui.Post(() =>
        {
            // Too late: the tile was cleared, the size changed or the library closed. Nothing ever showed this bitmap.
            if (ct.IsCancellationRequested || !Current(load))
            {
                bitmap.Dispose();
                return;
            }

            _cache.Add(key, bitmap);
            Show(load, key, _cache.TryGet(key)!);
        });
    }

    // Read and decoded off the UI thread, a few at a time. Never throws: null when cancelled, missing or unreadable.
    private async Task<Bitmap?> ReadThumbAsync(ThumbCacheKey key, int side, CancellationToken ct)
    {
        try
        {
            return await Task.Run(async () =>
            {
                await _slots.WaitAsync(ct).ConfigureAwait(false);
                try
                {
                    var thumb = await _source.GetThumbAsync(key.FileId, key.Kind, ct).ConfigureAwait(false);
                    ct.ThrowIfCancellationRequested();
                    return thumb is null ? null : Decode(thumb, side);
                }
                finally
                {
                    _slots.Release();
                }
            }, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return null;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Trace.TraceWarning($"Grid: no thumbnail for file {key.FileId}: {e.Message}");
            return null;
        }
    }

    // One pin per load. The picture shown before is let go only once the tile draws the new one.
    private void Show(Load load, ThumbCacheKey key, Bitmap bitmap)
    {
        var before = load.Pinned;
        if (before != key)
        {
            _cache.Pin(key);
            load.Pinned = key;
        }

        load.Tile.Thumbnail = bitmap;
        if (before is not null && before != key) _cache.Unpin(before);
    }

    private static Bitmap DecodeBitmap(EncodedThumb thumb, int side)
    {
        using var stream = new MemoryStream(thumb.Data, writable: false);
        var longest = Math.Max(thumb.Width, thumb.Height);
        return side > 0 && longest > side
            ? Bitmap.DecodeToWidth(stream, Math.Max(1, (int)((long)thumb.Width * side / longest)))
            : new Bitmap(stream);
    }

    private sealed class Load(FileTile tile)
    {
        public FileTile Tile { get; } = tile;
        public int Containers { get; set; } = 1;
        public CancellationTokenSource Cancel { get; set; } = new();
        public ThumbCacheKey? Pinned { get; set; }

        /// <summary>Thumbnail loads of this tile that have not ended.</summary>
        public int Reading;
    }

    private sealed class LibrarySource(LibraryHost host) : ITileSource
    {
        public Task<IReadOnlyList<TileInfo>> GetInfoAsync(IReadOnlyList<long> ids, CancellationToken ct) =>
            FileQueries.GetTilesAsync(host.Session.Db, ids, ct);

        public Task<EncodedThumb?> GetThumbAsync(long fileId, ThumbKind kind, CancellationToken ct) => host.Thumbs.GetAsync(fileId, kind, ct);
    }
}
