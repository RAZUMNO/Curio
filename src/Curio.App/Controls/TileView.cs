using System.ComponentModel;
using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using Curio.App.ViewModels;

namespace Curio.App.Controls;

/// <summary>
/// What one grid tile shows, held by one control and drawn by the theme's <see cref="ITilePainter"/>. A tile of
/// separate controls costs too much per scrolled page (the grid's frame budget), and here a thumbnail that arrives needs
/// no layout pass. Brushes, sizes and how the list treats the tile come through styles (Views/TileStyles.axaml).
/// </summary>
public sealed class TileView : Control
{
    public static readonly StyledProperty<ITilePainter?> PainterProperty = AvaloniaProperty.Register<TileView, ITilePainter?>(nameof(Painter));
    public static readonly StyledProperty<bool> IsSelectedProperty = AvaloniaProperty.Register<TileView, bool>(nameof(IsSelected));
    public static readonly StyledProperty<bool> IsHoveredProperty = AvaloniaProperty.Register<TileView, bool>(nameof(IsHovered));
    public static readonly StyledProperty<bool> HasKeyboardFocusProperty =
        AvaloniaProperty.Register<TileView, bool>(nameof(HasKeyboardFocus));
    public static readonly StyledProperty<IBrush?> BackgroundProperty = AvaloniaProperty.Register<TileView, IBrush?>(nameof(Background));
    public static readonly StyledProperty<IBrush?> IconBrushProperty = AvaloniaProperty.Register<TileView, IBrush?>(nameof(IconBrush));
    public static readonly StyledProperty<IBrush?> BadgeBackgroundProperty =
        AvaloniaProperty.Register<TileView, IBrush?>(nameof(BadgeBackground));
    public static readonly StyledProperty<IBrush?> BadgeForegroundProperty =
        AvaloniaProperty.Register<TileView, IBrush?>(nameof(BadgeForeground));
    public static readonly StyledProperty<IBrush?> AccentBrushProperty = AvaloniaProperty.Register<TileView, IBrush?>(nameof(AccentBrush));
    public static readonly StyledProperty<IBrush?> OnAccentBrushProperty = AvaloniaProperty.Register<TileView, IBrush?>(nameof(OnAccentBrush));
    public static readonly StyledProperty<IBrush?> SelectedBrushProperty = AvaloniaProperty.Register<TileView, IBrush?>(nameof(SelectedBrush));
    public static readonly StyledProperty<IBrush?> HoverFrameBrushProperty =
        AvaloniaProperty.Register<TileView, IBrush?>(nameof(HoverFrameBrush));
    public static readonly StyledProperty<IBrush?> FocusBrushProperty = AvaloniaProperty.Register<TileView, IBrush?>(nameof(FocusBrush));
    public static readonly StyledProperty<Geometry?> TickProperty = AvaloniaProperty.Register<TileView, Geometry?>(nameof(Tick));
    public static readonly StyledProperty<CornerRadius> CornerRadiusProperty = Border.CornerRadiusProperty.AddOwner<TileView>();
    public static readonly StyledProperty<CornerRadius> BadgeRadiusProperty =
        AvaloniaProperty.Register<TileView, CornerRadius>(nameof(BadgeRadius));
    public static readonly StyledProperty<Thickness> BadgeMarginProperty = AvaloniaProperty.Register<TileView, Thickness>(nameof(BadgeMargin));
    public static readonly StyledProperty<Thickness> BadgePaddingProperty = AvaloniaProperty.Register<TileView, Thickness>(nameof(BadgePadding));
    public static readonly StyledProperty<double> BadgeHeightProperty = AvaloniaProperty.Register<TileView, double>(nameof(BadgeHeight));
    public static readonly StyledProperty<double> FontSizeProperty = TextBlock.FontSizeProperty.AddOwner<TileView>();
    public static readonly StyledProperty<double> IconSizeProperty = AvaloniaProperty.Register<TileView, double>(nameof(IconSize));

    private FileTile? _tile;
    private FormattedText? _badgeText;

    static TileView()
    {
        AffectsRender<TileView>(PainterProperty, IsSelectedProperty, IsHoveredProperty, HasKeyboardFocusProperty, BackgroundProperty,
            IconBrushProperty, BadgeBackgroundProperty, BadgeForegroundProperty, AccentBrushProperty, OnAccentBrushProperty,
            SelectedBrushProperty, HoverFrameBrushProperty, FocusBrushProperty, TickProperty, CornerRadiusProperty,
            BadgeRadiusProperty, BadgeMarginProperty, BadgePaddingProperty, BadgeHeightProperty, FontSizeProperty, IconSizeProperty);
    }

