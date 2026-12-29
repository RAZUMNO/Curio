using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace Curio.App.Themes.SilverPalace;

/// <summary>The pack's bitmaps, decoded at the width they are drawn and freed when the pack leaves. UI thread only.</summary>
internal static class SilverPictures
{
    private static readonly Dictionary<(string File, int Width), Bitmap> Decoded = [];

    /// <summary>Test seam: how many bitmaps are held.</summary>
    internal static int Held => Decoded.Count;

    /// <summary><paramref name="file"/> of <c>Assets/Themes</c>, <paramref name="width"/> pixels wide; never wider than it is.</summary>
    public static Bitmap Get(string file, int width, int fullWidth)
    {
        width = Math.Min(width, fullWidth);
        if (Decoded.TryGetValue((file, width), out var bitmap)) return bitmap;
        using var stream = AssetLoader.Open(new Uri("avares://Curio/Assets/Themes/" + file));
        return Decoded[(file, width)] = width == fullWidth ? new Bitmap(stream) : Bitmap.DecodeToWidth(stream, width);
    }

    public static void Release()
    {
        foreach (var bitmap in Decoded.Values) bitmap.Dispose();
        Decoded.Clear();
    }
}
