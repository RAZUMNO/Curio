using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Curio.App.Resources;
using Curio.App.Services;
using Curio.App.ViewModels;
using Curio.App.Views;
using Curio.Data.Library;
using Curio.Data.Tests;
using Xunit;

namespace Curio.App.Tests;

/// <summary>
/// The window must never close while the library is still being disposed ("Close library", "Open another", a backup
/// restore): a real <see cref="MainWindow"/> with a real host whose "dispose.library" step waits on a gate.
/// </summary>
public class ShellCloseTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + Timeout;
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "timed out waiting for the window");
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(5, TestContext.Current.CancellationToken);
        }

        Dispatcher.UIThread.RunJobs();
    }

    private static (MainWindow Window, ShellViewModel Shell, StepLog Steps, ManualResetEventSlim Gate) ShowWindowWithGate(HostFixture fixture, TempDir tmp)
    {
        var steps = new StepLog();
        var gate = new ManualResetEventSlim(false);
        steps.At("dispose.library", () => gate.Wait(TimeSpan.FromSeconds(30)));
        var platform = fixture.Platform();
        var shell = UiTestHarness.Shell(new AppSettingsStore(Path.Combine(tmp.Path, "settings.json")), platform);
        shell.OpenForTests = (r, p, ct) => LibraryHost.OpenAsync(r, platform, p, ct, fixture.Options(steps));
        var window = new MainWindow { DataContext = shell };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        return (window, shell, steps, gate);
    }

    [AvaloniaFact]
    public async Task Close_library_keeps_the_window_open_until_the_dispose_ended()
    {
        using var f = new HostFixture();
        using var tmp = new TempDir();
        var steps = new StepLog();
        using var gate = new ManualResetEventSlim(false);
        steps.At("dispose.library", () => gate.Wait(TimeSpan.FromSeconds(30)));
        var shell = UiTestHarness.Shell(new AppSettingsStore(Path.Combine(tmp.Path, "settings.json")), f.Platform());
        shell.OpenForTests = (r, p, ct) => LibraryHost.OpenAsync(r, f.Platform(), p, ct, f.Options(steps));
        var window = new MainWindow { DataContext = shell };
        var closed = false;
        window.Closed += (_, _) => closed = true;
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            await shell.OpenLibraryAsync(new HostOpenRequest(f.Root, true));
            var page = Assert.IsType<LibraryPageViewModel>(shell.CurrentPage);

            var closing = shell.CloseLibraryAsync();
            await WaitUntilAsync(() => !shell.HasLibrary);
            Assert.True(shell.NeedsCloseConfirmation);               // the dispose is still running
            Assert.Equal(Strings.StatusClosing, page.ActivityText);  // the status bar says so

            window.Close();
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(30, TestContext.Current.CancellationToken);
            Dispatcher.UIThread.RunJobs();
            Assert.False(closed, "the window closed while the library was still being disposed");
            Assert.True(shell.NeedsCloseConfirmation);

            gate.Set();
            await closing;
            await WaitUntilAsync(() => closed);
            Assert.Equal(1, steps.Steps.Count(s => s == "dispose.library"));
        }
        finally
        {
            gate.Set();
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task A_window_closed_twice_waits_for_the_dispose_and_disposes_the_host_once()
    {
        using var f = new HostFixture();
        using var tmp = new TempDir();
        var (window, shell, steps, gate) = ShowWindowWithGate(f, tmp);
        var closed = false;
        window.Closed += (_, _) => closed = true;
        try
        {
            await shell.OpenLibraryAsync(new HostOpenRequest(Path.Combine(tmp.Path, "lib"), true));
            Assert.IsType<LibraryPageViewModel>(shell.CurrentPage);

            window.Close();
            window.Close();   // a second close request while disposing is ignored
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(30, TestContext.Current.CancellationToken);
            Dispatcher.UIThread.RunJobs();
            Assert.False(closed, "the window closed while the library was still being disposed");
            Assert.True(shell.NeedsCloseConfirmation);

            gate.Set();
            await WaitUntilAsync(() => closed);
            Assert.Equal(1, steps.Steps.Count(s => s == "dispose.library"));
            Assert.False(shell.HasLibrary);
        }
        finally
        {
            gate.Set();
            window.Close();
        }
    }
}
