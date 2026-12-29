using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;

namespace Curio.App.Controls;

/// <summary>
/// One of the theme's icons: an outline on a 20 x 20 grid, stroked <see cref="Line"/> wide with round caps and corners, in the text's
/// colour, or a <see cref="FilledIcon"/> where the theme gives one. It is decoration to a screen reader; a button that has only an icon names itself.
/// </summary>
public sealed class ThemeIcon : Control
{
    private const double Grid = 20;

    public static readonly StyledProperty<string?> IconKeyProperty =
        AvaloniaProperty.Register<ThemeIcon, string?>(nameof(IconKey));
    public static readonly StyledProperty<double> SizeProperty = AvaloniaProperty.Register<ThemeIcon, double>(nameof(Size), 16);
    public static readonly StyledProperty<double> LineProperty = AvaloniaProperty.Register<ThemeIcon, double>(nameof(Line), 2);
    public static readonly StyledProperty<IBrush?> ForegroundProperty = TextElement.ForegroundProperty.AddOwner<ThemeIcon>();

    public static readonly StyledProperty<IBrush?> ShadowProperty = AvaloniaProperty.Register<ThemeIcon, IBrush?>(nameof(Shadow));

    public static readonly StyledProperty<IBrush?> HaloProperty = AvaloniaProperty.Register<ThemeIcon, IBrush?>(nameof(Halo));
    public static readonly StyledProperty<double> HaloWidthProperty = AvaloniaProperty.Register<ThemeIcon, double>(nameof(HaloWidth));

    // A Geometry, stroked, or a FilledIcon.
    private static readonly StyledProperty<object?> DrawingProperty =
        AvaloniaProperty.Register<ThemeIcon, object?>("Drawing");

    private Pen? _pen;

    static ThemeIcon()
    {
        AffectsRender<ThemeIcon>(DrawingProperty, ForegroundProperty, ShadowProperty, SizeProperty, LineProperty, HaloProperty,
            HaloWidthProperty);
        AffectsMeasure<ThemeIcon>(SizeProperty);
    }

    /// <summary>A key of <see cref="Themes.TokenKeys.Icons"/>.</summary>
    public string? IconKey
    {
        get => GetValue(IconKeyProperty);
        set => SetValue(IconKeyProperty, value);
    }

    public double Size
    {
        get => GetValue(SizeProperty);
        set => SetValue(SizeProperty, value);
    }

    /// <summary>The stroke's width on the 20 grid: less for a large icon, which would else be drawn heavy.</summary>
    public double Line
    {
        get => GetValue(LineProperty);
        set => SetValue(LineProperty, value);
    }

    public IBrush? Foreground
    {
        get => GetValue(ForegroundProperty);
        set => SetValue(ForegroundProperty, value);
    }

    /// <summary>A filled icon's own shape again under it, a twentieth of its size to the right and down.</summary>
    public IBrush? Shadow
    {
        get => GetValue(ShadowProperty);
        set => SetValue(ShadowProperty, value);
    }

    /// <summary>A filled icon's outline under it, which keeps it off what lies behind.</summary>
    public IBrush? Halo
    {
        get => GetValue(HaloProperty);
        set => SetValue(HaloProperty, value);
    }

    /// <summary>The whole stroke of <see cref="Halo"/>, on the icon's own grid; half of it shows.</summary>
    public double HaloWidth
    {
        get => GetValue(HaloWidthProperty);
        set => SetValue(HaloWidthProperty, value);
    }

    /// <summary>What the pack that shows draws for <see cref="IconKey"/>.</summary>
    internal Geometry? Geometry => GetValue(DrawingProperty) is FilledIcon filled ? filled.Data : GetValue(DrawingProperty) as Geometry;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IconKeyProperty)
        {
            // A dynamic resource, so that another pack brings its own drawing.
            if (IconKey is { } key) this[!DrawingProperty] = new DynamicResourceExtension(key);
            else ClearValue(DrawingProperty);
        }
        else if (change.Property == ForegroundProperty || change.Property == LineProperty)
        {
            _pen = null;
        }
    }

    protected override Avalonia.Size MeasureOverride(Avalonia.Size availableSize) => new(Size, Size);

    public override void Render(DrawingContext context)
    {
        if (Geometry is not { } geometry || Foreground is not { } brush) return;
        var filled = GetValue(DrawingProperty) as FilledIcon;
        if (filled is null) _pen ??= new Pen(brush, Line, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
        var scale = Size / (filled?.Grid ?? Grid);
        var at = new Point((Bounds.Width - Size) / 2, (Bounds.Height - Size) / 2);
        if (filled is not null && Shadow is { } shadow)
        {
            using var under = context.PushTransform(Matrix.CreateScale(scale, scale) * Matrix.CreateTranslation(at.X + (Size / 20), at.Y + (Size / 20)));
            context.DrawGeometry(shadow, null, geometry);
        }

        using (context.PushTransform(Matrix.CreateScale(scale, scale) * Matrix.CreateTranslation(at.X, at.Y)))
        {
            if (filled is not null && Halo is { } halo) context.DrawGeometry(null, new Pen(halo, HaloWidth), geometry);
            context.DrawGeometry(filled is null ? null : brush, filled is null ? _pen : null, geometry);
        }
    }
}
