using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Avalonia.Styling;
using Curio.App.Controls;

namespace Curio.App.Themes.Endfield;

/// <summary>
/// Endfield's tile (the board's <c>.cell</c>): square, a faint edge, a dark badge at the upper left and a small + in the
/// crossing of the gaps at its lower right. Selected, it has a white (light: black) ring after a gap and a yellow bar
/// with its name and a tick; hovered, a grey ring. The keyboard's outline stands outside where the ring goes.
/// </summary>
internal sealed class EndfieldTilePainter : ITilePainter
{
    private const double Gap = 16;                      // between two tiles: the + stands in its middle
    private const double CrossArm = 4;                  // the + is 9 px: its middle and 4 each way
    private const double RingGap = 2;
    private const double RingWidth = 3;
    private const double HoverWidth = 2;
    private const double FocusWidth = 2;
    private const double FocusGap = 2;                  // from the tile
    private const double FocusPastRing = 1;             // from a selected tile's ring
    private const double BarHeight = 30;
    private const double BarPadding = 10;
    private const double BarGap = 8;                    // from the name to the tick
    private const double TickBox = 14;                  // the tick's room at the bar's right
    private const double TickScale = 0.75;              // of the icons' 20 grid
    private const double TickLine = 2;
    private const double BadgeInset = 7;
    private const double BadgePadding = 8;
    private const double BadgeHeight = 21;
    private const double IconLine = 2;                  // on the icons' 20 grid, as ThemeIcon draws it
    private const double CropFromTop = 0.3;             // of what a filling picture loses in height

    // Kept between tiles; made anew when the brush or the scale changes.
    private Pen? _edge, _ring, _hover, _focus, _tick, _icon;
    private (ThemeVariant Variant, Colours Colours)? _colours;

    // 148 x 218, with half of the 16 px gap on every side (EndfieldTheme.axaml gives the rows that padding).
    public Size CellSize => new(164, 234);

    // Nothing ahead of time: only a selected tile has its name laid out, when it is first drawn.
    public void Measure(TileView tile, Size size)
    {
    }

    public void Paint(DrawingContext context, TileView tile, in TileState state)
    {
        var bounds = new Rect(tile.Bounds.Size);
        var scale = TopLevel.GetTopLevel(tile)?.RenderScaling ?? 1;
        var colours = ColoursFor(tile);

        context.FillRectangle(tile.Background ?? Brushes.Transparent, bounds);
        DrawContent(context, tile, bounds);
        DrawBadge(context, tile, bounds, scale);
        if (colours is not null)
        {
            DrawCross(context, colours.Cross, bounds, scale);
            if (state.Selected) DrawName(context, tile, colours, bounds, scale);
            // One device pixel, inside the tile's edge.
            var line = Math.Max(1, Math.Round(scale)) / scale;
            context.DrawRectangle(null, Square(ref _edge, colours.Edge, line), bounds.Deflate(line / 2));
        }

        if (state.Selected) Ring(context, ref _ring, tile.FocusBrush, RingWidth, bounds, RingGap);

        if (state.Focused)
        {
            var from = state.Selected ? RingGap + RingWidth + FocusPastRing : FocusGap;
            Ring(context, ref _focus, tile.FocusBrush, FocusWidth, bounds, from);
        }
        else if (state.Hovered && !state.Selected)
        {
            Ring(context, ref _hover, tile.HoverFrameBrush, HoverWidth, bounds, 0);
        }
    }

