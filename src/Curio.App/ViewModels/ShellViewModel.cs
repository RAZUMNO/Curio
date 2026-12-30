using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Data.Sqlite;
using Curio.App.Resources;
using Curio.App.Services;
using Curio.Core.Files;
using Curio.Data.Library;
using Curio.Data.Maintenance;
using Curio.Online.Updates;

namespace Curio.App.ViewModels;

/// <summary>
/// The shell of the window: which page shows (start, opening, library), the banners of the open library and the toasts.
/// It opens and closes the <see cref="LibraryHost"/> and remembers the last library in the app settings.
/// </summary>
public sealed partial class ShellViewModel : ObservableObject, IDisposable
{
    private readonly UiContext _ui;
    private readonly PlatformServices _platform;
    private readonly int? _demoItemCount;
    private readonly HashSet<string> _seenNotices = [];
    private readonly Dictionary<BannerViewModel, HostNotice> _bannerNotices = [];
    private readonly HostNoticeActions _noticeActions;
    private LibraryHost? _host;
    private Action<HostNotice>? _noticeHandler;
    private CancellationTokenSource? _openCts;
    private Task? _openTask;
    private Task? _disposing;
    private Task? _restoring;
    private readonly Dictionary<string, string> _restored = new(StringComparer.OrdinalIgnoreCase);   // library folder -> backup put there
    private Task _move = Task.CompletedTask;          // the one operation on the files folder at a time: move, retry, abandon, recheck, relocate
    private RelocateViewModel? _relocate;             // while its window is open
    private CancellationTokenSource? _moveCancel;
    private LibraryToasts? _toasts;                   // the open library's
    private bool _picking;                            // the backups are being listed or their window is open
    private bool _opening;
    private bool _closing;
    private readonly UpdateService? _updates;
    private HostOpenRequest? _openRequest;   // what the running open is for
    private string? _restoringRoot;          // the library a running restore puts a backup into
    private bool _restartWanted;       // "Restart now": the next close installs and starts Curio again
    private bool _noInstall;           // Windows shuts down: the running close starts no update program
    private UpdateOnClose? _updateOnClose;   // set once the running close has only the update program left

    /// <param name="demoItemCount">Null opens the last library; a count shows the demo library page with that many tiles.</param>
    public ShellViewModel(IUiDispatcher dispatcher, IDialogService dialogs, AppSettingsStore settings, PlatformServices platform,
        IToastService? toasts = null, int? demoItemCount = null, IClipboardFiles? clipboard = null,
        IClipboardText? clipboardText = null, IPlaybackClock? playback = null, UpdateService? updates = null,
        IWebPages? pages = null)
    {
        ArgumentNullException.ThrowIfNull(dispatcher);
        ArgumentNullException.ThrowIfNull(dialogs);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(platform);
        ToastHost = new ToastHostViewModel(toasts as ToastService ?? new ToastService(dispatcher));
        _ui = new UiContext(dispatcher, dialogs, toasts ?? ToastHost, settings) 
        {
            Clipboard = clipboard ?? NoClipboardFiles.Instance,
            ClipboardText = clipboardText ?? NoClipboardText.Instance,
            Playback = playback ?? StoppedPlaybackClock.Instance,
            Pages = pages ?? NoWebPages.Instance,
        };
        _platform = platform;
        _updates = updates;
        if (updates is not null)
        {
            _ui = _ui with
            {
                Updates = new UpdatesViewModel(updates, platform.Clock, _ui.Toasts, RestartToUpdateAsync, _ui.Pages),
            };
        }

        _demoItemCount = demoItemCount;
        _noticeActions = new HostNoticeActions(RestoreBackupAsync, RetryMoveAsync, AbandonMoveAsync, ResumeJobsAsync,
            RecheckFilesRootAsync, LocateFilesRootAsync, UseFilesRootAnywayAsync);
        CurrentPage = demoItemCount is { } count ? NewLibraryPage(null, count) : NewStartPage();
    }

    /// <summary>The banners of the open library, shown by the library page.</summary>
    public ObservableCollection<BannerViewModel> Banners { get; } = [];

    /// <summary>The message on screen: beside the title on the library page, at the top on the others.</summary>
    public ToastHostViewModel ToastHost { get; }

    /// <summary>The page in the window: <see cref="StartPageViewModel"/>, <see cref="OpeningPageViewModel"/> or <see cref="LibraryPageViewModel"/>.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OutsideLibrary), nameof(IsStart))]
    public partial object? CurrentPage { get; private set; }

    /// <summary>The start or the opening page shows: the window itself then has the header and the message.</summary>
    public bool OutsideLibrary => CurrentPage is not LibraryPageViewModel;

    public bool IsStart => CurrentPage is StartPageViewModel;

    public bool HasLibrary => _host is not null;

    internal UpdatesViewModel? Updates => _ui.Updates;

    /// <summary>
    /// True when closing the window must wait for the library to be let go: a library is open, one is opening, or a close
    /// or a backup restore is running.
    /// </summary>
    public bool NeedsCloseConfirmation =>
        _host is not null || _opening || _closing || _disposing is not null || _restoring is not null;

    /// <summary>
    /// True when closing the window may have an update to start, so the window waits also with no library open. The rest
    /// is asked by the close itself, off the UI thread.
    /// </summary>
    public bool HasUpdateToStart => _updates is { } updates && (_restartWanted || updates.MayInstallOnClose);

    /// <summary>The shell asks the window to close itself the ordinary way.</summary>
    public event Action? CloseWanted;

    /// <summary>Test seam: replaces <see cref="LibraryHost.OpenAsync(HostOpenRequest, PlatformServices, IProgress{OpenStage}, CancellationToken)"/>.</summary>
    internal Func<HostOpenRequest, IProgress<OpenStage>, CancellationToken, Task<LibraryHost>>? OpenForTests { get; set; }

