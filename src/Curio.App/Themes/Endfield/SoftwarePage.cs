using System.Buffers;
using System.Numerics;
using System.Runtime.InteropServices;
using SkiaSharp;

namespace Curio.App.Themes.Endfield;

/// <summary>
/// <see cref="PageGlows"/>' page where the processor draws. Skia shades each gradient pixel by pixel there, which over the
/// whole page costs tenths of a second a paint. So the page is composed once for its size and colours, without rounding, as
/// a coarse grid of points <c>cell</c> apart, and a paint blends between them, rounding with the dither, only where it
/// paints. Held: the grid, 1.5 MB at most; no Skia object. Any thread.
/// </summary>
internal sealed class SoftwarePage
{
    private const int FinestCell = 8;
    private const int MostBytes = 1_500_000;   // with the rows below, under 2 MB for a page of any size
    private const int Band = 16;   // rows composed and handed to Skia at a time: a small buffer, which the pool keeps

    // Ordered dither, 8 x 8: what is added to a channel before its fraction is cut off, in 65536ths of a level.
    private static readonly int[] Dither =
    [
        .. new[]
        {
            0, 32, 8, 40, 2, 34, 10, 42, 48, 16, 56, 24, 50, 18, 58, 26, 12, 44, 4, 36, 14, 46, 6, 38, 60, 28, 52, 20, 62, 30,
            54, 22, 3, 35, 11, 43, 1, 33, 9, 41, 51, 19, 59, 27, 49, 17, 57, 25, 15, 47, 7, 39, 13, 45, 5, 37, 63, 31, 55, 23,
            61, 29, 53, 21,
        }.Select(v => (v * 1024) + 512),
    ];

    private readonly Lock _gate = new();
    private PointGrid? _grid;
    private int _composed;

    /// <summary>Test seam: how often the grid was composed.</summary>
    internal int Composed => Volatile.Read(ref _composed);

    /// <summary>Test seam: the bytes held.</summary>
    internal int Bytes => _grid is { } grid ? grid.Points.Length * 16 : 0;

    public void Release()
    {
        lock (_gate) _grid = null;
    }

    /// <summary>
    /// Paints what the canvas' clip leaves of the page, <paramref name="width"/> x <paramref name="height"/> from the
    /// canvas' origin. False, with nothing painted, if the canvas is turned or mirrored.
    /// </summary>
    public bool TryPaint(SKCanvas canvas, float width, float height, int[] shades, Action<SKCanvas> page)
    {
        var matrix = canvas.TotalMatrix;
        if (matrix.SkewX != 0 || matrix.SkewY != 0 || matrix.Persp0 != 0 || matrix.Persp1 != 0 || matrix.ScaleX <= 0 ||
            matrix.ScaleY <= 0) return false;

        // The device pixels whose centres are on the page, as a rectangle without antialiasing covers them, and in the clip.
        var clip = canvas.DeviceClipBounds;
        var left = Math.Max(clip.Left, (int)MathF.Ceiling(matrix.TransX - 0.5f));
        var top = Math.Max(clip.Top, (int)MathF.Ceiling(matrix.TransY - 0.5f));
        var right = Math.Min(clip.Right, (int)MathF.Ceiling(matrix.TransX + (width * matrix.ScaleX) - 0.5f));
        var bottom = Math.Min(clip.Bottom, (int)MathF.Ceiling(matrix.TransY + (height * matrix.ScaleY) - 0.5f));
        if (right <= left || bottom <= top) return true;

        var grid = Compose(width, height, shades, page);
        var columns = right - left;
        var pixels = ArrayPool<uint>.Shared.Rent(columns * Band);
        var row = ArrayPool<Vector4>.Shared.Rent(grid.Columns);
        try
        {
            canvas.Save();
            canvas.ResetMatrix();
            for (var y = top; y < bottom; y += Band)
            {
                var rows = Math.Min(Band, bottom - y);
                for (var i = 0; i < rows; i++)
                {
                    Row(grid, row, (y + i + 0.5f - matrix.TransY) / matrix.ScaleY / grid.Cell, y + i,
                        pixels.AsSpan(i * columns, columns), left, matrix);
                }

                using var image = SKImage.FromPixelCopy(new SKImageInfo(columns, rows, SKColorType.Bgra8888, SKAlphaType.Opaque),
                    MemoryMarshal.AsBytes(pixels.AsSpan(0, columns * rows)), columns * 4);
                canvas.DrawImage(image, left, y);
            }

            canvas.Restore();
        }
        finally
        {
            ArrayPool<uint>.Shared.Return(pixels);
            ArrayPool<Vector4>.Shared.Return(row);
        }

        return true;
    }

