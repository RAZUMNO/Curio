using System.Diagnostics;
using System.Globalization;
using Curio.App.Resources;
using Curio.Core.Undo;
using Curio.Data.Library;

namespace Curio.App.Services;

/// <summary>
/// The undo steps of one open library's session, newest last (spec §6.5). Undos run one after the other; a step leaves the
/// list as soon as it is asked for, so it is undone once, and goes back to its place when its undo threw, or was blocked
/// while a newer step is there to undo first (a blocked step with none is given up).
/// It also owns the one "Undo" offer of the library: a new one replaces the one shown, and it is withdrawn when its step has
/// left the history, or its undo begins.
/// All members are for the UI thread.
/// </summary>
public sealed class UndoHistory(int maxSteps = 100, long maxBytes = 64L << 20)
{
    private readonly List<Entry> _steps = [];
    private readonly HashSet<long> _waiting = [];   // the orders of the steps taken out to run and not finished
    private readonly List<IUndoStep> _queued = [];   // taken out and not started: its offer stays until it is
    private Task _running = Task.CompletedTask;
    private readonly List<LargeUndo> _large = [];    // asked for and not finished, oldest first
    private long _pushed;
    private (ToastMessage Toast, IUndoStep Step, IToastService Toasts)? _offer;

    /// <summary>A step came or went.</summary>
    public event Action? Changed;

    /// <summary><see cref="ActivityText"/> changed.</summary>
    public event Action? ActivityChanged;

    /// <summary>An undo that takes long enough to be told runs or waits: another Ctrl+Z is not for an older step yet.</summary>
    public bool IsUndoingLarge => _large.Count > 0;

    /// <summary>"Undoing…" while a large undo runs, else null.</summary>
    public string? ActivityText => IsClosed || _large.Count == 0 ? null
        : _large[0] is { Done: > 0, Files: > 1 } undo
            ? string.Format(CultureInfo.CurrentCulture, Strings.UndoRunningFiles, undo.Done, undo.Files)
            : Strings.UndoRunning;

    /// <summary>A step was dropped for the limits, or removed (not: taken out to run).</summary>
    internal event Action<IUndoStep>? Dropped;

    public bool CanUndo => _steps.Count > 0;

    /// <summary>The step <see cref="UndoAsync(CancellationToken)"/> would undo.</summary>
    internal IUndoStep? Newest => _steps.Count > 0 ? _steps[^1].Step : null;

    internal bool IsClosed { get; private set; }

    /// <summary>The order of the last push; pushes are numbered from 1.</summary>
    internal long Pushed => _pushed;

    /// <summary>The order of <see cref="Newest"/>, 0 when there is none.</summary>
    internal long NewestOrder => _steps.Count > 0 ? _steps[^1].Order : 0;

    public bool Contains(IUndoStep step) => IndexOf(step) >= 0;

    /// <summary>The steps still to be undone, oldest first (not those asked for already).</summary>
    internal IReadOnlyList<IUndoStep> Steps => [.. _steps.Select(e => e.Step)];

    /// <summary>Drops a step that has nothing left to undo; nothing when it is not there.</summary>
    internal void Remove(IUndoStep step)
    {
        var index = IndexOf(step);
        if (index < 0) return;
        _steps.RemoveAt(index);
        Dropped?.Invoke(step);
        OnChanged();
    }

    /// <summary>
    /// Says what was done, with "Undo" while the step is in the history: the offer before it goes at once, so that the new
    /// one is seen. For a step that is not in the history the text is said alone.
    /// </summary>
    public void Offer(IUndoStep step, string text, IToastService toasts, Func<Task> undo)
    {
        ArgumentNullException.ThrowIfNull(step);
        ArgumentNullException.ThrowIfNull(toasts);
        ArgumentNullException.ThrowIfNull(undo);
        if (!Contains(step))
        {
            toasts.Show(new ToastMessage(text, []));
            return;
        }

        WithdrawOffer();
        var toast = new ToastMessage(text, [new ToastAction(Strings.ToastUndo, undo)]);
        _offer = (toast, step, toasts);
        toasts.Show(toast);
    }