    /// <summary>Test seam: how the library page waits.</summary>
    internal Func<TimeSpan, CancellationToken, Task>? DelayForTests { get; set; }

    /// <summary>Test seam: replaces <see cref="LibraryHost.RestoreNewestBackupAsync"/>.</summary>
    internal Func<string, PlatformServices, string?, Task<string>>? RestoreForTests { get; set; }

    /// <summary>Opens the library remembered in the app settings, when there is one. Called once after the window shows.</summary>
    public Task StartAsync()
    {
        if (_demoItemCount is not null) return Task.CompletedTask;
        var last = _ui.AppSettings.Load().LastLibraryPath;
        return string.IsNullOrEmpty(last) ? Task.CompletedTask : OpenLibraryAsync(new HostOpenRequest(last, Create: false));
    }

    /// <summary>
    /// Opens <paramref name="request"/>: closes the library that is open first, shows the opening page for the stages,
    /// then the library page; a failure shows the start page with the sentence for the failure.
    /// </summary>
    public Task OpenLibraryAsync(HostOpenRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (Busy) return Task.CompletedTask;
        _opening = true;
        _openRequest = request;
        var task = OpenCoreAsync(request);
        if (!task.IsCompleted) _openTask = task;
        return task;
    }

    /// <summary>"Close library": lets the library go (the title row shows "Closing…") and shows the start page.</summary>
    public async Task CloseLibraryAsync()
    {
        if (Busy) return;
        await CloseHostAsync();
        if (CurrentPage is LibraryPageViewModel) CurrentPage = NewStartPage();
    }

    /// <summary>
    /// "Restart now": closes the window the ordinary way, installs what is ready and starts Curio again. With a second
    /// Curio open nothing is closed. Returns why nothing was asked of the window, for who was clicked to say it; null
    /// when the close was asked for, or one runs already.
    /// </summary>
    public async Task<string?> RestartToUpdateAsync()
    {
        if (_updates is not { } updates || _closing) return null;
        var other = await Task.Run(updates.OtherCopyRuns);
        if (_closing) return null;
        if (other) return Strings.UpdateOtherCopy;

        // Asked before anything is closed: another window may have deleted the download.
        var problem = await updates.CheckReadyAsync();
        if (_closing) return null;
        // Damaged: nothing is left to install.
        if (problem == UpdateProblem.Damaged) return Strings.UpdateGone;
        if (problem is not null) return UpdatesViewModel.ProblemText(problem.Value, updates.Ready?.Version);

        _restartWanted = true;
        CloseWanted?.Invoke();
        // A close that something stopped before it got here (a dialog of the window) must not leave it set.
        _restartWanted = false;
        return null;
    }

    /// <summary>
    /// Windows shuts down: a close that runs starts no update program. True when that was all it still had to do, so the
    /// window may go at once.
    /// </summary>
    internal bool GiveUpInstall()
    {
        _noInstall = true;
        var onlyThatLeft = _updateOnClose is not null;
        _updateOnClose?.GiveUp();
        return onlyThatLeft;
    }

    /// <summary>
    /// The window is closing: returns false when the shell is already closing. A second close request is then ignored,
    /// but gives up an update that is being started, so that the first one closes the window. Else it waits for an open, a
    /// dispose or a restore in progress, lets the library go, starts the update program when there is one to start and
    /// returns true when the window may close. False too when unsaved settings are kept, or when a restart could not be
    /// had: the library is then opened again.
    /// </summary>
    /// <param name="install">False when Windows shuts down: nothing is installed.</param>
    public async Task<bool> RequestCloseAsync(bool install = true)
    {
        if (_closing)
        {
            _updateOnClose?.GiveUp();
            return false;
        }

        if (!NeedsCloseConfirmation && !(install && HasUpdateToStart)) return true;
        var restart = install && _restartWanted;
        _restartWanted = false;   // forgotten, however this close ends
        _noInstall = !install;
        _closing = true;
        HostOpenRequest? reopen;
        string? failure = null;
        try
        {
            // Unsaved settings: the same question as closing their window.
            if (CurrentPage is LibraryPageViewModel { Settings: { } settings } && !await settings.CanCloseAsync()) return false;
            var (opening, restoring) = (_openRequest, _restoringRoot);
            ShowClosing();
            CancelOpen();
            await WaitForAsync(_openTask);
            while (true)
            {
                var waiting = _disposing ?? _restoring;
                if (waiting is null) break;
                await WaitForAsync(waiting);
            }

            // What a restart that cannot start brings back. A library whose creation this close stopped is not created
            // after all: the start page.
            var root = _host?.Session.Layout.LibraryRoot ?? restoring;
            reopen = root is not null ? new HostOpenRequest(root, Create: false)
                : opening is { Create: false } ? opening
                : null;
            await CloseHostAsync();
            if (!_noInstall && _updates is { } updates && (restart || updates.MayInstallOnClose))
            {
                failure = await InstallUpdateAsync(updates, restart);
            }

            if (failure is null) return true;
        }
        finally
        {
            _closing = false;
            _updateOnClose = null;
        }

        // The window stays, with what it had.
        if (reopen is not null) await OpenLibraryAsync(reopen);
        else CurrentPage = NewStartPage();
        Toast(failure);
        return false;
    }

