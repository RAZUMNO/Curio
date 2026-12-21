using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Curio.App.Resources;
using Curio.App.Services;

namespace Curio.App.ViewModels;

/// <summary>
/// The library page: the sidebar with its navigation and the "Library" menu, the top bar's slots, the grid slot, the right
/// pane and the status bar. It owns the banners and the host's notices, and it is the only page that shows them — the start
/// page never does.
/// <para>
/// <paramref name="host"/> is null in demo mode (<c>--demo-items N</c>) and in the snapshot tests: the grid slot then holds
/// the M0 placeholder grid and nothing else is live.
/// </para>
/// </summary>
public sealed partial class LibraryPageViewModel : ObservableObject
{
    private readonly UiContext _ui;
    private LibraryHost? _host;
    private readonly HashSet<string> _shown = new(StringComparer.Ordinal);
    private Task? _maintenance;

    /// <summary>The shell, so a banner's action can close and reopen the library.</summary>
    internal ShellViewModel? Shell { get; set; }

    /// <summary>The platform the host was built on; restoring a backup needs it.</summary>
    internal PlatformServices? Platform { get; set; }

    /// <summary>The library's folder, or null in demo mode.</summary>
    internal string? Root { get; set; }

    /// <summary>The open host, or null in demo mode.</summary>
    public LibraryHost? Host => _host;

    /// <summary>
    /// Drops the host: the page is going away (the shell disposes it), so nothing here may use it any more. The banner's
    /// actions check this before they act.
    /// </summary>
    internal void Detach() => _host = null;

    private NavItem _selectedView;

    /// <summary>
    /// Which view the sidebar shows (Inbox, All files, Trash). The view binds it two ways; the setter is what the compiled
    /// binding needs.
    /// </summary>
    public NavItem SelectedView
    {
        get => _selectedView;
        set => SetProperty(ref _selectedView, value);
    }

    [ObservableProperty]
    private string _statusText;

    [ObservableProperty]
    private string? _activityText;

    /// <summary>True while the library is closing: the status bar says so and the menu commands do nothing.</summary>
    [ObservableProperty]
    private bool _closing;

    /// <summary>True while a banner's action runs: the banner's buttons are disabled.</summary>
    [ObservableProperty]
    private bool _busy;

    /// <summary>True when a real host is open (demo mode has a page and no host).</summary>
    public bool HasHost => _host is not null;

    /// <summary>True when the grid has nothing to show (an empty library, or no host and no demo tiles).</summary>
    public bool IsEmpty => Tiles.Count == 0;

    /// <summary>True when the activity line has something to say.</summary>
    public bool HasActivity => !string.IsNullOrEmpty(ActivityText);

    /// <summary>Settings open in their own window from Task 20; until then the menu entry is disabled.</summary>
    public bool SettingsEnabled { get; set; }

    /// <summary>What the sidebar's "Library" menu asks the shell to do.</summary>
    public IAsyncRelayCommand CloseLibraryCommand { get; set; } = null!;

    public IAsyncRelayCommand OpenAnotherCommand { get; set; } = null!;

    /// <summary>The sidebar's navigation entries; the disabled ones are placeholders for later versions.</summary>
    public IReadOnlyList<NavItem> NavItems { get; } =
    [
        NavItem.Of("inbox", Strings.NavInbox),
        NavItem.Of("all", Strings.NavAllFiles),
        NavItem.Of("trash", Strings.NavTrash),
        NavItem.Later("folders", Strings.NavFolders, Strings.NavLater),
        NavItem.Later("smart", Strings.NavSmartFolders, Strings.NavLater),
        NavItem.Later("downloads", Strings.NavDownloads, Strings.NavLater),
    ];

    /// <summary>The right pane's tab strip.</summary>
    public RightPaneViewModel RightPane { get; } = new();

    /// <summary>The banners shown over the grid.</summary>
    public ObservableCollection<BannerViewModel> Banners { get; } = [];