    /// <summary>The step of the offer that is still to be seen, or null.</summary>
    internal IUndoStep? Offered => _offer is { } offer && (offer.Toasts is not IToastTracker tracker || tracker.IsPending(offer.Toast))
        ? offer.Step
        : null;

    /// <summary>Takes the offer away.</summary>
    internal void WithdrawOffer()
    {
        var offer = _offer;
        _offer = null;
        if (offer is { } o) (o.Toasts as IToastTracker)?.Withdraw(o.Toast);
    }

    /// <summary>False for a step too large to keep: the caller asks first, and then does not push it.</summary>
    public bool Fits(long bytes) => bytes <= maxBytes;

    public void Push(IUndoStep step)
    {
        ArgumentNullException.ThrowIfNull(step);
        if (IsClosed || !Fits(step.Bytes)) return;
        _steps.Add(new Entry(++_pushed, step));
        Trim();
        OnChanged();
    }

    /// <summary>Undoes the newest step; null when there is none.</summary>
    public Task<UndoResult?> UndoAsync(CancellationToken ct) =>
        Newest is { } step ? UndoAsync(step, ct) : Task.FromResult<UndoResult?>(null);

    /// <summary>Undoes this step, after the undos asked for before; null when it is not (or no longer) in the history.</summary>
    public Task<UndoResult?> UndoAsync(IUndoStep step, CancellationToken ct)
    {
        var index = IndexOf(step);
        if (index < 0) return Task.FromResult<UndoResult?>(null);
        var entry = _steps[index];
        _steps.RemoveAt(index);
        _waiting.Add(entry.Order);
        _queued.Add(step);
        // Told as long edits are: many files, or many rows of them.
        var large = step.Files > LargeFiles || step.Bytes > LargeBytes ? new LargeUndo(step.Files) : null;
        if (large is not null)
        {
            _large.Add(large);
            ActivityChanged?.Invoke();
        }

        var run = RunAsync(_running, entry, large, ct);
        _running = run;
        OnChanged();
        return run;
    }

    /// <summary>The library is closing: drops the steps and the undos still waiting, and completes when the running one ended.</summary>
    internal Task CloseAsync()
    {
        if (!IsClosed)
        {
            IsClosed = true;
            _steps.Clear();
            OnChanged();
        }

        return EndedAsync(_running);

        // Its failure is for whoever asked for it.
        static async Task EndedAsync(Task running) => await running.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
    }

    private async Task<UndoResult?> RunAsync(Task previous, Entry entry, LargeUndo? large, CancellationToken ct)
    {
        await previous.ConfigureAwait(ConfigureAwaitOptions.ContinueOnCapturedContext | ConfigureAwaitOptions.SuppressThrowing);
        try
        {
            _queued.Remove(entry.Step);
            if (IsClosed) return null;
            if (ReferenceEquals(_offer?.Step, entry.Step)) WithdrawOffer();
            // Progress<T> posts to the UI thread this runs on.
            var progress = large is null ? null : new Progress<int>(done =>
            {
                if (!_large.Contains(large)) return;
                large.Done = done;
                ActivityChanged?.Invoke();
            });
            var result = await entry.Step.UndoAsync(progress, ct);
            // Only undoing a newer step can unblock one; without any, it never can be undone.
            if (result.Blocked && (_steps.Exists(e => e.Order > entry.Order) || _waiting.Any(o => o > entry.Order))) PutBack(entry);
            return result;
        }
        catch
        {
            PutBack(entry);
            throw;
        }
        finally
        {
            _waiting.Remove(entry.Order);
            if (large is not null && _large.Remove(large)) ActivityChanged?.Invoke();
        }
    }

    private void PutBack(Entry entry)
    {
        if (IsClosed) return;
        var index = _steps.FindIndex(e => e.Order > entry.Order);
        _steps.Insert(index < 0 ? _steps.Count : index, entry);
        Trim();
        OnChanged();
    }

    private void OnChanged()
    {
        if (_offer is { } offer && (IsClosed || (!Contains(offer.Step) && !_queued.Contains(offer.Step)))) WithdrawOffer();
        Changed?.Invoke();
    }

