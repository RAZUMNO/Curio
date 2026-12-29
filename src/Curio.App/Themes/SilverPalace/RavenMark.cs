using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Curio.App.Themes.SilverPalace;

/// <summary>
/// The raven in one colour, as wide as its bounds. It uses the header's decoded picture, so it takes no memory of its own.
/// Decoration.
/// </summary>
public sealed class RavenMark : Control
{
    private const double HeaderWidth = 372;   // as the header draws it (SilverHeader)

    public static readonly StyledProperty<IBrush?> FillProperty = AvaloniaProperty.Register<RavenMark, IBrush?>(nameof(Fill));

    static RavenMark() => AffectsRender<RavenMark>(FillProperty);

    public RavenMark() => IsHitTestVisible = false;

    public IBrush? Fill
    {
        get => GetValue(FillProperty);
        set => SetValue(FillProperty, value);
    }

    public override void Render(DrawingContext context)
    {
        if (Fill is not { } fill || Bounds.Width <= 0 || Bounds.Height <= 0) return;
        var scale = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
        var raven = SilverPictures.Get("silver-raven.png", (int)Math.Ceiling(HeaderWidth * scale), 1000);
        var all = new Rect(Bounds.Size);
        using var shape = context.PushOpacityMask(new ImageBrush(raven) { Stretch = Stretch.Uniform }, all);
        context.FillRectangle(fill, all);
    }
}
