using System.Diagnostics;
using System.Globalization;
using Avalonia.Automation;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Curio.App.Resources;
using Curio.App.Services;
using Curio.Core.Time;
using Curio.Core.Updates;
using Curio.Online.Updates;

namespace Curio.App.ViewModels;

/// <summary>
/// The updates as the user sees them (MU spec §7.2): the state as text and buttons, for Settings and the start page, and
/// the message about a version that is ready, once per version and run. It reads only what <see cref="UpdateService"/>
/// holds in memory, all at one moment: a worker changes it between two notifications. UI thread.
/// </summary>
public sealed partial class UpdatesViewModel : ObservableObject, IDisposable
{
    private readonly UpdateService _service;
    private readonly IClock _clock;
    private readonly IToastService _toasts;
    private readonly Func<Task<string?>> _restart;
    private readonly IWebPages _pages;
    private readonly HashSet<Version> _told = [];
    private UpdateSnapshot _seen;   // what the view shows: taken anew for each round of notifications
    private (ToastMessage Message, Version Version)? _message;
    private ToastMessage? _gone;   // the message that says the download is gone
    private (string Text, int Looks)? _said;   // what a click did not get done: until the next click or a finished look
    private (string?, UpdatePhase, Version?) _announced;
    private bool _checked;       // "Check now" was pressed: what it fetches is news also with automatic updates off
    private bool _restarting;

    public UpdatesViewModel(UpdateService service, IClock clock, IToastService toasts, Func<Task<string?>> restart,
        IWebPages pages)
    {
        ArgumentNullException.ThrowIfNull(service);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(toasts);
        ArgumentNullException.ThrowIfNull(restart);
        ArgumentNullException.ThrowIfNull(pages);
        _service = service;
        _clock = clock;
        _toasts = toasts;
        _restart = restart;
        _pages = pages;
        _seen = service.Snapshot();
        CheckCommand = new AsyncRelayCommand(CheckAsync, () => CanCheck, AsyncRelayCommandOptions.AllowConcurrentExecutions);
        // Not disabled while it runs: the button would lose the keyboard's focus.
        RestartCommand = new AsyncRelayCommand(() => RestartAsync(fromMessage: false), () => CanRestart,
            AsyncRelayCommandOptions.AllowConcurrentExecutions);
        service.Changed += OnChanged;
        Tell();
    }

    public string VersionText => string.Format(CultureInfo.CurrentCulture, Strings.UpdateVersion, AppVersion.Text);

    public string StateText => Said ?? Text(_seen.State, _seen.LastLook, _clock.NowMs);

    /// <summary>
    /// Whether a screen reader is told of <see cref="StateText"/>: of another sentence, not of each percent of a
    /// download. It changes before the text does.
    /// </summary>
    public AutomationLiveSetting Announce { get; private set; } = AutomationLiveSetting.Polite;

    private string? Said => _said is { } said && said.Looks == _seen.FinishedLooks ? said.Text : null;

    public bool Automatic
    {
        get => _seen.Automatic;
        set
        {
            if (value == _service.Automatic) return;
            Saving = SwitchAsync(() => _service.SetAutomaticAsync(value));
            NotifyAll();   // it counts at once
        }
    }

    public bool Tests
    {
        get => _seen.Tests;
        set
        {
            // Against what is shown: the service may know the mark of a test version before the view does.
            if (value == _seen.Tests) return;
            Saving = SwitchAsync(() => _service.SetTestsAsync(value));
            NotifyAll();
        }
    }

    /// <summary>The note under the box, and its help text.</summary>
    public string TestsHint => _seen.TestsByVersion ? Strings.UpdateTestsHintRunning : Strings.UpdateTestsHint;

    /// <summary>The last switch being stored.</summary>
    internal Task Saving { get; private set; } = Task.CompletedTask;

    public bool IsInstalled => _seen.State.Phase != UpdatePhase.NotInstalled;

