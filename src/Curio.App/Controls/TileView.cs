using System.ComponentModel;
using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Rendering;
using Avalonia.VisualTree;
using Curio.App.ViewModels;

namespace Curio.App.Controls;

/// <summary>
/// What one grid tile shows, held by one control and drawn by the theme's <see cref="ITilePainter"/>. A tile of
/// separate controls costs too much per scrolled page (the grid's frame budget), and here a thumbnail that arrives needs
/// no layout pass. Brushes, sizes and how the list treats the tile come through styles (Views/TileStyles.axaml).
/// </summary>
public sealed class TileView : Control, ICustomHitTest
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
    private bool _stale = true;                 // the painter has not measured what there is to draw now
    private Size _measuredFor;
    private string? _title;
    private bool _titled;
    private (TilePlaceholder Kind, Geometry? Geometry)? _icon;
    private ListBoxItem? _container;

    public TileView()
    {
        ResourcesChanged += (_, _) => _icon = null;
        ActualThemeVariantChanged += (_, _) => _icon = null;
    }

    static TileView()
    {
        AffectsRender<TileView>(PainterProperty, IsSelectedProperty, IsHoveredProperty, HasKeyboardFocusProperty, BackgroundProperty,
            IconBrushProperty, BadgeBackgroundProperty, BadgeForegroundProperty, AccentBrushProperty, OnAccentBrushProperty,
            SelectedBrushProperty, HoverFrameBrushProperty, FocusBrushProperty, TickProperty, CornerRadiusProperty,
            TextElement.FontFamilyProperty, TextElement.ForegroundProperty,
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

    /// <summary>The file's name as it is shown, without its ending; null when it has none.</summary>
    public string? Title
    {
        get
        {
            if (!_titled) (_title, _titled) = (TileBadges.Title(_tile?.Info), true);
            return _title;
        }
    }

    /// <summary>
    /// Room for what a painter laid out for this tile in <see cref="ITilePainter.Measure"/>. Cleared when the file, its
    /// facts, the painter, the font, a text brush or the size changes; <c>Measure</c> then comes before the next paint.
    /// </summary>
    public object? LayoutCache { get; set; }

    /// <summary>The still, or the playing loop's frame.</summary>
    internal Bitmap? Picture => _tile?.PreviewFrame ?? _tile?.Thumbnail;

    /// <summary>The badge's text, laid out once and kept like <see cref="LayoutCache"/>; null without a badge.</summary>
    internal FormattedText? BadgeText => _tile?.Badge is { } badge
        ? _badgeText ??= new FormattedText(badge, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            BadgeFace, FontSize, BadgeForeground)
        : null;

    /// <summary>The height of the badge's capitals and digits, which a painter centres on.</summary>
    internal double BadgeCapitalHeight => CapitalHeight.Of(BadgeFace, FontSize);

    private Typeface BadgeFace => new(GetValue(TextElement.FontFamilyProperty), weight: FontWeight.SemiBold);

    /// <summary>The icon drawn now, from the token <c>Placeholder…Geometry</c>; null when there is none.</summary>
    internal Geometry? Icon
    {
        get
        {
            if (_tile is not { Placeholder: not TilePlaceholder.None and var kind }) return null;
            if (_icon is not { } icon || icon.Kind != kind)
            {
                this.TryFindResource($"Placeholder{kind}Geometry", ActualThemeVariant, out var found);
                _icon = icon = (kind, found as Geometry);
            }

            return icon.Geometry;
        }
    }

    // Followed by hand, not through bindings: a scrolled page re-prepares dozens of tiles.
    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        Follow(DataContext as FileTile);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _container = this.FindAncestorOfType<ListBoxItem>();
        Follow(DataContext as FileTile);
        NameContainer();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        Follow(null);
        _container = null;
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        var property = change.Property;
        if (property == PainterProperty || property == BadgeForegroundProperty || property == FontSizeProperty
            || property == TextElement.FontFamilyProperty || property == TextElement.ForegroundProperty)
            Stale();
    }

    private void Follow(FileTile? tile)
    {
        if (ReferenceEquals(tile, _tile)) return;
        if (_tile is not null) _tile.PropertyChanged -= OnTileChanged;
        _tile = tile;
        if (_tile is not null) _tile.PropertyChanged += OnTileChanged;
        Stale();
        ShowTip();
        NameContainer();
        InvalidateVisual();
    }

    private void OnTileChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(FileTile.Tooltip)) ShowTip();
        if (e.PropertyName is nameof(FileTile.Badge) or nameof(FileTile.Info))
        {
            Stale();
            NameContainer();
        }

        InvalidateVisual();
    }

    private void Stale()
    {
        _stale = true;
        _titled = false;
        _badgeText = null;
        (LayoutCache as IDisposable)?.Dispose();
        LayoutCache = null;
        InvalidateVisual();
    }

    private void MeasurePainter(Size size)
    {
        if (!_stale || Painter is not { } painter) return;
        (_stale, _measuredFor) = (false, size);
        painter.Measure(this, size);
    }

    // The tile draws itself, so the container that gets the focus carries its name.
    private void NameContainer()
    {
        if (_tile is null || _container is not { } container) return;
        var title = Title;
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
        if (finalSize != _measuredFor) Stale();
        MeasurePainter(finalSize);
        return base.ArrangeOverride(finalSize);
    }

    /// <summary>A tile is its own box, however far past it a painter draws.</summary>
    public bool HitTest(Point point) => new Rect(Bounds.Size).Contains(point);

    public override void Render(DrawingContext context)
    {
        MeasurePainter(Bounds.Size);
        Painter?.Paint(context, this, new TileState(IsSelected, IsHovered, HasKeyboardFocus));
    }
}
