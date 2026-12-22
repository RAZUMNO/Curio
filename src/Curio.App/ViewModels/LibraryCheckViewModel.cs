using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Curio.App.Resources;
using Curio.App.Services;
using Curio.Core.Library;
using Curio.Data.Library;
using Curio.Data.Maintenance;
using Curio.Data.Repositories;
using Curio.Data.Sql;

namespace Curio.App.ViewModels;

/// <summary>
/// The Check tab: the library check's findings by kind, "Check library" with its progress and Cancel, and "Show in folder".
/// It only reads and shows: nothing here changes or deletes a file. Findings are read and built on a worker.
/// <see cref="CloseAsync"/> (the library is closing) cancels a running check. Public members are for the UI thread.
/// </summary>
public sealed partial class LibraryCheckViewModel : ObservableObject
{
    // The progress bar moves at most ten times a second, however often the check reports.
    private static readonly TimeSpan ProgressEvery = TimeSpan.FromMilliseconds(100);

    private static readonly string[] KindOrder =
        [LibraryCheck.Missing, LibraryCheck.HashMismatch, LibraryCheck.CheckFailed, LibraryCheck.UnknownInTrash, MoveFilesRoot.LeftoversFinding, LibraryCheck.TagCountsWrong];

    private readonly LibraryHost _host;
    private readonly UiContext _ui;
    private readonly CancellationTokenSource _closing = new();
    private readonly List<Task> _reads = [];
    private CancellationTokenSource? _run;
    private Task _work = Task.CompletedTask;
    private Task _latestRead = Task.CompletedTask;
    private long? _newestFile;
    private int _version;
    private bool _closed;

