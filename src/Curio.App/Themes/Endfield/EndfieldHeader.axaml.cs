using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Curio.App.Controls;
using Curio.App.Resources;
using Curio.App.Services;
using Curio.App.ViewModels;

namespace Curio.App.Themes.Endfield;

/// <summary>Endfield's header. Its data context is the <see cref="LibraryPageViewModel"/>.</summary>
public partial class EndfieldHeader : PageHeader
{
    private const double High = 116, Lower = 92;
    private const double PlacesLeft = 278, TightPlacesLeft = 244;   // right of the plate's slant
    private const double PlaceGap = 6, TightPlaceGap = 2;
    private const double BareWidth = 54;                             // a place without its name: the ring's box
    private const double CapRoom = 18;                               // a key cap's padding and lines beside its number
    private const double Least = 240, Most = 420;                    // the search box
    private const double Between = 8;                                // the least room between two things
    private const double DrawnGap = 37;                              // from the places to the search box, where there is room
    private const double AddGap = 10;                                // from the search box to Add files
    private const double TraySide = 13;

    private double _addWidth;        // Add files with its words, as last seen

    public EndfieldHeader()
    {
        InitializeComponent();
        // The glass stands at the box's right end.
        var field = (TextBox)Search.Field;
        var glass = field.InnerLeftContent;
        field.InnerLeftContent = null;
        field.InnerRightContent = glass;
        LayoutUpdated += (_, _) => Fit();
    }

    // The sidebar does not reach up into this header.
    public override double SidebarEdge
    {
        set { }
    }

    public override double SidebarRoom => double.PositiveInfinity;

    public override event Action? SidebarRoomChanged
    {
        add { }
        remove { }
    }

    public override bool ShowsCount => false;

    public override event Action? ShowsCountChanged
    {
        add { }
        remove { }
    }

    public override Control SearchField => Search.Field;

    protected override Button? PanelButton(RightPaneTab tab) => tab switch
    {
        RightPaneTab.Jobs => JobsButton,
        RightPaneTab.Review => ReviewButton,
        RightPaneTab.Check => CheckButton,
        _ => null,
    };

    // Places everything by the window's size and by what the places, the search box and the tools need, which grows with
    // long numbers and long names. It is measured, never assumed: the font can change.
    private void Fit()
    {
        if (DataContext is not LibraryPageViewModel page || Bounds.Width <= 0) return;
        var width = Bounds.Width;
        var layout = EndfieldHeaderLayout.For(width, page.Layout.Art);
        Classes.Set("low", layout.Low);
        Classes.Set("bare", !layout.Words);
        Classes.Set("bareplaces", !layout.Names || !page.Layout.PlaceLabels);
        Set(this, HeightProperty, layout.Low ? Lower : High);
        Set(LibraryMenuButton, MarginProperty, new Thickness(20, layout.Low ? 14 : 22, 0, 0));
        var trayTop = layout.Low ? 50 : 67;
        Set(Tray, MarginProperty, new Thickness(0, trayTop, TraySide, 0));

        // 100 apart as drawn, down to 74 as the window narrows.
        var placeWidth = layout.Names ? Math.Clamp((0.084 * width) - 27, 74, 100 - PlaceGap) : BareWidth;
        if (!(Resources.TryGetValue("PlaceWidth", out var had) && had is double last && last == placeWidth))
            Resources["PlaceWidth"] = placeWidth;

        // Right of the places: the search box, then Add files, then the window's buttons in one row. Where that does not
        // fit, Add files goes down beside the tools. Numbers so long that even that leaves no room draw the places closer.
        // Widths are read from parts without a margin of their own that this sets: rounding to device pixels would else
        // give another width at every new place, and the layout would not come to rest.
        var captions = Captions.DesiredSize.Width;
        var shortAdd = Classes.Contains("shortadd");
        if (!shortAdd) _addWidth = Adds.DesiredSize.Width;
        var places = PlacesList.ItemsPanelRoot?.DesiredSize.Width ?? 0;
        var tight = PlacesLeft + Uncrowded() + Between + Least > width - captions - Between;
        Classes.Set("tight", tight);
        var left = tight ? TightPlacesLeft : PlacesLeft;
        if (PlacesList.ItemsPanelRoot is StackPanel row) row.Spacing = tight ? TightPlaceGap : PlaceGap;
        Set(PlacesList, MarginProperty, new Thickness(left, 9, 0, 0));
        var placesEnd = left + places;

        var right = width - captions - Between;
        var beside = right - _addWidth - AddGap;
        var one = beside - placesEnd >= Least + Between;
        if (one) right = beside;
        var search = Math.Clamp(right - placesEnd - DrawnGap, Least, Most);
        Set(SearchSlot, WidthProperty, search);
        Set(SearchSlot, MarginProperty, new Thickness(right - search, layout.Low ? 8 : 12, 0, 0));

        double addLeft, addTop;
        if (one)
        {
            (addLeft, addTop) = (right + AddGap, layout.Low ? 6 : 10);
            shortAdd = false;
        }
        else
        {
            var tools = Panels.DesiredSize.Width;
            addLeft = width - TraySide - tools - AddGap - _addWidth;
            shortAdd = addLeft < placesEnd + Between / 2;
            if (shortAdd) addLeft = width - TraySide - tools - AddGap - Adds.DesiredSize.Width;
            addTop = trayTop - 3;
        }

        Classes.Set("shortadd", shortAdd);
        Set(AddSlot, MarginProperty, new Thickness(addLeft, addTop, 0, 0));

        // The black disc begins right of the places, so that no thick line runs behind a name.
        Field.CentreX = Math.Max(RadarField.DrawnCentre, placesEnd + 316);
    }

    // How wide the places are when not crowded, also while they are: worked out from their numbers, so that it is the same
    // either way and a header can go back when the numbers shrink.
    private double Uncrowded()
    {
        if (PlacesList.ItemsPanelRoot is not StackPanel row || row.Children.Count == 0) return 0;
        var width = PlaceGap * (row.Children.Count - 1);
        foreach (var place in row.Children)
        {
            var count = place.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault(t => t.Classes.Contains("count"));
            var cap = count is { IsEffectivelyVisible: true } ? count.DesiredSize.Width + CapRoom : 0;
            width += Math.Max(place.DesiredSize.Width, cap);
        }

        return width;
    }

    // Only a change, so that LayoutUpdated comes to rest.
    private static void Set<T>(Control control, StyledProperty<T> property, T value)
    {
        if (!EqualityComparer<T>.Default.Equals(control.GetValue(property), value)) control.SetValue(property, value);
    }

    // The button names what is on. A theme with one version has none.
    protected override void ShowTheme(ThemeService themes)
    {
        var dark = themes.IsDark;
        var name = dark ? Strings.HeaderThemeDark : Strings.HeaderThemeLight;
        ThemeButton.IsVisible = themes.Pack.HasLight;
        ThemeGlyph.IconKey = dark ? "MoonGeometry" : "SunGeometry";
        ThemeLabel.Text = name;
        ThemeLabelRoom.Text = dark ? Strings.HeaderThemeLight : Strings.HeaderThemeDark;
        AutomationProperties.SetName(ThemeButton, name);
        ToolTip.SetTip(ThemeButton, dark ? Strings.HeaderThemeDarkTip : Strings.HeaderThemeLightTip);
    }
}
