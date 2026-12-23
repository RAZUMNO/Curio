using System.ComponentModel;
using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.VisualTree;
using Curio.App.ViewModels;

namespace Curio.App.Controls;

/// <summary>
/// What one grid tile shows, drawn by one control: the background, the thumbnail (or the preview loop's frame) fit inside it (or the placeholder icon)
/// and the badge. A tile of separate controls costs too much per scrolled page (the grid's frame budget), and here a
/// thumbnail that arrives needs no layout pass. Brushes, sizes and the icons come from the tokens through styles.
/// </summary>
public sealed class TileView : Control
{
    public static readonly StyledProperty<IBrush?> BackgroundProperty = AvaloniaProperty.Register<TileView, IBrush?>(nameof(Background));
    public static readonly StyledProperty<IBrush?> IconBrushProperty = AvaloniaProperty.Register<TileView, IBrush?>(nameof(IconBrush));
    public static readonly StyledProperty<IBrush?> BadgeBackgroundProperty =
        AvaloniaProperty.Register<TileView, IBrush?>(nameof(BadgeBackground));
    public static readonly StyledProperty<IBrush?> BadgeForegroundProperty =
        AvaloniaProperty.Register<TileView, IBrush?>(nameof(BadgeForeground));
    public static readonly StyledProperty<CornerRadius> CornerRadiusProperty = Border.CornerRadiusProperty.AddOwner<TileView>();
    public static readonly StyledProperty<Thickness> BadgeMarginProperty = AvaloniaProperty.Register<TileView, Thickness>(nameof(BadgeMargin));
    public static readonly StyledProperty<Thickness> BadgePaddingProperty = AvaloniaProperty.Register<TileView, Thickness>(nameof(BadgePadding));
    public static readonly StyledProperty<double> FontSizeProperty = TextBlock.FontSizeProperty.AddOwner<TileView>();
    public static readonly StyledProperty<double> IconSizeProperty = AvaloniaProperty.Register<TileView, double>(nameof(IconSize));

    private FileTile? _tile;
    private FormattedText? _text;
    private Pen? _iconPen;

    static TileView()
    {
        AffectsRender<TileView>(BackgroundProperty, IconBrushProperty,
            BadgeBackgroundProperty, BadgeForegroundProperty, CornerRadiusProperty, BadgeMarginProperty, BadgePaddingProperty,
            FontSizeProperty, IconSizeProperty);
    }

    public IBrush? Background
    {
        get => GetValue(BackgroundProperty);
        set => SetValue(BackgroundProperty, value);
    }

    public IBrush? IconBrush
    {
        get => GetValue(IconBrushProperty);
        set => SetValue(IconBrushProperty, value);
    }

    public IBrush? BadgeBackground
    {
        get => GetValue(BadgeBackgroundProperty);
        set => SetValue(BadgeBackgroundProperty, value);
    }

    public IBrush? BadgeForeground
    {
        get => GetValue(BadgeForegroundProperty);
        set => SetValue(BadgeForegroundProperty, value);
    }

    public CornerRadius CornerRadius
    {
        get => GetValue(CornerRadiusProperty);
        set => SetValue(CornerRadiusProperty, value);
    }

    public Thickness BadgeMargin
    {
        get => GetValue(BadgeMarginProperty);
        set => SetValue(BadgeMarginProperty, value);
    }

    public Thickness BadgePadding
    {
        get => GetValue(BadgePaddingProperty);
        set => SetValue(BadgePaddingProperty, value);
    }

    public double FontSize
    {
        get => GetValue(FontSizeProperty);
        set => SetValue(FontSizeProperty, value);
    }

    public double IconSize
    {
        get => GetValue(IconSizeProperty);
        set => SetValue(IconSizeProperty, value);
    }

