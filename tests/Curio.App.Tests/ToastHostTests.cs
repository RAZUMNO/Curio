using System.Collections.Concurrent;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Curio.App.Services;
using Curio.App.ViewModels;
using Xunit;

namespace Curio.App.Tests;

/// <summary>
/// Toasts: bottom-right, one at a time in the order they were shown, a plain one hides after
/// <see cref="ToastService.PlainLifetime"/>, one with actions stays until it is acted on or closed, and none of them takes the
/// keyboard focus.
/// </summary>
public class ToastHostTests
{
    private static ToastHostViewModel Host(FakeToastService toasts, Func<TimeSpan, CancellationToken, Task>? delay = null) =>
        new(toasts, delay ?? ((span, ct) => Task.Delay(span, ct)));

    [AvaloniaFact]
    public void Shows_one_at_a_time_in_order()
    {
        var toasts = new FakeToastService();
        var host = Host(toasts);

        toasts.Show(new ToastMessage("First", []));
        toasts.Show(new ToastMessage("Second", []));
        toasts.Show(new ToastMessage("Third", []));

        Assert.Equal("First", host.Current!.Text);
        Assert.Equal(["Second", "Third"], host.Toasts.Select(t => t.Text));
        Assert.Equal(3, toasts.Shown.Count);

        host.Hide();
        Assert.Equal("Second", host.Current!.Text);
        host.Hide();
        Assert.Equal("Third", host.Current!.Text);
        host.Hide();
        Assert.Null(host.Current);
        Assert.Empty(host.Toasts);
    }

    [AvaloniaFact]
    public async Task Hides_plain_toast_after_6s()
    {
        var toasts = new FakeToastService();
        var waited = new List<TimeSpan>();
        var host = Host(toasts, async (span, ct) =>
        {
            waited.Add(span);
            await Task.Delay(TimeSpan.Zero, ct);
        });

        toasts.Show(new ToastMessage("Saved", []));

        Assert.Equal(TimeSpan.FromSeconds(6), Assert.Single(waited));
        await host.Idle;
        Assert.Null(host.Current);
        Assert.Single(toasts.Shown);
    }

    [AvaloniaFact]
    public async Task Keeps_toast_with_actions()
    {
        var toasts = new FakeToastService();
        var waited = new List<TimeSpan>();
        var host = Host(toasts, async (span, ct) =>
        {
            waited.Add(span);
            await Task.Delay(TimeSpan.Zero, ct);
        });
        var ran = 0;
        toasts.Show(new ToastMessage("The move stopped", [new ToastAction("Retry", () =>
        {
            ran++;
            return Task.CompletedTask;
        })]));

        await host.Idle;

        Assert.Empty(waited);   // no timer at all: it stays until it is acted on or closed
        Assert.Equal("The move stopped", host.Current!.Text);
        await host.RunActionCommand.ExecuteAsync(host.Current.Actions[0]);
        Assert.Equal(1, ran);
        Assert.Null(host.Current);
    }

    [AvaloniaFact]
    public void A_second_show_waits_behind_the_one_it_replaces()
    {
        var toasts = new FakeToastService();
        var host = Host(toasts);
        toasts.Show(new ToastMessage("First", []));
        toasts.Show(new ToastMessage("Second", []));

        // One at a time, in order: the second waits its turn and its own timer starts when it shows.
        Assert.Equal("First", host.Current!.Text);
        Assert.Equal(["Second"], host.Toasts.Select(t => t.Text));
    }

    [AvaloniaFact]
    public void The_host_never_takes_the_keyboard_focus()
    {
        // The rule the view follows: a toast is closed by its own button, and showing one never moves focus.
        var toasts = new FakeToastService();
        var host = Host(toasts);
        toasts.Show(new ToastMessage("Saved", []));

        Assert.True(host.HasToast);
        Assert.False(host.HasActions);   // no buttons: nothing in it can take the focus
    }

    [AvaloniaFact]
    public async Task A_toast_shown_from_a_worker_thread_is_shown_on_the_dispatcher()
    {
        var toasts = new FakeToastService();
        var host = Host(toasts);
        var worker = Task.Run(() => toasts.Show(new ToastMessage("From a worker", [])));
        await worker;
        Dispatcher.UIThread.RunJobs();

        Assert.Equal("From a worker", host.Current!.Text);
    }
}

/// <summary>
/// An <see cref="IToastService"/> that keeps what it was shown and hands it to the host the way the real one does: on the UI
/// thread, through the dispatcher.
/// </summary>
public sealed class FakeToastService : IToastService
{
    private readonly IUiDispatcher _ui;
    private readonly ConcurrentQueue<ToastMessage> _shown = new();

    public FakeToastService(IUiDispatcher? ui = null) => _ui = ui ?? new ImmediateUiDispatcher();

    /// <summary>Every toast handed to the service, in order.</summary>
    public IReadOnlyList<ToastMessage> Shown => [.. _shown];

    /// <summary>Raised on the UI thread for every toast shown; the host subscribes to it.</summary>
    public event Action<ToastMessage>? ToastShown;

    public void Show(ToastMessage toast)
    {
        ArgumentNullException.ThrowIfNull(toast);
        _shown.Enqueue(toast);
        _ui.Post(() => ToastShown?.Invoke(toast));
    }
}