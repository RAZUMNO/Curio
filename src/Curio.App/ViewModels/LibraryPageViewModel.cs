using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Curio.App.Resources;
using Curio.App.Services;
using Curio.Core.Import;
using Curio.Core.Search;

namespace Curio.App.ViewModels;

/// <summary>
/// The library page: sidebar (the Library menu and the navigation views), the top bar with the search slot, the banner
/// area, the grid slot, the right pane with its four tabs and the status bar. Later tasks fill the empty slots
/// (<see cref="SidebarCommands"/>, <see cref="Search"/>, <see cref="Grid"/>, <see cref="Inspector"/>, <see cref="Jobs"/>,
/// <see cref="Review"/>, <see cref="CheckPanel"/>); a null slot renders nothing. With a null host and
/// <c>demoItemCount</c> &gt; 0 the page is the demo library: placeholder tiles and no library behind them.
/// </summary>
public sealed partial class LibraryPageViewModel : ObservableObject
{
    private NavItem _lastEnabled;
    private bool _reverting;

    public LibraryPageViewModel(LibraryHost? host, UiContext ui, int demoItemCount = 0)
    {
        ArgumentNullException.ThrowIfNull(ui);
        ArgumentOutOfRangeException.ThrowIfNegative(demoItemCount);
        Host = host;
        Ui = ui;
        NavItems =
        [
            new NavItem("inbox", Strings.NavInbox),
            new NavItem("all", Strings.NavAllFiles),
            new NavItem("trash", Strings.NavTrash),
            new NavItem("folders", Strings.NavFolders, false, Strings.NavLaterTooltip),
            new NavItem("smart", Strings.NavSmartFolders, false, Strings.NavLaterTooltip),
            new NavItem("downloads", Strings.NavDownloads, false, Strings.NavLaterTooltip),
        ];
        _lastEnabled = NavItems[0];
        SelectedView = _lastEnabled;
        RightPane = new RightPaneViewModel();
        Jobs = host is null ? null : new JobsViewModel(host, ui, RightPane);
        Import = host is null ? null : new ImportCommandsViewModel(host, ui, RightPane, Jobs);
        Items = demoItemCount > 0 ? Enumerable.Range(0, demoItemCount).ToArray() : [];
        StatusText = string.Format(CultureInfo.CurrentCulture, Strings.StatusItemCount, Items.Count);
        ActivityText = "";
        if (Jobs is not null) Jobs.PropertyChanged += OnJobsChanged;
        if (host is not null) (Search, Grid) = StartSearch(host, ui);
        if (Jobs is not null) Jobs.BatchFinished += OnBatchFinished;
    }

    /// <summary>The open library, or null in demo mode.</summary>
    public LibraryHost? Host { get; }

    /// <summary>The services the page and its children share.</summary>
    public UiContext Ui { get; }

    public IReadOnlyList<NavItem> NavItems { get; }

    [ObservableProperty]
    public partial NavItem? SelectedView { get; set; }

    public RightPaneViewModel RightPane { get; }

    /// <summary>The shell's banners (bound by the view); null while no shell set them.</summary>
    [ObservableProperty]
    public partial ObservableCollection<BannerViewModel>? Banners { get; set; }

    /// <summary>The ways to import; null in demo mode, where there is no library to import into.</summary>
    public ImportCommandsViewModel? Import { get; }

    /// <summary>Slot above the navigation list: Add files… / Add folder….</summary>
    public object? SidebarCommands => Import;

    /// <summary>The search bar in the top bar; null in demo mode.</summary>
    public SearchBarViewModel? Search { get; }

    /// <summary>The grid of the search result; null in demo mode (the placeholder tiles show instead).</summary>
    public GridViewModel? Grid { get; }

    /// <summary>Slot of the Info tab (Task 17).</summary>
    public object? Inspector => null;

    /// <summary>The Jobs tab: batches, their progress and reports; null in demo mode.</summary>
    public JobsViewModel? Jobs { get; }

    /// <summary>Slot of the Review tab (Task 18).</summary>
    public object? Review => null;

    /// <summary>Slot of the Check tab (Task 19).</summary>
    public object? CheckPanel => null;

