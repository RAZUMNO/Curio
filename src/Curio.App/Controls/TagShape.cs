using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Curio.App.Controls;

/// <summary>The outline of a luggage tag: a point on the left, two rounded corners on the right.</summary>
public sealed class TagShape : Control
{
    public static readonly StyledProperty<IBrush?> FillProperty = AvaloniaProperty.Register<TagShape, IBrush?>(nameof(Fill));
    public static readonly StyledProperty<double> PointProperty = AvaloniaProperty.Register<TagShape, double>(nameof(Point), 10);
    public static readonly StyledProperty<double> RadiusProperty = AvaloniaProperty.Register<TagShape, double>(nameof(Radius), 5);

    private StreamGeometry? _shape;
    private (double Width, double Height, double Point, double Radius) _shapeOf;

    static TagShape() => AffectsRender<TagShape>(FillProperty, PointProperty, RadiusProperty);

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

    public override void Render(DrawingContext context)
    {
        var (width, height) = (Bounds.Width, Bounds.Height);
        if (Fill is not { } fill || width <= Point + Radius) return;
        if (_shape is null || _shapeOf != (width, height, Point, Radius))
            (_shape, _shapeOf) = (Outline(width, height), (width, height, Point, Radius));
        context.DrawGeometry(fill, null, _shape);
    }

    private StreamGeometry Outline(double width, double height)
    {
        var corner = new Size(Radius, Radius);
        var shape = new StreamGeometry();
        using (var path = shape.Open())
        {
            path.BeginFigure(new Avalonia.Point(0, height / 2), isFilled: true);
            path.LineTo(new Avalonia.Point(Point, 0));
            path.LineTo(new Avalonia.Point(width - Radius, 0));
            path.ArcTo(new Avalonia.Point(width, Radius), corner, 0, false, SweepDirection.Clockwise);
            path.LineTo(new Avalonia.Point(width, height - Radius));
            path.ArcTo(new Avalonia.Point(width - Radius, height), corner, 0, false, SweepDirection.Clockwise);
            path.LineTo(new Avalonia.Point(Point, height));
            path.EndFigure(isClosed: true);
        }

        return shape;
    }
}