    /// <summary>
    /// Whether a picture of this shape fills a tile of that one: only when filling cuts off at most 30 % of it
    /// (spec §8). Else it is shown whole on the mat.
    /// </summary>
    public static bool Fills(Size picture, Size tile)
    {
        if (picture.Width <= 0 || picture.Height <= 0 || tile.Width <= 0 || tile.Height <= 0) return false;
        var shapes = picture.Width / picture.Height / (tile.Width / tile.Height);
        return Math.Min(shapes, 1 / shapes) >= 0.7;
    }

    public ITilePainter? Painter
    {
        get => GetValue(PainterProperty);
        set => SetValue(PainterProperty, value);
    }

    public bool IsSelected
    {
        get => GetValue(IsSelectedProperty);
        set => SetValue(IsSelectedProperty, value);
    }

    public bool IsHovered
    {
        get => GetValue(IsHoveredProperty);
        set => SetValue(IsHoveredProperty, value);
    }

    public bool HasKeyboardFocus
    {
        get => GetValue(HasKeyboardFocusProperty);
        set => SetValue(HasKeyboardFocusProperty, value);
    }

    public IBrush? AccentBrush
    {
        get => GetValue(AccentBrushProperty);
        set => SetValue(AccentBrushProperty, value);
    }

    public IBrush? OnAccentBrush
    {
        get => GetValue(OnAccentBrushProperty);
        set => SetValue(OnAccentBrushProperty, value);
    }

    public IBrush? SelectedBrush
    {
        get => GetValue(SelectedBrushProperty);
        set => SetValue(SelectedBrushProperty, value);
    }

    public IBrush? HoverFrameBrush
    {
        get => GetValue(HoverFrameBrushProperty);
        set => SetValue(HoverFrameBrushProperty, value);
    }

    public IBrush? FocusBrush
    {
        get => GetValue(FocusBrushProperty);
        set => SetValue(FocusBrushProperty, value);
    }

    /// <summary>The tick of a selected tile, an outline on the icons' 20 grid.</summary>
    public Geometry? Tick
    {
        get => GetValue(TickProperty);
        set => SetValue(TickProperty, value);
    }

    public CornerRadius BadgeRadius
    {
        get => GetValue(BadgeRadiusProperty);
        set => SetValue(BadgeRadiusProperty, value);
    }

    public double BadgeHeight
    {
        get => GetValue(BadgeHeightProperty);
        set => SetValue(BadgeHeightProperty, value);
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

    /// <summary>The still, or the playing loop's frame.</summary>
    internal Bitmap? Picture => _tile?.PreviewFrame ?? _tile?.Thumbnail;

    /// <summary>The badge's text, laid out once per file and kept until it changes; null without a badge.</summary>
    internal FormattedText? BadgeText => _tile?.Badge is { } badge
        ? _badgeText ??= new FormattedText(badge, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            new Typeface(GetValue(Avalonia.Controls.Documents.TextElement.FontFamilyProperty), weight: FontWeight.SemiBold),
            FontSize, BadgeForeground)
        : null;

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
        if (change.Property == BadgeForegroundProperty || change.Property == FontSizeProperty) _badgeText = null;
    }

    private void Follow(FileTile? tile)
    {
        if (ReferenceEquals(tile, _tile)) return;
        if (_tile is not null) _tile.PropertyChanged -= OnTileChanged;
        _tile = tile;
        if (_tile is not null) _tile.PropertyChanged += OnTileChanged;
        _badgeText = null;
        ShowTip();
        NameContainer();
        InvalidateVisual();
    }

    private void OnTileChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(FileTile.Badge)) _badgeText = null;
        else if (e.PropertyName == nameof(FileTile.Tooltip)) ShowTip();
        if (e.PropertyName is nameof(FileTile.Badge) or nameof(FileTile.Info)) NameContainer();
        InvalidateVisual();
    }

    // The tile draws itself, so the container that gets the focus carries its name.
    private void NameContainer()
    {
        if (_tile is null || this.FindAncestorOfType<ListBoxItem>() is not { } container) return;
        var title = TileBadges.Title(_tile.Info);
        var kind = TileBadges.Name(_tile.Info, _tile.Badge);
        AutomationProperties.SetName(container, title ?? kind);
        AutomationProperties.SetHelpText(container, title is null ? null : kind);
    }

    // Almost no tile has one.
    private void ShowTip()
    {
        var tip = _tile?.Tooltip;
        if (tip is not null || ToolTip.GetTip(this) is not null) ToolTip.SetTip(this, tip);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        Painter?.Measure(this, finalSize);
        return base.ArrangeOverride(finalSize);
    }

    public override void Render(DrawingContext context) =>
        Painter?.Paint(context, this, new TileState(IsSelected, IsHovered, HasKeyboardFocus));
}
