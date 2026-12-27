using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Curio.App.Services;
using Curio.App.ViewModels;
using Curio.App.Views;
using Curio.Data.Library;
using Xunit;

namespace Curio.App.Tests;

/// <summary>The two buttons of the updates under the keyboard, on the start page and in Settings.</summary>
public class UpdateKeyboardTests
{
    private static readonly Version Next = UpdateRig.Next;

    private static T Named<T>(Visual root, string name) where T : Control =>
        root.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);

    private static void Enter(Window window)
    {
        window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        Dispatcher.UIThread.RunJobs();
    }

    private static object? Focused(Window window) => window.FocusManager?.GetFocusedElement();

    private static async Task WaitForAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(20);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "timed out waiting");
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(5, TestContext.Current.CancellationToken);
        }

        Dispatcher.UIThread.RunJobs();
    }

    private static async Task WithStartPage(UpdateRig rig, Func<Window, Task> test)
    {
        var window = new MainWindow { DataContext = rig.Shell };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            await test(window);
        }
        finally
        {
            window.Close();
            await WaitForAsync(() => !window.IsVisible);
        }
    }

    private static async Task WithSettings(UpdateRig rig, Func<SettingsWindow, SettingsViewModel, Task> test)
    {
        await using var f = await SettingsFixture.CreateAsync();
        var vm = new SettingsViewModel(f.Host, f.Ui with { Updates = rig.Updates });
        await vm.SettledAsync();
        var window = new SettingsWindow { DataContext = vm };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            Named<ListBox>(window, "SectionList").SelectedIndex = 4;
            Dispatcher.UIThread.RunJobs();
            await test(window, vm);
        }
        finally
        {
            window.Close();
            await vm.CloseAsync();
        }
    }

    [AvaloniaFact]
    public async Task On_the_start_page_Enter_after_a_check_restarts()
    {
        await using var rig = new UpdateRig();
        rig.Updater.Offered = FakeUpdater.Offer(Next);
        await WithStartPage(rig, async window =>
        {
            Named<Button>(window, "CheckButton").Focus(NavigationMethod.Tab);
            Enter(window);
            await rig.Service.WhenIdle;
            Dispatcher.UIThread.RunJobs();

            Assert.Same(Named<Button>(window, "RestartButton"), Focused(window));
            // No release: Enter clicks on the way down, and the restart may have closed the window before the key is up.
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            await WaitForAsync(() => rig.Updater.Installed.Count == 1);
            Assert.Empty(rig.Dialogs.FolderTitles);
        });
    }

    [AvaloniaFact]
    public async Task On_the_start_page_a_withdrawn_version_hands_the_focus_to_the_check()
    {
        await using var rig = new UpdateRig();
        await rig.FindAsync(Next);
        await WithStartPage(rig, async window =>
        {
            Named<Button>(window, "RestartButton").Focus(NavigationMethod.Tab);
            rig.Updater.Offered = null;
            await rig.CheckAsync();

            Assert.Same(Named<Button>(window, "CheckButton"), Focused(window));
        });
    }

    [AvaloniaFact]
    public async Task In_Settings_Enter_after_a_check_checks_again_and_does_not_save()
    {
        await using var rig = new UpdateRig();
        rig.Updater.Offered = FakeUpdater.Offer(Next);
        await WithSettings(rig, async (window, vm) =>
        {
            var check = Named<Button>(window, "CheckButton");
            // Not the Enter that opened the window: that one is held back.
            var later = Environment.TickCount64 + 60_000;
            window.Enter.Now = () => later;
            check.Focus(NavigationMethod.Tab);
            Enter(window);
            await rig.Service.WhenIdle;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(Next, rig.Service.Ready?.Version);

            Assert.Same(check, Focused(window));
            Enter(window);
            await rig.Service.WhenIdle;
            Assert.Equal(2, rig.Updater.Finds.Count);
            Assert.True(window.IsVisible);
        });
    }

    [AvaloniaFact]
    public async Task In_Settings_a_withdrawn_version_hands_the_focus_to_the_check()
    {
        await using var rig = new UpdateRig();
        await rig.FindAsync(Next);
        await WithSettings(rig, async (window, vm) =>
        {
            Named<Button>(window, "RestartButton").Focus(NavigationMethod.Tab);
            rig.Updater.Offered = null;
            await rig.CheckAsync();

            Assert.Same(Named<Button>(window, "CheckButton"), Focused(window));
        });
    }

    [AvaloniaFact]
    public async Task With_a_version_ready_Settings_offers_both_and_Restart_is_at_the_edge()
    {
        await using var rig = new UpdateRig(stored: s => s with { GetUpdates = false });
        await rig.FindAsync(Next);
        await WithSettings(rig, (window, vm) =>
        {
            var check = Named<Button>(window, "CheckButton");
            var restart = Named<Button>(window, "RestartButton");
            Assert.True(check.IsEffectivelyVisible);
            Assert.True(restart.IsEffectivelyVisible);
            window.UpdateLayout();
            double Left(Control c) => c.TranslatePoint(default, window)!.Value.X;
            Assert.True(Left(restart) >= Left(check) + check.Bounds.Width, "Restart now is not at the edge");
            return Task.CompletedTask;
        });
    }

    [AvaloniaTheory]
    [InlineData("ready")]
    [InlineData("failed")]
    [InlineData("not-installed-version")]
    public async Task The_start_page_offers_what_fits_the_state(string state)
    {
        await using var rig = new UpdateRig(stored: state == "not-installed-version"
            ? s => s with { UpdateTried = Curio.Core.Updates.ReleaseVersion.Text(Next) }
            : null);
        await rig.FindAsync(Next);
        if (state == "failed")
        {
            rig.Updater.FindFails = new Curio.Online.Updates.UpdateException(Curio.Online.Updates.UpdateProblem.Offline);
            await rig.CheckAsync();
        }

        await WithStartPage(rig, window =>
        {
            Assert.True(Named<Button>(window, "RestartButton").IsEffectivelyVisible);
            Assert.Equal(state != "ready", Named<Button>(window, "CheckButton").IsEffectivelyVisible);
            return Task.CompletedTask;
        });
    }

    [AvaloniaFact]
    public async Task Restart_now_keeps_the_focus_while_the_restart_is_asked_for()
    {
        await using var rig = new UpdateRig();
        await rig.FindAsync(Next);
        var asking = new TaskCompletionSource<string?>();
        using var updates = new UpdatesViewModel(rig.Service, rig.Library.Clock, new FakeToastService(), () => asking.Task,
            NoWebPages.Instance);
        var view = new StartPage { DataContext = new StartPageViewModel(rig.Dialogs, _ => Task.CompletedTask) { Updates = updates } };
        var window = new Window { Content = view };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        var restart = Named<Button>(window, "RestartButton");
        restart.Focus(NavigationMethod.Tab);

        Enter(window);

        Assert.True(restart.IsEffectivelyEnabled);
        Assert.Same(restart, Focused(window));
        asking.SetResult(null);
        window.Close();
    }

    [AvaloniaTheory]
    [InlineData("start")]
    [InlineData("settings")]
    public async Task A_version_withdrawn_between_two_notifications_hands_the_focus_to_the_check(string place)
    {
        var ui = new HeldUiDispatcher();
        await using var rig = new UpdateRig(dispatcher: ui);
        await rig.FindAsync(Next);
        await WithPlace(rig, place, async window =>
        {
            Named<Button>(window, "RestartButton").Focus(NavigationMethod.Tab);

            await ChangeBetweenNotificationsAsync(rig, ui, offered: null);

            Assert.Same(Named<Button>(window, "CheckButton"), Focused(window));
        });
    }

    // In Settings "Check now" stays, so only the focus must too.
    [AvaloniaTheory]
    [InlineData("start", "RestartButton")]
    [InlineData("settings", "CheckButton")]
    public async Task A_version_found_between_two_notifications_keeps_the_focus_on_a_button(string place, string expected)
    {
        var ui = new HeldUiDispatcher();
        await using var rig = new UpdateRig(dispatcher: ui);
        await WithPlace(rig, place, async window =>
        {
            Named<Button>(window, "CheckButton").Focus(NavigationMethod.Tab);

            await ChangeBetweenNotificationsAsync(rig, ui, FakeUpdater.Offer(Next));

            Assert.True(Named<Button>(window, "RestartButton").IsEffectivelyVisible);
            Assert.Same(Named<Button>(window, expected), Focused(window));
        });
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task One_round_of_notifications_shows_one_state(bool withdrawn)
    {
        var ui = new HeldUiDispatcher();
        await using var rig = new UpdateRig(dispatcher: ui);
        if (withdrawn) await rig.FindAsync(Next);
        var updates = rig.Updates;
        (bool, bool, bool, bool, string) Seen() => (updates.ShowRestart, updates.ShowStartCheck, updates.CanRestart,
            updates.RestartCommand.CanExecute(null), updates.StateText);
        var before = Seen();
        var seen = new List<(bool, bool, bool, bool, string)>();
        // Every notification of the round after the change, the change included.
        var changed = false;
        updates.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(updates.Announce) && !changed)
            {
                changed = true;
                ui.Holding = true;
                rig.Updater.Offered = withdrawn ? null : FakeUpdater.Offer(Next);
                OnWorker(rig.Service.CheckNowAsync);
            }

            if (ui.Holding) seen.Add(Seen());
        };

        await RoundAsync(rig);

        Assert.NotEmpty(seen);
        Assert.All(seen, state => Assert.Equal(before, state));
        ui.Release();
        Assert.Equal(!withdrawn, updates.ShowRestart);
    }

    [AvaloniaFact]
    public void A_focused_button_that_is_disabled_hands_the_focus_to_the_other()
    {
        var first = new Button();
        var second = new Button();
        FocusPair.Keep(first, second);
        var window = new Window { Content = new StackPanel { Children = { first, second } } };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        first.Focus(NavigationMethod.Tab);

        first.IsEnabled = false;
        Dispatcher.UIThread.RunJobs();

        Assert.Same(second, Focused(window));
        window.Close();
    }

    private static Task WithPlace(UpdateRig rig, string place, Func<Window, Task> test) => place == "start"
        ? WithStartPage(rig, test)
        : WithSettings(rig, (window, _) => test(window));

    // Every property is told once more, with nothing changed.
    private static async Task RoundAsync(UpdateRig rig)
    {
        await rig.Service.ReadSettingsAsync();
        Dispatcher.UIThread.RunJobs();
    }

    // As a worker does it: the service changes in the middle of a round of notifications, and says so only later.
    private static async Task ChangeBetweenNotificationsAsync(UpdateRig rig, HeldUiDispatcher ui,
        Curio.Online.Updates.ReleaseOffer? offered)
    {
        var changed = false;
        rig.Updates.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(UpdatesViewModel.ShowRestart) || changed) return;
            changed = true;
            ui.Holding = true;
            rig.Updater.Offered = offered;
            OnWorker(rig.Service.CheckNowAsync);
        };

        await RoundAsync(rig);
        Assert.True(changed);
        ui.Release();
    }

    private static void OnWorker(Func<Task> work) =>
        Assert.True(Task.Run(work).Wait(TimeSpan.FromSeconds(20)), "timed out waiting");

    /// <summary>As <see cref="UiThreadDispatcher"/>, but what is posted while holding waits for the test.</summary>
    private sealed class HeldUiDispatcher : IUiDispatcher
    {
        private readonly System.Collections.Concurrent.ConcurrentQueue<Action> _held = new();

        public volatile bool Holding;

        public void Post(Action action)
        {
            if (Holding) _held.Enqueue(action);
            else UiThreadDispatcher.Instance.Post(action);
        }

        public void Release()
        {
            // What the round itself left to do runs first.
            Dispatcher.UIThread.RunJobs();
            Holding = false;
            while (_held.TryDequeue(out var action)) action();
            Dispatcher.UIThread.RunJobs();
        }
    }
}
