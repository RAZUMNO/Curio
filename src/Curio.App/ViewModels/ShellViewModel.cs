using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Curio.App.Resources;
using Curio.App.Services;

namespace Curio.App.ViewModels;

/// <summary>
/// Opens a library, off the UI thread. The app opens it with <see cref="LibraryHost.OpenAsync"/>; a test answers it with a
/// fake so it can watch what the shell does with a host, a failure, or none at all.
/// </summary>
public interface ILibraryHostFactory
{
    Task<LibraryHost> OpenAsync(HostOpenRequest request, IProgress<OpenStage> progress, CancellationToken ct);
}

/// <summary>
/// Opens a library on the platform the shell was built with (the app's real one, a test's fixture).
/// </summary>
internal sealed class PlatformHostFactory(UiContext ui) : ILibraryHostFactory
{
    public Task<LibraryHost> OpenAsync(HostOpenRequest request, IProgress<OpenStage> progress, CancellationToken ct) =>
        LibraryHost.OpenAsync(request, ui.Platform!, progress, ct);
}

/// <summary>
/// The shell: which page shows, the banners, and the library's life cycle (open, close, dispose). <see cref="CurrentPage"/> is
/// a <see cref="StartPageViewModel"/>, an <see cref="OpeningPageViewModel"/> or a <see cref="LibraryPageViewModel"/>; the
/// window hosts it through a <see cref="Avalonia.Controls.DataTemplate"/> per type.
/// </summary>
public sealed partial class ShellViewModel : ObservableObject, ILibraryOpener
{
    private readonly UiContext _ui;
    private readonly ILibraryHostFactory _hosts;
    private readonly CancellationTokenSource _cancel = new();

    [ObservableProperty]
    private object? _currentPage;

    /// <summary>The page shown when nothing is open, with its error.</summary>
    public StartPageViewModel Start { get; }

    public ShellViewModel(UiContext ui, ILibraryHostFactory hosts)
    {
        ArgumentNullException.ThrowIfNull(ui);
        ArgumentNullException.ThrowIfNull(hosts);
        _ui = ui;
        _hosts = hosts;
        Start = new StartPageViewModel(ui, this) { RememberedPath = ui.AppSettings };
    }

    /// <summary>The library page when one is open, else null (demo mode has a page and no host).</summary>
    public LibraryPageViewModel? Library { get; private set; }

    /// <summary>The open host, or null.</summary>
    public LibraryHost? Host { get; private set; }

    /// <summary>True while an open is running.</summary>
    public bool IsOpening { get; private set; }

    /// <summary>True from the first close request until the host is disposed.</summary>
    public bool IsClosing { get; private set; }

    /// <summary>The remembered library, or null on a first run.</summary>
    public string? LastLibraryPath => _ui.AppSettings.Load().LastLibraryPath;

    /// <summary>
    /// Start-up: opens the last library when one is remembered, and shows the start page when there is none. A failed
    /// auto-open shows the start page with its sentence; the remembered path is cleared only for a folder that is not a library.
    /// </summary>
    public Task StartAsync()
    {
        var last = LastLibraryPath;
        if (last is null)
        {
            CurrentPage = Start;
            return Task.CompletedTask;
        }

        return OpenLibraryAsync(new HostOpenRequest(last, Create: false));
    }

    /// <summary>Demo mode (<c>--demo-items N</c>): the library page with N placeholder tiles and no library.</summary>
    public void StartDemo(int itemCount) => Show(new LibraryPageViewModel(null, _ui, itemCount));