    private static void Row(PointGrid grid, Vector4[] row, float down, int y, Span<uint> pixels, int left, SKMatrix matrix)
    {
        var j = Math.Clamp((int)down, 0, grid.Rows - 2);
        var t = down - j;
        var first = (left + 0.5f - matrix.TransX) / matrix.ScaleX / grid.Cell;
        var step = 1 / matrix.ScaleX / grid.Cell;
        var last = grid.Columns - 2;
        var from = Math.Clamp((int)first, 0, last);
        var to = Math.Clamp((int)(first + (step * (pixels.Length - 1))), 0, last) + 1;
        for (var i = from; i <= to; i++)
        {
            var above = grid.Points[(j * grid.Columns) + i];
            row[i] = above + ((grid.Points[((j + 1) * grid.Columns) + i] - above) * t);
        }

        // Cell by cell, in whole numbers (16 bits of fraction): a pixel is three additions, with any processor.
        var dither = Dither.AsSpan((y & 7) * 8, 8);
        for (var x = 0; x < pixels.Length;)
        {
            var i = Math.Clamp((int)(first + (step * x)), 0, last);
            var end = i == last ? pixels.Length : Math.Clamp((int)MathF.Ceiling((i + 1 - first) / step), x + 1, pixels.Length);
            var change = row[i + 1] - row[i];
            var from65536 = (row[i] + (change * Math.Max(0, first + (step * x) - i))) * 65536;
            var step65536 = change * (step * 65536);
            var (b, g, r) = ((int)from65536.X, (int)from65536.Y, (int)from65536.Z);
            var (db, dg, dr) = ((int)step65536.X, (int)step65536.Y, (int)step65536.Z);
            for (; x < end; x++)
            {
                var d = dither[(left + x) & 7];
                pixels[x] = 0xFF00_0000u | (uint)(((r + d) & 0xFF_0000) | (((g + d) >> 8) & 0xFF00) | ((b + d) >> 16));
                (b, g, r) = (b + db, g + dg, r + dr);
            }
        }
    }

    private PointGrid Compose(float width, float height, int[] shades, Action<SKCanvas> page)
    {
        lock (_gate)
        {
            if (_grid is { } held && held.Width == width && held.Height == height && held.Shades.AsSpan().SequenceEqual(shades))
                return held;

            // Coarser on a page so large that the grid would be over its limit.
            var cell = Math.Max(FinestCell, (int)MathF.Ceiling(MathF.Sqrt(width * height * 16 / MostBytes)));
            int columns, rows;
            while (true)
            {
                (columns, rows) = ((int)MathF.Ceiling(width / cell) + 1, (int)MathF.Ceiling(height / cell) + 1);
                if ((long)columns * rows * 16 <= MostBytes) break;
                cell++;
            }

            using var surface = SKSurface.Create(new SKImageInfo(columns, rows, SKColorType.RgbaF32, SKAlphaType.Premul));
            // Point (i, j) of the grid is the page at (i, j) * cell.
            surface.Canvas.Translate(0.5f, 0.5f);
            surface.Canvas.Scale(1f / cell);
            page(surface.Canvas);
            surface.Canvas.Flush();

            using var drawn = surface.PeekPixels();
            var points = new Vector4[columns * rows];
            for (var y = 0; y < rows; y++)
            {
                var line = MemoryMarshal.Cast<byte, float>(drawn.GetPixelSpan().Slice(y * drawn.RowBytes, columns * 16));
                for (var x = 0; x < columns; x++)
                {
                    // In the order of the pixels' bytes: blue, green, red, alpha.
                    points[(y * columns) + x] = new Vector4(line[(4 * x) + 2], line[(4 * x) + 1], line[4 * x], 1f) * 255f;
                }
            }

            Interlocked.Increment(ref _composed);
            return _grid = new PointGrid(width, height, shades, cell, columns, rows, points);
        }
    }

    private sealed record PointGrid(float Width, float Height, int[] Shades, int Cell, int Columns, int Rows, Vector4[] Points);
}
