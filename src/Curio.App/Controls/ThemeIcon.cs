using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;

namespace Curio.App.Controls;

/// <summary>
/// One of the theme's icons: an outline on a 20 x 20 grid, stroked <see cref="Line"/> wide with round caps and corners, in the text's
/// colour. It is decoration to a screen reader; a button that has only an icon names itself.
/// </summary>
public sealed class ThemeIcon : Control
{
    private const double Grid = 20;

    public static readonly StyledProperty<string?> IconKeyProperty =
        AvaloniaProperty.Register<ThemeIcon, string?>(nameof(IconKey));
    public static readonly StyledProperty<double> SizeProperty = AvaloniaProperty.Register<ThemeIcon, double>(nameof(Size), 16);
    public static readonly StyledProperty<double> LineProperty = AvaloniaProperty.Register<ThemeIcon, double>(nameof(Line), 2);
    public static readonly StyledProperty<IBrush?> ForegroundProperty = TextElement.ForegroundProperty.AddOwner<ThemeIcon>();

    private static readonly StyledProperty<Geometry?> GeometryProperty =
        AvaloniaProperty.Register<ThemeIcon, Geometry?>("Geometry");

    private Pen? _pen;

    static ThemeIcon()
    {
        AffectsRender<ThemeIcon>(GeometryProperty, ForegroundProperty, SizeProperty, LineProperty);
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

    /// <summary>What the pack that shows draws for <see cref="IconKey"/>.</summary>
    internal Geometry? Geometry => GetValue(GeometryProperty);

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IconKeyProperty)
        {
            // A dynamic resource, so that another pack brings its own drawing.
            if (IconKey is { } key) this[!GeometryProperty] = new DynamicResourceExtension(key);
            else ClearValue(GeometryProperty);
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
        _pen ??= new Pen(brush, Line, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
        var scale = Size / Grid;
        var at = new Point((Bounds.Width - Size) / 2, (Bounds.Height - Size) / 2);
        using (context.PushTransform(Matrix.CreateScale(scale, scale) * Matrix.CreateTranslation(at.X, at.Y)))
            context.DrawGeometry(null, _pen, geometry);
    }
}