    private void DrawContent(DrawingContext context, TileView tile, Rect bounds)
    {
        if (tile.Picture is { Size: { Width: > 0, Height: > 0 } size } picture)
        {
            if (TileView.Fills(size, bounds.Size))
            {
                var part = bounds.Size / Math.Max(bounds.Width / size.Width, bounds.Height / size.Height);
                var from = new Rect(new Point((size.Width - part.Width) / 2, (size.Height - part.Height) * CropFromTop), part);
                context.DrawImage(picture, from, bounds);
            }
            else
            {
                var fit = Math.Min(bounds.Width / size.Width, bounds.Height / size.Height);
                context.DrawImage(picture, new Rect(size), bounds.CenterRect(new Rect(size * fit)));
            }
        }
        else if (tile.Icon is { } icon && tile.IconBrush is { } brush)
        {
            if (!ReferenceEquals(_icon?.Brush, brush))
                _icon = new Pen(brush, IconLine, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
            var scale = tile.IconSize / 20;
            var at = bounds.Center - (new Point(10, 10) * scale);
            using (context.PushTransform(Matrix.CreateScale(scale, scale) * Matrix.CreateTranslation(at.X, at.Y)))
                context.DrawGeometry(null, _icon, icon);
        }
    }

    private static void DrawBadge(DrawingContext context, TileView tile, Rect bounds, double scale)
    {
        if (tile.BadgeText is not { } text) return;
        var box = new Rect(BadgeInset, BadgeInset, text.Width + (2 * BadgePadding), BadgeHeight);
        context.DrawRectangle(tile.BadgeBackground, null, new RoundedRect(box, tile.BadgeRadius.TopLeft));
        // The capitals and digits in the middle, the baseline on a whole device pixel.
        var baseline = Math.Round((box.Y + ((box.Height + tile.BadgeCapitalHeight) / 2)) * scale) / scale;
        context.DrawText(text, new Point(box.X + BadgePadding, baseline - text.Baseline));
    }

    // Its two lines are a device pixel each, on whole device pixels; the neighbours' tiles and rings leave it room.
    private static void DrawCross(DrawingContext context, IBrush brush, Rect bounds, double scale)
    {
        var line = Math.Max(1, Math.Round(scale)) / scale;
        var x = Math.Round((bounds.Right + (Gap / 2)) * scale) / scale;
        var y = Math.Round((bounds.Bottom + (Gap / 2)) * scale) / scale;
        context.FillRectangle(brush, new Rect(x, y - CrossArm, line, (2 * CrossArm) + 1));
        // In two halves, so that the middle is not painted twice.
        context.FillRectangle(brush, new Rect(x - CrossArm, y, CrossArm, line));
        context.FillRectangle(brush, new Rect(x + line, y, CrossArm + 1 - line, line));
    }

    // The yellow bar over the picture's foot: the name, cut when too long, and the tick, which also a file without a name has.
    private void DrawName(DrawingContext context, TileView tile, Colours colours, Rect bounds, double scale)
    {
        var bar = new Rect(0, bounds.Height - BarHeight, bounds.Width, BarHeight);
        context.FillRectangle(colours.Bar, bar);
        if (tile.Tick is { } tick)
        {
            var at = new Point(bar.Right - BarPadding - (TickBox / 2), bar.Center.Y) - (new Point(10, 10) * TickScale);
            if (!ReferenceEquals(_tick?.Brush, colours.Ink)) _tick = new Pen(colours.Ink, TickLine / TickScale);
            using (context.PushTransform(Matrix.CreateScale(TickScale, TickScale) * Matrix.CreateTranslation(at.X, at.Y)))
                context.DrawGeometry(null, _tick, tick);
        }

        if (tile.Title is not { } title) return;
        var face = new Typeface(tile.GetValue(TextElement.FontFamilyProperty), weight: FontWeight.SemiBold);
        if (tile.LayoutCache is not TextLayout name)
        {
            tile.LayoutCache = name = new TextLayout(title, face, colours.NameSize, colours.Ink,
                textTrimming: TextTrimming.CharacterEllipsis,
                maxWidth: Math.Max(0, bar.Width - (2 * BarPadding) - BarGap - TickBox), maxLines: 1);
        }

        // The capitals in the middle of the bar, the baseline on a whole device pixel.
        var baseline = Math.Round((bar.Y + ((bar.Height + CapitalHeight.Of(face, colours.NameSize)) / 2)) * scale) / scale;
        name.Draw(context, new Point(BarPadding, baseline - name.TextLines[0].Baseline));
    }

    // A square-cornered line round the tile, its inner edge `from` outside the tile's.
    private static void Ring(DrawingContext context, ref Pen? pen, IBrush? brush, double width, Rect tile, double from)
    {
        if (brush is not null) context.DrawRectangle(null, Square(ref pen, brush, width), tile.Inflate(from + (width / 2)));
    }

    private static Pen Square(ref Pen? pen, IBrush brush, double width) =>
        pen is not null && ReferenceEquals(pen.Brush, brush) && pen.Thickness == width ? pen : pen = new Pen(brush, width);

    private Colours? ColoursFor(TileView tile)
    {
        var variant = tile.ActualThemeVariant;
        if (_colours is { } kept && kept.Variant == variant) return kept.Colours;
        if (Colours.From(tile) is not { } colours) return null;
        _colours = (variant, colours);
        return colours;
    }

    /// <summary>What the pack's resources give the painter; read once for a mode.</summary>
    private sealed record Colours(IBrush Edge, IBrush Cross, IBrush Bar, IBrush Ink, double NameSize)
    {
        public static Colours? From(TileView tile)
        {
            T? Find<T>(string key) => tile.TryFindResource(key, tile.ActualThemeVariant, out var found) && found is T value
                ? value
                : default;

            return Find<IBrush>("TileEdgeBrush") is { } edge && Find<IBrush>("TileCrossBrush") is { } cross
                && Find<IBrush>("AccentFillBrush") is { } bar && Find<IBrush>("OnAccentFillBrush") is { } ink
                    ? new Colours(edge, cross, bar, ink, Find<double>("FontSizeBody"))
                    : null;
        }
    }
}
