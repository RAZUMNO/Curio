using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Media;
using Curio.App.Controls;

namespace Curio.App.Themes.Endfield;

/// <summary>
/// The parts of an empty page. With room for it, they stand on the round screen: icon and title in its middle, the line of
/// text and the buttons under them, all of it moved up where that would leave the disc. Without (a side panel, a low window)
/// they stand under one another, as in Curio. Its children, in order: the field, the icon, the title, the text and the
/// buttons.
/// </summary>
public sealed class RoundNote : Panel
{
    private const double Gap = 14;
    private const double Close = 4;             // between title and text, without the disc
    private const double Apart = 6;             // and on it
    private const double PlainWidth = 420;
    private const double Drawn = 464;           // the disc the field draws
    private const double Room = 40;             // kept free beside and over the disc
    private const double Edge = 6;              // kept free inside it
    private const double Lift = 8;              // as drawn, the disc stands a little above the middle of its room
    private const double LowWindow = 700;       // as the header and the pictures behind the panes
    private static readonly double[] Sizes = [Drawn, 400, 340];
    private static readonly Size Field = new(640, 560);   // the disc, and the circles and crosses round it

    private double _disc;    // 0: none
    private double _top;     // of the icon, from the disc's middle
    private ScaleTransform? _shrunk;

    private RadarField Screen => (RadarField)Children[0];
    private ThemeIcon Icon => (ThemeIcon)Children[1];
    private TextBlock Title => (TextBlock)Children[2];
    private TextBlock Said => (TextBlock)Children[3];
    private ContentPresenter Buttons => (ContentPresenter)Children[4];

    protected override Size MeasureOverride(Size available)
    {
        var low = TopLevel.GetTopLevel(this) is { } top && top.ClientSize.Height < LowWindow;
        _disc = 0;
        if (!low && double.IsFinite(available.Width) && double.IsFinite(available.Height))
        {
            var size = Sizes.FirstOrDefault(s => s + Room <= available.Width && s + Room <= available.Height);
            if (size > 0 && Fits(size)) _disc = size;
        }

        var round = _disc > 0;
        if (!round) Dress(false, Math.Min(available.Width, PlainWidth));
        Screen.Opacity = round ? 1 : 0;
        Screen.RenderTransform = round && _disc < Drawn ? Shrunk(_disc / Drawn) : null;
        Screen.Measure(round ? Field : default);
        if (round) return available;
        return new Size(Math.Max(Icon.DesiredSize.Width, Math.Max(Title.DesiredSize.Width,
            Math.Max(Said.DesiredSize.Width, Buttons.DesiredSize.Width))), Stacked(Close));
    }

    // The same transform while the size is the same: a new one would have the field make its geometries anew.
    private ScaleTransform Shrunk(double by)
    {
        if (_shrunk?.ScaleX != by) _shrunk = new ScaleTransform(by, by);
        return _shrunk;
    }

    // Sizes the parts for one of the two arrangements (the pack's styles of .round) and measures them.
    private void Dress(bool round, double width)
    {
        Classes.Set("round", round);
        var room = new Size(width, double.PositiveInfinity);
        foreach (var part in new Control[] { Icon, Title, Said, Buttons }) part.Measure(room);
    }

    // Whether all of it stands inside a disc of this size, with icon and title in its middle or, if not, with the whole.
    private bool Fits(double disc)
    {
        Dress(true, disc * 0.72);
        var radius = (disc / 2) - Edge;
        var head = Icon.DesiredSize.Height + (Title.IsVisible ? Gap + Title.DesiredSize.Height : 0);
        foreach (var top in new[] { -head / 2, -Stacked(Apart) / 2 })
        {
            _top = top;
            var inside = true;
            foreach (var (part, at) in Places(Apart, top))
            {
                var x = part.DesiredSize.Width / 2;
                var y = Math.Max(Math.Abs(at), Math.Abs(at + part.DesiredSize.Height));
                inside &= (x * x) + (y * y) <= radius * radius;
            }

            if (inside) return true;
        }

        return false;
    }

    // The shown parts, one under another from <paramref name="top"/>: each with its upper edge.
    private IEnumerable<(Control Part, double Top)> Places(double close, double top)
    {
        var y = top;
        foreach (var part in new Control[] { Icon, Title, Said, Buttons })
        {
            if (!part.IsVisible || part.DesiredSize.Height <= 0) continue;
            if (part != Icon) y += part == Said && Title.IsVisible ? close : Gap;
            yield return (part, y);
            y += part.DesiredSize.Height;
        }
    }

    private double Stacked(double close) => Places(close, 0).Select(p => p.Top + p.Part.DesiredSize.Height).LastOrDefault();

    protected override Size ArrangeOverride(Size size)
    {
        var round = _disc > 0;
        var centre = new Point(size.Width / 2, (size.Height / 2) - Lift);
        Screen.Arrange(round ? new Rect(centre.X - (Field.Width / 2), centre.Y - (Field.Height / 2), Field.Width, Field.Height) : default);
        var words = new List<Rect>();
        foreach (var (part, top) in Places(round ? Apart : Close, round ? centre.Y + _top : 0))
        {
            var wide = Math.Min(part.DesiredSize.Width, size.Width);
            var at = new Rect((size.Width - wide) / 2, top, wide, part.DesiredSize.Height);
            part.Arrange(at);
            words.Add(part is TextBlock text ? WordRects.Words(text, at.Size).Translate(at.Position) : at);
        }

        if (Screen.Words is not { } before || !before.SequenceEqual(words)) Screen.Words = words;
        return size;
    }
}
