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

    private static async Task WithStartPage(UpdateRig rig, Func<MainWindow, Task> test)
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
            Enter(window);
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
}
