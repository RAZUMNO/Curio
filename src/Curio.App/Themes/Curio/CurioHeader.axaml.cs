using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using Curio.App.Controls;
using Curio.App.Resources;
using Curio.App.Services;
using Curio.App.ViewModels;

namespace Curio.App.Themes.Curio;

/// <summary>Curio's header. Its data context is the <see cref="LibraryPageViewModel"/>.</summary>
public partial class CurioHeader : UserControl, IPageHeader
{
    private ThemeService? _themes;   // followed while on screen
    private double _namesWidth;      // what the places' names add to their row, as last seen

    public CurioHeader()
    {
        InitializeComponent();
        LayoutUpdated += (_, _) => FitPlaces();
    }

    /// <summary>Test seam: whether anything may move.</summary>
    internal Func<bool> Animations { get; set; } = AnimationSettings.AnimationsEnabled;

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
        if (room == SidebarRoom) return;
        SidebarRoom = room;
        SidebarRoomChanged?.Invoke();
    }

    public double SidebarEdge
    {
        set => SidebarSpace.Width = value;
    }

    public double SidebarRoom { get; private set; } = double.PositiveInfinity;

    public event Action? SidebarRoomChanged;

    public bool ShowsCount => false;

    public event Action? ShowsCountChanged
    {
        add { }
        remove { }
    }

    public Control SearchField => Search.Field;

    public void FocusSearch() => Search.Field.Focus();

    public void FocusPanel(RightPaneTab tab) => (tab switch
    {
        RightPaneTab.Jobs => JobsButton,
        RightPaneTab.Review => ReviewButton,
        RightPaneTab.Check => CheckButton,
        _ => null,
    })?.Focus(NavigationMethod.Tab);

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Classes.Set("still", !Animations());
        FollowTheme(DataContext as LibraryPageViewModel);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        FollowTheme(null);
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (VisualRoot is not null) FollowTheme(DataContext as LibraryPageViewModel);
    }

    private void FollowTheme(LibraryPageViewModel? page)
    {
        var themes = page?.Ui.Themes;
        if (!ReferenceEquals(_themes, themes))
        {
            if (_themes is not null) _themes.Changed -= ShowTheme;
            _themes = themes;
            if (_themes is not null) _themes.Changed += ShowTheme;
        }

        ShowTheme();
    }

    // The button names what is on. A theme with one version has none.
    private void ShowTheme()
    {
        if (_themes is not { } themes) return;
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
