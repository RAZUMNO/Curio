using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Curio.App.Themes.Endfield;

/// <summary>
/// The light plate the name stands on: its right edge slants, a grey strip with a thin line follows it, faint triangles lie
/// on it, and under it runs the line of pink, mint and yellow, the only one in the app. It is light in both modes.
/// Decoration: no hit test, no automation peer.
/// </summary>
public sealed class EndfieldPlate : Control
{
    private const double Slant = 0.5;       // to the right, per px down
    private const double PlateWidth = 240;  // at its foot
    private const double LineHeight = 5;

    private static readonly IBrush Shadow = new SolidColorBrush(Color.FromRgb(0x3C, 0x3C, 0x3C));
    private static readonly IBrush Strip = new SolidColorBrush(Color.FromRgb(0x6A, 0x6A, 0x69));
    private static readonly IPen Hatch = new Pen(new SolidColorBrush(Color.FromArgb(0x0D, 0, 0, 0)));
    private static readonly IBrush[] Colours =
    [
        new SolidColorBrush(Color.FromRgb(0xF0, 0x3C, 0xC8)),
        new SolidColorBrush(Color.FromRgb(0x35, 0xE6, 0xB0)),
        new SolidColorBrush(Color.FromRgb(0xFF, 0xF5, 0x00)),
    ];

    public static readonly StyledProperty<IBrush?> FillProperty = AvaloniaProperty.Register<EndfieldPlate, IBrush?>(nameof(Fill));

    static EndfieldPlate() => AffectsRender<EndfieldPlate>(FillProperty);

    public EndfieldPlate() => IsHitTestVisible = false;

    public IBrush? Fill
    {
        get => GetValue(FillProperty);
        set => SetValue(FillProperty, value);
    }

    public override void Render(DrawingContext context)
    {
        var height = Bounds.Height;
        if (height <= 0) return;
        var lean = Slant * height;
        context.DrawGeometry(Shadow, null, Slanted(0, PlateWidth + 22 - lean, height));
        context.DrawGeometry(Strip, null, Slanted(PlateWidth + 12 - lean, PlateWidth + 15 - lean, height));
        var plate = Slanted(0, PlateWidth - lean, height);
        context.DrawGeometry(Fill, null, plate);
        using (context.PushGeometryClip(plate))
        {
            // Lines 20 apart in three directions.
            for (var y = height - 0.5; y > 0; y -= 20) context.DrawLine(Hatch, new Point(0, y), new Point(PlateWidth, y));
            var step = 20 / Math.Cos(Math.PI / 6);
            var rise = height * Math.Tan(Math.PI / 6);
            for (var x = 0.0; x < PlateWidth + rise; x += step)
            {
                context.DrawLine(Hatch, new Point(x, height), new Point(x - rise, 0));
                context.DrawLine(Hatch, new Point(PlateWidth - x, height), new Point(PlateWidth - x + rise, 0));
            }
        }

        // Under the header's own lower edge, its right end cut like the plate.
        var top = height - 1 - LineHeight;
        for (var i = 0; i < Colours.Length; i++)
        {
            var left = i * PlateWidth / 3;
            var right = left + (PlateWidth / 3);
            var last = i == Colours.Length - 1;
            context.DrawGeometry(Colours[i], null,
                Quad(new Point(left, top), new Point(last ? right - (Slant * LineHeight) : right, top),
                    new Point(right, top + LineHeight), new Point(left, top + LineHeight)));
        }
    }

    // From the left edge (or a strip's left side) to a right side that leans out on its way down.
    private StreamGeometry Slanted(double left, double right, double height) => Quad(new Point(left, 0), new Point(right, 0),
        new Point(right + (Slant * height), height), new Point(left > 0 ? left + (Slant * height) : 0, height));

    private static StreamGeometry Quad(Point a, Point b, Point c, Point d)
    {
        var geometry = new StreamGeometry();
        using var path = geometry.Open();
        path.BeginFigure(a, true);
        path.LineTo(b);
        path.LineTo(c);
        path.LineTo(d);
        path.EndFigure(true);
        return geometry;
    }
}