    // The library is let go: what is left is to start the update program. Returns why a restart could not be had and the
    // window stays. After an ordinary close there is nobody to tell; the next start says that the version was not
    // installed.
    private async Task<string?> InstallUpdateAsync(UpdateService updates, bool restart)
    {
        var last = _updateOnClose = new UpdateOnClose(updates);
        // The page of the library that is gone must take no more clicks.
        var closing = CurrentPage as OpeningPageViewModel ?? new OpeningPageViewModel(_ui.Dispatcher, CancelOpen);
        closing.ShowClosing();
        CurrentPage = closing;

        var version = updates.Ready?.Version;   // a failed install may forget it
        var problem = await last.RunAsync(restart);
        if (problem is null || !restart) return null;
        // In use by another copy that was opened meanwhile, or by the update program.
        return problem == UpdateProblem.InUse && await Task.Run(updates.OtherCopyRuns)
            ? Strings.UpdateOtherCopy
            : UpdatesViewModel.ProblemText(problem.Value, version);
    }

    /// <summary>Adds the banner for <paramref name="notice"/> (on the UI thread); equal notices are shown once.</summary>
    public void AddBanner(HostNotice notice)
    {
        ArgumentNullException.ThrowIfNull(notice);
        if (notice is PauseNotice pause)
        {
            ApplyPause(pause);
            return;
        }

        if (notice is TagRulesNotice && _host?.Tags.RulesBroken == false) return;   // a rule was removed meanwhile
        if (HostNoticeText.Text(notice) is not { } text) return;
        if (!_seenNotices.Add(HostNoticeText.Key(notice))) return;
        ShowBanner(notice, text);
    }

    // A pause comes and goes, so it is not one of the notices shown once. A notice that no longer matches the scheduler
    // (the startup list can be shown after a later resume) is dropped; one for a new reason replaces the banner.
    private void ApplyPause(PauseNotice notice)
    {
        if (_host is { } host && host.Scheduler.IsPaused(notice.JobType) == (notice.Reason is null)) return;
        var text = HostNoticeText.Text(notice);
        var current = _bannerNotices.FirstOrDefault(p => p.Value is PauseNotice shown && shown.JobType == notice.JobType).Key;
        if (current is not null)
        {
            if (current.Text == text) return;
            RemoveBanner(current);
        }

        if (text is not null) ShowBanner(notice, text);
    }

    private void ShowBanner(HostNotice notice, string text)
    {
        var banner = new BannerViewModel(text, HostNoticeText.Actions(notice, _noticeActions), HostNoticeText.Dismissable(notice),
            HostNoticeText.Tone(notice), RemoveBanner);
        _bannerNotices[banner] = notice;
        Banners.Add(banner);
    }

    public void Dispose()
    {
        ToastHost.Dispose();
        _ui.Updates?.Dispose();
        if (_host is not null && _noticeHandler is not null) _host.Notice -= _noticeHandler;
        _noticeHandler = null;
        _host = null;
    }

    // True while an open, a close of the window, a dispose or a restore runs: nothing else may start meanwhile.
    private bool Busy => _opening || _closing || _disposing is not null || _restoring is not null;

    // ---- opening

    private async Task OpenCoreAsync(HostOpenRequest request)
    {
        try
        {
            if (_host is not null) await CloseHostAsync();
            if (_closing)
            {
                // The window was closed while the library before this one was let go: the page says so, and no other is opened.
                var last = new OpeningPageViewModel(_ui.Dispatcher, CancelOpen);
                last.ShowClosing();
                CurrentPage = last;
                return;
            }

            var cts = new CancellationTokenSource();
            _openCts = cts;
            var opening = new OpeningPageViewModel(_ui.Dispatcher, CancelOpen);
            CurrentPage = opening;
            try
            {
                // Nothing of a library is touched while the update program may still stop this process.
                if (_updates is { } updates && await Task.Run(updates.UpdateRuns, cts.Token))
                {
                    opening.ShowUpdating();
                    await updates.WaitForUpdateAsync(cts.Token);
                }

                var open = OpenForTests ?? ((r, progress, ct) => LibraryHost.OpenAsync(r, _platform, progress, ct));
                var host = await open(request, new StageProgress(opening), cts.Token);
                _host = host;
                _restored.Remove(request.Root);
                // A notice posted just before the library closed must not land on the next library: add it only while this
                // host is still the open one.
                var handler = new Action<HostNotice>(notice => _ui.Dispatcher.Post(() =>
                {
                    if (ReferenceEquals(_host, host)) AddBanner(notice);
                }));
                _noticeHandler = handler;
                host.Notice += handler;
                host.Tags.Changed += change =>
                {
                    if (change.Rules && !host.Tags.RulesBroken)
                    {
                        _ui.Dispatcher.Post(() =>
                        {
                            if (ReferenceEquals(_host, host)) ForgetBanners(n => n is TagRulesNotice);
                        });
                    }
                };
                CurrentPage = NewLibraryPage(host);
                host.RebuildFailed += () => _ui.Dispatcher.Post(() =>
                {
                    if (ReferenceEquals(_host, host)) _toasts?.Show(new ToastMessage(Strings.ToastRebuildFailed, []));
                });
                Remember(request.Root);
                _ui.Dispatcher.Post(() =>
                {
                    if (!ReferenceEquals(_host, host)) return;
                    foreach (var notice in host.StartupNotices) AddBanner(notice);
                });
            }
            catch (OperationCanceledException)
            {
                CurrentPage = NewStartPage();
            }
            catch (LibraryOpenException e)
            {
                ShowFailure(request, e);
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                // Every other failure (an unsupported file store, a bug) shows the start page too: the opening page must not stay.
                ShowFailure(request, new LibraryOpenException(OpenFailure.Unreadable, e.Message, e));
            }
            finally
            {
                if (ReferenceEquals(_openCts, cts)) _openCts = null;
                cts.Dispose();
            }
        }
        finally
        {
            _opening = false;
            _openRequest = null;
            _openTask = null;
        }
    }

