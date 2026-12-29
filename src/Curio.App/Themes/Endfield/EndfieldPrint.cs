using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Curio.App.Controls;

namespace Curio.App.Themes.Endfield;

/// <summary>
/// The white edge and the shadow round the preview's picture, wherever <see cref="PreviewImage"/> puts it: this control
/// takes the same room and lies under it. UI thread only.
/// </summary>
public sealed class EndfieldPrint : Control
{
    public static readonly StyledProperty<Bitmap?> SourceProperty = AvaloniaProperty.Register<EndfieldPrint, Bitmap?>(nameof(Source));
    public static readonly StyledProperty<int> LongestSideProperty = AvaloniaProperty.Register<EndfieldPrint, int>(nameof(LongestSide));

    private const double Edge = 4;

    private static readonly IBrush Paper = Brushes.White;
    private static readonly BoxShadows Shadow = BoxShadows.Parse("0 6 20 0 #61000000");

    static EndfieldPrint() => AffectsRender<EndfieldPrint>(SourceProperty, LongestSideProperty);

    public EndfieldPrint() => IsHitTestVisible = false;

    public Bitmap? Source
    {
        get => GetValue(SourceProperty);
        set => SetValue(SourceProperty, value);
    }

    public int LongestSide
    {
        get => GetValue(LongestSideProperty);
        set => SetValue(LongestSideProperty, value);
    }

    public override void Render(DrawingContext context)
    {
        if (Source is not { } source || Bounds.Width <= 0 || Bounds.Height <= 0) return;
        var at = PreviewImage.Place(source.Size, Bounds.Size, LongestSide);
        context.DrawRectangle(Paper, null, new RoundedRect(at.Inflate(Edge)), Shadow);
    }
}