    /// <summary>
    /// Opens <paramref name="request"/>: the opening page shows each stage, then the library page takes over. A failure puts
    /// the start page back with its sentence.
    /// </summary>
    public async Task OpenAsync(HostOpenRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (IsOpening || IsClosing) return;
        IsOpening = true;
        var opening = new OpeningPageViewModel();
        CurrentPage = opening;
        var progress = new StageReporter(opening, _ui.Dispatcher);
        try
        {
            var host = await _hosts.OpenAsync(request, progress, _cancel.Token);
            Host = host;
            var page = new LibraryPageViewModel(host, _ui)
            {
                Root = request.Root,
                Platform = _ui.Platform,
                FirstPaint = () => host.Maintenance.Start(),
            };
            Show(page);
            page.AddStartupNotices();
            _ui.AppSettings.Save(_ui.AppSettings.Load() with { LastLibraryPath = request.Root });
        }
        catch (LibraryOpenException e)
        {
            Fail(e.Failure, e.Detail);
        }
        catch (Exception e)
        {
            // Anything else the platform threw (an IOException, an UnauthorizedAccessException, …): the opening page would
            // otherwise stay up for good, so the start page comes back with the message as the detail.
            Fail(OpenFailure.Unreadable, e.Message);
        }
        finally
        {
            IsOpening = false;
        }
    }

    /// <summary>Opens a library; the name the start page and the "Library" menu use.</summary>
    public Task OpenLibraryAsync(HostOpenRequest request) => OpenAsync(request);

    /// <summary>Shows <paramref name="page"/> and gives it the shell, so its banner actions can work.</summary>
    private void Show(LibraryPageViewModel page)
    {
        page.Shell = this;
        Library = page;
        CurrentPage = page;
    }

    private void AddBanner(HostNotice notice)
    {
        if (Library is { } page) page.AddNotice(notice);
    }

    /// <summary>Puts the start page back after a failed open, with its sentence and nothing of the old library left.</summary>
    private void Fail(OpenFailure failure, string? detail)
    {
        Host = null;
        Library = null;
        Start.Fail(failure, detail);
        CurrentPage = Start;
    }

    /// <summary>"Close library": disposes the host and shows the start page.</summary>
    public async Task CloseLibraryAsync()
    {
        if (IsOpening || IsClosing) return;
        var host = Host;
        var page = Library;
        page?.SetClosing(true);
        page?.Detach();
        IsClosing = true;
        Host = null;
        Library = null;
        try
        {
            if (host is not null) await host.DisposeAsync();
        }
        finally
        {
            IsClosing = false;
        }

        CurrentPage = Start;
    }

    /// <summary>
    /// "Open another library…": closes the current library first, then asks for a folder and opens it. A cancelled picker
    /// leaves the user on the start page.
    /// </summary>
    [RelayCommand]
    private Task OpenAnotherAsync() => OpenAnotherLibraryAsync();

    public async Task OpenAnotherLibraryAsync()
    {
        await CloseLibraryAsync();
        var folder = await _ui.Dialogs.PickFolderAsync(Strings.StartPickLibraryFolder);
        if (folder is null) return;   // cancelled: CloseLibraryAsync already put the start page up
        await OpenAsync(new HostOpenRequest(folder, Create: false));
    }

    /// <summary>The "Library" menu's "Close library" entry.</summary>
    [RelayCommand]
    private Task CloseAsync() => CloseLibraryAsync();

    /// <summary>Settings open in their own window (Task 20); until then the menu entry is disabled.</summary>
    public bool SettingsEnabled => false;

    /// <summary>
    /// The window's close request. With a library open the window cancels the close, disposes the host here (the status bar
    /// says "Closing…") and closes again; a second request while disposing is ignored. True means "close now".
    /// </summary>
    public async Task<bool> RequestCloseAsync()
    {
        if (IsClosing) return false;
        if (Host is null) return true;
        IsClosing = true;
        var host = Host;
        Library?.SetClosing(true);
        Library?.Detach();
        Host = null;
        Library = null;
        try
        {
            await host.DisposeAsync();
            return true;
        }
        finally
        {
            IsClosing = false;
        }
    }

    /// <summary>Posts each stage the host reports to <paramref name="opening"/> on the UI thread.</summary>
    private sealed class StageReporter(OpeningPageViewModel opening, IUiDispatcher dispatcher) : IProgress<OpenStage>
    {
        public void Report(OpenStage value) => dispatcher.Post(() => opening.Stage = value);
    }
}