    public LibraryCheckViewModel(LibraryHost host, UiContext ui)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(ui);
        _host = host;
        _ui = ui;
        Verify = (progress, ct) => host.Check.VerifyAllAsync(progress, ct);
        Reveal = RevealInFolder.Show;
        CheckCommand = new AsyncRelayCommand(CheckAsync, () => !_closed && !IsChecking);
        ForgetOldFolderCommand = new AsyncRelayCommand(() => Guarded.RunAsync(ForgetOldFolderAsync, Tell), () => !_closed);
        ConfirmFolderCommand = new AsyncRelayCommand(() => Guarded.RunAsync(ConfirmFolderAsync, Tell), () => !_closed);
        CancelCommand = new RelayCommand(Cancel, () => _run is { IsCancellationRequested: false });
        ShowInFolderCommand = new AsyncRelayCommand<FindingViewModel>(ShowInFolderAsync, AsyncRelayCommandOptions.AllowConcurrentExecutions);
        host.Maintenance.StartupChecksFinished += OnStartupChecksFinished;
        host.Check.CountingTags = OnCountingTags;
        _ = RefreshAsync();
    }

    public ObservableCollection<FindingGroupViewModel> Groups { get; } = [];

    /// <summary>What the list shows: each group's header, then its findings (the list is virtualized).</summary>
    [ObservableProperty]
    public partial IReadOnlyList<ICheckRow> Rows { get; private set; } = [];

    /// <summary>How many findings there are: the tab header.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty))]
    public partial int Count { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EmptyText))]
    public partial bool IsChecking { get; private set; }

    /// <summary>0 to 1 while a check runs, else null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ProgressValue))]
    public partial double? Progress { get; private set; }

    public double ProgressValue => Progress ?? 0;

    /// <summary>How the last check ended, or null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStatus))]
    public partial string? StatusText { get; private set; }

    public bool HasStatus => StatusText is not null;

    public bool IsEmpty => Count == 0;

    public string EmptyText => IsChecking ? Strings.CheckRunning : Strings.CheckNothingFound;

    public IAsyncRelayCommand CheckCommand { get; }

    public IRelayCommand CancelCommand { get; }

    public IAsyncRelayCommand<FindingViewModel> ShowInFolderCommand { get; }

    public IAsyncRelayCommand ForgetOldFolderCommand { get; }

    /// <summary>True while an earlier move's old copies are still recorded.</summary>
    [ObservableProperty]
    public partial bool CanForgetOldFolder { get; private set; }

    public IAsyncRelayCommand ConfirmFolderCommand { get; }

    /// <summary>
    /// True while the files folder holds files the library does not know and nothing shows the folder is its own: the user
    /// can say that it is (<see cref="LibrarySession.ConfirmFilesRootAsync"/>).
    /// </summary>
    [ObservableProperty]
    public partial bool CanConfirmFolder { get; private set; }

    /// <summary>The library has a newer file than the last reading saw (a check adopted one).</summary>
    public event Action? LibraryChanged;

    /// <summary>A check ended (this one or the start-up one): it may have adopted or held files.</summary>
    public event Action? Finished;

    /// <summary>Test seam: the check.</summary>
    internal Func<IProgress<double>, CancellationToken, Task> Verify { get; set; }

    /// <summary>Test seam: opens the file manager (called on a worker).</summary>
    internal Action<string> Reveal { get; set; }

    /// <summary>Reads the findings again; completes once they are shown (or a newer reading is).</summary>
    public Task RefreshAsync()
    {
        if (_closed) return Task.CompletedTask;
        var version = ++_version;
        var read = Task.Run(Read);
        _reads.RemoveAll(t => t.IsCompleted);
        _reads.Add(read);
        return _latestRead = ShowAsync(read, version);
    }

    /// <summary>Cancels a running check and completes when the library is let go.</summary>
    internal Task CloseAsync()
    {
        if (!_closed)
        {
            _closed = true;
            _host.Maintenance.StartupChecksFinished -= OnStartupChecksFinished;
            _host.Check.CountingTags = null;
            _closing.Cancel();
            CheckCommand.NotifyCanExecuteChanged();
        }

        return Task.WhenAll(_reads.Append(_work))
            .ContinueWith(static t => _ = t.Exception, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    private void Tell(string problem)
    {
        if (!_closed) _ui.Toasts.Show(new ToastMessage(problem, []));
    }

    private async Task ForgetOldFolderAsync()
    {
        if (_closed) return;
        var forget = ForgetOldFolder.RunAsync(_host, _ui, () => _closed);
        _reads.Add(forget);
        await forget;
        await RefreshAsync();
    }

    private async Task ConfirmFolderAsync()
    {
        if (_closed || IsChecking) return;
        var folder = NameText.Of(_host.Session.Layout.FilesRoot);
        var message = string.Format(CultureInfo.CurrentCulture, Strings.ConfirmOwnFolderMessage, folder);
        if (!await _ui.Dialogs.ConfirmAsync(Strings.ConfirmOwnFolderTitle, message, Strings.ConfirmOwnFolderButton) || _closed) return;
        var session = _host.Session;
        var confirm = Task.Run(session.ConfirmFilesRootAsync);
        _reads.Add(confirm);
        try
        {
            if (!await confirm)
            {
                _ui.Toasts.Show(new ToastMessage(Strings.ToastFolderNotConfirmed, []));
                return;
            }
        }
        catch (LibraryBusyException)
        {
            _ui.Toasts.Show(new ToastMessage(Strings.ToastLibraryBusy, []));
            return;
        }

        await CheckAsync();
    }

    // On a worker thread.
    private Reading Read()
    {
        var layout = _host.Session.Layout;
        using var c = _host.Session.Db.OpenReader();
        var found = FindingsRepository.ListWithFiles(c);
        long newest;
        using (var cmd = c.Cmd("SELECT ifnull(max(id), 0) FROM files")) newest = (long)cmd.ExecuteScalar()!;
        var groups = found.GroupBy(f => f.Finding.Kind)
            .OrderBy(g => Array.IndexOf(KindOrder, g.Key))
            .Select(g => new FindingGroupViewModel(g.Key, [.. g.Select(f => Item(f, layout))]))
            .ToList();
        var rows = new List<ICheckRow>(found.Count + groups.Count);
        foreach (var group in groups)
        {
            rows.Add(group);
            rows.AddRange(group.Items);
        }

        return new Reading(groups, rows, found.Count, newest, _host.Move.PendingCleanupRoot is not null,
            _host.Session.FilesRootNeedsConfirmation());
    }

    private static FindingViewModel Item(FindingWithFile found, LibraryLayout layout)
    {
        var f = found.Finding;
        // A move's leftovers name the old files folder in the detail; a row's finding without a path still has its file.
        var path = f.Kind == MoveFilesRoot.LeftoversFinding ? f.Detail
            : f.Path ?? (found is { Sha256: { } sha, Ext: { } ext }
                ? found.Status == LibraryCheck.Trashed ? layout.TrashPath(sha, ext) : layout.StoredPath(sha, ext)
                : null);
        var name = f.Kind == MoveFilesRoot.LeftoversFinding ? Strings.CheckOldFolderName
            : found.Name is { } arrived ? NameText.Of(arrived)
            : path is null ? Strings.CheckDatabaseName
            : NameText.Of(Path.GetFileName(Path.TrimEndingDirectorySeparator(path)));
        return new FindingViewModel(name, FindingText.Explain(f), path is null ? "" : NameText.Of(path), path);
    }

    private async Task ShowAsync(Task<Reading> read, int version)
    {
        Reading reading;
        try
        {
            reading = await read.ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Trace.TraceWarning($"Library check: the findings could not be read: {e}");
            return;
        }

        if (version != _version)
        {
            await _latestRead.ConfigureAwait(false);
            return;
        }

        await PostAsync(() =>
        {
            if (!_closed && version == _version) Apply(reading);
        }).ConfigureAwait(false);
    }

    private void Apply(Reading reading)
    {
        Groups.Clear();
        foreach (var group in reading.Groups) Groups.Add(group);
        Rows = reading.Rows;
        Count = reading.Count;
        CanForgetOldFolder = reading.CleanupPending;
        CanConfirmFolder = reading.Unproven;
        var grew = reading.NewestFile > _newestFile;
        _newestFile = reading.NewestFile;
        if (grew) LibraryChanged?.Invoke();
    }

    private async Task CheckAsync()
    {
        if (_closed || IsChecking) return;
        if (!_host.Session.FilesRootAvailable)
        {
            StatusText = Strings.ToastFilesUnavailable;
            return;
        }

        // A files-root move holds the files: the check would only wait for it, so it says so like the other actions.
        if (_host.Session.Maintenance.TryEnterShared() is not { } free)
        {
            _ui.Toasts.Show(new ToastMessage(Strings.ToastLibraryBusy, []));
            return;
        }

        free.Dispose();
        using var run = CancellationTokenSource.CreateLinkedTokenSource(_closing.Token);
        using var ticking = new CancellationTokenSource();
        _run = run;
        IsChecking = true;
        Progress = 0;
        StatusText = null;
        NotifyCommands();
        var latest = new Latest();
        var verify = Verify;
        var ct = run.Token;
        // Waits for nothing that needs the UI thread: closing awaits it from there.
        var work = Task.Run(() => verify(latest, ct), CancellationToken.None);
        _work = work;
        var ticks = TickAsync(latest, ticking.Token);
        string? status = null;
        var busy = false;
        try
        {
            await work.ConfigureAwait(false);
            status = Strings.CheckDone;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            status = Strings.CheckCancelled;
        }
        catch (LibraryBusyException)
        {
            busy = true;
        }
        catch (RestorePendingException)
        {
            status = Strings.CheckRestorePending;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Trace.TraceWarning($"Library check failed: {e}");
            status = Strings.CheckStopped;
        }

        await ticking.CancelAsync().ConfigureAwait(false);
        await ticks.ConfigureAwait(false);
        // Shown before the check counts as over, also after a cancel: what was found so far is there.
        var refresh = Task.CompletedTask;
        await PostAsync(() =>
        {
            _run = null;
            NotifyCommands();
            refresh = RefreshAsync();
        }).ConfigureAwait(false);
        await refresh.ConfigureAwait(false);
        await PostAsync(() =>
        {
            IsChecking = false;
            Progress = null;
            NotifyCommands();
            if (_closed) return;
            StatusText = status;
            if (busy) _ui.Toasts.Show(new ToastMessage(Strings.ToastLibraryBusy, []));
            Finished?.Invoke();
        }).ConfigureAwait(false);
    }

    private async Task TickAsync(Latest latest, CancellationToken ct)
    {
        var shown = 0.0;
        try
        {
            while (true)
            {
                await _ui.Delay(ProgressEvery, ct).ConfigureAwait(false);
                var value = latest.Value;
                if (value == shown) continue;
                shown = value;
                _ui.Dispatcher.Post(() =>
                {
                    if (!_closed && !ct.IsCancellationRequested) Progress = value;
                });
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // the check ended
        }
    }

    private void Cancel()
    {
        _run?.Cancel();
        CancelCommand.NotifyCanExecuteChanged();
    }

    private void NotifyCommands()
    {
        CheckCommand.NotifyCanExecuteChanged();
        CancelCommand.NotifyCanExecuteChanged();
    }

    private async Task ShowInFolderAsync(FindingViewModel? item)
    {
        if (_closed || item?.RevealPath is not { } path) return;
        // Explorer would open some folder above the missing one. Other places (an old files folder) still open.
        if (!_host.Session.FilesRootAvailable && LibraryPaths.IsSameOrInside(path, _host.Session.Layout.FilesRoot))
        {
            _ui.Toasts.Show(new ToastMessage(Strings.ToastFilesUnavailable, []));
            return;
        }

        var reveal = Reveal;
        try
        {
            await Task.Run(() => reveal(path)).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Trace.TraceWarning($"Show in folder failed for '{path}': {e.Message}");
            _ui.Toasts.Show(new ToastMessage(Strings.ToastRevealFailed, []));
        }
    }

    // Raised on a worker.
    // The files are read and the bar is full: the tab says what still runs. Before the run's end is posted, so never after it.
    private void OnCountingTags() => _ui.Dispatcher.Post(() =>
    {
        if (_closed || !IsChecking) return;
        Progress = 1;
        StatusText = Strings.CheckCountingTags;
    });

    private void OnStartupChecksFinished() => _ui.Dispatcher.Post(() => _ = AfterStartupChecksAsync());

    private async Task AfterStartupChecksAsync()
    {
        await RefreshAsync().ConfigureAwait(false);
        await PostAsync(() =>
        {
            if (!_closed) Finished?.Invoke();
        }).ConfigureAwait(false);
    }

    private Task PostAsync(Action action)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _ui.Dispatcher.Post(() =>
        {
            try
            {
                action();
            }
            finally
            {
                done.SetResult();
            }
        });
        return done.Task;
    }

    private sealed record Reading(List<FindingGroupViewModel> Groups, List<ICheckRow> Rows, int Count, long NewestFile, bool CleanupPending, bool Unproven);

    /// <summary>The check's latest progress, read by the ticker.</summary>
    private sealed class Latest : IProgress<double>
    {
        private double _value;

        public double Value => Volatile.Read(ref _value);

        public void Report(double value) => Volatile.Write(ref _value, value);
    }
}