    // Before a backup is written: false when the wait for the update program was given up. A window that is closing
    // does not wait at all, and so restores nothing while that program runs.
    private async Task<bool> UpdateProgramEndedAsync(OpeningPageViewModel page)
    {
        if (_updates is not { } updates || !await Task.Run(updates.UpdateRuns)) return true;
        if (_closing) return false;

        using var cts = new CancellationTokenSource();
        _openCts = cts;
        page.ShowUpdating();
        try
        {
            await updates.WaitForUpdateAsync(cts.Token);
            return true;
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            return false;
        }
        finally
        {
            if (ReferenceEquals(_openCts, cts)) _openCts = null;
        }
    }

    private void CancelOpen()
    {
        try
        {
            _openCts?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // the open finished already
        }
    }

    private void ShowFailure(HostOpenRequest request, LibraryOpenException e)
    {
        var start = NewStartPage();
        start.ShowFailure(e.Failure, e.Detail, opening: !request.Create);
        if (e.DatabaseDamaged) start.OfferRestore(() => RestoreClosedAsync(request.Root), _restored.ContainsKey(request.Root));
        // Going back to an older Curio: only a backup from before the update opens here.
        else if (e.Failure == OpenFailure.TooNew)
        {
            start.OfferRestore(() => ChooseBackupAsync(request.Root, host: null, preferBeforeUpdate: true), older: false);
        }

        CurrentPage = start;
        if (e.Failure == OpenFailure.NotALibrary) ForgetIfRemembered(request.Root);
    }

    private Task OpenAnotherLibraryAsync() => PickAndOpenAsync();

    private async Task PickAndOpenAsync()
    {
        if (Busy) return;
        if (await _ui.Dialogs.PickFolderAsync(Strings.StartOpenTitle) is { } folder)
        {
            await OpenLibraryAsync(new HostOpenRequest(folder, Create: false));
        }
    }

    // ---- closing

    private void ShowClosing()
    {
        if (CurrentPage is LibraryPageViewModel page) page.ActivityText = Strings.StatusClosing;
        else if (CurrentPage is OpeningPageViewModel opening) opening.ShowClosing();
    }

    private Task CloseHostAsync()
    {
        // Before anything is torn down: an open import dialog is cancelled, no new import starts, and the Jobs panel stops
        // listening to the scheduler and touching the screen.
        var page = CurrentPage as LibraryPageViewModel;
        if (page is not null) page.ActivityText = Strings.StatusClosing;
        // Nothing of this library stays on screen or comes later: not its toasts, and a running move is cancelled.
        _toasts?.Close();
        _toasts = null;
        _moveCancel?.Cancel();
        _relocate?.RequestClose();
        // A running search is cancelled and awaited too: it reads the database the host is about to close.
        var imports = Task.WhenAll(page?.Import?.CloseAsync() ?? Task.CompletedTask, page?.Jobs?.CloseAsync() ?? Task.CompletedTask,
            page?.CloseSearchAsync() ?? Task.CompletedTask, page?.Inspector?.CloseAsync() ?? Task.CompletedTask,
            page?.Preview?.CloseAsync() ?? Task.CompletedTask,
            page?.Review?.CloseAsync() ?? Task.CompletedTask, page?.CheckPanel?.CloseAsync() ?? Task.CompletedTask,
            page?.Settings?.CloseAsync() ?? Task.CompletedTask, page?.CloseThumbnailAsync() ?? Task.CompletedTask,
            page?.Undo.CloseAsync() ?? Task.CompletedTask, page?.Edits?.CloseAsync() ?? Task.CompletedTask,
            page?.Tags?.CloseAsync() ?? Task.CompletedTask, page?.TagsPage?.CloseAsync() ?? Task.CompletedTask,
            page?.CloseFoldersAsync() ?? Task.CompletedTask, page?.CloseExportAsync() ?? Task.CompletedTask,
            page?.CloseCountsAsync() ?? Task.CompletedTask, _move);
        var host = _host;
        _host = null;
        if (host is not null && _noticeHandler is not null) host.Notice -= _noticeHandler;
        _noticeHandler = null;
        _seenNotices.Clear();
        _bannerNotices.Clear();
        Banners.Clear();
        return host is null ? Task.CompletedTask : DisposeHostAsync(host, imports);
    }

    private async Task DisposeHostAsync(LibraryHost host, Task imports)
    {
        var disposing = DisposeCoreAsync(host, imports);
        _disposing = disposing;
        try
        {
            await disposing;
        }
        finally
        {
            if (ReferenceEquals(_disposing, disposing)) _disposing = null;
        }
    }

    private static async Task DisposeCoreAsync(LibraryHost host, Task imports)
    {
        await WaitForAsync(imports);   // a batch being enqueued goes in whole; a move lets go of the files
        try
        {
            await Task.Run(() => host.DisposeAsync().AsTask());   // its first steps may block: not on the UI thread
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Trace.TraceWarning($"Closing the library failed: {e.Message}");
        }
    }

    private static async Task WaitForAsync(Task? task)
    {
        if (task is null) return;
        try
        {
            await task;
        }
        catch (OperationCanceledException)
        {
            // cancelled by this close
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Trace.TraceWarning($"Waiting while closing failed: {e.Message}");
        }
    }

    private StartPageViewModel NewStartPage() => new(_ui.Dialogs, OpenLibraryAsync) { Updates = _ui.Updates };

    private LibraryPageViewModel NewLibraryPage(LibraryHost? host, int demoItemCount = 0)
    {
        _toasts = new LibraryToasts(_ui.Toasts);
        return new(host, _ui with { Toasts = _toasts, Delay = DelayForTests ?? _ui.Delay }, demoItemCount)
        {
            StartMove = StartMove,
            CloseLibraryRequested = CloseLibraryAsync,
            OpenAnotherRequested = OpenAnotherLibraryAsync,
            RestoreRequested = RestoreChosenAsync,
            Banners = Banners,
            Messages = ToastHost,
        };
    }

    // ---- settings

