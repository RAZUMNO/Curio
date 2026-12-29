using Avalonia.Media.Imaging;

namespace Curio.App.Themes.SilverPalace;

/// <summary>
/// Bitmaps that several controls draw, each kept while one of them holds it. A control keeps what it draws in a field and
/// hands that field to <see cref="Hold"/> and <see cref="Drop"/>. UI thread only.
/// </summary>
/// <param name="disposes">
/// Free a bitmap as soon as nobody holds it. Only where the last frame has a count of its own on it (DrawImage); a
/// bitmap in a brush has none, and is left to the finalizer.
/// </param>
internal sealed class SharedBitmaps<TKey>(bool disposes)
    where TKey : notnull
{
    private readonly Dictionary<TKey, (Bitmap Bitmap, int Holders)> _kept = [];

    public int Count => _kept.Count;

    /// <summary>Makes <paramref name="held"/> the bitmap of <paramref name="key"/>, and gives up what it was.</summary>
    public Bitmap Hold(ref Bitmap? held, TKey key, Func<Bitmap> make)
    {
        var kept = _kept.TryGetValue(key, out var found);
        if (kept && ReferenceEquals(found.Bitmap, held)) return found.Bitmap;
        Drop(ref held);
        var bitmap = kept ? found.Bitmap : make();
        _kept[key] = (bitmap, found.Holders + 1);
        return held = bitmap;
    }

    public void Drop(ref Bitmap? held)
    {
        var bitmap = held;
        held = null;
        if (bitmap is null) return;
        foreach (var (key, kept) in _kept)
        {
            // Not found: Release has thrown it away already.
            if (!ReferenceEquals(kept.Bitmap, bitmap)) continue;
            if (kept.Holders > 1)
            {
                _kept[key] = (bitmap, kept.Holders - 1);
            }
            else
            {
                _kept.Remove(key);
                if (disposes) bitmap.Dispose();
            }

            return;
        }
    }

    /// <summary>The pack leaves: all of them are freed.</summary>
    public void Release()
    {
        foreach (var (bitmap, _) in _kept.Values) bitmap.Dispose();
        _kept.Clear();
    }
}
