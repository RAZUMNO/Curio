using Avalonia;
using Avalonia.Controls;
using Avalonia.Data.Converters;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Curio.App.Resources;
using Curio.App.ViewModels;

namespace Curio.App.Views;

/// <summary>The body of the settings window: the list of sections and the open one. It starts on the first.</summary>
public partial class SettingsSections : UserControl
{
    public static readonly DirectProperty<SettingsSections, bool> OnAppearanceProperty =
        AvaloniaProperty.RegisterDirect<SettingsSections, bool>(nameof(OnAppearance), s => s.OnAppearance);

    private bool _onAppearance;
    private NavigationMethod? _onThemes;   // how the focus came to a theme's card; null while it is elsewhere

    /// <summary>A theme's picture, from its address. Read anew for each window, so that nothing stays in memory.</summary>
    public static IValueConverter Picture { get; } = new FuncValueConverter<string?, Bitmap?>(static address =>
    {
        if (address is null) return null;
        using var stream = AssetLoader.Open(new Uri(address));
        return new Bitmap(stream);
    });

    /// <summary>What a screen reader adds to the name of a theme without a light version.</summary>
    public static IValueConverter NightOnly { get; } =
        new FuncValueConverter<bool, string?>(static hasLight => hasLight ? null : Strings.ThemeNightOnly);

    public SettingsSections()
    {
        InitializeComponent();
        FocusPair.Keep(CheckButton, RestartButton);
        SectionList.SelectionChanged += (_, e) =>
        {
            if (ReferenceEquals(e.Source, SectionList)) ShowSection();
        };
        SectionList.SelectedIndex = 0;
        ShowSection();
        AddHandler(GotFocusEvent, (_, e) =>
            _onThemes = e.Source is Visual card && ThemeBox.IsVisualAncestorOf(card) ? e.NavigationMethod : null);
        ThemeBox.SelectionChanged += (_, _) => Dispatcher.UIThread.Post(FocusTheme, DispatcherPriority.Loaded);
    }

    // Another theme builds the list's cards anew, and the one with the focus goes with the old ones.
    private void FocusTheme()
    {
        // Posted: the window can be closed by now.
        if (TopLevel.GetTopLevel(this) is not { IsVisible: true } window) return;
        if (_onThemes is not { } method || window.FocusManager?.GetFocusedElement() is not null) return;
        UpdateLayout();
        ThemeBox.ContainerFromIndex(ThemeBox.SelectedIndex)?.Focus(
            method == NavigationMethod.Pointer ? NavigationMethod.Pointer : NavigationMethod.Tab);
    }

    public bool OnAppearance
    {
        get => _onAppearance;
        private set => SetAndRaise(OnAppearanceProperty, ref _onAppearance, value);
    }

    internal bool IsDropDownOpen => PlayBox.IsDropDownOpen;

    internal void FocusList() => (SectionList.SelectedItem as Control)?.Focus();

    /// <summary>Opens the section of the view-model's property <paramref name="field"/> and puts the cursor in its box.</summary>
    internal void ShowField(string field)
    {
        var (item, box) = field switch
        {
            nameof(SettingsViewModel.BackupFolder) => (LibraryItem, BackupBox),
            nameof(SettingsViewModel.TrashDays) => (ImportItem, TrashDaysBox),
            nameof(SettingsViewModel.NearMatchThreshold) => (ImportItem, NearMatchBox),
            nameof(SettingsViewModel.PixelLimitMegapixels) => (GridItem, PixelLimitBox),
            _ => (GridItem, CacheCapBox),
        };
        SectionList.SelectedItem = item;
        UpdateLayout();   // the section was hidden: it has no place to scroll to yet
        box.Focus();
        box.SelectAll();
        // The whole field, with the reason under the box.
        var group = box.Parent is Grid row ? row.Parent : box.Parent;
        (group as Control)?.BringIntoView();
    }

    private void ShowSection()
    {
        var index = SectionList.SelectedIndex;
        if (index < 0) return;
        AppearanceSection.IsVisible = index == 0;
        LibrarySection.IsVisible = index == 1;
        ImportSection.IsVisible = index == 2;
        GridSection.IsVisible = index == 3;
        UpdatesSection.IsVisible = index == 4;
        OnAppearance = index == 0;
        SectionScroll.Offset = default;
    }
}
