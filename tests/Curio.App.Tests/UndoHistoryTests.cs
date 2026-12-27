using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Threading;
using Curio.App.Services;
using Curio.App.ViewModels;
using Curio.Core.Undo;

namespace Curio.App.Tests;

/// <summary>A step that only counts; <see cref="Hold"/> keeps its undo running, <see cref="Fail"/> makes it throw.</summary>
internal sealed class FakeStep(string name, List<string>? log = null, long bytes = 10) : IUndoStep
{
    public string Kind { get; init; } = UndoKinds.TagsAdded;
    public int Files => 1;
    public long Bytes => bytes;
    public TaskCompletionSource? Hold { get; set; }
    public Exception? Fail { get; set; }
    public UndoResult Result { get; init; } = new(1, 0);
    public int Runs { get; private set; }

    public async Task<UndoResult> UndoAsync(IProgress<int>? progress, CancellationToken ct)
    {
        Runs++;
        log?.Add(name + " started");
        if (Hold is not null) await Hold.Task;
        if (Fail is not null) throw Fail;
        log?.Add(name + " done");
        return Result;
    }
}

public class UndoHistoryTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static TaskCompletionSource Gate() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    [AvaloniaFact]
    public async Task Newest_step_first()
    {
        var log = new List<string>();
        var history = new UndoHistory();
        Assert.False(history.CanUndo);
        Assert.Null(await history.UndoAsync(Ct));
        var changes = 0;
        history.Changed += () => changes++;
        history.Push(new FakeStep("a", log));
        history.Push(new FakeStep("b", log) { Result = new UndoResult(7, 0) });

        Assert.Equal(new UndoResult(7, 0), await history.UndoAsync(Ct));
        Assert.True(history.CanUndo);
        await history.UndoAsync(Ct);

        Assert.Equal(["b started", "b done", "a started", "a done"], log);
        Assert.False(history.CanUndo);
        Assert.Equal(4, changes);
    }

    [AvaloniaFact]
    public async Task A_step_can_be_undone_out_of_order_once()
    {
        var history = new UndoHistory();
        var older = new FakeStep("older");
        var newer = new FakeStep("newer");
        history.Push(older);
        history.Push(newer);

        Assert.NotNull(await history.UndoAsync(older, Ct));

        Assert.False(history.Contains(older));
        Assert.True(history.Contains(newer));
        Assert.Null(await history.UndoAsync(older, Ct));
        Assert.Equal(1, older.Runs);
        Assert.Equal(0, newer.Runs);
    }

    [AvaloniaTheory]
    [InlineData(3, 1_000L, 10L)]    // the count
    [InlineData(100, 30L, 10L)]     // the bytes
    public void Oldest_steps_go_at_the_limits(int maxSteps, long maxBytes, long each)
    {
        var history = new UndoHistory(maxSteps, maxBytes);
        FakeStep[] steps = [new("1", bytes: each), new("2", bytes: each), new("3", bytes: each), new("4", bytes: each)];

        foreach (var step in steps) history.Push(step);

        Assert.Equal([false, true, true, true], steps.Select(history.Contains));
    }

    [AvaloniaFact]
    public void A_step_above_the_byte_limit_does_not_fit_and_is_not_kept()
    {
        var history = new UndoHistory();
        Assert.True(history.Fits(64L << 20));
        Assert.False(history.Fits((64L << 20) + 1));
        var small = new FakeStep("small");
        history.Push(small);

        var big = new FakeStep("big", bytes: (64L << 20) + 1);
        history.Push(big);

        Assert.False(history.Contains(big));
        Assert.True(history.Contains(small));    // the older steps stay
    }

    [AvaloniaFact]
    public void A_removed_step_takes_its_offer_with_it()
    {
        var history = new UndoHistory();
        var toasts = new FakeToastService();
        FakeStep older = new("older"), step = new("step");
        history.Push(older);
        history.Push(step);
        history.Offer(step, "done", toasts, () => Task.CompletedTask);
        var changes = 0;
        history.Changed += () => changes++;
        var dropped = new List<IUndoStep>();
        history.Dropped += dropped.Add;
        Assert.Equal([older, step], history.Steps);

        history.Remove(step);
        history.Remove(step);   // not there: nothing

        Assert.Equal([older], history.Steps);
        Assert.Equal([step], dropped);
        Assert.Equal(1, changes);
        Assert.False(toasts.IsPending(toasts.Shown[^1]));
    }

    [AvaloniaFact]
    public async Task A_failed_undo_keeps_the_step()
    {
        var log = new List<string>();
        var history = new UndoHistory();
        var older = new FakeStep("older", log) { Fail = new InvalidOperationException("boom") };
        var newer = new FakeStep("newer", log);
        history.Push(older);
        history.Push(newer);

        await Assert.ThrowsAsync<InvalidOperationException>(() => history.UndoAsync(older, Ct));

        Assert.True(history.Contains(older));
        await history.UndoAsync(Ct);             // back at its place: the newer one is still first
        Assert.Equal(1, newer.Runs);
        older.Fail = null;
        Assert.NotNull(await history.UndoAsync(Ct));
        Assert.Equal(2, older.Runs);
        Assert.False(history.CanUndo);
    }

    [AvaloniaFact]
    public async Task A_blocked_step_with_no_newer_step_is_dropped()
    {
        var history = new UndoHistory();
        var older = new FakeStep("older");
        var blocked = new FakeStep("blocked") { Result = new UndoResult(0, 0, Blocked: true) };
        history.Push(older);
        history.Push(blocked);

        await history.UndoAsync(Ct);

        Assert.False(history.Contains(blocked));   // nothing newer can unblock it
        await history.UndoAsync(Ct);               // Ctrl+Z reaches the older step
        Assert.Equal(1, older.Runs);
    }

    [AvaloniaFact]
    public async Task A_blocked_step_stays_while_a_newer_one_waits_to_run()
    {
        var history = new UndoHistory();
        var blocked = new FakeStep("blocked") { Result = new UndoResult(0, 0, Blocked: true), Hold = Gate() };
        var newer = new FakeStep("newer");
        history.Push(blocked);
        history.Push(newer);

        var first = history.UndoAsync(blocked, Ct);   // a toast's Undo of the older step,
        var second = history.UndoAsync(Ct);           // then Ctrl+Z, which waits behind it
        blocked.Hold.SetResult();
        await first;
        await second;

        Assert.True(history.Contains(blocked));
    }

    [AvaloniaFact]
    public async Task Two_presses_undo_two_steps()
    {
        var log = new List<string>();
        var history = new UndoHistory();
        var newer = new FakeStep("newer", log) { Hold = Gate() };
        history.Push(new FakeStep("older", log));
        history.Push(newer);

        var first = history.UndoAsync(Ct);
        var second = history.UndoAsync(Ct);

        Assert.False(history.CanUndo);
        Assert.Equal(["newer started"], log);    // one after the other
        newer.Hold.SetResult();
        await first;
        await second;
        Assert.Equal(["newer started", "newer done", "older started", "older done"], log);
    }

    [AvaloniaFact]
    public async Task A_failed_undo_does_not_stop_the_one_waiting_behind_it()
    {
        var history = new UndoHistory();
        var failing = new FakeStep("failing") { Hold = Gate(), Fail = new InvalidOperationException("boom") };
        var other = new FakeStep("other");
        history.Push(other);
        history.Push(failing);

        var first = history.UndoAsync(Ct);
        var second = history.UndoAsync(Ct);
        failing.Hold.SetResult();

        await Assert.ThrowsAsync<InvalidOperationException>(() => first);
        Assert.NotNull(await second);
        Assert.True(history.Contains(failing));
        Assert.False(history.Contains(other));
    }

    [AvaloniaFact]
    public async Task Closing_waits_for_the_running_undo_and_drops_the_rest()
    {
        var history = new UndoHistory();
        var waiting = new FakeStep("waiting");
        var running = new FakeStep("running") { Hold = Gate(), Fail = new InvalidOperationException("boom") };
        history.Push(waiting);
        history.Push(running);
        var first = history.UndoAsync(Ct);
        var queued = history.UndoAsync(Ct);

        var closing = history.CloseAsync();
        Assert.False(closing.IsCompleted);
        running.Hold.SetResult();
        await closing;                            // a failed undo does not fail the close

        await Assert.ThrowsAsync<InvalidOperationException>(() => first);
        Assert.Null(await queued);
        Assert.Equal(0, waiting.Runs);
        Assert.False(history.CanUndo);            // the failed one is not put back either
        history.Push(new FakeStep("late"));
        Assert.False(history.CanUndo);
    }

    [AvaloniaFact]
    public async Task Ctrl_z_in_a_text_box_leaves_the_history_alone()
    {
        await using var p = await GridRefreshTests.Page.OpenAsync(2);
        var step = new FakeStep("tags");
        p.Library.Undo.Push(step);
        p.Search.Focus();
        Dispatcher.UIThread.RunJobs();

        p.Press(Key.Z, PhysicalKey.Z, RawInputModifiers.Control);
        await p.SettleAsync();
        Assert.Equal(0, step.Runs);

        p.ClickTile(0);
        Assert.True(p.Library.UndoCommand!.CanExecute(null));
        p.Press(Key.Z, PhysicalKey.Z, RawInputModifiers.Control);
        await p.PumpAsync(() => step.Runs == 1, "the undo");
        Assert.False(p.Library.UndoCommand.CanExecute(null));
    }

    [AvaloniaFact]
    public async Task Closing_waits_for_an_undo()
    {
        await using var p = await GridRefreshTests.Page.OpenAsync(2);
        var library = p.Library;
        var step = new FakeStep("tags") { Hold = Gate() };
        library.Undo.Push(new FakeStep("older"));
        library.Undo.Push(step);
        p.ClickTile(0);
        p.Press(Key.Z, PhysicalKey.Z, RawInputModifiers.Control);
        Assert.Equal(1, step.Runs);

        var closing = p.Shell.CloseLibraryAsync();
        await p.SettleAsync();
        Assert.False(closing.IsCompleted);
        Assert.False(library.Undo.CanUndo);
        step.Hold.SetResult();

        await p.PumpAsync(() => closing.IsCompleted, "the close");
    }

    [AvaloniaFact]
    public async Task Closing_during_a_trash_undo_waits_for_the_file_in_hand()
    {
        await using var p = await GridRefreshTests.Page.OpenAsync(2);
        var library = p.Library;
        var commands = p.Grid.Commands;
        p.Grid.Selection.SelectRange(0, 1);
        await commands.TrashSelectedAsync();
        Dispatcher.UIThread.RunJobs();
        var offer = p.Toasts.Shown[^1];
        using var release = new ManualResetEventSlim();
        var started = 0;
        commands.Moving = _ =>
        {
            Interlocked.Increment(ref started);
            release.Wait(TimeSpan.FromSeconds(30));
        };
        p.Press(Key.Z, PhysicalKey.Z, RawInputModifiers.Control);
        await p.PumpAsync(() => Volatile.Read(ref started) == 1, "the restore");
        var host = library.Host!;

        var closing = p.Shell.CloseLibraryAsync();
        await p.SettleAsync();
        Assert.False(closing.IsCompleted);
        var shown = p.Toasts.Shown.Count;
        release.Set();

        await p.PumpAsync(() => closing.IsCompleted, "the close");
        await closing;
        Assert.Equal(1, started);                        // the second file was not started
        Assert.Equal(shown, p.Toasts.Shown.Count);       // nothing of this library is said or offered afterwards
        Assert.False(p.Toasts.IsPending(offer));
        await p.Shell.OpenLibraryAsync(new HostOpenRequest(host.Session.Layout.LibraryRoot, false));
        await p.PumpAsync(() => p.Shell.CurrentPage is LibraryPageViewModel { Grid.Items.Count: 1 }, "the restored file");
    }
}
