using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace Curio.App.Themes.SilverPalace;

/// <summary>
/// The gilt rosette of a banknote, as large as its bounds allow and in their middle. Its thousands of line segments are
/// drawn once per size in pixels and kept while a rosette that drew it is shown. Its middle is empty for what stands on
/// it: within 198 / 1024 of the width from its centre. Decoration.
/// </summary>
public sealed class Rosette : Control
{
    private const double Units = 1024;   // the drawing is made on a square of this side, centred on 0,0
    private static readonly Dictionary<int, Shared> Drawn = [];
    private readonly List<(int Pixels, Shared Bitmap)> _held = [];   // every size this one has drawn

    private sealed class Shared(RenderTargetBitmap bitmap)
    {
        public RenderTargetBitmap Bitmap { get; } = bitmap;
        public int Users { get; set; }
    }

    public Rosette() => IsHitTestVisible = false;

    /// <summary>Test seam: how many bitmaps are held.</summary>
    internal static int Cached => Drawn.Count;

    public static void Release()
    {
        foreach (var drawn in Drawn.Values) drawn.Bitmap.Dispose();
        Drawn.Clear();
    }

    public override void Render(DrawingContext context)
    {
        var side = Math.Min(Bounds.Width, Bounds.Height);
        if (side <= 0) return;
        var pixels = (int)Math.Ceiling(side * (TopLevel.GetTopLevel(this)?.RenderScaling ?? 1));
        if (!Drawn.TryGetValue(pixels, out var drawn)) Drawn[pixels] = drawn = new Shared(Draw(pixels));
        if (!_held.Contains((pixels, drawn)))
        {
            _held.Add((pixels, drawn));
            drawn.Users++;
        }

        context.DrawImage(drawn.Bitmap, new Rect(0, 0, pixels, pixels),
            new Rect((Bounds.Width - side) / 2, (Bounds.Height - side) / 2, side, side));
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        foreach (var (pixels, drawn) in _held)
        {
            // Release may have thrown it away already.
            if (--drawn.Users > 0 || !Drawn.TryGetValue(pixels, out var current) || current != drawn) continue;
            Drawn.Remove(pixels);
            drawn.Bitmap.Dispose();
        }

        _held.Clear();
    }

    private static RenderTargetBitmap Draw(int pixels)
    {
        var bitmap = new RenderTargetBitmap(new PixelSize(pixels, pixels));
        using var context = bitmap.CreateDrawingContext();
        var gold = new SolidColorBrush(Color.FromRgb(0xD9, 0xB6, 0x6A));
        using var place = context.PushTransform(Matrix.CreateTranslation(Units / 2, Units / 2)
            * Matrix.CreateScale(pixels / Units, pixels / Units));

        // Three bands of interlaced waves: radius, swing, waves around, copies turned by a step.
        Band(context, gold, 452, 38, 30, 8, 1.5, 1.1, 0.8);
        Band(context, gold, 340, 78, 16, 12, 1.875, 1.1, 0.95);
        Band(context, gold, 236, 24, 40, 6, 1.5, 1, 0.9);
        foreach (var (radius, line) in new[] { (499.0, 2.2), (492, 1), (266, 1.6), (206, 2), (198, 0.9) })
        {
            context.DrawEllipse(null, new Pen(gold, line), default, radius, radius);
        }

        var tick = new StreamGeometry();
        using (var path = tick.Open())
        {
            path.BeginFigure(new Point(0, -510), isFilled: true);
            path.LineTo(new Point(3, -501));
            path.LineTo(new Point(-3, -501));
            path.EndFigure(isClosed: true);
        }

        for (var degrees = 0; degrees < 360; degrees += 3)
        {
            using (context.PushTransform(Matrix.CreateRotation(degrees * Math.PI / 180)))
                context.DrawGeometry(gold, null, tick);
        }

        return bitmap;
    }

    private static void Band(DrawingContext context, IBrush gold, double radius, double swing, int waves, int copies,
        double step, double line, double opacity)
    {
        const int Segments = 1440;
        var wave = new StreamGeometry();
        using (var path = wave.Open())
        {
            for (var i = 0; i < Segments; i++)
            {
                var angle = i * 2 * Math.PI / Segments;
                var far = radius + (swing * Math.Sin(waves * angle));
                var point = new Point(far * Math.Cos(angle), far * Math.Sin(angle));
                if (i == 0) path.BeginFigure(point, isFilled: false);
                else path.LineTo(point);
            }

            path.EndFigure(isClosed: true);
        }

        var pen = new Pen(gold, line);
        using var faint = context.PushOpacity(opacity);
        for (var copy = 0; copy < copies; copy++)
        {
            using (context.PushTransform(Matrix.CreateRotation(copy * step * Math.PI / 180)))
                context.DrawGeometry(null, pen, wave);
        }
    }
}