    private void Trim()
    {
        while (_steps.Count > maxSteps || _steps.Sum(e => e.Step.Bytes) > maxBytes)
        {
            var dropped = _steps[0].Step;
            _steps.RemoveAt(0);
            Dropped?.Invoke(dropped);
        }
    }

    private int IndexOf(IUndoStep step) => _steps.FindIndex(e => ReferenceEquals(e.Step, step));

    private readonly record struct Entry(long Order, IUndoStep Step);

    private const int LargeFiles = 1_000;
    private const long LargeBytes = 32L * 5_000;

    private sealed class LargeUndo(int files)
    {
        public int Files { get; } = files;
        public int Done { get; set; }
    }
}

/// <summary>Thrown by a step that could not finish and has said so itself: it stays in the history, nothing more is shown.</summary>
internal sealed class UndoNotDoneException() : Exception("The undo did not finish.");

/// <summary>Runs one undo of the history for the user: it never throws, and says what could not be put back.</summary>
internal static class UndoReport
{
    public static async Task RunAsync(UndoHistory history, IUndoStep step, IToastService toasts)
    {
        string? text = null;
        try
        {
            if (await history.UndoAsync(step, CancellationToken.None) is { } result)
                text = result.Blocked && !history.Contains(step) ? Strings.UndoNever : Text(step.Kind, result);
        }
        catch (Exception e) when (e is UndoNotDoneException or OperationCanceledException)
        {
            // said already, or the library is closing
        }
        catch (LibraryBusyException)
        {
            text = Strings.ToastLibraryBusy;
        }
        catch (FilesRootUnavailableException)
        {
            text = Strings.ToastFilesUnavailable;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Trace.TraceWarning($"Undo ({step.Kind}) failed: {e.Message}");
            text = string.Format(CultureInfo.CurrentCulture, Strings.UndoFailed, e.Message);
        }

        if (text is not null && !history.IsClosed) toasts.Show(new ToastMessage(text, []));
    }

    private static string? Text(string kind, UndoResult result)
    {
        var smart = kind is UndoKinds.SmartSaved or UndoKinds.SmartUpdated or UndoKinds.SmartRenamed or UndoKinds.SmartMoved
            or UndoKinds.SmartDeleted;
        if (smart && result.NameTaken) return Strings.UndoNameTakenSmart;
        if (smart && result.Gone > 0) return Strings.UndoGoneSmart;
        var folder = kind is UndoKinds.FolderCreated or UndoKinds.FolderRenamed or UndoKinds.FolderMoved or UndoKinds.FolderDeleted;
        if (result.Blocked) return folder ? Strings.UndoBlockedFolder : Strings.UndoBlocked;
        if (result.NameTaken) return folder ? Strings.UndoNameTakenFolder : Strings.UndoNameTaken;
        if (result.Kept) return kind == UndoKinds.SmartSaved ? Strings.UndoSmartKept : Strings.UndoFolderKept;
        if (result.Gone == 0) return null;
        if (kind is UndoKinds.FolderCreated or UndoKinds.FolderRenamed or UndoKinds.FolderMoved) return Strings.UndoGoneFolder;
        // Undoing files put into or taken out of a folder: the files or the folder may be gone.
        if (kind is UndoKinds.FolderFilesAdded or UndoKinds.FolderFilesRemoved or UndoKinds.FolderOrder)
        {
            return result.Gone == 1 ? Strings.UndoGoneFolderItemOne
                : string.Format(CultureInfo.CurrentCulture, Strings.UndoGoneFolderItemMany, result.Gone);
        }
        // A change of files counts files; a change of the tags themselves may count tags and rules too.
        var files = kind is UndoKinds.TagsAdded or UndoKinds.TagsRemoved or UndoKinds.Rating
            or UndoKinds.Archived or UndoKinds.Unarchived or UndoKinds.Trash or UndoKinds.FolderDeleted;
        if (result.Gone == 1) return files ? Strings.UndoGoneFileOne : Strings.UndoGoneOtherOne;
        return string.Format(CultureInfo.CurrentCulture, files ? Strings.UndoGoneFileMany : Strings.UndoGoneOtherMany, result.Gone);
    }
}
