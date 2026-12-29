using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Media.Immutable;

namespace Curio.App.Themes.SilverPalace;

/// <summary>
/// The night sky behind the header's upper row: painted clouds and birds (<c>docs/design/icon/silver-paint.py</c>) and stars. Its
/// pattern is 1920 wide, stands in the middle and repeats to both sides, every other one mirrored. Decoration.
/// </summary>
public sealed class StarSky : Control
{
    private const double PatternWidth = 1920;
    private const double PatternHeight = 80;   // a lower or higher row shows its middle

    private const int PaintedWidth = 2880;    // drawn PatternWidth wide
    private const double PaintedHeight = 100;

    private static readonly Color[] Lights = [Colors.White, Color.FromRgb(0xB9, 0xD2, 0xFF), Color.FromRgb(0xEB, 0xCF, 0x8C)];
    private static readonly IImmutableBrush Gold = new ImmutableSolidColorBrush(Color.FromRgb(0xF3, 0xDD, 0xA4));

    // x, y, radius in tenths, one of Lights, opacity in hundredths.
    private const string Dots =
        "453,10,11,0,44 128,32,8,1,48 1030,22,6,1,51 1810,4,8,0,47 595,48,8,1,86 648,31,6,1,50 538,72,8,1,90 "
        + "1099,67,6,0,60 553,35,6,0,51 1531,8,11,2,95 996,50,8,1,95 376,33,6,2,73 531,28,8,2,69 1736,9,5,2,49 "
        + "1469,48,6,1,55 341,36,5,0,77 1720,73,8,1,54 618,13,11,2,76 149,48,11,0,43 733,73,8,2,36 "
        + "86,15,8,0,69 844,17,6,1,39 106,14,6,2,37 942,20,5,1,85 562,76,6,0,47 843,38,6,0,62 1243,34,6,0,46 "
        + "71,21,6,1,60 502,26,8,2,42 1094,73,5,0,58 826,71,6,0,53 905,69,8,0,67 1257,53,8,0,90 1836,8,8,2,75 "
        + "86,69,6,0,75 116,14,11,2,63 775,31,5,1,90 25,67,5,0,84 1503,67,5,1,45 1168,63,11,2,61 152,53,5,0,69 "
        + "493,59,5,0,40 1688,69,8,0,85 163,42,11,1,82 597,19,11,0,41 220,48,8,2,95 799,55,11,1,73 "
        + "1806,49,11,0,42 1072,29,6,1,77 627,66,8,2,93 9,14,8,1,68 934,55,11,2,40 471,65,8,1,81 "
        + "1893,48,5,2,89 1045,69,8,2,82 1177,35,6,0,81 695,51,6,0,40 276,62,6,0,89 714,45,8,2,72 "
        + "179,32,6,0,74 627,24,5,2,36 1823,63,8,1,45 1122,39,5,1,45 920,68,6,2,82 1268,65,11,2,49 "
        + "940,18,8,1,80 1031,41,11,0,65 1861,25,11,0,70 482,68,11,2,69 1586,32,11,2,37 982,36,8,2,83 "
        + "1748,58,11,1,73 916,47,5,1,90 133,12,5,1,59 1117,48,8,1,66 302,9,5,0,40 520,67,8,2,88 "
        + "1348,56,11,1,88 1381,43,5,2,88 299,32,6,0,64 130,14,8,2,58 1310,66,8,1,58 812,4,5,0,93 "
        + "293,14,5,1,49 17,69,6,0,95 1356,70,11,0,86 1601,45,5,0,72 1751,25,11,2,79 1576,18,8,0,73 "
        + "651,64,6,0,88 1264,54,8,2,64 1834,71,6,2,38 997,63,6,1,47 137,60,6,2,54 975,68,5,1,86 "
        + "1197,48,5,2,93 20,54,6,0,50 1418,28,8,0,73 773,15,11,1,80 1656,24,8,1,77 840,15,5,0,88 "
        + "1789,22,11,2,91 786,58,6,0,52 166,32,8,2,90 254,58,5,1,72 1346,71,8,2,48 1233,59,8,1,62 "
        + "1901,14,6,2,86 219,74,8,2,70 289,57,6,2,80 1451,61,6,0,37 623,26,8,1,45 413,73,6,2,91 "
        + "1783,52,8,2,90 1287,39,6,1,59 1155,39,8,0,61 779,5,5,1,44 421,20,6,2,76 737,42,5,1,46 669,75,6,1,37 "
        + "367,63,8,2,65 79,25,11,1,43 721,36,8,1,62 262,4,11,1,42 567,43,5,0,45 1297,7,6,2,55 38,51,11,0,49 "
        + "1124,48,6,1,71 448,57,8,1,79 1782,64,8,0,71 1853,4,6,0,69 1638,39,5,1,88 1144,75,6,2,78 "
        + "1146,6,8,1,78 90,64,6,2,46 1200,24,8,1,74 1460,41,5,1,52 801,2,8,1,47 1300,61,5,0,47 1301,17,6,1,78 "
        + "1433,8,5,1,88 1835,40,11,1,41 1230,51,6,2,77 119,7,6,0,93 1712,73,8,2,55 532,45,5,2,73 "
        + "135,73,6,1,81 1047,33,8,2,57 1457,41,11,1,94 869,75,5,2,68";

