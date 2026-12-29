using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Curio.App.Themes.Endfield;

/// <summary>Which of the drawing's two fields a <see cref="RadarField"/> draws.</summary>
public enum RadarPart
{
    /// <summary>Behind the header: dots to the window's right edge, and circles round a centre below it.</summary>
    Header,

    /// <summary>Behind an empty page: the round screen, in the middle of the control.</summary>
    Page,
}

/// <summary>
/// The round black screen of the game's main menu: dots, thin circles, a broken ring and crosses, as
/// docs/design/boards/endfield-dark.html draws them. Decoration: no hit test, no automation peer. Its geometries are made
/// once per size. UI thread only.
/// </summary>
public sealed class RadarField : Control
{
    /// <summary>Where the header's circles have their centre, from the control's left, as drawn.</summary>
    public const double DrawnCentre = 1012;

    /// <summary>The radius of the header's black disc, and where its centre lies, below the header.</summary>
    public const double HeaderDisc = 330, HeaderCentreY = 232;

    private const double DotsFrom = 240;   // the logo's plate lies over what is left of it

    public static readonly StyledProperty<IBrush?> InkProperty = AvaloniaProperty.Register<RadarField, IBrush?>(nameof(Ink));
    public static readonly StyledProperty<IBrush?> DiskProperty = AvaloniaProperty.Register<RadarField, IBrush?>(nameof(Disk));
    public static readonly StyledProperty<IBrush?> LineProperty = AvaloniaProperty.Register<RadarField, IBrush?>(nameof(Line));
    public static readonly StyledProperty<RadarPart> PartProperty = AvaloniaProperty.Register<RadarField, RadarPart>(nameof(Part));
    public static readonly StyledProperty<double> CentreXProperty =
        AvaloniaProperty.Register<RadarField, double>(nameof(CentreX), DrawnCentre);

    private Geometry? _dots;
    private (double Width, double Opacity, Geometry Arc)[]? _rings;
    private Geometry? _crosses, _ticks;
    private (Size Size, RadarPart Part, double CentreX, double Scale) _made;
    private double _line = 1;   // a whole number of device pixels, near 1

    static RadarField() => AffectsRender<RadarField>(InkProperty, DiskProperty, LineProperty, PartProperty, CentreXProperty);

    public RadarField()
    {
        IsHitTestVisible = false;
        ClipToBounds = true;
    }

    public IBrush? Ink
    {
        get => GetValue(InkProperty);
        set => SetValue(InkProperty, value);
    }

    /// <summary>The disc's fill.</summary>
    public IBrush? Disk
    {
        get => GetValue(DiskProperty);
        set => SetValue(DiskProperty, value);
    }

    /// <summary>The one golden circle.</summary>
    public IBrush? Line
    {
        get => GetValue(LineProperty);
        set => SetValue(LineProperty, value);
    }

    public RadarPart Part
    {
        get => GetValue(PartProperty);
        set => SetValue(PartProperty, value);
    }

    /// <summary>The header's centre, moved right where the places need the room.</summary>
    public double CentreX
    {
        get => GetValue(CentreXProperty);
        set => SetValue(CentreXProperty, value);
    }

    private Point Centre => Part == RadarPart.Header ? new Point(CentreX, HeaderCentreY) : new Point(Bounds.Width / 2, Bounds.Height / 2);

    public override void Render(DrawingContext context)
    {
        if (Ink is not { } ink || Bounds.Width <= 0 || Bounds.Height <= 0) return;
        Make();
        var header = Part == RadarPart.Header;
        var centre = Centre;
        var disc = header ? HeaderDisc : 232;
        context.DrawEllipse(Disk, null, centre, disc, disc);
        using (context.PushOpacity(header ? 0.16 : 0.3)) context.DrawGeometry(ink, null, _dots!);
        foreach (var (width, opacity, arc) in _rings!)
        {
            using (context.PushOpacity(opacity)) context.DrawGeometry(null, new Pen(ink, width), arc);
        }

        // The golden one, whose brush brings its own opacity.
        if (Line is { } line)
            context.DrawEllipse(null, new Pen(line, header ? 1.2 : 1.4), centre, header ? 268 : 240, header ? 268 : 240);

        if (_ticks is not null)
        {
            using (context.PushOpacity(0.4)) context.DrawGeometry(null, new Pen(ink), _ticks);
        }

        using (context.PushOpacity(0.5)) context.DrawGeometry(null, new Pen(ink, _line), _crosses!);
    }

    private void Make()
    {
        var scale = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
        var now = (Bounds.Size, Part, CentreX, scale);
        if (_dots is not null && _made == now) return;
        _made = now;
        _line = Math.Max(1, Math.Round(scale)) / scale;
        var centre = Centre;
        if (Part == RadarPart.Header) MakeHeader(centre);
        else MakePage(centre);
    }