    /// <summary>The demo placeholder tiles (indices): empty while a real library is open.</summary>
    public IReadOnlyList<int> Items { get; }

    public bool IsPlaceholderGrid => Host is null && Items.Count > 0;

    /// <summary>
    /// Nothing to show: an empty demo library, or a library whose Inbox or "All files" holds nothing (not a search that
    /// found nothing, and not an empty Trash).
    /// </summary>
    public bool IsEmpty => Grid is null
        ? Items.Count == 0
        : Grid.FoundNothing && string.IsNullOrWhiteSpace(Search!.Text) && Search.View != LibraryView.Trash;

    /// <summary>False until Task 17 fills the Info tab (the view shows a hint instead).</summary>
    public bool HasInspector => Inspector is not null;

    /// <summary>The status bar's file count.</summary>
    [ObservableProperty]
    public partial string StatusText { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasActivity))]
    public partial string ActivityText { get; set; }

    public bool HasActivity => !string.IsNullOrEmpty(ActivityText);

    /// <summary>The shell's "Close library" (null in demo mode).</summary>
    public Func<Task>? CloseLibraryRequested { get; set; }

    /// <summary>The shell's "Open another library…" (null in demo mode).</summary>
    public Func<Task>? OpenAnotherRequested { get; set; }

    [RelayCommand]
    private Task CloseLibrary() => CloseLibraryRequested?.Invoke() ?? Task.CompletedTask;

    [RelayCommand]
    private Task OpenAnother() => OpenAnotherRequested?.Invoke() ?? Task.CompletedTask;

    /// <summary>The library is closing: stops the search bar and waits for the running search to let go of the library.</summary>
    internal Task CloseSearchAsync()
    {
        Search?.Close();
        return Grid?.CloseAsync() ?? Task.CompletedTask;
    }

    // Wires the bar, the grid and the sidebar together and shows the first view.
    private (SearchBarViewModel, GridViewModel) StartSearch(LibraryHost host, UiContext ui)
    {
        var search = new SearchBarViewModel(ui.Dispatcher);
        var grid = new GridViewModel(host, ui);
        // The delayed maintenance (backup, check, trash purge) starts after the first grid paint, never before it.
        grid.FirstPaint += host.Maintenance.Start;
        grid.Failed += search.ShowFailure;
        grid.DeletedFound += search.ShowDeleted;
        grid.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(GridViewModel.CountText)) StatusText = grid.CountText;
            if (e.PropertyName == nameof(GridViewModel.FoundNothing)) OnPropertyChanged(nameof(IsEmpty));
        };
        search.SearchRequested += request => _ = grid.RunAsync(request);
        search.SubmitNow();
        StatusText = grid.CountText;
        return (search, grid);
    }

    private static LibraryView? ViewOf(NavItem item) => item.Key switch
    {
        "inbox" => LibraryView.Inbox,
        "all" => LibraryView.All,
        "trash" => LibraryView.Trash,
        _ => null,
    };

    // New files do not show by themselves: the grid reads its search again when that loses nothing of the user's.
    private void OnBatchFinished(long batchId)
    {
        var report = Jobs!.Batches.FirstOrDefault(b => b.BatchId == batchId)?.Report;
        if (report?.ByKind.GetValueOrDefault(ImportOutcomeKind.Imported) > 0) Grid?.RefreshIfUndisturbed();
    }

    private void OnJobsChanged(object? sender, PropertyChangedEventArgs e)
    {
        // "Closing…" stays once the library is being let go.
        if (e.PropertyName == nameof(JobsViewModel.ActivityText) && ActivityText != Strings.StatusClosing)
        {
            ActivityText = Jobs!.ActivityText ?? "";
        }
    }

    partial void OnSelectedViewChanged(NavItem? value)
    {
        if (_reverting) return;
        if (value is { IsEnabled: false })
        {
            // The views that arrive in a later version cannot be selected: put the previous one back.
            _reverting = true;
            SelectedView = _lastEnabled;
            _reverting = false;
            return;
        }

        if (value is null) return;
        _lastEnabled = value;
        if (Search is not null && ViewOf(value) is { } view) Search.View = view;
    }
}
