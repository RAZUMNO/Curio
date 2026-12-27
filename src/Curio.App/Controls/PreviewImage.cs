using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace Curio.App.Controls;

/// <summary>
/// A picture shown whole, centred in its room, with rounded corners. It grows into the room up to the longest side of the
/// file itself (<see cref="LongestSide"/>; 0: no limit), so a small thumbnail and a large one of the same file stand in
/// the same place.
/// </summary>
public sealed class PreviewImage : Control
{
    public static readonly StyledProperty<Bitmap?> SourceProperty = AvaloniaProperty.Register<PreviewImage, Bitmap?>(nameof(Source));
    public static readonly StyledProperty<int> LongestSideProperty = AvaloniaProperty.Register<PreviewImage, int>(nameof(LongestSide));
    public static readonly StyledProperty<double> RadiusProperty = AvaloniaProperty.Register<PreviewImage, double>(nameof(Radius));

    static PreviewImage() => AffectsRender<PreviewImage>(SourceProperty, LongestSideProperty, RadiusProperty);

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

    public double Radius
    {
        get => GetValue(RadiusProperty);
        set => SetValue(RadiusProperty, value);
    }

    /// <summary>Where a picture of size <paramref name="picture"/> stands in <paramref name="room"/>.</summary>
    internal static Rect Place(Size picture, Size room, int longestSide)
    {
        var longest = Math.Max(picture.Width, picture.Height);
        var scale = Math.Min(room.Width / picture.Width, room.Height / picture.Height);
        if (longestSide > 0) scale = Math.Min(scale, longestSide / longest);
        var size = picture * scale;
        return new Rect((room.Width - size.Width) / 2, (room.Height - size.Height) / 2, size.Width, size.Height);
    }

    public override void Render(DrawingContext context)
    {
        if (Source is not { } source || Bounds.Width <= 0 || Bounds.Height <= 0) return;
        var at = Place(source.Size, Bounds.Size, LongestSide);
        using (context.PushClip(new RoundedRect(at, Radius)))
            context.DrawImage(source, new Rect(source.Size), at);
    }
}