    private void MakeHeader(Point centre)
    {
        var dots = new StreamGeometry();
        using (var path = dots.Open())
        {
            // Rows 28 apart, every other one half a step to the right.
            for (var row = 0; 8 + (28 * row) < Bounds.Height; row++)
            {
                for (var x = DotsFrom + (row % 2 * 14); x < Bounds.Width; x += 28) Square(path, x, 8 + (28 * row), 2);
            }
        }

        _dots = dots;
        _ticks = null;
        _rings =
        [
            Ring(centre, HeaderDisc, 1, 0.16),
            Ring(centre, 300, 5, 0.16, (212, 26), (242, 40), (287, 18)),
            Ring(centre, 224, 1, 0.14, [.. Enumerable.Range(0, 30).Select(i => (i * 12.0, 8.0))]),
            Ring(centre, 620, 1, 0.1),
            Ring(centre, 900, 1, 0.08),
        ];
        // Placed by the drawn centre, so that they move with the circles.
        _crosses = Crosses(centre - new Point(DrawnCentre, HeaderCentreY), 5,
            new Point(692, 98), new Point(1240, 58), new Point(1530, 98), new Point(1660, 30));
    }

    private void MakePage(Point centre)
    {
        // For each row, 32 apart: how far out its dots reach, and how near the middle they come (the picture and the words
        // stand there).
        (int Out, int In)[] rows =
            [(80, 0), (128, 0), (144, 0), (192, 0), (176, 48), (192, 96), (208, 80), (192, 96), (176, 48), (192, 0), (144, 0), (128, 0), (80, 0)];
        var dots = new StreamGeometry();
        using (var path = dots.Open())
        {
            for (var row = 0; row < rows.Length; row++)
            {
                var (far, near) = rows[row];
                for (var x = -far; x <= far; x += 32)
                {
                    if (Math.Abs(x) >= near) Square(path, centre.X + x, centre.Y + (32 * (row - 6)), 2.4);
                }
            }
        }

        _dots = dots;
        _rings =
        [
            Ring(centre, 232, 1, 0.25),
            Ring(centre, 250, 7, 0.8, (130, 34), (167, 44), (214, 30), (310, 34), (347, 44), (34, 30)),
            Ring(centre, 150, 1, 0.3, [.. Enumerable.Range(0, 17).Select(i => (i * 22.0, i < 16 ? 16.0 : 8.0))]),
            Ring(centre, 196, 1, 0.18, (20, 100), (140, 100), (260, 100)),
            Ring(centre, 274, 1, 0.14),
        ];
        var ticks = new StreamGeometry();
        using (var path = ticks.Open())
        {
            foreach (var (x, y, dx, dy) in new[] { (-268, -6, -40, -6), (-268, 0, -46, -7), (-268, 6, -40, -6) })
            {
                path.BeginFigure(centre + new Point(x, y), false);
                path.LineTo(centre + new Point(x + dx, y + dy));
                path.EndFigure(false);
            }
        }

        _ticks = ticks;
        _crosses = Crosses(centre, 7, new Point(-300, -170), new Point(300, -196), new Point(262, 230), new Point(-250, 214));
    }

    private static void Square(StreamGeometryContext path, double x, double y, double side)
    {
        path.BeginFigure(new Point(x, y), true);
        path.LineTo(new Point(x + side, y));
        path.LineTo(new Point(x + side, y + side));
        path.LineTo(new Point(x, y + side));
        path.EndFigure(true);
    }

    // A circle, or its arcs: each from a start (clockwise from three o'clock) over an angle of less than half a turn.
    private static (double, double, Geometry) Ring(Point centre, double radius, double width, double opacity,
        params (double From, double Sweep)[] arcs)
    {
        if (arcs.Length == 0) return (width, opacity, new EllipseGeometry(new Rect(centre.X - radius, centre.Y - radius, 2 * radius, 2 * radius)));
        var geometry = new StreamGeometry();
        using (var path = geometry.Open())
        {
            foreach (var (from, sweep) in arcs)
            {
                path.BeginFigure(At(from), false);
                path.ArcTo(At(from + sweep), new Size(radius, radius), 0, false, SweepDirection.Clockwise);
                path.EndFigure(false);
            }
        }

        return (width, opacity, geometry);

        Point At(double angle) => centre + (radius * new Point(Math.Cos(angle * Math.PI / 180), Math.Sin(angle * Math.PI / 180)));
    }

    private StreamGeometry Crosses(Point origin, double arm, params Point[] at)
    {
        var geometry = new StreamGeometry();
        using var path = geometry.Open();
        foreach (var point in at)
        {
            // The middle of the line on the device's grid, so that it covers whole pixels.
            var c = new Point(Snap(origin.X + point.X), Snap(origin.Y + point.Y));
            path.BeginFigure(c - new Point(arm, 0), false);
            path.LineTo(c + new Point(arm, 0));
            path.EndFigure(false);
            path.BeginFigure(c - new Point(0, arm), false);
            path.LineTo(c + new Point(0, arm));
            path.EndFigure(false);
        }

        return geometry;
    }

    private double Snap(double at)
    {
        var scale = _made.Scale;
        var pixels = Math.Round(_line * scale);
        return (Math.Floor(at * scale) + (pixels % 2 / 2)) / scale;
    }
}
