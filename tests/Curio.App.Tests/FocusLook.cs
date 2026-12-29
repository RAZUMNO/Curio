using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace Curio.App.Tests;

/// <summary>Whether a focus mark is seen: a focused frame held against the same one without the focus.</summary>
internal static class FocusLook
{
    private const int Out = 7;

    /// <summary>
    /// The sides of <paramref name="at"/> that have no mark. A side has one if across its middle, from 7 outside it to 7
    /// inside (less with <paramref name="inside"/>; -1 looks only outside), some pixel differs from the same pixel without
    /// the focus at 3 : 1.
    /// </summary>
    public static List<string> Missing(WriteableBitmap without, WriteableBitmap with, Rect at, int inside = Out)
    {
        var sides = new (string Name, double X, double Y, int Dx, int Dy)[]
        {
            ("top", at.Center.X, at.Y, 0, -1), ("bottom", at.Center.X, at.Bottom - 1, 0, 1),
            ("left", at.X, at.Center.Y, -1, 0), ("right", at.Right - 1, at.Center.Y, 1, 0),
        };
        var (width, height) = (with.PixelSize.Width, with.PixelSize.Height);
        return [.. sides.Where(s => !Enumerable.Range(-inside, inside + Out + 1).Any(d =>
        {
            var (x, y) = ((int)s.X + (s.Dx * d), (int)s.Y + (s.Dy * d));
            return x >= 0 && y >= 0 && x < width && y < height
                && ThemeKitTests.Contrast(At(with, x, y), At(without, x, y)) >= 3;
        })).Select(s => s.Name)];
    }

    private static Color At(WriteableBitmap frame, int x, int y)
    {
        var pixel = Snapshots.PixelAt(frame, x, y);
        using var locked = frame.Lock();
        var red = locked.Format == Avalonia.Platform.PixelFormat.Rgba8888 ? 0 : 16;
        return Color.FromRgb((byte)(pixel >> red), (byte)(pixel >> 8), (byte)(pixel >> (16 - red)));
    }
}
