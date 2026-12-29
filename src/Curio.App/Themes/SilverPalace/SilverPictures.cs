using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace Curio.App.Themes.SilverPalace;

/// <summary>
/// The pack's pictures, decoded at the width they are drawn. A width is kept while a control holds it, and all are freed
/// when the pack leaves. UI thread only.
/// </summary>
internal static class SilverPictures
{
    // They are drawn as brushes.
    private static readonly SharedBitmaps<(string File, int Width)> Decoded = new(disposes: false);

    /// <summary>Test seam: how many bitmaps are held.</summary>
    internal static int Held => Decoded.Count;

    /// <summary>
    /// Makes <paramref name="held"/> <paramref name="file"/> of <c>Assets/Themes</c>, <paramref name="width"/> pixels
    /// wide; never wider than it is.
    /// </summary>
    public static Bitmap Hold(ref Bitmap? held, string file, int width, int fullWidth)
    {
        width = Math.Min(width, fullWidth);
        return Decoded.Hold(ref held, (file, width), () =>
        {
            using var stream = AssetLoader.Open(new Uri("avares://Curio/Assets/Themes/" + file));
            return width == fullWidth ? new Bitmap(stream) : Bitmap.DecodeToWidth(stream, width);
        });
    }

    public static void Drop(ref Bitmap? held) => Decoded.Drop(ref held);

    public static void Release() => Decoded.Release();
}