    /// <summary>Also while a look runs: a press joins it, and then hears how it ends.</summary>
    public bool CanCheck => IsInstalled;

    /// <summary>A version is ready: "Restart now" is offered.</summary>
    public bool ShowRestart => _seen.Ready is not null;

    /// <summary>The start page's one line keeps "Check for updates" for every state but a ready one.</summary>
    public bool ShowStartCheck => _seen.State.Phase != UpdatePhase.Ready;

    public bool CanRestart => ShowRestart;

    public IAsyncRelayCommand CheckCommand { get; }

    public IAsyncRelayCommand RestartCommand { get; }

    public void Dispose() => _service.Changed -= OnChanged;

    /// <summary>The line that says <paramref name="state"/>.</summary>
    /// <param name="lastLook">When a look last got an answer, in ms since 1970; <paramref name="now"/> likewise.</param>
    internal static string Text(UpdateState state, long? lastLook, long now) => state.Phase switch
    {
        UpdatePhase.NotInstalled => Strings.UpdateNotInstalled,
        UpdatePhase.Checking => Strings.UpdateChecking,
        UpdatePhase.Downloading => Format(Strings.UpdateDownloading, ReleaseVersion.Text(state.Version!), state.Percent),
        UpdatePhase.Ready => Format(Strings.UpdateReady, ReleaseVersion.Text(state.Version!)),
        UpdatePhase.Failed => ProblemText(state.Problem ?? UpdateProblem.Unreadable, state.Version),
        _ when state.Version is { } newer => Format(Strings.UpdateNewer, ReleaseVersion.Text(newer)),
        _ => When(lastLook, now) is { } when ? Format(Strings.UpdateNone, when) : Strings.UpdateNever,
    };

    /// <summary>The sentence for a reason. <paramref name="version"/>: the one that was to be installed.</summary>
    internal static string ProblemText(UpdateProblem problem, Version? version) => problem switch
    {
        UpdateProblem.Offline => Strings.UpdateFailedOffline,
        UpdateProblem.Limit => Strings.UpdateFailedLimit,
        UpdateProblem.Server => Strings.UpdateFailedServer,
        UpdateProblem.Unreadable => Strings.UpdateFailedUnreadable,
        UpdateProblem.NotSigned => Strings.UpdateFailedNotSigned,
        UpdateProblem.Damaged => Strings.UpdateFailedDamaged,
        UpdateProblem.DiskFull => Strings.UpdateFailedDiskFull,
        UpdateProblem.Disk => Strings.UpdateFailedDisk,
        UpdateProblem.InUse => Strings.UpdateFailedInUse,
        _ => version is null
            ? Strings.UpdateNotInstalled
            : Format(Strings.UpdateFailedInstall, ReleaseVersion.Text(version), AppVersion.Text),
    };

    private static string Format(string format, params object[] values) =>
        string.Format(CultureInfo.CurrentCulture, format, values);

    // In the user's own format; null when there is no time to tell (never looked, or a time that makes no sense).
    private static string? When(long? at, long now)
    {
        if (at is not { } ms || ms < 0 || ms > DateTimeOffset.MaxValue.ToUnixTimeMilliseconds()) return null;
        var then = DateTimeOffset.FromUnixTimeMilliseconds(ms).LocalDateTime;
        var today = DateTimeOffset.FromUnixTimeMilliseconds(now).LocalDateTime.Date;
        var time = then.ToString("t", CultureInfo.CurrentCulture);
        return then.Date == today ? Format(Strings.UpdateTimeToday, time)
            : then.Date == today.AddDays(-1) ? Format(Strings.UpdateTimeYesterday, time)
            : then.ToString("d", CultureInfo.CurrentCulture);
    }

    private async Task CheckAsync()
    {
        _checked = true;
        _said = null;
        await _service.CheckNowAsync();
        OnChanged();
    }

