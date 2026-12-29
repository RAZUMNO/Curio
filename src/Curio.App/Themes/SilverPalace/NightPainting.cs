using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace Curio.App.Themes.SilverPalace;

/// <summary>
/// The painted night behind the pages (<c>docs/design/icon/silver-paint.py</c>): banks of clouds, birds, and pale ground at the
/// foot. It fills its place and keeps its proportions, seen from the foot up. Decoration.
/// </summary>
public sealed class NightPainting : Control
{
    private const int FullWidth = 1680;
    private const double Clouds = 0.82;   // down to here it is dark enough for text

    public static readonly StyledProperty<bool> GroundProperty = AvaloniaProperty.Register<NightPainting, bool>(nameof(Ground), true);

    private Bitmap? _picture;

    static NightPainting() => AffectsRender<NightPainting>(GroundProperty);

    public NightPainting()
    {
        IsHitTestVisible = false;
        ClipToBounds = true;
        RenderOptions.SetBitmapInterpolationMode(this, BitmapInterpolationMode.MediumQuality);
    }

    /// <summary>The pale ground shows at the foot. Without it only the clouds do, where text could come to stand.</summary>
    public bool Ground
    {
        get => GetValue(GroundProperty);
        set => SetValue(GroundProperty, value);
    }

    public override void Render(DrawingContext context)
    {
        if (_picture is not { } picture || Bounds.Width <= 0 || Bounds.Height <= 0) return;
        double width = picture.Size.Width, height = picture.Size.Height * (Ground ? 1 : Clouds);
        var scale = Math.Max(Bounds.Width / width, Bounds.Height / height);
        var seen = new Size(Bounds.Width / scale, Bounds.Height / scale);
        context.DrawImage(picture, new Rect(new Point((width - seen.Width) / 2, height - seen.Height), seen), new Rect(Bounds.Size));
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        SilverPictures.Hold(ref _picture, "silver-night.jpg", FullWidth, FullWidth);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        SilverPictures.Drop(ref _picture);
    }
}