    private void Remember(string root)
    {
        try
        {
            var settings = _ui.AppSettings.Load();
            if (!string.Equals(settings.LastLibraryPath, root, StringComparison.OrdinalIgnoreCase))
            {
                _ui.AppSettings.Update(s => s with { LastLibraryPath = root });
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning($"The last library path could not be saved: {e.Message}");
        }
    }

    private void ForgetIfRemembered(string root)
    {
        try
        {
            var settings = _ui.AppSettings.Load();
            if (settings.LastLibraryPath is { } remembered && string.Equals(remembered, root, StringComparison.OrdinalIgnoreCase))
            {
                _ui.AppSettings.Update(s => s with { LastLibraryPath = null });
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning($"The last library path could not be forgotten: {e.Message}");
        }
    }

    // ---- banner actions

    private void Toast(string text) => _ui.Toasts.Show(new ToastMessage(text, []));

    private void RemoveBanner(BannerViewModel banner)
    {
        if (Banners.Remove(banner)) _bannerNotices.Remove(banner);
    }

    /// <summary>The toast for a finished move: it names the folder where old copies are left when the cleanup is pending.</summary>
    internal static string MoveResumedText(MoveResult result) =>
        result.Outcome == MoveOutcome.MovedCleanupPending
            ? string.Format(CultureInfo.CurrentCulture, Strings.ToastMoveCleanupPending, result.PendingCleanupRoot ?? "")
            : Strings.ToastMoveResumed;

    // The banner goes when the scheduler says the type runs again (its own notice), not here.
    private Task ResumeJobsAsync(string type)
    {
        _host?.Scheduler.Resume(type);
        return Task.CompletedTask;
    }

    private async Task RestoreBackupAsync()
    {
        if (Busy) return;
        if (_host is not { } host) return;
        var root = host.Session.Layout.LibraryRoot;
        if (!await _ui.Dialogs.ConfirmAsync(Strings.ConfirmRestoreTitle, Strings.ConfirmRestoreMessage, Strings.ConfirmRestoreButton,
                cancelByDefault: true, danger: true)) return;
        if (Busy || !ReferenceEquals(_host, host)) return;
        await TrackRestoreAsync(root, NewestBackup(root, olderThan: null), chosen: false);
    }

    private Func<Task<string>> NewestBackup(string root, string? olderThan) =>
        () => (RestoreForTests ?? LibraryHost.RestoreNewestBackupAsync)(root, _platform, olderThan);

    // "Restore a backup…" of the Library menu.
    private Task RestoreChosenAsync() =>
        _host is { } host ? ChooseBackupAsync(host.Session.Layout.LibraryRoot, host, preferBeforeUpdate: false) : Task.CompletedTask;

    // The list, the choice, then the same way as the banner's restore. host: the open library; null when it is on the
    // start page, because it does not open. preferBeforeUpdate: it is too new, so the backup from before the update opens.
    // chooseOne: the newest was not taken by itself, because it could not be told which backup that is.
    private async Task ChooseBackupAsync(string root, LibraryHost? host, bool preferBeforeUpdate, bool chooseOne = false)
    {
        if (Busy || _picking) return;
        _picking = true;
        try
        {
            var page = CurrentPage;
            bool Gone() => !ReferenceEquals(_host, host) || (host is null && !ReferenceEquals(CurrentPage, page));
            IReadOnlyList<BackupFile> backups;
            string? away;
            try
            {
                // An open library knows its backup folder; a closed one is asked.
                var layout = host?.Session.Layout;
                (backups, away) = await Task.Run(() => (
                    layout is null ? LibraryRestore.List(root, _platform.Files) : BackupService.List(_platform.Files, layout),
                    LibraryRestore.BackupFolderAway(root, _platform.Files)));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or SqliteException)
            {
                if (Gone()) return;
                var failed = string.Format(CultureInfo.CurrentCulture, Strings.RestoreListFailed, e.Message);
                if (host is null) Toast(failed);
                else _toasts?.Show(new ToastMessage(failed, []));
                return;
            }

            if (Busy || Gone()) return;
            var chosen = await _ui.Dialogs.PickBackupAsync(
                new RestoreBackupViewModel(backups, preferBeforeUpdate: preferBeforeUpdate, away: away, chooseOne: chooseOne));
            if (chosen is null || Busy || Gone()) return;
            await TrackRestoreAsync(root, () => LibraryHost.RestoreBackupAsync(root, chosen.Path, _platform), chosen: true);
        }
        finally
        {
            _picking = false;
        }
    }

    // From the start page: the library is not open and does not open. A backup restored before that still does not is
    // passed over for the next older one.
    private async Task RestoreClosedAsync(string root)
    {
        if (Busy || CurrentPage is not StartPageViewModel page) return;
        var olderThan = _restored.GetValueOrDefault(root);
        if (!await _ui.Dialogs.ConfirmAsync(Strings.ConfirmRestoreTitle,
                olderThan is null ? Strings.ConfirmRestoreMessage : Strings.ConfirmRestoreOlderMessage, Strings.ConfirmRestoreButton,
                cancelByDefault: true, danger: true)) return;
        if (Busy || !ReferenceEquals(CurrentPage, page)) return;
        await TrackRestoreAsync(root, NewestBackup(root, olderThan), chosen: false);
    }

    private async Task TrackRestoreAsync(string root, Func<Task<string>> put, bool chosen)
    {
        _restoringRoot = root;
        var restore = RestoreCoreAsync(root, put, chosen);
        _restoring = restore;
        string? choose;
        try
        {
            choose = await restore;
        }
        finally
        {
            if (ReferenceEquals(_restoring, restore)) _restoring = null;
            _restoringRoot = null;
        }

        // The newest was not taken by itself: the user chooses.
        if (choose is not null)
        {
            await ChooseBackupAsync(root, _host, preferBeforeUpdate: false, chooseOne: choose == LibraryRestore.Choose);
        }
    }

    // put restores over the closed library and names the file it put there; chosen: the user picked that file.
    // When the user has to choose the backup, returns why; else null.
    private async Task<string?> RestoreCoreAsync(string root, Func<Task<string>> put, bool chosen)
    {
        await CloseHostAsync();
        var restoring = new OpeningPageViewModel(_ui.Dispatcher, CancelOpen);
        restoring.ShowRestoring();
        if (_closing) restoring.ShowClosing();
        CurrentPage = restoring;
        string? unfinished = null;
        string? choose = null;
        try
        {
            if (!await UpdateProgramEndedAsync(restoring))
            {
                CurrentPage = NewStartPage();
                return null;
            }

            restoring.ShowRestoring();
            var backup = await put();
            // What the user chose is not where the start page's "older backup" goes on from.
            if (!chosen) _restored[root] = backup;
            Toast(string.Format(CultureInfo.CurrentCulture, Strings.ToastBackupRestored, backup));
        }
        catch (RestoreUnfinishedException e)
        {
            // The open below finishes it or not: told after it.
            Trace.TraceWarning($"Restore of '{e.Backup}' is not finished: {e.Message}");
            unfinished = e.Backup;
            if (!chosen) _restored[root] = e.Backup;
        }
        catch (FileNotFoundException e) when (e.Message is LibraryRestore.FolderAway or LibraryRestore.Choose)
        {
            choose = e.Message;
        }
        catch (FileNotFoundException e) when (chosen && e.Message == LibraryRestore.NoBackup)
        {
            Toast(Strings.RestoreGone);
        }
        catch (InvalidDataException e) when (chosen && e.Message == LibraryRestore.NoUsableBackup)
        {
            Toast(Strings.RestoreRefusedUnusable);
        }
        catch (InvalidDataException e) when (e.Message == LibraryRestore.TooNew)
        {
            Toast(Strings.RestoreRefusedTooNew);
        }
        catch (InvalidDataException e) when (e.Message == LibraryRestore.TooOld)
        {
            Toast(Strings.RestoreRefusedTooOld);
        }
        catch (FileNotFoundException e) when (e.Message == LibraryRestore.NoBackup)
        {
            Toast(string.Format(CultureInfo.CurrentCulture, Strings.ToastBackupMissing, e.FileName ?? root));
        }
        catch (InvalidDataException e) when (e.Message == LibraryRestore.NoUsableBackup)
        {
            Toast(Strings.ToastBackupUnusable);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Toast(string.Format(CultureInfo.CurrentCulture, Strings.ToastRestoreFailed, e.Message));
        }

        _restoring = null;   // the restore is over: reopening is an ordinary open again
        await OpenLibraryAsync(new HostOpenRequest(root, Create: false));
        if (unfinished is null) return choose;
        var database = LibraryPaths.DefaultLayout(root).LibraryDb;
        Toast(await Task.Run(() => _platform.Files.Exists(database))
            ? string.Format(CultureInfo.CurrentCulture, Strings.ToastBackupRestored, unfinished)
            : Strings.ToastRestoreUnfinished);
        return null;
    }

    /// <summary>
    /// A move to a new files root, the same kind of operation as "Try again" and "Abandon": one at a time, cancelled and
    /// awaited when the library closes. Banners and the Check panel are up to date when the returned task ends. Null when
    /// another move runs (or the library is not the open one).
    /// </summary>
    internal Task<MoveResult>? StartMove(LibraryHost host, string target, IProgress<double> progress, CancellationToken ct)
    {
        if (Busy || !ReferenceEquals(_host, host) || !_move.IsCompleted) return null;
        var cancel = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var token = cancel.Token;
        var work = Task.Run(() => host.Move.RunAsync(target, progress, token), CancellationToken.None);
        _moveCancel = cancel;
        var move = FinishMoveAsync(host, target, work, cancel);
        _move = move;
        return move;
    }

    private async Task<MoveResult> FinishMoveAsync(LibraryHost host, string target, Task<MoveResult> work, CancellationTokenSource cancel)
    {
        string? error = null;
        try
        {
            return await work;
        }
        catch (OperationCanceledException)
        {
            error = Strings.MoveCancelledReason;
            throw;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            error = e.Message;
            throw;
        }
        finally
        {
            if (ReferenceEquals(_moveCancel, cancel)) _moveCancel = null;
            cancel.Dispose();
            await ShowMoveStateAsync(host, target, error);
        }
    }

    // What a move changed on screen: the pending-move banner, the sync notice of the files folder and the findings.
    private async Task ShowMoveStateAsync(LibraryHost host, string target, string? error)
    {
        if (!ReferenceEquals(_host, host)) return;
        try
        {
            var (pending, moved, hit) = await Task.Run(() =>
            {
                var root = host.Session.Layout.FilesRoot;
                var switched = LibraryPaths.Normalize(target) is { } asked && LibraryPaths.SamePath(asked, root);
                return (host.Move.PendingTarget, switched, switched ? host.SyncDetector.Detect(root) : null);
            });
            if (!ReferenceEquals(_host, host)) return;
            if (pending is null)
            {
                ForgetBanners(n => n is MovePendingNotice);
            }
            else if (error is not null && LibraryPaths.Normalize(target) is { } asked && LibraryPaths.SamePath(asked, pending))
            {
                ForgetBanners(n => n is MovePendingNotice);
                AddBanner(new MovePendingNotice(pending, error));
            }

            if (moved)
            {
                ForgetBanners(n => n is SyncFolderNotice { Target: SyncTarget.FilesRoot });
                if (hit is not null) AddBanner(new SyncFolderNotice(hit, SyncTarget.FilesRoot));
            }

            if (CurrentPage is LibraryPageViewModel { CheckPanel: { } check }) _ = check.RefreshAsync();
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Trace.TraceWarning($"The screen could not be brought up to date after a move: {e.Message}");
        }
    }

    // Removes matching banners and forgets them, so that an equal notice can be shown again.
    private void ForgetBanners(Func<HostNotice, bool> which)
    {
        foreach (var (banner, notice) in _bannerNotices.Where(p => which(p.Value)).ToList())
        {
            _seenNotices.Remove(HostNoticeText.Key(notice));
            RemoveBanner(banner);
        }
    }

    private Task RetryMoveAsync()
    {
        if (Busy || _host is not { } host) return Task.CompletedTask;
        return RunMoveAsync(host, async ct => (MoveResumedText(await host.Move.ResumePendingAsync(NoProgress.Instance, ct)), true),
            Strings.ToastMoveStillPending);
    }

    private async Task AbandonMoveAsync()
    {
        if (Busy) return;
        if (_host is not { } host) return;
        if (!await _ui.Dialogs.ConfirmAsync(Strings.ConfirmAbandonMoveTitle, Strings.ConfirmAbandonMoveMessage, Strings.ConfirmAbandonMoveButton,
                cancelByDefault: true, danger: true)) return;
        if (Busy || !ReferenceEquals(_host, host)) return;
        await RunMoveAsync(host, async ct =>
        {
            var result = await host.Move.AbandonPendingAsync(ct);
            // Nothing was given up: the move and its banner stay.
            if (result.TargetNotOurs) return (MoveErrorText.For(MoveFilesRoot.TargetNotOurs), false);
            if (result.Target is not { } target || (!result.TargetUnreachable && result.KeptCount == 0)) return (Strings.ToastMoveAbandoned, true);
            // An unreachable target keeps the move pending, and its banner.
            return (HostNoticeText.Abandoned(target, result.TargetUnreachable, result.KeptCount), !result.TargetUnreachable);
        }, Strings.ToastMoveAbandonFailed);
    }

    // Says why an action did nothing: one operation on the files folder runs at a time.
    private bool FilesFolderBusy()
    {
        if (_move.IsCompleted) return false;
        _toasts?.Show(new ToastMessage(Strings.RelocateBusy, []));
        return true;
    }

    // One move operation at a time, on a worker (it lists and hashes files), with a token that CloseHostAsync cancels before
    // it waits for the task. The worker never needs the UI thread, so that wait cannot deadlock. The work says what to tell
    // and whether the pending move is over.
    private async Task RunMoveAsync(LibraryHost host, Func<CancellationToken, Task<(string Text, bool Over)>> work, string failed)
    {
        if (FilesFolderBusy()) return;
        using var cancel = new CancellationTokenSource();
        var token = cancel.Token;
        var move = Task.Run(() => work(token), CancellationToken.None);
        _move = move;
        _moveCancel = cancel;
        string text;
        var over = false;
        try
        {
            (text, over) = await move;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Trace.TraceWarning($"The files folder move did not finish: {e.Message}");
            text = string.Format(CultureInfo.CurrentCulture, failed, MoveErrorText.For(e.Message));
        }
        finally
        {
            if (ReferenceEquals(_moveCancel, cancel)) _moveCancel = null;
        }

        if (!ReferenceEquals(_host, host)) return;   // the library was closed meanwhile: nothing of it is told any more
        if (over) ForgetBanners(n => n is MovePendingNotice);
        if (CurrentPage is LibraryPageViewModel { CheckPanel: { } check }) _ = check.RefreshAsync();
        _toasts?.Show(new ToastMessage(text, []));
    }

    // ---- the files folder is not there

    private Task RecheckFilesRootAsync()
    {
        if (Busy || _host is not { } host || FilesFolderBusy()) return Task.CompletedTask;
        return BringBackAsync(host, host.RecheckFilesRootAsync, Strings.ToastFilesBack,
            () => string.Format(CultureInfo.CurrentCulture, Strings.ToastFilesStillUnavailable, host.Session.Layout.FilesRoot));
    }

    // "Use this folder anyway": only for the folder the library records, and only after saying what is not in it.
    private async Task UseFilesRootAnywayAsync()
    {
        if (Busy || _host is not { } host || FilesFolderBusy()) return;
        var folder = host.Session.Layout.FilesRoot;
        using var cancel = new CancellationTokenSource();
        var count = host.CountMissingFilesAsync(cancel.Token);
        _move = count;
        _moveCancel = cancel;
        (int Missing, int Total)? counted;
        try
        {
            counted = await count;
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Trace.TraceWarning($"The files folder could not be looked through: {e}");
            _toasts?.Show(new ToastMessage(string.Format(CultureInfo.CurrentCulture, Strings.ToastActionFailed, e.Message), []));
            return;
        }
        finally
        {
            if (ReferenceEquals(_moveCancel, cancel)) _moveCancel = null;
        }

        if (!ReferenceEquals(_host, host)) return;
        var unreachable = string.Format(CultureInfo.CurrentCulture, Strings.ToastFilesAnywayUnreachable, folder);
        if (counted is not { } files)
        {
            _toasts?.Show(new ToastMessage(unreachable, []));
            return;
        }

        var message = files.Missing switch
        {
            0 => string.Format(CultureInfo.CurrentCulture, Strings.ConfirmUseAnywayMessageNone, folder),
            1 => string.Format(CultureInfo.CurrentCulture, Strings.ConfirmUseAnywayMessageOne, files.Total, folder),
            _ => string.Format(CultureInfo.CurrentCulture, Strings.ConfirmUseAnywayMessage, files.Missing, files.Total, folder),
        };
        if (!await _ui.Dialogs.ConfirmAsync(Strings.ConfirmUseAnywayTitle, message, Strings.ConfirmUseAnywayButton)) return;
        if (Busy || !ReferenceEquals(_host, host) || FilesFolderBusy()) return;
        await BringBackAsync(host, host.UseFilesRootAnywayAsync, Strings.ToastFilesAnyway, () => unreachable);
    }

    private async Task BringBackAsync(LibraryHost host, Func<CancellationToken, Task<bool>> bringBack, string done, Func<string> notBack)
    {
        using var cancel = new CancellationTokenSource();
        var token = cancel.Token;
        var page = CurrentPage as LibraryPageViewModel;
        var check = Task.Run(async () =>
        {
            // A pending move runs to its end here, which can take long: the title row says so.
            if (host.Move.PendingTarget is not null) _ui.Dispatcher.Post(() =>
            {
                if (ReferenceEquals(_host, host)) page?.ShowFilesActivity(Strings.StatusFinishingMove);
            });
            return await bringBack(token);
        }, CancellationToken.None);
        _move = check;
        _moveCancel = cancel;
        var back = false;
        string? error = null;
        try
        {
            back = await check;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Trace.TraceWarning($"The files folder could not be checked: {e}");
            error = e.Message;
        }
        finally
        {
            if (ReferenceEquals(_moveCancel, cancel)) _moveCancel = null;
        }

        if (!ReferenceEquals(_host, host)) return;
        page?.ShowFilesActivity(null);
        if (back)
        {
            await ShowFilesStateAsync(host);
            _toasts?.Show(new ToastMessage(done, []));
        }
        else
        {
            var text = error is null ? notBack() : string.Format(CultureInfo.CurrentCulture, Strings.ToastActionFailed, error);
            _toasts?.Show(new ToastMessage(text, []));
        }
    }

    private async Task LocateFilesRootAsync()
    {
        if (Busy || _host is not { } host || _relocate is not null) return;
        if (await _ui.Dialogs.PickFolderAsync(Strings.RelocatePickTitle) is not { } target) return;
        if (Busy || !ReferenceEquals(_host, host) || _relocate is not null) return;
        if (await Task.Run(() => host.InProgramFolder(target)))
        {
            if (ReferenceEquals(_host, host)) _toasts?.Show(new ToastMessage(Strings.SettingsFolderInProgram, []));
            return;
        }

        if (Busy || !ReferenceEquals(_host, host) || _relocate is not null) return;
        var relocate = new RelocateViewModel(target,
            (root, verifyAll, progress, ct) => StartRelocate(host, root, verifyAll, progress, ct),
            () => host.Session.FilesRootAvailable, _ui.Dispatcher);
        _relocate = relocate;
        try
        {
            await _ui.Dialogs.ShowRelocateAsync(relocate);
        }
        finally
        {
            if (ReferenceEquals(_relocate, relocate)) _relocate = null;
        }
    }

    // A relocation, tracked like a move: one at a time, cancelled and awaited when the library closes.
    private Task<RelocateReport>? StartRelocate(LibraryHost host, string target, bool verifyAll, IProgress<double> progress, CancellationToken ct)
    {
        if (Busy || !ReferenceEquals(_host, host) || !_move.IsCompleted) return null;
        var cancel = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var token = cancel.Token;
        var work = Task.Run(() => host.RelocateFilesRootAsync(target, verifyAll, progress, token), CancellationToken.None);
        _moveCancel = cancel;
        var relocation = FinishRelocateAsync(host, work, cancel);
        _move = relocation;
        return relocation;
    }

    private async Task<RelocateReport> FinishRelocateAsync(LibraryHost host, Task<RelocateReport> work, CancellationTokenSource cancel)
    {
        try
        {
            var report = await work;
            if (report.Result == RelocateResult.Switched && ReferenceEquals(_host, host))
            {
                ForgetBanners(n => n is SyncFolderNotice { Target: SyncTarget.FilesRoot });
                await ShowFilesStateAsync(host);
            }

            return report;
        }
        finally
        {
            if (ReferenceEquals(_moveCancel, cancel)) _moveCancel = null;
            cancel.Dispose();
        }
    }

    // What the files coming back changes on screen. A files folder that is still not usable keeps its banner.
    private async Task ShowFilesStateAsync(LibraryHost host)
    {
        try
        {
            var (available, root, foreign, pending, hit) = await Task.Run(() =>
            {
                var files = host.Session.Layout.FilesRoot;
                var available = host.Session.FilesRootAvailable;
                return (available, files, !available && host.Session.FilesRootIsForeign, host.Move.PendingTarget ?? host.Move.PendingCleanupRoot,
                    host.SyncDetector.Detect(files));
            });
            if (!ReferenceEquals(_host, host)) return;
            ForgetBanners(n => n is FilesRootUnavailableNotice);
            if (!available)
            {
                AddBanner(new FilesRootUnavailableNotice(root, foreign));   // after a switch it names the new folder
                return;
            }

            if (pending is null) ForgetBanners(n => n is MovePendingNotice);
            if (hit is not null) AddBanner(new SyncFolderNotice(hit, SyncTarget.FilesRoot));
            if (CurrentPage is not LibraryPageViewModel page) return;
            if (page.Grid is { } grid)
            {
                grid.Tiles.Reload();   // the placeholders of files that can be read again
                grid.Player.Reload();
                page.Preview?.Reload();
                _ = grid.RefreshAsync();
            }

            page.Covers?.Reload();
            _ = page.CheckPanel?.RefreshAsync();
            _ = page.Review?.RefreshAsync();
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Trace.TraceWarning($"The screen could not be brought up to date after the files folder came back: {e.Message}");
        }
    }

    /// <summary>Reports the open stages to the opening page (from the worker thread that opens the library).</summary>
    private sealed class StageProgress(OpeningPageViewModel page) : IProgress<OpenStage>
    {
        public void Report(OpenStage value) => page.Report(value);
    }

}
