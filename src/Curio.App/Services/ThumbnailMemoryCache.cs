using Avalonia.Media.Imaging;
using Curio.Core.Thumbs;

namespace Curio.App.Services;

/// <summary>
/// <paramref name="Side"/>: the longest side the stored picture was decoded to; 0 as it is stored. <paramref name="Version"/>:
/// counts the times the file's thumbnail was replaced, so an older picture is never found again (eviction lets it go).
/// </summary>
public sealed record ThumbCacheKey(long FileId, ThumbKind Kind, int Side = 0, int Version = 0);

/// <summary>
/// Decoded thumbnails, least recently used evicted first once they take more than the cap (width × height × 4 bytes each).
/// A pinned bitmap (one a tile shows) is never evicted or disposed by eviction; an evicted one is disposed. Its one user,
/// <see cref="TileLoader"/>, calls it on the UI thread, so bitmaps are disposed there.
/// </summary>
public sealed class ThumbnailMemoryCache(long capBytes)
{
    public const long DefaultCapBytes = 128L << 20;

    private readonly Lock _lock = new();
    private readonly LinkedList<Entry> _order = new();   // most recently used first
    private readonly Dictionary<ThumbCacheKey, LinkedListNode<Entry>> _entries = [];
    private long _bytes;

    /// <summary>How a bitmap is let go (tests record it).</summary>
    internal Action<Bitmap> Release { get; init; } = b => b.Dispose();

    /// <summary>The decoded bytes held now.</summary>
    public long Bytes
    {
        get
        {
            lock (_lock) return _bytes;
        }
    }

    public Bitmap? TryGet(ThumbCacheKey key)
    {
        lock (_lock)
        {
            if (!_entries.TryGetValue(key, out var node)) return null;
            _order.Remove(node);
            _order.AddFirst(node);
            return node.Value.Bitmap;
        }
    }

    /// <summary>
    /// Takes <paramref name="bitmap"/> over (a key already held keeps its bitmap and the new one is disposed). The entry
    /// added is not evicted by its own addition, so that it can be pinned.
    /// </summary>
    public void Add(ThumbCacheKey key, Bitmap bitmap)
    {
        ArgumentNullException.ThrowIfNull(bitmap);
        lock (_lock)
        {
            if (_entries.TryGetValue(key, out var held))
            {
                if (!ReferenceEquals(held.Value.Bitmap, bitmap)) Release(bitmap);
                return;
            }

            var entry = new Entry(key, bitmap, (long)bitmap.PixelSize.Width * bitmap.PixelSize.Height * 4);
            _entries[key] = _order.AddFirst(entry);
            _bytes += entry.Bytes;
            Trim(keep: entry);
        }
    }

    public void Pin(ThumbCacheKey key)
    {
        lock (_lock)
        {
            if (_entries.TryGetValue(key, out var node)) node.Value.Pins++;
        }
    }

    public void Unpin(ThumbCacheKey key)
    {
        lock (_lock)
        {
            if (!_entries.TryGetValue(key, out var node) || node.Value.Pins == 0) return;
            node.Value.Pins--;
            Trim(keep: null);
        }
    }

    /// <summary>Disposes everything, pinned or not: only when no control draws any of it any more.</summary>
    public void Clear()
    {
        lock (_lock)
        {
            foreach (var entry in _order) Release(entry.Bitmap);
            _order.Clear();
            _entries.Clear();
            _bytes = 0;
        }
    }

    // Under _lock.
    private void Trim(Entry? keep)
    {
        var node = _order.Last;
        while (node is not null && _bytes > capBytes)
        {
            var previous = node.Previous;
            var entry = node.Value;
            if (entry.Pins == 0 && !ReferenceEquals(entry, keep))
            {
                _order.Remove(node);
                _entries.Remove(entry.Key);
                _bytes -= entry.Bytes;
                Release(entry.Bitmap);
            }

            node = previous;
        }
    }

    private sealed class Entry(ThumbCacheKey key, Bitmap bitmap, long bytes)
    {
        public ThumbCacheKey Key { get; } = key;
        public Bitmap Bitmap { get; } = bitmap;
        public long Bytes { get; } = bytes;
        public int Pins { get; set; }
    }
}
