using Curio.App.Services;
using Curio.App.ViewModels;
using Xunit;

namespace Curio.App.Tests;

public class ToastHostTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    /// <summary>A <see cref="ToastHostViewModel"/> delay the test releases one wait at a time.</summary>
    private sealed class ControlledDelay
    {
        private readonly Queue<TaskCompletionSource> _waiting = new();
        private readonly SemaphoreSlim _waitingSignal = new(0);
        private readonly List<TimeSpan> _spans = [];

        public IReadOnlyList<TimeSpan> Spans
        {
            get
            {
                lock (_spans) return [.. _spans];
            }
        }

        public async Task WaitAsync(TimeSpan span, CancellationToken ct)
        {
            var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (_spans) _spans.Add(span);
            lock (_waiting) _waiting.Enqueue(tcs);
            _waitingSignal.Release();
            using var cancel = ct.Register(() => tcs.TrySetCanceled(ct));
            await tcs.Task;
        }

        /// <summary>Waits until the host asked for a delay.</summary>
        public Task NextWaitAsync() => _waitingSignal.WaitAsync(Timeout);

        public void Release()
        {
            lock (_waiting)
            {
                // Waits whose toast left the screen were cancelled: the oldest one still waiting is released.
                while (_waiting.Count > 0)
                {
                    if (_waiting.Dequeue().TrySetResult()) return;
                }
            }
        }
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + Timeout;
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "timed out waiting for the toast host");
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }
    }

    [Fact]
    public async Task Shows_one_at_a_time_in_order()
    {
        var delay = new ControlledDelay();
        var host = new ToastHostViewModel(ImmediateUiDispatcher.Instance, delay.WaitAsync);

        host.Show(new ToastMessage("first", []));
        Assert.Equal("first", host.Current!.Text);
        Assert.Equal(TimeSpan.FromSeconds(6), Assert.Single(delay.Spans));
        host.Show(new ToastMessage("second", []));
        host.Show(new ToastMessage("third", []));
        Assert.Equal("first", host.Current!.Text);

        delay.Release();
        await WaitUntilAsync(() => host.Current?.Text == "second");

        host.Current!.CloseCommand.Execute(null);
        await WaitUntilAsync(() => host.Current?.Text == "third");

        await delay.NextWaitAsync();
        delay.Release();
        await WaitUntilAsync(() => host.Current is null);
    }

    [Fact]
    public async Task Hides_plain_toast_after_6s()
    {
        var delay = new ControlledDelay();
        var host = new ToastHostViewModel(ImmediateUiDispatcher.Instance, delay.WaitAsync);

        host.Show(new ToastMessage("plain", []));

        Assert.Equal("plain", host.Current!.Text);
        Assert.True(host.HasCurrent);
        await delay.NextWaitAsync();
        Assert.Equal(TimeSpan.FromSeconds(6), Assert.Single(delay.Spans));
        delay.Release();
        await WaitUntilAsync(() => host.Current is null);
        Assert.False(host.HasCurrent);
    }

    [Fact]
    public async Task Keeps_toast_with_actions()
    {
        var delay = new ControlledDelay();
        var host = new ToastHostViewModel(ImmediateUiDispatcher.Instance, delay.WaitAsync);
        var ran = false;

        host.Show(new ToastMessage("with action", [new ToastAction("Show report", () => { ran = true; return Task.CompletedTask; })]));
        var toast = host.Current!;
        Assert.True(toast.HasActions);
        Assert.Equal("Show report", Assert.Single(toast.Actions).Label);

        await Task.Delay(50, TestContext.Current.CancellationToken);   // well past any delay the host would have asked for
        Assert.Empty(delay.Spans);
        Assert.Same(toast, host.Current);

        await toast.Actions[0].RunCommand.ExecuteAsync(null);

        Assert.True(ran);
        await WaitUntilAsync(() => host.Current is null);
    }

    [Fact]
    public void Close_hides_the_current_toast()
    {
        var delay = new ControlledDelay();
        var host = new ToastHostViewModel(ImmediateUiDispatcher.Instance, delay.WaitAsync);

        host.Show(new ToastMessage("with action", [new ToastAction("Go", () => Task.CompletedTask)]));
        host.Current!.CloseCommand.Execute(null);

        Assert.Null(host.Current);
    }

    [Fact]
    public async Task A_throwing_action_shows_a_toast_with_the_message()
    {
        var delay = new ControlledDelay();
        var host = new ToastHostViewModel(ImmediateUiDispatcher.Instance, delay.WaitAsync);
        host.Show(new ToastMessage("with action",
            [new ToastAction("Go", () => Task.FromException(new InvalidOperationException("disk full")))]));
        var toast = host.Current!;

        await toast.Actions[0].RunCommand.ExecuteAsync(null);   // must not throw

        await WaitUntilAsync(() => host.Current?.Text != "with action");
        Assert.Contains("disk full", host.Current!.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Closing_the_toast_while_its_action_runs_does_not_close_the_next_toast()
    {
        var delay = new ControlledDelay();
        var host = new ToastHostViewModel(ImmediateUiDispatcher.Instance, delay.WaitAsync);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        host.Show(new ToastMessage("with action", [new ToastAction("Go", () => gate.Task)]));
        var toast = host.Current!;

        var running = toast.Actions[0].RunCommand.ExecuteAsync(null);
        Assert.False(running.IsCompleted);
        toast.CloseCommand.Execute(null);          // the user closes the toast while its action runs
        host.Show(new ToastMessage("next", []));
        Assert.Equal("next", host.Current!.Text);

        gate.TrySetResult();
        await running;

        Assert.Equal("next", host.Current!.Text);  // the action's end did not close the next toast
    }

    private static ToastMessage Undo(string text) => new(text, [new ToastAction("Undo", () => Task.CompletedTask)]);

    private static ToastMessage Report(string text) => new(text, [new ToastAction("Show report", () => Task.CompletedTask)]) { IsReport = true };

    [Fact]
    public void An_undo_toast_takes_the_screen_from_a_report_which_comes_back()
    {
        var host = new ToastHostViewModel(ImmediateUiDispatcher.Instance, new ControlledDelay().WaitAsync);
        host.Show(Report("report"));

        host.Show(Undo("undo"));

        Assert.Equal("undo", host.Current!.Text);
        host.Current.CloseCommand.Execute(null);
        Assert.Equal("report", host.Current!.Text);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_plain_toast_takes_the_screen_from_a_sticky_one(bool report)
    {
        var host = new ToastHostViewModel(ImmediateUiDispatcher.Instance, new ControlledDelay().WaitAsync);
        host.Show(report ? Report("sticky") : Undo("sticky"));

        host.Show(new ToastMessage("failed", []));

        Assert.Equal("failed", host.Current!.Text);
        host.Current.CloseCommand.Execute(null);
        Assert.Equal("sticky", host.Current!.Text);
    }

    [Fact]
    public async Task A_report_waiting_behind_an_undo_gets_its_turn_after_six_seconds()
    {
        var delay = new ControlledDelay();
        var host = new ToastHostViewModel(ImmediateUiDispatcher.Instance, delay.WaitAsync);
        var undo = Undo("undo");
        host.Show(undo);
        Assert.Empty(delay.Spans);   // nothing waits: it stays

        host.Show(Report("report"));
        Assert.Equal("undo", host.Current!.Text);
        delay.Release();

        await WaitUntilAsync(() => host.Current?.Text == "report");
        Assert.True(host.IsPending(undo));
        host.Current!.CloseCommand.Execute(null);
        Assert.Equal("undo", host.Current!.Text);
    }

    [Fact]
    public void Only_the_newest_report_is_kept()
    {
        var host = new ToastHostViewModel(ImmediateUiDispatcher.Instance, new ControlledDelay().WaitAsync);
        var first = Report("first");
        host.Show(first);
        host.Show(Report("second"));

        Assert.Equal("second", host.Current!.Text);
        Assert.False(host.IsPending(first));
        host.Current.CloseCommand.Execute(null);
        Assert.Null(host.Current);
    }

    [Fact]
    public void A_late_post_shows_what_is_current_now()
    {
        var ui = new ReversingUiDispatcher();
        var host = new ToastHostViewModel(ui, new ControlledDelay().WaitAsync);
        host.Show(Report("first"));
        host.Show(Undo("second"));

        ui.RunNewestFirst();   // two threads posted in the other order than they changed the queue

        Assert.Equal("second", host.Current!.Text);
    }

    private sealed class ReversingUiDispatcher : IUiDispatcher
    {
        private readonly Stack<Action> _posted = new();

        public void Post(Action action) => _posted.Push(action);

        public void RunNewestFirst()
        {
            while (_posted.TryPop(out var action)) action();
        }
    }
}
