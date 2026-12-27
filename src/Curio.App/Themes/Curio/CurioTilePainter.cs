using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Curio.App.Controls;

namespace Curio.App.Themes.Curio;

/// <summary>
/// Curio's tile (the board's <c>.pic</c>): rounded, no frame. Selected, it becomes a tray in the selected colour with a
/// 3 px accent frame around and a ticked corner; hovered, a thin frame. Frames and the keyboard's outline lie in the gap
/// around the tile, except on a selected one, whose outline lies in its tray.
/// </summary>
internal sealed class CurioTilePainter : ITilePainter
{
    private const double Tray = 6;
    private const double TrayPictureRadius = 3;
    private const double FrameWidth = 3;
    private const double HoverWidth = 2;
    private const double FocusWidth = 2;
    private const double FocusGap = 2;
    private const double TickCorner = 28;
    private const double TickSize = 15;
    private const double TickLine = 3;          // on the icons' 20 grid
    private const double IconLine = 2;          // on the icons' 20 grid, as ThemeIcon draws it
    private const double CropFromTop = 0.3;     // of what a filling picture loses in height

    // Kept between tiles; made anew when the brush changes (another mode or theme).
    private Pen? _frame, _hover, _focus, _tick, _icon;

    // 156 x 204, with half of the 8 px gap on every side.
    public Size CellSize => new(164, 212);

    public void Measure(TileView tile, Size size)
    {
    }

    public void Paint(DrawingContext context, TileView tile, in TileState state)
    {
        var bounds = new Rect(tile.Bounds.Size);
        var radius = tile.CornerRadius.TopLeft;
        var (area, areaRadius) = (bounds, radius);
        if (state.Selected)
        {
            context.DrawRectangle(tile.SelectedBrush, null, new RoundedRect(bounds, radius));
            (area, areaRadius) = (bounds.Deflate(Tray), TrayPictureRadius);
        }

        using (context.PushClip(new RoundedRect(area, areaRadius)))
        {
            context.FillRectangle(tile.Background ?? Brushes.Transparent, area);
            DrawContent(context, tile, bounds.Size, area);
        }

        DrawBadge(context, tile, bounds);

        if (state.Focused)
        {
            // Inside the tray of a selected tile (its frame has the gap around it), else around the tile.
            var at = state.Selected ? -(FocusGap + (FocusWidth / 2)) : FocusGap + (FocusWidth / 2);
            Ring(context, ref _focus, tile.FocusBrush, FocusWidth, bounds, at, radius);
        }

        if (state.Selected)
        {
            Ring(context, ref _frame, tile.AccentBrush, FrameWidth, bounds, FrameWidth / 2, radius);
            DrawTick(context, tile, bounds);
        }
        else if (state.Hovered && !state.Focused)
        {
            Ring(context, ref _hover, tile.HoverFrameBrush, HoverWidth, bounds, HoverWidth / 2, radius);
        }
    }

    private void DrawContent(DrawingContext context, TileView tile, Size tileSize, Rect area)
    {
        if (tile.Picture is { Size: { Width: > 0, Height: > 0 } size } picture)
        {
            var whole = new Rect(size);
            // Decided by the tile, not the area, so that selecting never turns a filled picture into a whole one.
            if (TileView.Fills(size, tileSize))
            {
                var part = area.Size / Math.Max(area.Width / size.Width, area.Height / size.Height);
                var from = new Rect(new Point((size.Width - part.Width) / 2, (size.Height - part.Height) * CropFromTop), part);
                context.DrawImage(picture, from, area);
            }
            else
            {
                var scale = Math.Min(area.Width / size.Width, area.Height / size.Height);
                context.DrawImage(picture, whole, area.CenterRect(new Rect(size * scale)));
            }
        }
        else if (tile.Icon is { } icon && tile.IconBrush is { } brush)
        {
            var scale = tile.IconSize / 20;
            var at = area.Center - (new Point(10, 10) * scale);
            using (context.PushTransform(Matrix.CreateScale(scale, scale) * Matrix.CreateTranslation(at.X, at.Y)))
                context.DrawGeometry(null, Line(ref _icon, brush, IconLine), icon);
        }
    }

    private static void DrawBadge(DrawingContext context, TileView tile, Rect bounds)
    {
        if (tile.BadgeText is not { } text) return;
        var (padding, margin) = (tile.BadgePadding, tile.BadgeMargin);
        var box = new Size(text.Width + padding.Left + padding.Right, tile.BadgeHeight);
        var origin = new Point(margin.Left, bounds.Bottom - margin.Bottom - box.Height);
        context.DrawRectangle(tile.BadgeBackground, null, new RoundedRect(new Rect(origin, box), tile.BadgeRadius.TopLeft));
        // The capitals and digits in the middle, not the line, which has more room above them than below. Their baseline
        // goes on a whole device pixel, so that they stay sharp.
        var scale = TopLevel.GetTopLevel(tile)?.RenderScaling ?? 1;
        var baseline = Math.Round((origin.Y + ((box.Height + tile.BadgeCapitalHeight) / 2)) * scale) / scale;
        context.DrawText(text, new Point(origin.X + padding.Left, baseline - text.Baseline));
    }

    // The accent corner at the top right, rounded where it meets the picture.
    private void DrawTick(DrawingContext context, TileView tile, Rect bounds)
    {
        var corner = new Rect(bounds.Right - TickCorner, bounds.Top, TickCorner, TickCorner);
        context.DrawRectangle(tile.AccentBrush, null, new RoundedRect(corner, 0, TrayPictureRadius, 0, 8));
        if (tile.Tick is not { } tick || tile.OnAccentBrush is not { } ink) return;
        var scale = TickSize / 20;
        var at = corner.Center - (new Point(10, 10) * scale);
        using (context.PushTransform(Matrix.CreateScale(scale, scale) * Matrix.CreateTranslation(at.X, at.Y)))
            context.DrawGeometry(null, Line(ref _tick, ink, TickLine), tick);
    }

    // A line round the tile, its middle `out` outside the tile's edge (inside it, when negative).
    private static void Ring(DrawingContext context, ref Pen? pen, IBrush? brush, double width, Rect tile, double @out, double radius)
    {
        if (brush is null) return;
        context.DrawRectangle(null, Line(ref pen, brush, width), new RoundedRect(tile.Inflate(@out), radius + @out));
    }

    private static Pen Line(ref Pen? pen, IBrush brush, double width) =>
        ReferenceEquals(pen?.Brush, brush) ? pen! : pen = new Pen(brush, width, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
}
