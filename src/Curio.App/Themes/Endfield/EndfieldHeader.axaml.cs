using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Curio.App.Controls;
using Curio.App.Resources;
using Curio.App.Services;
using Curio.App.ViewModels;

namespace Curio.App.Themes.Endfield;

// Stand-in until Task 2
/// <summary>Endfield's header. Its data context is the <see cref="LibraryPageViewModel"/>.</summary>
public partial class EndfieldHeader : PageHeader
{
    private double _namesWidth;      // what the places' names add to their row, as last seen
    private double _sidebarRoom = double.PositiveInfinity;

    public EndfieldHeader()
    {
        InitializeComponent();
        LayoutUpdated += (_, _) => FitPlaces();
    }

    // The places drop their names when the layout says so, and also when long numbers leave no room for them: nothing is
    // ever pushed off the row. Decided by the width with names, seen or remembered, so it cannot swing to and fro.
    private void FitPlaces()
    {
        if (DataContext is not LibraryPageViewModel page || PlacesLine.Bounds.Width <= 0) return;
        var bare = Classes.Contains("bareplaces");
        if (!bare)
        {
            _namesWidth = PlacesList.GetVisualDescendants().OfType<TextBlock>().Where(t => t.Classes.Contains("placename"))
                .Sum(t => t.DesiredSize.Width + t.Margin.Left + (t.Parent as StackPanel)!.Spacing);
        }

        var needed = SidebarSpace.Width + PlacesList.DesiredSize.Width + (bare ? _namesWidth : 0) + Panels.DesiredSize.Width;
        Classes.Set("bareplaces", !page.Layout.PlaceLabels || needed > PlacesLine.Bounds.Width);

        // The names give way first; then the sidebar stops where the icons, numbers and buttons end.
        var room = Math.Max(0, PlacesLine.Bounds.Width - (PlacesList.DesiredSize.Width - (bare ? 0 : _namesWidth))
            - Panels.DesiredSize.Width);
        if (room == _sidebarRoom) return;
        _sidebarRoom = room;
        SidebarRoomChanged?.Invoke();
    }

    public override double SidebarEdge
    {
        set => SidebarSpace.Width = value;
    }

    public override double SidebarRoom => _sidebarRoom;

    public override event Action? SidebarRoomChanged;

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
