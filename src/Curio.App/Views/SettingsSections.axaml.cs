using Avalonia;
using Avalonia.Controls;
using Curio.App.ViewModels;

namespace Curio.App.Views;

/// <summary>The body of the settings window: the list of sections and the open one. It starts on the first.</summary>
public partial class SettingsSections : UserControl
{
    public static readonly DirectProperty<SettingsSections, bool> OnAppearanceProperty =
        AvaloniaProperty.RegisterDirect<SettingsSections, bool>(nameof(OnAppearance), s => s.OnAppearance);

    private bool _onAppearance;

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
