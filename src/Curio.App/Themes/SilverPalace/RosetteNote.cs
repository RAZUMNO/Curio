using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Shapes;
using Curio.App.Controls;

namespace Curio.App.Themes.SilverPalace;

/// <summary>
/// The parts of an empty page. With room for it, the title stands in the middle of a rosette, over the line of text and
/// the buttons. Without (a side panel, a low window, a title too long for the rosette) icon, title, text and buttons
/// stand under one another. Its children, in order: the disc behind the rosette, the rosette, the icon, the title, the
/// text and the buttons.
/// </summary>
public sealed class RosetteNote : Panel
{
    private const double Gap = 14;
    private const double Close = 4;           // between title and text
    private const double Below = 130;         // kept free at the bottom: the page's horizon is bright there
    private const double Side = 40;           // beside the rosette
    private const double Clear = 198.0 / 1024;   // the rosette's innermost ring, of its width
    private static readonly double[] Sizes = [420, 360, 320];   // few, as each is a bitmap
    private static readonly double[] Letters = [23, 20];

    private double _seal;   // the rosette's size; 0: none

    private Ellipse Disc => (Ellipse)Children[0];
    private Rosette Seal => (Rosette)Children[1];
    private ThemeIcon Icon => (ThemeIcon)Children[2];
    private TextBlock Title => (TextBlock)Children[3];
    private TextBlock Said => (TextBlock)Children[4];
    private ContentPresenter Buttons => (ContentPresenter)Children[5];

    protected override Size MeasureOverride(Size available)
    {
        var width = Math.Min(available.Width, MaxWidth);
        var below = new Size(width, double.PositiveInfinity);
        Said.Measure(below);
        Buttons.Measure(below);
        Icon.Measure(below);
        var rest = Stacked(Said, Buttons);

        _seal = 0;
        if (Title.IsVisible && double.IsFinite(available.Height))
        {
            foreach (var size in Sizes)
            {
                if (available.Width < size + Side || size + rest + Below > available.Height) continue;
                if (!FitsIn(size * Clear)) continue;
                _seal = size;
                break;
            }
        }

        var shown = _seal > 0;
        Classes.Set("sealed", shown);
        Disc.Opacity = Seal.Opacity = shown ? 1 : 0;
        Icon.Opacity = shown ? 0 : 1;
        Disc.Measure(new Size(_seal, _seal));
        Seal.Measure(new Size(_seal, _seal));

        var widest = Math.Max(Said.DesiredSize.Width, Buttons.DesiredSize.Width);
        if (shown) return new Size(Math.Max(_seal, widest), available.Height);

        Title.FontSize = Letters[^1];
        Title.Measure(below);
        widest = Math.Max(widest, Math.Max(Icon.DesiredSize.Width, Title.DesiredSize.Width));
        var high = Icon.DesiredSize.Height + Gap + Title.DesiredSize.Height;
        if (Said.IsVisible) high += Close + Said.DesiredSize.Height;
        if (Buttons.IsVisible) high += Gap + Buttons.DesiredSize.Height;
        return new Size(widest, high);
    }

    // Whether the title, in one of its sizes, stands within a circle of this radius.
    private bool FitsIn(double radius)
    {
        var width = radius * 1.72;
        foreach (var letters in Letters)
        {
            Title.FontSize = letters;
            Title.Measure(new Size(width, double.PositiveInfinity));
            var said = Title.DesiredSize;
            var whole = Title.TextLayout.WidthIncludingTrailingWhitespace <= width + 0.5;   // no word is cut
            if (whole && Math.Sqrt((said.Width * said.Width) + (said.Height * said.Height)) / 2 <= radius - 4) return true;
        }

        return false;
    }

    private static double Stacked(params Control[] parts) =>
        parts.Where(p => p.IsVisible && p.DesiredSize.Height > 0).Sum(p => Gap + p.DesiredSize.Height);

    protected override Size ArrangeOverride(Size size)
    {
        double y = 0;
        void Put(Control part, double gap)
        {
            if (!part.IsVisible) return;
            var wanted = part.DesiredSize;
            var wide = Math.Min(wanted.Width, size.Width);
            part.Arrange(new Rect((size.Width - wide) / 2, y + gap, wide, wanted.Height));
            y += gap + wanted.Height;
        }

        if (_seal > 0)
        {
            var whole = _seal + Stacked(Said, Buttons);
            y = Math.Max(0, Math.Min((size.Height - whole) / 2, size.Height - Below - whole));
            var ring = new Rect((size.Width - _seal) / 2, y, _seal, _seal);
            Disc.Arrange(ring.Deflate(4));
            Seal.Arrange(ring);
            Title.Arrange(ring.CenterRect(new Rect(Title.DesiredSize)));
            Icon.Arrange(default);
            y += _seal;
            Put(Said, Gap);
            Put(Buttons, Gap);
        }
        else
        {
            Disc.Arrange(default);
            Seal.Arrange(default);
            Put(Icon, 0);
            Put(Title, Gap);
            Put(Said, Close);
            Put(Buttons, Gap);
        }

        return size;
    }
}
