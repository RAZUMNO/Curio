using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Curio.App.Controls;

namespace Curio.App.Themes.SilverPalace;

/// <summary>
/// A silver frame with curls in two corners and a hard blue shadow. With a <see cref="Picture"/> it hugs the place where a
/// <see cref="PreviewImage"/> with margin <see cref="Room"/> draws it; without one it stands as an empty frame of
/// <see cref="EmptySize"/>, or round the whole room. It draws beside the picture only, so it lies under it, and nothing
/// in it is blurred or moves.
/// </summary>
public sealed class SilverFrame : Control
{
    public static readonly StyledProperty<Bitmap?> PictureProperty = AvaloniaProperty.Register<SilverFrame, Bitmap?>(nameof(Picture));
    public static readonly StyledProperty<int> LongestSideProperty = AvaloniaProperty.Register<SilverFrame, int>(nameof(LongestSide));
    public static readonly StyledProperty<Size> EmptySizeProperty = AvaloniaProperty.Register<SilverFrame, Size>(nameof(EmptySize));
    public static readonly StyledProperty<Thickness> RoomProperty = AvaloniaProperty.Register<SilverFrame, Thickness>(nameof(Room));
    public static readonly StyledProperty<double> BandProperty = AvaloniaProperty.Register<SilverFrame, double>(nameof(Band), 6);
    public static readonly StyledProperty<IBrush?> SilverProperty = AvaloniaProperty.Register<SilverFrame, IBrush?>(nameof(Silver));
    public static readonly StyledProperty<IBrush?> BackProperty = AvaloniaProperty.Register<SilverFrame, IBrush?>(nameof(Back));
    public static readonly StyledProperty<IBrush?> ShadowProperty = AvaloniaProperty.Register<SilverFrame, IBrush?>(nameof(Shadow));
    public static readonly StyledProperty<Geometry?> CurlProperty = AvaloniaProperty.Register<SilverFrame, Geometry?>(nameof(Curl));
    public static readonly StyledProperty<Geometry?> StarsProperty = AvaloniaProperty.Register<SilverFrame, Geometry?>(nameof(Stars));
    public static readonly StyledProperty<IBrush?> CurlBrushProperty = AvaloniaProperty.Register<SilverFrame, IBrush?>(nameof(CurlBrush));
    public static readonly StyledProperty<double> CurlScaleProperty = AvaloniaProperty.Register<SilverFrame, double>(nameof(CurlScale), 1);

    static SilverFrame() => AffectsRender<SilverFrame>(PictureProperty, LongestSideProperty, EmptySizeProperty, RoomProperty,
        BandProperty, SilverProperty, BackProperty, ShadowProperty, CurlProperty, StarsProperty, CurlBrushProperty,
        CurlScaleProperty);

    public Bitmap? Picture
    {
        get => GetValue(PictureProperty);
        set => SetValue(PictureProperty, value);
    }

    public int LongestSide
    {
        get => GetValue(LongestSideProperty);
        set => SetValue(LongestSideProperty, value);
    }

    /// <summary>The inside of a frame without a picture; 0 by 0: as large as the room.</summary>
    public Size EmptySize
    {
        get => GetValue(EmptySizeProperty);
        set => SetValue(EmptySizeProperty, value);
    }

    /// <summary>What is kept free round the picture, for the frame and what reaches out of it.</summary>
    public Thickness Room
    {
        get => GetValue(RoomProperty);
        set => SetValue(RoomProperty, value);
    }

    public double Band
    {
        get => GetValue(BandProperty);
        set => SetValue(BandProperty, value);
    }

    public IBrush? Silver
    {
        get => GetValue(SilverProperty);
        set => SetValue(SilverProperty, value);
    }

    /// <summary>Inside the frame, behind the picture.</summary>
    public IBrush? Back
    {
        get => GetValue(BackProperty);
        set => SetValue(BackProperty, value);
    }

    public IBrush? Shadow
    {
        get => GetValue(ShadowProperty);
        set => SetValue(ShadowProperty, value);
    }

    public Geometry? Curl
    {
        get => GetValue(CurlProperty);
        set => SetValue(CurlProperty, value);
    }

    public Geometry? Stars
    {
        get => GetValue(StarsProperty);
        set => SetValue(StarsProperty, value);
    }

    public IBrush? CurlBrush
    {
        get => GetValue(CurlBrushProperty);
        set => SetValue(CurlBrushProperty, value);
    }

    public double CurlScale
    {
        get => GetValue(CurlScaleProperty);
        set => SetValue(CurlScaleProperty, value);
    }

    /// <summary>The frame's inside, where the picture stands.</summary>
    internal Rect Inside()
    {
        var room = new Rect(Bounds.Size).Deflate(Room);
        if (room.Width <= 0 || room.Height <= 0) return default;
        if (Picture is { } picture) return PreviewImage.Place(picture.Size, room.Size, LongestSide).Translate(room.Position);
        var empty = EmptySize;
        if (empty.Width <= 0 || empty.Height <= 0) return room;
        return room.CenterRect(new Rect(new Size(Math.Min(empty.Width, room.Width), Math.Min(empty.Height, room.Height))));
    }

    public override void Render(DrawingContext context)
    {
        var inside = Inside();
        if (inside.Width <= 0 || inside.Height <= 0) return;
        var outside = inside.Inflate(Band);
        // As the board's: out to the left and below, in from the top and the right.
        if (Shadow is { } shadow)
            context.FillRectangle(shadow, new Rect(outside.X - 11, outside.Y + 16, outside.Width - 5, outside.Height - 6));
        if (Silver is { } silver) context.FillRectangle(silver, outside);
        if (Back is { } back) context.FillRectangle(back, inside);
        Corner(context, inside.TopLeft, CurlScale, Curl);
        Corner(context, inside.TopLeft, CurlScale, Stars);
        Corner(context, inside.BottomRight, -CurlScale, Curl);
    }

    // A negative scale turns the drawing by half a turn.
    private void Corner(DrawingContext context, Point at, double scale, Geometry? drawing)
    {
        if (drawing is null || CurlBrush is not { } brush) return;
        using (context.PushTransform(Matrix.CreateScale(scale, scale) * Matrix.CreateTranslation(at.X, at.Y)))
            context.DrawGeometry(brush, null, drawing);
    }
}
