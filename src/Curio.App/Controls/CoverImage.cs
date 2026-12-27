using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace Curio.App.Controls;

/// <summary>A picture that fills its room, cut around a point of it: <see cref="FocusX"/> and <see cref="FocusY"/> say which part
/// of what does not fit is cut at the left and at the top (0 to 1).</summary>
public sealed class CoverImage : Control
{
    public static readonly StyledProperty<Bitmap?> ImageProperty = AvaloniaProperty.Register<CoverImage, Bitmap?>(nameof(Image));
    public static readonly StyledProperty<double> FocusXProperty = AvaloniaProperty.Register<CoverImage, double>(nameof(FocusX), 0.5);
    public static readonly StyledProperty<double> FocusYProperty = AvaloniaProperty.Register<CoverImage, double>(nameof(FocusY), 0.5);

    static CoverImage() => AffectsRender<CoverImage>(ImageProperty, FocusXProperty, FocusYProperty);

    public Bitmap? Image
    {
        get => GetValue(ImageProperty);
        set => SetValue(ImageProperty, value);
    }

    public double FocusX
    {
        get => GetValue(FocusXProperty);
        set => SetValue(FocusXProperty, value);
    }

    public double FocusY
    {
        get => GetValue(FocusYProperty);
        set => SetValue(FocusYProperty, value);
    }

    /// <summary>The part of a picture of size <paramref name="image"/> that fills <paramref name="room"/>.</summary>
    internal static Rect Source(Size image, Size room, double focusX, double focusY)
    {
        var scale = Math.Max(room.Width / image.Width, room.Height / image.Height);
        var shown = room / scale;
        return new Rect((image.Width - shown.Width) * focusX, (image.Height - shown.Height) * focusY, shown.Width, shown.Height);
    }

    public override void Render(DrawingContext context)
    {
        if (Image is not { } image || Bounds.Width <= 0 || Bounds.Height <= 0) return;
        context.DrawImage(image, Source(image.Size, Bounds.Size, FocusX, FocusY), new Rect(Bounds.Size));
    }
}
