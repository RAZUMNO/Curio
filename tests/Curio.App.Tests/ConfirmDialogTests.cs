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
}
