using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Media.TextFormatting;
using Curio.App.Controls;

namespace Curio.App.Themes.SilverPalace;

/// <summary>
/// Silver Palace's tile (the board's <c>.pic</c>): square, no frame, a light notched ribbon at the upper right. Selected,
/// it has a silver frame with curls at the upper left, a blue shadow to the lower left and its name on a light plate, all
/// of which reach a little past the tile; hovered, a thin silver line. The keyboard's outline stands clear of the frame.
/// </summary>
internal sealed class SilverTilePainter : ITilePainter
{
    private const double FrameWidth = 5;
    private const double FrameOut = 3;                  // how far the frame's outer edge lies past the tile
    private const double PlateInset = 2;                // the frame's inner edge
    private const double PlateHeight = 26;
    private const double PlatePadding = 8;
    private const double ShadowLeft = 9;
    private const double ShadowTop = 12;
    private const double ShadowRight = 12;              // in from the tile's right edge
    private const double ShadowBottom = 8;
    private const double CurlScale = 94.0 / 260;        // the board's curls: 260 units of the drawing on 94 pixels
    private const double HoverWidth = 2;
    private const double FocusWidth = 2;
    private const double FocusGap = 2;
    private const double IconLine = 2;                  // on the icons' 20 grid, as ThemeIcon draws it
    private const double CropFromTop = 0.3;             // of what a filling picture loses in height
    private const double RibbonTop = 8;
    private const double RibbonOut = 4;
    private const double RibbonNotch = 6;
    private const double RibbonNotchedEnd = 13;         // the room before the text, with the notch
    private const double RibbonFlatEnd = 9;

    // The curls, in pixels of the scale last drawn at.
    private (double Scale, RenderTargetBitmap Bitmap, Point At)? _curls;
    private Pen? _frame, _edge, _hover, _focus, _icon;
    private Look? _look;
    private (double Height, Geometry Shape)? _notch;

    /// <summary>Test seam: how many bitmaps are held.</summary>
    internal int Cached => _curls is null ? 0 : 1;

    // 156 x 204, with half of the 8 px gap on every side.
    public Size CellSize => new(164, 212);

    // Nothing ahead of time: only a selected tile has its name laid out, when it is first drawn.
    public void Measure(TileView tile, Size size)
    {
    }

    public void Release()
    {
        _curls?.Bitmap.Dispose();
        _curls = null;
    }

