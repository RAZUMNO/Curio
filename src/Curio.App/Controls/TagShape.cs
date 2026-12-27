using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Curio.App.Controls;

/// <summary>
/// The outline of a luggage tag: a point on the left, two rounded corners on the right. Filled, it fills its bounds. With a
/// <see cref="Stroke"/> it is a line around a tag that lies <see cref="Gap"/> and the line's thickness inside the bounds.
/// </summary>
public sealed class TagShape : Control
{
    public static readonly StyledProperty<IBrush?> FillProperty = AvaloniaProperty.Register<TagShape, IBrush?>(nameof(Fill));
    public static readonly StyledProperty<double> PointProperty = AvaloniaProperty.Register<TagShape, double>(nameof(Point), 10);
    public static readonly StyledProperty<double> RadiusProperty = AvaloniaProperty.Register<TagShape, double>(nameof(Radius), 5);

    public static readonly StyledProperty<IBrush?> StrokeProperty = AvaloniaProperty.Register<TagShape, IBrush?>(nameof(Stroke));

    public static readonly StyledProperty<Thickness> StrokeThicknessProperty =
        AvaloniaProperty.Register<TagShape, Thickness>(nameof(StrokeThickness));

    public static readonly StyledProperty<double> GapProperty = AvaloniaProperty.Register<TagShape, double>(nameof(Gap));

    private StreamGeometry? _shape;
    private (Rect Tag, double Away, double Point, double Radius) _shapeOf;

    static TagShape() =>
        AffectsRender<TagShape>(FillProperty, PointProperty, RadiusProperty, StrokeProperty, StrokeThicknessProperty, GapProperty);

    public IBrush? Fill
    {
        get => GetValue(FillProperty);
        set => SetValue(FillProperty, value);
    }

    /// <summary>How far the point reaches in from the left.</summary>
    public double Point
    {
        get => GetValue(PointProperty);
        set => SetValue(PointProperty, value);
    }

    public double Radius
    {
        get => GetValue(RadiusProperty);
        set => SetValue(RadiusProperty, value);
    }

    /// <summary>The line around the tag; null: none.</summary>
    public IBrush? Stroke
    {
        get => GetValue(StrokeProperty);
        set => SetValue(StrokeProperty, value);
    }

    /// <summary>The line's width, the same on all sides (a <see cref="Thickness"/>, as the outline's token is one).</summary>
    public Thickness StrokeThickness
    {
        get => GetValue(StrokeThicknessProperty);
        set => SetValue(StrokeThicknessProperty, value);
    }

    /// <summary>The room between the tag and the line around it.</summary>
    public double Gap
    {
        get => GetValue(GapProperty);
        set => SetValue(GapProperty, value);
    }

    public override void Render(DrawingContext context)
    {
        var line = Stroke is null ? 0 : StrokeThickness.Left;
        var tag = new Rect(Bounds.Size).Deflate(Stroke is null ? 0 : Gap + line);
        if ((Fill is null && Stroke is null) || tag.Width <= Point + Radius) return;
        var away = Stroke is null ? 0 : Gap + (line / 2);   // of the middle of the line from the tag
        if (_shape is null || _shapeOf != (tag, away, Point, Radius))
            (_shape, _shapeOf) = (Outline(tag, away), (tag, away, Point, Radius));
        context.DrawGeometry(Fill, Stroke is null ? null : new Pen(Stroke, line, lineJoin: PenLineJoin.Round), _shape);
    }

    // The tag's outline, or the one that runs `away` outside it: parallel on every side, with the same centres of the corners.
    private StreamGeometry Outline(Rect tag, double away)
    {
        var half = tag.Height / 2;
        var slant = Math.Sqrt((Point * Point) + (half * half));
        var (top, bottom, right) = (tag.Y - away, tag.Bottom + away, tag.Right + away);
        var tip = tag.X - (away * slant / half);
        var bend = tag.X + (((Point * (half + away)) - (away * slant)) / half);   // where the slants reach the top and bottom
        var radius = Radius + away;
        var corner = new Size(radius, radius);
        var shape = new StreamGeometry();
        using (var path = shape.Open())
        {
            path.BeginFigure(new Avalonia.Point(tip, tag.Y + half), isFilled: true);
            path.LineTo(new Avalonia.Point(bend, top));
            path.LineTo(new Avalonia.Point(right - radius, top));
            path.ArcTo(new Avalonia.Point(right, top + radius), corner, 0, false, SweepDirection.Clockwise);
            path.LineTo(new Avalonia.Point(right, bottom - radius));
            path.ArcTo(new Avalonia.Point(right - radius, bottom), corner, 0, false, SweepDirection.Clockwise);
            path.LineTo(new Avalonia.Point(bend, bottom));
            path.EndFigure(isClosed: true);
        }

        return shape;
    }
}