    // One for all the places that offer it: the service checks the download first, which takes a moment.
    private async Task RestartAsync(bool fromMessage)
    {
        if (!CanRestart || _restarting) return;
        _restarting = true;
        _said = null;
        NotifyAll();
        try
        {
            if (await _restart() is not { } refusal) return;
            Say(refusal);
            // Clicked in the message line: the answer comes there too.
            if (fromMessage)
            {
                var message = new ToastMessage(refusal, []);
                if (refusal == Strings.UpdateGone) _gone = message;
                _toasts.Show(message);
            }
        }
        finally
        {
            _restarting = false;
            NotifyAll();
        }
    }

    private async Task SwitchAsync(Func<Task> store)
    {
        _said = null;
        try
        {
            await store();
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Trace.TraceWarning($"An update setting could not be saved: {e.GetType().Name}");
            Say(Format(Strings.SettingsSaveFailed, e.Message));
        }

        NotifyAll();
    }

    private void Say(string text) => _said = (text, _service.FinishedLooks);

    private async Task OpenNewsAsync(Version version)
    {
        var page = ReleaseFeed.Page(version);
        if (!await _pages.OpenAsync(page)) _toasts.Show(new ToastMessage(Format(Strings.UpdateNewsFailed, page), []));
    }

    private void OnChanged()
    {
        NotifyAll();
        Tell();
    }

    // "The download is gone" holds only until a version is ready again, however it got there.
    private void DropGone()
    {
        if (_seen.Ready is null) return;
        if (_said?.Text == Strings.UpdateGone) _said = null;
        if (_gone is not { } message) return;
        (_toasts as IToastTracker)?.Withdraw(message);
        _gone = null;
    }

    private void NotifyAll()
    {
        _seen = _service.Snapshot();
        DropGone();
        var state = _seen.State;
        var sentence = (Said, state.Phase, state.Version);
        Announce = sentence == _announced && sentence is (null, UpdatePhase.Downloading, _)
            ? AutomationLiveSetting.Off
            : AutomationLiveSetting.Polite;
        _announced = sentence;
        OnPropertyChanged(nameof(Announce));
        OnPropertyChanged(nameof(StateText));
        OnPropertyChanged(nameof(Automatic));
        OnPropertyChanged(nameof(Tests));
        OnPropertyChanged(nameof(TestsHint));
        OnPropertyChanged(nameof(IsInstalled));
        OnPropertyChanged(nameof(CanCheck));
        OnPropertyChanged(nameof(ShowRestart));
        OnPropertyChanged(nameof(ShowStartCheck));
        OnPropertyChanged(nameof(CanRestart));
        CheckCommand.NotifyCanExecuteChanged();
        RestartCommand.NotifyCanExecuteChanged();
    }

    // The message: it comes when a version is ready, goes when that version is withdrawn, and stays away once closed.
    private void Tell()
    {
        var ready = _seen.Ready;
        if (_message is { } shown && shown.Version != ready?.Version)
        {
            var tracker = _toasts as IToastTracker;
            // Not closed by the user: it is told again when its version is ready again.
            if (tracker?.IsPending(shown.Message) == true) _told.Remove(shown.Version);
            tracker?.Withdraw(shown.Message);
            _message = null;
        }

        // A version that could not be installed is not "ready" again (the state says so instead). With automatic updates
        // off, one that only lay there from an earlier run is left alone.
        if (ready is null || _seen.State.Phase != UpdatePhase.Ready || !(_seen.Automatic || _checked)) return;
        var version = ready.Version;
        if (!_told.Add(version)) return;
        var message = new ToastMessage(Format(Strings.UpdateReady, ReleaseVersion.Text(version)),
        [
            new ToastAction(Strings.UpdateRestart, () => RestartAsync(fromMessage: true)) { KeepsMessage = true },
            new ToastAction(Strings.UpdateNews, () => OpenNewsAsync(version)) { KeepsMessage = true },
        ])
        {
            IsNews = true,
        };
        _message = (message, version);
        _toasts.Show(message);
    }
}