    /// <summary>The grid's items: the demo placeholders in demo mode, else the file ids a search streams (Task 15).</summary>
    public ObservableCollection<int> Tiles { get; } = [];

    /// <summary>The slots later tasks fill; an empty one renders nothing.</summary>
    public object? SidebarCommands { get; set; }

    public object? SearchSlot { get; set; }

    private object? _gridSlot;

    /// <summary>
    /// The grid slot. Task 15 fills it with the real grid; while it is null the page shows
    /// <see cref="ShowsPlaceholderGrid"/> instead.
    /// </summary>
    public object? GridSlot
    {
        get => _gridSlot;
        set
        {
            if (SetProperty(ref _gridSlot, value))
            {
                OnPropertyChanged(nameof(ShowsPlaceholderGrid));
            }
        }
    }

    /// <summary>
    /// True while nothing has filled <see cref="GridSlot"/>: the page shows the M0 placeholder grid, which
    /// <c>--demo-items N</c> fills, instead.
    /// </summary>
    public bool ShowsPlaceholderGrid => _gridSlot is null;

    public object? InspectorSlot { get; set; }

    public object? JobsSlot { get; set; }

    public object? ReviewSlot { get; set; }

    public object? CheckSlot { get; set; }

    /// <summary>
    /// Runs once, after the grid's first paint, and starts the host's start-up maintenance. The shell sets it to
    /// <c>host.Maintenance.Start</c>.
    /// </summary>
    public Action? FirstPaint { get; set; }

    /// <summary>The placeholder tile count in demo mode; 0 with a real host.</summary>
    public int DemoItemCount { get; }

    public LibraryPageViewModel(LibraryHost? host, UiContext ui, int demoItemCount = 0)
    {
        ArgumentNullException.ThrowIfNull(ui);
        _host = host;
        _ui = ui;
        _selectedView = NavItems[0];
        _statusText = string.Format(CultureInfo.CurrentCulture, Strings.GridItemCount, 0);
        DemoItemCount = demoItemCount;
        foreach (var index in Enumerable.Range(0, demoItemCount)) Tiles.Add(index);
        if (host is not null) host.Notice += n => ui.Dispatcher.Post(() => AddNotice(n));
    }

    /// <summary>Shows <paramref name="notice"/> as a banner. Equal notices (same type and payload) are shown once.</summary>
    public void AddNotice(HostNotice notice)
    {
        var banner = BannerViewModel.For(notice, _ui, this);
        if (banner is null) return;
        if (!_shown.Add(banner.NoticeKey)) return;
        Banners.Add(banner);
    }

    /// <summary>Shows the notices the host found while it opened, once the page is up.</summary>
    public void AddStartupNotices()
    {
        if (_host is null) return;
        foreach (var notice in _host.StartupNotices) AddNotice(notice);
    }

    /// <summary>Removes <paramref name="banner"/> (its dismiss button, or the code that acted on it).</summary>
    public void Remove(BannerViewModel? banner)
    {
        if (banner is null) return;
        Banners.Remove(banner);
        _shown.Remove(banner.NoticeKey);
    }

    /// <summary>The status bar's item count.</summary>
    public void SetItemCount(int count) => StatusText = string.Format(CultureInfo.CurrentCulture, Strings.GridItemCount, count);

    /// <summary>The status bar's activity line ("Opening library…", "Closing…", or an import's progress).</summary>
    public void SetActivity(string? text)
    {
        ActivityText = text;
        OnPropertyChanged(nameof(HasActivity));
    }

    /// <summary>"Close library" and "Open another library…" go through here: the page says it is closing.</summary>
    public void SetClosing(bool value)
    {
        Closing = value;
        SetActivity(value ? Strings.CommonClosing : null);
    }

    /// <summary>
    /// Starts the host's start-up maintenance once, after the grid's first paint (Task 11b: the host does not start it, the UI
    /// does).
    /// </summary>
    public void RunFirstPaint()
    {
        if (_maintenance is not null || _host is null) return;
        _maintenance = Task.CompletedTask;
        FirstPaint?.Invoke();
    }
}