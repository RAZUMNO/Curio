using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Curio.App.Controls;

/// <summary>How an end of a <see cref="PlateShape"/> is cut.</summary>
public enum PlateEnd
{
    Flat,

    /// <summary>A tip in the middle of the end.</summary>
    Point,

    /// <summary>A swallow's tail: the end is cut in at its middle.</summary>
    Notch,

    /// <summary>A slanted end: the lower corner stands further in than the upper one.</summary>
    Slant,
}

/// <summary>A plate whose ends can be pointed or notched, filling its bounds; its line lies inside them.</summary>
public sealed class PlateShape : Control
{
    public static readonly StyledProperty<IBrush?> FillProperty = AvaloniaProperty.Register<PlateShape, IBrush?>(nameof(Fill));
    public static readonly StyledProperty<IBrush?> StrokeProperty = AvaloniaProperty.Register<PlateShape, IBrush?>(nameof(Stroke));
    public static readonly StyledProperty<double> StrokeThicknessProperty =
        AvaloniaProperty.Register<PlateShape, double>(nameof(StrokeThickness), 1);
    public static readonly StyledProperty<PlateEnd> LeftProperty = AvaloniaProperty.Register<PlateShape, PlateEnd>(nameof(Left));
    public static readonly StyledProperty<PlateEnd> RightProperty = AvaloniaProperty.Register<PlateShape, PlateEnd>(nameof(Right));
    public static readonly StyledProperty<double> DepthProperty = AvaloniaProperty.Register<PlateShape, double>(nameof(Depth), 10);
    public static readonly StyledProperty<double> CutProperty = AvaloniaProperty.Register<PlateShape, double>(nameof(Cut));

    static PlateShape() => AffectsRender<PlateShape>(FillProperty, StrokeProperty, StrokeThicknessProperty, LeftProperty,
        RightProperty, DepthProperty, CutProperty);

    public IBrush? Fill
    {
        get => GetValue(FillProperty);
        set => SetValue(FillProperty, value);
    }

    public IBrush? Stroke
    {
        get => GetValue(StrokeProperty);
        set => SetValue(StrokeProperty, value);
    }

    public double StrokeThickness
    {
        get => GetValue(StrokeThicknessProperty);
        set => SetValue(StrokeThicknessProperty, value);
    }

    public PlateEnd Left
    {
        get => GetValue(LeftProperty);
        set => SetValue(LeftProperty, value);
    }

    public PlateEnd Right
    {
        get => GetValue(RightProperty);
        set => SetValue(RightProperty, value);
    }

    /// <summary>How far a point or a notch reaches along the plate.</summary>
    public double Depth
    {
        get => GetValue(DepthProperty);
        set => SetValue(DepthProperty, value);
    }

    /// <summary>How much of the lower right corner is taken off, along each of its two sides.</summary>
    public double Cut
    {
        get => GetValue(CutProperty);
        set => SetValue(CutProperty, value);
    }

    public override void Render(DrawingContext context)
    {
        var line = Stroke is null ? 0 : StrokeThickness;
        var box = new Rect(Bounds.Size).Deflate(line / 2);
        if ((Fill is null && Stroke is null) || box.Width <= 0 || box.Height <= 0) return;
        context.DrawGeometry(Fill, Stroke is null ? null : new Pen(Stroke, line), Outline(box));
    }

    private StreamGeometry Outline(Rect box)
    {
        var depth = Math.Min(Depth, box.Width / 2);
        var middle = box.Center.Y;
        // Where the corners stand, and where the middle of an end is, inward from the box's side.
        var (leftCorner, leftMiddle) = Ends(Left, depth);
        var (rightCorner, rightMiddle) = Ends(Right, depth);
        var topLeft = new Point(box.X + leftCorner, box.Y);
        var low = new Point(box.Right - rightCorner - Slant(Right), box.Bottom);
        var lowLeft = new Point(box.X + leftCorner + Slant(Left), box.Bottom);
        double Slant(PlateEnd end) => end == PlateEnd.Slant ? depth : 0;
        var right = new Point(box.Right - rightMiddle, middle);
        var shape = new StreamGeometry();
        using (var path = shape.Open())
        {
            path.BeginFigure(topLeft, isFilled: true);
            path.LineTo(new Point(box.Right - rightCorner, box.Y));
            if (HasMiddle(Right)) path.LineTo(right);
            if (Cut > 0)
            {
                path.LineTo(Towards(low, HasMiddle(Right) ? right : new Point(box.Right - rightCorner, box.Y), Cut));
                path.LineTo(Towards(low, lowLeft, Cut));
            }
            else
            {
                path.LineTo(low);
            }

            path.LineTo(lowLeft);
            if (HasMiddle(Left)) path.LineTo(new Point(box.X + leftMiddle, middle));
            path.EndFigure(isClosed: true);
        }

        return shape;
    }

    private static bool HasMiddle(PlateEnd end) => end is PlateEnd.Point or PlateEnd.Notch;

    private static (double Corner, double Middle) Ends(PlateEnd end, double depth) => end switch
    {
        PlateEnd.Point => (depth, 0),
        PlateEnd.Notch => (0, depth),
        _ => (0, 0),
    };

    private static Point Towards(Point from, Point to, double far)
    {
        var way = to - from;
        var length = Math.Sqrt((way.X * way.X) + (way.Y * way.Y));
        return length <= far ? to : from + (way * (far / length));
    }
}