    /// <summary>The icon drawn now, from the token <c>Placeholder…Geometry</c>; null when there is none.</summary>
    internal Geometry? Icon =>
        _tile is { Placeholder: not TilePlaceholder.None and var kind } && Application.Current is { } app
        && app.TryGetResource($"Placeholder{kind}Geometry", app.ActualThemeVariant, out var found)
            ? found as Geometry
            : null;

    // Followed by hand, not through bindings: a scrolled page re-prepares dozens of tiles.
    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        Follow(DataContext as FileTile);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Follow(DataContext as FileTile);
        NameContainer();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        Follow(null);
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == BadgeForegroundProperty || change.Property == FontSizeProperty) _text = null;
        if (change.Property == IconBrushProperty) _iconPen = null;
    }

    private void Follow(FileTile? tile)
    {
        if (ReferenceEquals(tile, _tile)) return;
        if (_tile is not null) _tile.PropertyChanged -= OnTileChanged;
        _tile = tile;
        if (_tile is not null) _tile.PropertyChanged += OnTileChanged;
        _text = null;
        ShowTip();
        NameContainer();
        InvalidateVisual();
    }

    private void OnTileChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(FileTile.Badge)) _text = null;
        else if (e.PropertyName == nameof(FileTile.Tooltip)) ShowTip();
        if (e.PropertyName is nameof(FileTile.Badge) or nameof(FileTile.Info)) NameContainer();
        InvalidateVisual();
    }

    // The tile draws itself, so the container that gets the focus carries its name.
    private void NameContainer()
    {
        if (_tile is not null && this.FindAncestorOfType<ListBoxItem>() is { } container)
            AutomationProperties.SetName(container, TileBadges.Name(_tile.Info, _tile.Badge));
    }

    // Almost no tile has one.
    private void ShowTip()
    {
        var tip = _tile?.Tooltip;
        if (tip is not null || ToolTip.GetTip(this) is not null) ToolTip.SetTip(this, tip);
    }

    public override void Render(DrawingContext context)
    {
        var bounds = new Rect(Bounds.Size);
        using var clip = context.PushClip(new RoundedRect(bounds, CornerRadius.TopLeft));
        context.FillRectangle(Background ?? Brushes.Transparent, bounds);
        // A playing tile draws the loop's frame instead of the still.
        if ((_tile?.PreviewFrame ?? _tile?.Thumbnail) is { } image && image.Size is { Width: > 0, Height: > 0 } size)
        {
            var scale = Math.Min(bounds.Width / size.Width, bounds.Height / size.Height);
            context.DrawImage(image, new Rect(size), bounds.CenterRect(new Rect(size * scale)));
        }
        else if (Icon is { } icon && IconBrush is { } brush)
        {
            // An outline on the icons' 20 grid, as ThemeIcon draws it.
            _iconPen ??= new Pen(brush, 2, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
            var scale = IconSize / 20;
            var at = bounds.Center - (new Point(10, 10) * scale);
            using (context.PushTransform(Matrix.CreateScale(scale, scale) * Matrix.CreateTranslation(at.X, at.Y)))
                context.DrawGeometry(null, _iconPen, icon);
        }

        if (_tile?.Badge is { } badge) DrawBadge(context, bounds, badge);
    }

    private void DrawBadge(DrawingContext context, Rect bounds, string badge)
    {
        _text ??= new FormattedText(badge, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            new Typeface(TextElementFont), FontSize, BadgeForeground);
        var (padding, margin) = (BadgePadding, BadgeMargin);
        var box = new Size(_text.Width + padding.Left + padding.Right, _text.Height + padding.Top + padding.Bottom);
        var origin = new Point(bounds.Right - margin.Right - box.Width, bounds.Bottom - margin.Bottom - box.Height);
        context.DrawRectangle(BadgeBackground, null, new RoundedRect(new Rect(origin, box), CornerRadius.TopLeft));
        context.DrawText(_text, origin + new Point(padding.Left, padding.Top));
    }

    private FontFamily TextElementFont => GetValue(Avalonia.Controls.Documents.TextElement.FontFamilyProperty);
}
