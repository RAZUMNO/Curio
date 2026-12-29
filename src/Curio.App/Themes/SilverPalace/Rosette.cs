using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace Curio.App.Themes.SilverPalace;

/// <summary>
/// The gilt rosette of a banknote, as large as its bounds allow and in their middle. Its thousands of line segments are
/// drawn once per size in pixels and kept while a rosette shows that size. Its middle is empty for what stands on it:
/// within 198 / 1024 of the width from its centre. Decoration.
/// </summary>
public sealed class Rosette : Control
{
    private const double Units = 1024;   // the drawing is made on a square of this side, centred on 0,0
    private static readonly SharedBitmaps<int> Drawn = new(disposes: true);
    private Bitmap? _held;
    private TopLevel? _top;

    public Rosette() => IsHitTestVisible = false;

    /// <summary>Test seam: how many bitmaps are held.</summary>
    internal static int Cached => Drawn.Count;

    public static void Release() => Drawn.Release();

    public override void Render(DrawingContext context)
    {
        var side = Math.Min(Bounds.Width, Bounds.Height);
        if (side <= 0) return;
        var pixels = (int)Math.Ceiling(side * (TopLevel.GetTopLevel(this)?.RenderScaling ?? 1));
        var bitmap = Drawn.Hold(ref _held, pixels, () => Draw(pixels));
        context.DrawImage(bitmap, new Rect(0, 0, pixels, pixels),
            new Rect((Bounds.Width - side) / 2, (Bounds.Height - side) / 2, side, side));
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _top = TopLevel.GetTopLevel(this);
        if (_top is not null) _top.ScalingChanged += Rescaled;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        if (_top is not null) _top.ScalingChanged -= Rescaled;
        _top = null;
        Drawn.Drop(ref _held);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        // One with no room is not drawn again, so it would keep what it last drew.
        if (change.Property == BoundsProperty && Math.Min(Bounds.Width, Bounds.Height) <= 0) Drawn.Drop(ref _held);
    }

    // A hidden one too gives up the old scale.
    private void Rescaled(object? sender, EventArgs e)
    {
        Drawn.Drop(ref _held);
        InvalidateVisual();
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
