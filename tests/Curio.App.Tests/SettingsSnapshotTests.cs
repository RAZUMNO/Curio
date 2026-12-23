using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Curio.App.Resources;
using Curio.App.ViewModels;
using Curio.App.Views;
using Curio.Data.Maintenance;
using Xunit;

namespace Curio.App.Tests;

public class SettingsSnapshotTests
{
    [AvaloniaFact]
    public async Task Settings_window()
    {
        await using var f = await SettingsFixture.CreateAsync();
        var vm = await f.OpenAsync();
        vm.TrashDays = "0";
        var window = new SettingsWindow { DataContext = vm };
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            var texts = window.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text).ToList();
            Assert.Contains(vm.FilesRoot, texts.Concat(window.GetVisualDescendants().OfType<TextBox>().Select(t => t.Text)));
            Assert.Contains(vm.Errors["TrashDays"], texts);
            Assert.Contains(vm.CacheSizesText, texts);
            Assert.False(window.FindControl<Button>("SaveButton")!.IsEffectivelyEnabled);
            var frame = Snapshots.Capture(window, "settings-window");
            Assert.True(Snapshots.DistinctColors(frame) >= 3);
        }
        finally
        {
            vm.TrashDays = "30";
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task Tab_goes_through_the_controls_in_visual_order()
    {
        await using var f = await SettingsFixture.CreateAsync();
        var vm = await f.OpenAsync();
        var window = new SettingsWindow { DataContext = vm };
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            vm.TrashDays = "31";   // Save enabled
            var order = new List<string>();
            for (var i = 0; i < 15; i++)
            {
                window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
                Dispatcher.UIThread.RunJobs();
                order.Add(((Control)window.FocusManager!.GetFocusedElement()!).Name ?? "?");
            }

            Assert.Equal(
            [
                "FilesRootBox", "MoveButton", "BackupBox", "BrowseButton", "TrashDaysBox", "RememberBox", "NearMatchBox",
                "PixelLimitBox", "CacheCapBox", "RebuildButton", "PlayBox", "PlayWhileScrollingBox", "CancelButton", "SaveButton", "FilesRootBox",
            ], order);
        }
        finally
        {
            vm.TrashDays = "30";
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task Escape_asks_before_changes_are_lost_and_Enter_saves()
    {
        await using var f = await SettingsFixture.CreateAsync();
        var vm = await f.OpenAsync();
        var owner = new Window();
        owner.Show();
        var window = new SettingsWindow { DataContext = vm };
        try
        {
            var closed = window.ShowDialog(owner);
            Dispatcher.UIThread.RunJobs();
            vm.TrashDays = "31";
            f.Dialogs.ConfirmAnswer = false;

            void Press(Key key, PhysicalKey physical)
            {
                window.KeyPress(key, RawInputModifiers.None, physical, null);
                Dispatcher.UIThread.RunJobs();
                if (!window.IsVisible) return;   // the key closed it
                window.KeyRelease(key, RawInputModifiers.None, physical, null);
                Dispatcher.UIThread.RunJobs();
            }

            Press(Key.Escape, PhysicalKey.Escape);
            Assert.True(window.IsVisible);
            Assert.Single(f.Dialogs.Confirms);

            window.FindControl<TextBox>("TrashDaysBox")!.Focus();
            Press(Key.A, PhysicalKey.A);   // the user is in the dialog: Enter is theirs
            vm.TrashDays = "32";
            Press(Key.Enter, PhysicalKey.Enter);
            await closed.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

            Assert.Equal(32, f.Host.Session.Settings.TrashDays);
            Assert.False(window.IsVisible);
        }
        finally
        {
            owner.Close();
        }
    }

    [AvaloniaFact]
    public async Task Closing_the_progress_window_cancels_the_move_and_leaves_it_open_to_say_so()
    {
        await using var f = await SettingsFixture.CreateAsync();
        var gate = new TaskCompletionSource<MoveResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var vm = new MoveFilesRootViewModel(f.Host, Path.Combine(f.Library.Tmp.Path, "to"),
            (_, _, _, ct) => gate.Task.WaitAsync(ct), ImmediateUiDispatcher.Instance);
        var run = vm.RunAsync(TestContext.Current.CancellationToken);
        var owner = new Window();
        owner.Show();
        var window = new MoveFilesRootDialog { DataContext = vm };
        try
        {
            var closed = window.ShowDialog(owner);
            Dispatcher.UIThread.RunJobs();

            window.Close();
            Assert.True(window.IsVisible);
            await run.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(Strings.MoveCancelled, vm.ResultText);
            Assert.False(window.FindControl<Button>("CancelButton")!.IsVisible);
            Assert.True(window.FindControl<Button>("CloseButton")!.IsVisible);

            window.Close();
            await closed.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        }
        finally
        {
            owner.Close();
        }
    }
}
