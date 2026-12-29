using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Curio.App.Themes.Endfield;

/// <summary>
/// What the preview lays on its grey: faint height lines, and the yellow slope from the left edge down to the lower right,
/// with white lines on the part of it that the second, solid triangle leaves free. Decoration: no hit test, no automation peer. UI thread only.
/// </summary>
public sealed class EndfieldSlope : Control
{
    private static readonly IBrush Yellow = new SolidColorBrush(Color.FromRgb(0xFF, 0xF5, 0x00));
    private static readonly IBrush Faint = new SolidColorBrush(Color.FromRgb(0x19, 0x19, 0x19), 0.12);
    private static readonly IBrush Lines = new SolidColorBrush(Color.FromArgb(0xF2, 0xFF, 0xFF, 0xFF));

    public EndfieldSlope()
    {
        IsHitTestVisible = false;
        ClipToBounds = true;
    }

    public override void Render(DrawingContext context)
    {
        var (width, height) = Bounds.Size;
        if (width <= 0 || height <= 0) return;
        var area = new Rect(Bounds.Size);
        ContourLines.Paint(context, Faint, area, new Point(-500, -120), 0.8636, TileMode.None);
        var top = new Point(0, height * 0.2);
        var slope = Shape(top, new Point(width, height * 0.78), new Point(width, height), new Point(0, height));
        context.DrawGeometry(Yellow, null, slope);
        using (context.PushGeometryClip(slope))
            ContourLines.Paint(context, Lines, area, new Point(-760, -40), 0.91, TileMode.None);
        context.DrawGeometry(Yellow, null, Shape(top, new Point(width * 0.78, height), new Point(0, height)));
    }

    private static StreamGeometry Shape(params ReadOnlySpan<Point> corners)
    {
        var geometry = new StreamGeometry();
        using var path = geometry.Open();
        path.BeginFigure(corners[0], true);
        foreach (var corner in corners[1..]) path.LineTo(corner);
        path.EndFigure(true);
        return geometry;
    }
}
