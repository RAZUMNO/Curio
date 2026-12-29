using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace Curio.App.Themes.Endfield;

/// <summary>
/// Endfield's height lines: <c>endfield-contour.png</c> as a mask over <see cref="Ink"/>, so that each mode gives them its own
/// colour. The picture starts <see cref="Origin"/> from the control's upper left corner and is drawn <see cref="Zoom"/> times
/// its size. Decoration: no hit test, no automation peer. The picture is decoded once for the pack and freed by
/// <see cref="Release"/>. UI thread only.
/// </summary>
public sealed class ContourLines : Control
{
    public static readonly StyledProperty<IBrush?> InkProperty = AvaloniaProperty.Register<ContourLines, IBrush?>(nameof(Ink));
    public static readonly StyledProperty<Vector> OriginProperty = AvaloniaProperty.Register<ContourLines, Vector>(nameof(Origin));
    public static readonly StyledProperty<double> ZoomProperty = AvaloniaProperty.Register<ContourLines, double>(nameof(Zoom), 1);

    private static Bitmap? _picture;

    static ContourLines() => AffectsRender<ContourLines>(InkProperty, OriginProperty, ZoomProperty);

    public ContourLines() => IsHitTestVisible = false;

    public IBrush? Ink
    {
        get => GetValue(InkProperty);
        set => SetValue(InkProperty, value);
    }

    public Vector Origin
    {
        get => GetValue(OriginProperty);
        set => SetValue(OriginProperty, value);
    }

    public double Zoom
    {
        get => GetValue(ZoomProperty);
        set => SetValue(ZoomProperty, value);
    }

    /// <summary>Test seam: whether the picture is held.</summary>
    internal static bool Held => _picture is not null;

    public static void Release()
    {
        _picture?.Dispose();
        _picture = null;
    }

    public override void Render(DrawingContext context)
    {
        if (Ink is not { } ink || Bounds.Width <= 0 || Bounds.Height <= 0) return;
        if (_picture is null)
        {
            using var stream = AssetLoader.Open(new Uri("avares://Curio/Assets/Themes/endfield-contour.png"));
            _picture = new Bitmap(stream);
        }

        var area = new Rect(Bounds.Size);
        var mask = new ImageBrush(_picture)
        {
            Stretch = Stretch.Fill,
            TileMode = TileMode.Tile,
            DestinationRect = new RelativeRect(new Rect((Point)Origin, _picture.Size * Zoom), RelativeUnit.Absolute),
        };
        using (context.PushOpacityMask(mask, area))
            context.FillRectangle(ink, area);
    }
}
