using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Curio.App.Resources;
using Curio.App.Services;

namespace Curio.App.ViewModels;

/// <summary>What the header shows: the places with their numbers, what waits in Review and Check, and whether jobs run.
/// The counts that bring the places' numbers bring the sidebar's too.</summary>
public sealed partial class LibraryPageViewModel
{
    /// <summary>Inbox, All files, Tags, Trash. <see cref="SelectedView"/> says which one is marked.</summary>
    public IReadOnlyList<PlaceViewModel> Places { get; private set; } = [];

    /// <summary>What the window's size hides; the view sets it.</summary>
    [ObservableProperty]
    public partial PageLayout Layout { get; set; } =
        PageLayout.For(double.PositiveInfinity, double.PositiveInfinity, double.PositiveInfinity);

    partial void OnLayoutChanged(PageLayout oldValue, PageLayout newValue)
    {
        // A window that just became narrow has the right side closed.
        if (newValue.RightOverlay && !RightPane.IsOverlay) RightPane.IsOpen = false;
        RightPane.IsOverlay = newValue.RightOverlay;
    }

    public bool IsJobsRunning => Jobs?.IsRunning == true;

    public string JobsName => IsJobsRunning ? Strings.HeaderJobsRunning : Strings.RightPaneJobs;

    /// <summary>How many items wait in Review; empty for none.</summary>
    public string ReviewCountText => CountText(Review?.Count);

    public bool ReviewWaits => Review is { Count: > 0 };

    /// <summary>How many findings Check has; empty for none.</summary>
    public string CheckCountText => CountText(CheckPanel?.Count);

    public bool CheckWaits => CheckPanel is { Count: > 0 };

    /// <summary>Light when dark shows and dark when light shows, and kept.</summary>
    [RelayCommand]
    private void ToggleTheme() => Ui.Themes.Toggle();

    private static string CountText(int? count) => count is > 0 and var n ? n.ToString("N0", CultureInfo.CurrentCulture) : "";

    private void StartPlaces()
    {
        Places =
        [
            Place("inbox", Strings.NavInbox, "InboxGeometry"),
            Place("all", Strings.NavAllFiles, "FilesGeometry"),
            Place("tags", Strings.NavTags, "TagsGeometry"),
            Place("trash", Strings.NavTrash, "TrashGeometry"),
        ];
        MarkPlace();
    }

    private PlaceViewModel Place(string key, string title, string icon) =>
        new(key, title, icon, () => SelectedView = NavItems.First(n => n.Key == key));

    private void MarkPlace()
    {
        foreach (var place in Places) place.IsCurrent = place.Key == SelectedView?.Key;
    }

    // Raised on a worker thread. Detached when the counts are closed.
    private void FollowCounts()
    {
        if (Counts is not { } counts) return;
        counts.Changed += OnCountsChanged;
        ShowCounts(counts.Current);
    }

    private void OnCountsChanged(SidebarNumbers numbers) => Ui.Dispatcher.Post(() =>
    {
        if (!_closing.IsCancellationRequested) ShowCounts(Counts!.Current);
    });

    private void ShowCounts(SidebarNumbers? numbers)
    {
        if (numbers is null) return;
        Folders?.ShowCounts(numbers.Folders);
        SmartFolders?.ShowCounts(numbers.Smart);
        Covers?.Apply(numbers);
        if (numbers.Places is not { } places) return;
        foreach (var place in Places)
        {
            place.Count = place.Key switch
            {
                "inbox" => places.Inbox,
                "all" => places.All,
                "tags" => places.Tags,
                _ => places.Trash,
            };
            place.Waits = place.Key == "inbox" && places.Inbox > 0;
        }
    }
}
