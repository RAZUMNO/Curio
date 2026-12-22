using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Curio.App.Views;
using Xunit;

namespace Curio.App.Tests;

public class ConfirmDialogTests
{
    [AvaloniaFact]
    public async Task Escape_closes_the_dialog_with_false()
    {
        var owner = new MainWindow { DataContext = UiTestHarness.DemoShell(0) };
        owner.Show();
        var dialog = new ConfirmDialog("Restore", "Restore the newest backup?", "Restore");
        try
        {
            var answer = dialog.ShowDialog<bool?>(owner);
            Dispatcher.UIThread.RunJobs();
            Assert.True(dialog.IsVisible);

            dialog.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            Dispatcher.UIThread.RunJobs();

            Assert.False(await answer);
            Assert.False(dialog.IsVisible);
        }
        finally
        {
            owner.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_held_Enter_does_not_confirm_until_it_went_up(bool onTheButton)
    {
        var owner = new Window();
        owner.Show();
        var dialog = new ConfirmDialog("Restore", "Restore the newest backup?", "Restore");
        try
        {
            var answer = dialog.ShowDialog<bool?>(owner);
            Dispatcher.UIThread.RunJobs();
            if (onTheButton) dialog.FindControl<Button>("ConfirmButton")!.Focus();

            void Down()
            {
                if (!dialog.IsVisible) return;
                dialog.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                Dispatcher.UIThread.RunJobs();
            }

            Down();
            Down();
            Assert.True(dialog.IsVisible, "a repeat of the key that opened the dialog confirmed it");
            if (dialog.IsVisible) dialog.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            Down();

            Assert.True(await answer);
        }
        finally
        {
            owner.Close();
        }
    }
}
