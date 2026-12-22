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
/// All members are for the UI thread.
/// </summary>
public sealed class UndoHistory(int maxSteps = 100, long maxBytes = 64L << 20)
{
    private readonly List<Entry> _steps = [];
    private readonly HashSet<long> _waiting = [];   // the orders of the steps taken out to run and not finished
    private Task _running = Task.CompletedTask;
    private long _pushed;

    /// <summary>A step came or went.</summary>
    public event Action? Changed;

    /// <summary>A step was dropped for the limits (not: taken out to run).</summary>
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

    /// <summary>False for a step too large to keep: the caller asks first, and then does not push it.</summary>
    public bool Fits(long bytes) => bytes <= maxBytes;

    public void Push(IUndoStep step)
    {
        ArgumentNullException.ThrowIfNull(step);
        if (IsClosed || !Fits(step.Bytes)) return;
        _steps.Add(new Entry(++_pushed, step));
        Trim();
        Changed?.Invoke();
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
        var run = RunAsync(_running, entry, ct);
        _running = run;
        Changed?.Invoke();
        return run;
    }

    /// <summary>The library is closing: drops the steps and the undos still waiting, and completes when the running one ended.</summary>
    internal Task CloseAsync()
    {
        if (!IsClosed)
        {
            IsClosed = true;
            _steps.Clear();
            Changed?.Invoke();
        }

        return EndedAsync(_running);

        // Its failure is for whoever asked for it.
        static async Task EndedAsync(Task running) => await running.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
    }

    private async Task<UndoResult?> RunAsync(Task previous, Entry entry, CancellationToken ct)
    {
        await previous.ConfigureAwait(ConfigureAwaitOptions.ContinueOnCapturedContext | ConfigureAwaitOptions.SuppressThrowing);
        try
        {
            if (IsClosed) return null;
            var result = await entry.Step.UndoAsync(null, ct);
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
        }
    }

    private void PutBack(Entry entry)
    {
        if (IsClosed) return;
        var index = _steps.FindIndex(e => e.Order > entry.Order);
        _steps.Insert(index < 0 ? _steps.Count : index, entry);
        Trim();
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
        if (result.Blocked) return Strings.UndoBlocked;
        if (result.NameTaken) return Strings.UndoNameTaken;
        if (result.Gone == 0) return null;
        // A change of files counts files; a change of the tags themselves may count tags and rules too.
        var files = kind is UndoKinds.TagsAdded or UndoKinds.TagsRemoved or UndoKinds.Rating
            or UndoKinds.Archived or UndoKinds.Unarchived or UndoKinds.Trash;
        if (result.Gone == 1) return files ? Strings.UndoGoneFileOne : Strings.UndoGoneOtherOne;
        return string.Format(CultureInfo.CurrentCulture, files ? Strings.UndoGoneFileMany : Strings.UndoGoneOtherMany, result.Gone);
    }
}
