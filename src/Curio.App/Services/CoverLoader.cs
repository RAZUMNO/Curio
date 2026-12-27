using System.Diagnostics;
using Avalonia.Media.Imaging;
using Curio.Core.Thumbs;

namespace Curio.App.Services;

/// <summary>
/// The folders' cover pictures: a file's small thumbnail, read and decoded off the UI thread, two at a time. The
/// <see cref="Kept"/> used last are kept. A bitmap that falls out is not disposed, because a row may still draw it; what
/// holds no reference any more is collected.
/// </summary>
public sealed class CoverLoader
{
    private const int Kept = 200;

    /// <summary>The shorter side of a decoded cover: twice the 24 px at which the folder draws it.</summary>
    private const int DecodeSide = 48;

    private readonly Lock _lock = new();
    private readonly SemaphoreSlim _slots = new(2);
    private readonly CancellationTokenSource _closing = new();

    // Under the lock. The list's head is the one used last.
    private readonly Dictionary<long, LinkedListNode<(long File, Bitmap Cover)>> _cache = [];
    private readonly LinkedList<(long File, Bitmap Cover)> _used = new();
    private readonly HashSet<Task> _running = [];
    private readonly Dictionary<long, int> _forgotten = [];   // how often each file was forgotten

    public CoverLoader(LibraryHost host)
        : this((file, ct) => host.Thumbs.GetAsync(file, ThumbKind.T256, ct))
    {
        ArgumentNullException.ThrowIfNull(host);
    }

    internal CoverLoader(Func<long, CancellationToken, Task<EncodedThumb?>> read) => Read = read;

    /// <summary>Test seam: where a thumbnail comes from.</summary>
    internal Func<long, CancellationToken, Task<EncodedThumb?>> Read { get; set; }

    internal int KeptCount
    {
        get
        {
            lock (_lock) return _cache.Count;
        }
    }

    /// <summary>
    /// The cover of the file; null when it has no thumbnail, it cannot be read (logged), or the request was given up.
    /// </summary>
    public Task<Bitmap?> GetAsync(long fileId, CancellationToken ct)
    {
        lock (_lock)
        {
            if (_closing.IsCancellationRequested || ct.IsCancellationRequested) return Task.FromResult<Bitmap?>(null);
            if (_cache.TryGetValue(fileId, out var kept))
            {
                _used.Remove(kept);
                _used.AddFirst(kept);
                return Task.FromResult<Bitmap?>(kept.Value.Cover);
            }

            var loading = Task.Run(() => LoadAsync(fileId, ct), CancellationToken.None);
            _running.Add(loading);
            _ = loading.ContinueWith(
                t =>
                {
                    lock (_lock) _running.Remove(t);
                },
                CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            return loading;
        }
    }

    /// <summary>The file has a new thumbnail: the next request reads it, and no reading started before is kept.</summary>
    public void Forget(long fileId)
    {
        lock (_lock)
        {
            _forgotten[fileId] = _forgotten.GetValueOrDefault(fileId) + 1;
            if (_cache.Remove(fileId, out var kept)) _used.Remove(kept);
        }
    }

    /// <summary>Nothing is read any more; completes when the running readings ended.</summary>
    public Task CloseAsync()
    {
        lock (_lock)
        {
            _closing.Cancel();
            _cache.Clear();
            _used.Clear();
            return Task.WhenAll(_running);
        }
    }

    // Never throws.
    private async Task<Bitmap?> LoadAsync(long fileId, CancellationToken ct)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _closing.Token);
        var token = linked.Token;
        try
        {
            await _slots.WaitAsync(token).ConfigureAwait(false);
            try
            {
                int before;
                lock (_lock) before = _forgotten.GetValueOrDefault(fileId);
                if (await Read(fileId, token).ConfigureAwait(false) is not { } thumb) return null;
                token.ThrowIfCancellationRequested();
                var cover = Decode(thumb);
                lock (_lock)
                {
                    if (_closing.IsCancellationRequested) return null;
                    if (_forgotten.GetValueOrDefault(fileId) == before) Keep(fileId, cover);
                }

                return cover;
            }
            finally
            {
                _slots.Release();
            }
        }
        catch (Exception e) when (e is not OutOfMemoryException && token.IsCancellationRequested)
        {
            return null;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Trace.TraceWarning($"The cover of file {fileId} could not be loaded: {e.Message}");
            return null;
        }
    }

    // Under the lock.
    private void Keep(long fileId, Bitmap cover)
    {
        if (_cache.Remove(fileId, out var old)) _used.Remove(old);
        _cache[fileId] = _used.AddFirst((fileId, cover));
        while (_cache.Count > Kept)
        {
            _cache.Remove(_used.Last!.Value.File);
            _used.RemoveLast();
        }
    }

    private static Bitmap Decode(EncodedThumb thumb)
    {
        using var stream = new MemoryStream(thumb.Data, writable: false);
        if (Math.Min(thumb.Width, thumb.Height) <= DecodeSide) return new Bitmap(stream);
        return thumb.Width < thumb.Height ? Bitmap.DecodeToWidth(stream, DecodeSide) : Bitmap.DecodeToHeight(stream, DecodeSide);
    }
}