    public void Paint(DrawingContext context, TileView tile, in TileState state)
    {
        var bounds = new Rect(tile.Bounds.Size);
        var look = _look ??= Look.From(tile);
        var scale = TopLevel.GetTopLevel(tile)?.RenderScaling ?? 1;
        if (state.Selected && look is not null)
        {
            context.FillRectangle(look.Shadow, new Rect(-ShadowLeft, ShadowTop,
                bounds.Width + ShadowLeft - ShadowRight, bounds.Height + ShadowBottom - ShadowTop));
        }

        context.FillRectangle(tile.Background ?? Brushes.Transparent, bounds);
        DrawContent(context, tile, bounds);

        if (state.Selected && look is not null)
        {
            // The dark hairline within the silver, then the frame, its inner edge on the plate's.
            context.DrawRectangle(null, Square(ref _edge, tile.Background, 1), bounds.Deflate(PlateInset + 0.5));
            context.DrawRectangle(null, Square(ref _frame, look.Silver, FrameWidth), bounds.Inflate(FrameOut - (FrameWidth / 2)));
            DrawName(context, tile, look, bounds, scale);
        }

        if (state.Focused)
        {
            var at = (state.Selected ? FrameOut : 0) + FocusGap + (FocusWidth / 2);
            if (tile.FocusBrush is { } focus) context.DrawRectangle(null, Square(ref _focus, focus, FocusWidth), bounds.Inflate(at));
        }
        else if (state.Hovered && !state.Selected && look is not null)
        {
            context.DrawRectangle(null, Square(ref _hover, look.Line, HoverWidth), bounds.Inflate(HoverWidth / 2));
        }

        if (state.Selected && look is not null) DrawCurls(context, look, scale);
        DrawBadge(context, tile, bounds, scale);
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

    private static void DrawName(DrawingContext context, TileView tile, Look look, Rect bounds, double scale)
    {
        if (tile.Title is not { } title) return;
        var plate = new Rect(PlateInset, bounds.Height - PlateInset - PlateHeight, bounds.Width - (2 * PlateInset), PlateHeight);
        context.FillRectangle(look.Plate, plate);
        var face = new Typeface(tile.GetValue(TextElement.FontFamilyProperty), weight: FontWeight.SemiBold);
        var name = tile.LayoutCache as TextLayout;
        if (name is null)
        {
            tile.LayoutCache = name = new TextLayout(title, face, look.NameSize, look.Ink, TextAlignment.Center,
                textTrimming: TextTrimming.CharacterEllipsis, maxWidth: plate.Width - (2 * PlatePadding), maxLines: 1);
        }

        // The capitals in the middle of the plate, the baseline on a whole device pixel.
        var baseline = Math.Round((plate.Y + ((plate.Height + CapitalHeight.Of(face, look.NameSize)) / 2)) * scale) / scale;
        name.Draw(context, new Point(plate.X + PlatePadding, baseline - name.TextLines[0].Baseline));
    }

    private void DrawBadge(DrawingContext context, TileView tile, Rect bounds, double scale)
    {
        if (tile.BadgeText is not { } text || tile.BadgeBackground is not { } back) return;
        var height = tile.BadgeHeight;
        if (_notch is not { } notch || notch.Height != height) _notch = notch = (height, NotchedEnd(height));
        var width = Math.Ceiling(RibbonNotchedEnd + text.Width + RibbonFlatEnd);
        var box = new Rect(bounds.Width + RibbonOut - width, RibbonTop, width, height);
        using (context.PushTransform(Matrix.CreateTranslation(box.X, box.Y)))
            context.DrawGeometry(back, null, notch.Shape);
        // Over the notched end by half a pixel, so that no seam shows between the two.
        context.FillRectangle(back, new Rect(box.X + RibbonNotch, box.Y, box.Width - RibbonNotch, box.Height));
        var baseline = Math.Round((box.Y + ((box.Height + tile.BadgeCapitalHeight) / 2)) * scale) / scale;
        context.DrawText(text, new Point(box.X + RibbonNotchedEnd, baseline - text.Baseline));
    }

    private static StreamGeometry NotchedEnd(double height)
    {
        var shape = new StreamGeometry();
        using var path = shape.Open();
        path.BeginFigure(new Point(0, 0), isFilled: true);
        path.LineTo(new Point(RibbonNotch + 0.5, 0));
        path.LineTo(new Point(RibbonNotch + 0.5, height));
        path.LineTo(new Point(0, height));
        path.LineTo(new Point(RibbonNotch, height / 2));
        path.EndFigure(isClosed: true);
        return shape;
    }

    // Hundreds of curves: drawn once for a scale, and only the last scale is kept (the tiles are all in one window, and the
    // last frame has a count of its own on the old one). Their corner lies on the frame's inner edge.
    private void DrawCurls(DrawingContext context, Look look, double scale)
    {
        if (_curls is not { } curls || curls.Scale != scale)
        {
            var units = look.Curl.Bounds.Union(look.Stars.Bounds);
            var device = CurlScale * scale;
            var corner = PlateInset * scale;
            var (x, y) = (Math.Floor(corner + (units.X * device)), Math.Floor(corner + (units.Y * device)));
            var size = new PixelSize((int)Math.Ceiling(corner + (units.Right * device) - x),
                (int)Math.Ceiling(corner + (units.Bottom * device) - y));
            var bitmap = new RenderTargetBitmap(size);
            using (var drawing = bitmap.CreateDrawingContext())
            using (drawing.PushTransform(Matrix.CreateScale(device, device) * Matrix.CreateTranslation(corner - x, corner - y)))
            {
                drawing.DrawGeometry(look.CurlInk, null, look.Curl);
                drawing.DrawGeometry(look.CurlInk, null, look.Stars);
            }

            _curls?.Bitmap.Dispose();
            _curls = curls = (scale, bitmap, new Point(x, y));
        }

        var pixels = curls.Bitmap.PixelSize;
        context.DrawImage(curls.Bitmap, new Rect(0, 0, pixels.Width, pixels.Height),
            new Rect(curls.At.X / scale, curls.At.Y / scale, pixels.Width / scale, pixels.Height / scale));
    }

    // A square-cornered line, made anew only when the brush changes.
    private static Pen Square(ref Pen? pen, IBrush? brush, double width) =>
        pen is not null && ReferenceEquals(pen.Brush, brush) ? pen : pen = new Pen(brush, width);

    /// <summary>What the pack's resources give the painter; read once, from the first tile drawn.</summary>
    private sealed record Look(IBrush Silver, IBrush Shadow, IBrush CurlInk, IBrush Line, IBrush Plate, IBrush Ink,
        Geometry Curl, Geometry Stars, double NameSize)
    {
        public static Look? From(TileView tile)
        {
            T? Find<T>(string key) => tile.TryFindResource(key, tile.ActualThemeVariant, out var found) && found is T value
                ? value
                : default;

            return Find<IBrush>("SilverBrush") is { } silver && Find<IBrush>("SilverShadowBrush") is { } shadow
                && Find<IBrush>("SilverCurlBrush") is { } curlInk && Find<IBrush>("SilverLineBrush") is { } line
                && Find<IBrush>("SilverPlateBrush") is { } plate && Find<IBrush>("SilverPlateTextBrush") is { } ink
                && Find<Geometry>("SilverCurlGeometry") is { } curl && Find<Geometry>("SilverStarsGeometry") is { } stars
                    ? new Look(silver, shadow, curlInk, line, plate, ink, curl, stars, Find<double>("FontSizeSecondary"))
                    : null;
        }
    }
}
