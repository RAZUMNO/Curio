using System.Runtime.InteropServices;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media.Imaging;

namespace Curio.App.Tests;

/// <summary>
/// Renders a shown TopLevel through Skia and saves it as artifacts/snapshots/{name}.png,
/// so agents in cloud sessions (and CI artifact viewers) can look at the real UI.
/// </summary>
internal static class Snapshots
{
    public static WriteableBitmap Capture(TopLevel topLevel, string name)
    {
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        var frame = topLevel.CaptureRenderedFrame()
            ?? throw new InvalidOperationException("No frame rendered; UseHeadlessDrawing must be false.");
        Directory.CreateDirectory(RepoPaths.Snapshots);
        frame.Save(Path.Combine(RepoPaths.Snapshots, name + ".png"), PngBitmapEncoderOptions.Default);
        return frame;
    }

    /// <summary>Counts distinct 32-bit pixels on a sparse row sample, stopping at <paramref name="max"/>.</summary>
    public static int DistinctColors(WriteableBitmap bitmap, int max = 16)
    {
        using var fb = bitmap.Lock();
        var seen = new HashSet<int>();
        var row = new int[fb.Size.Width];
        for (var y = 0; y < fb.Size.Height; y += 7)
        {
            Marshal.Copy(fb.Address + (y * fb.RowBytes), row, 0, row.Length);
            foreach (var px in row)
            {
                if (seen.Add(px) && seen.Count >= max)
                {
                    return seen.Count;
                }
            }
        }

        return seen.Count;
    }

    public static uint PixelAt(WriteableBitmap bitmap, int x, int y)
    {
        using var fb = bitmap.Lock();
        return (uint)Marshal.ReadInt32(fb.Address + (y * fb.RowBytes) + (x * 4));
    }
}