    // x, y, the arm's length of a four-pointed star.
    private const string Sparks =
        "420,15,7 610,49,5 352,60,4 1290,14,6 1190,46,4 1500,57,5 90,10,4 1760,54,6 250,26.5,3.5 700,16,4";

    private static readonly (Point At, double Radius, IImmutableBrush Brush)[] Points =
    [
        .. Read(Dots).Select(d => (new Point(d[0], d[1]), d[2] / 10,
            (IImmutableBrush)new ImmutableSolidColorBrush(Lights[(int)d[3]], d[4] / 100))),
    ];

    private static readonly (Point At, double Arm)[] Stars = [.. Read(Sparks).Select(s => (new Point(s[0], s[1]), s[2]))];

    private const double RowHeight = 90;
    private bool _field;
    private Bitmap? _painting;

    /// <summary>Stars alone, over the whole height, with no sky of its own behind them: the pages outside the library.</summary>
    public bool Field
    {
        get => _field;
        set
        {
            _field = value;
            InvalidateVisual();
        }
    }

    public StarSky()
    {
        IsHitTestVisible = false;
        ClipToBounds = true;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (!Field) SilverPictures.Hold(ref _painting, "silver-sky.jpg", PaintedWidth, PaintedWidth);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        SilverPictures.Drop(ref _painting);
    }

    private static IEnumerable<double[]> Read(string rows) => rows.Split(' ', StringSplitOptions.RemoveEmptyEntries)
        .Select(row => row.Split(',').Select(n => double.Parse(n, CultureInfo.InvariantCulture)).ToArray());

    public override void Render(DrawingContext context)
    {
        if (Field)
        {
            RenderField(context);
            return;
        }

        var middle = (Bounds.Width - PatternWidth) / 2;
        var before = (int)Math.Ceiling(Math.Max(0, middle) / PatternWidth);
        for (var k = -before; middle + (k * PatternWidth) < Bounds.Width; k++)
        {
            var x = middle + (k * PatternWidth);
            if (_painting is { } painting)
            {
                // From the foot: the clouds stand on the band below, in a low row too.
                using var turned = context.PushTransform(k % 2 == 0
                    ? Matrix.CreateTranslation(x, Bounds.Height - PaintedHeight)
                    : Matrix.CreateScale(-1, 1) * Matrix.CreateTranslation(x + PatternWidth, Bounds.Height - PaintedHeight));
                context.DrawImage(painting, new Rect(painting.Size), new Rect(0, 0, PatternWidth, PaintedHeight));
            }

            using var at = context.PushTransform(Matrix.CreateTranslation(x, (Bounds.Height - PatternHeight) / 2));
            for (var i = 0; i < Points.Length; i += 2) context.DrawEllipse(Points[i].Brush, null, Points[i].At, Points[i].Radius, Points[i].Radius);
            foreach (var (point, arm) in Stars) context.DrawGeometry(Gold, null, Star(point, arm));
        }
    }

    // The pattern in rows, each moved along so that no column repeats; fainter toward the bottom.
    private void RenderField(DrawingContext context)
    {
        for (var row = 0; row * RowHeight < Bounds.Height; row++)
        {
            var moved = (row * 697) % PatternWidth;
            using var fade = context.PushOpacity(Math.Max(0.25, 0.8 - (row * RowHeight / Bounds.Height * 0.6)));
            for (var x = -moved; x < Bounds.Width; x += PatternWidth)
            {
                using var at = context.PushTransform(Matrix.CreateTranslation(x, row * RowHeight));
                for (var i = row % 3; i < Points.Length; i += 3)
                    context.DrawEllipse(Points[i].Brush, null, Points[i].At, Points[i].Radius, Points[i].Radius);
                for (var i = row % 4; i < Stars.Length; i += 4) context.DrawGeometry(Gold, null, Star(Stars[i].At, Stars[i].Arm));
            }
        }
    }

    private static StreamGeometry Star(Point at, double arm)
    {
        var waist = arm * 0.184;
        var star = new StreamGeometry();
        using var path = star.Open();
        path.BeginFigure(at + new Point(0, -arm), isFilled: true);
        foreach (var (x, y) in new[] { (waist, -waist), (arm, 0d), (waist, waist), (0d, arm), (-waist, waist), (-arm, 0d), (-waist, -waist) })
        {
            path.LineTo(at + new Point(x, y));
        }

        path.EndFigure(isClosed: true);
        return star;
    }
}
