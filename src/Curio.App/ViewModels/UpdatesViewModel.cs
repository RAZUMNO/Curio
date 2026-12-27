using System.Diagnostics;
using System.Globalization;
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
/// holds in memory. UI thread.
/// </summary>
public sealed partial class UpdatesViewModel : ObservableObject, IDisposable
{
    private readonly UpdateService _service;
    private readonly IClock _clock;
    private readonly IToastService _toasts;
    private readonly Func<Task> _restart;
    private readonly IWebPages _pages;
    private readonly HashSet<Version> _told = [];
    private (ToastMessage Message, Version Version)? _message;
    private (string Text, UpdateState State)? _saveFailed;   // said until the state moves on
    private bool _checked;       // "Check now" was pressed: what it fetches is news also with automatic updates off
    private bool _restarting;

    public UpdatesViewModel(UpdateService service, IClock clock, IToastService toasts, Func<Task> restart, IWebPages pages)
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
        CheckCommand = new AsyncRelayCommand(CheckAsync, () => CanCheck, AsyncRelayCommandOptions.AllowConcurrentExecutions);
        RestartCommand = new AsyncRelayCommand(RestartAsync, () => CanRestart);
        service.Changed += OnChanged;
        Tell();
    }

    public string VersionText => string.Format(CultureInfo.CurrentCulture, Strings.UpdateVersion, AppVersion.Text);

    public string StateText =>
        _saveFailed is { } failed && failed.State == _service.State
            ? failed.Text
            : Text(_service.State, _service.LastLook, _clock.NowMs);

    public bool Automatic
    {
        get => _service.Automatic;
        set
        {
            if (value != _service.Automatic) Saving = SwitchAsync(() => _service.SetAutomaticAsync(value));
        }
    }

    public bool Tests
    {
        get => _service.Tests;
        set
        {
            if (value != _service.Tests) Saving = SwitchAsync(() => _service.SetTestsAsync(value));
        }
    }

    /// <summary>The last switch being stored.</summary>
    internal Task Saving { get; private set; } = Task.CompletedTask;

    public bool IsInstalled => _service.State.Phase != UpdatePhase.NotInstalled;

    /// <summary>Also while a look runs: a press joins it, and then hears how it ends.</summary>
    public bool CanCheck => IsInstalled;

    /// <summary>A version is ready: the button is "Restart now".</summary>
    public bool ShowRestart => _service.Ready is not null;

    public bool CanRestart => ShowRestart && !_restarting;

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
        _saveFailed = null;
        await _service.CheckNowAsync();
        OnChanged();
    }

    // One for all the places that offer it: the service checks the download first, which takes a moment.
    private async Task RestartAsync()
    {
        if (!CanRestart) return;
        _restarting = true;
        _saveFailed = null;
        NotifyAll();
        try
        {
            await _restart();
        }
        finally
        {
            _restarting = false;
            NotifyAll();
        }
    }

    private async Task SwitchAsync(Func<Task> store)
    {
        _saveFailed = null;
        try
        {
            await store();
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Trace.TraceWarning($"An update setting could not be saved: {e.GetType().Name}");
            _saveFailed = (Format(Strings.SettingsSaveFailed, e.Message), _service.State);
        }

        NotifyAll();
    }

    private void OnChanged()
    {
        NotifyAll();
        Tell();
    }

    private void NotifyAll()
    {
        OnPropertyChanged(nameof(StateText));
        OnPropertyChanged(nameof(Automatic));
        OnPropertyChanged(nameof(Tests));
        OnPropertyChanged(nameof(IsInstalled));
        OnPropertyChanged(nameof(CanCheck));
        OnPropertyChanged(nameof(ShowRestart));
        OnPropertyChanged(nameof(CanRestart));
        CheckCommand.NotifyCanExecuteChanged();
        RestartCommand.NotifyCanExecuteChanged();
    }

    // The message: it comes when a version is ready, and goes when that version is withdrawn.
    private void Tell()
    {
        var ready = _service.Ready;
        if (_message is { } shown && shown.Version != ready?.Version)
        {
            (_toasts as IToastTracker)?.Withdraw(shown.Message);
            _message = null;
        }

        // A version that could not be installed is not "ready" again (the state says so instead). With automatic updates
        // off, one that only lay there from an earlier run is left alone.
        if (ready is null || _service.State.Phase != UpdatePhase.Ready || !(_service.Automatic || _checked)) return;
        var version = ready.Version;
        if (!_told.Add(version)) return;
        var message = new ToastMessage(Format(Strings.UpdateReady, ReleaseVersion.Text(version)),
        [
            new ToastAction(Strings.UpdateRestart, RestartAsync) { KeepsMessage = true },
            new ToastAction(Strings.UpdateNews, () => _pages.OpenAsync(ReleaseFeed.Page(version))) { KeepsMessage = true },
        ])
        {
            IsNews = true,
        };
        _message = (message, version);
        _toasts.Show(message);
    }
}
