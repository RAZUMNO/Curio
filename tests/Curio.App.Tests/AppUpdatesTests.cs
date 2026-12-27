using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Curio.App.Services;
using Curio.Data.Tests;
using Xunit;

namespace Curio.App.Tests;

/// <summary>What the app does with the updates: which updater, the start with the first window, the end at exit.</summary>
public sealed class AppUpdatesTests : IDisposable
{
    private readonly TempDir _tmp = new();
    private readonly FakeUpdater _updater = new();
    private readonly HandDelay _delay = new();

    public void Dispose() => _tmp.Dispose();

    private AppUpdates Wired(IAppUpdater updater) => new(updater,
        new AppSettingsStore(Path.Combine(_tmp.Path, "settings.json")), new FakeClock(1_700_000_000_000),
        ImmediateUiDispatcher.Instance, _delay.Delay);

    [Fact]
    public void A_demo_grid_gets_no_updater() => Assert.IsType<NoUpdater>(AppUpdates.UpdaterFor(demo: true));

    [AvaloniaFact]
    public async Task The_looks_start_once_when_the_window_shows()
    {
        var updates = Wired(_updater);
        var window = new Window();
        updates.StartWhenShown(window);
        Assert.Equal(0, _updater.Asked);

        window.Show();
        Dispatcher.UIThread.RunJobs();
        window.Hide();
        window.Show();
        Dispatcher.UIThread.RunJobs();

        var (span, _) = await _delay.NextAsync();
        Assert.Equal(TimeSpan.FromSeconds(30), span);
        Assert.Equal(1, _updater.Asked);
        Assert.False(_delay.AskedAgain);
        updates.Exit();
        window.Close();
    }

    [Fact]
    public async Task Exit_comes_back_while_a_look_hangs()
    {
        _updater.Offered = FakeUpdater.Offer(new Version(AppVersion.Current.Major, AppVersion.Current.Minor + 1, 0));
        _updater.DownloadGate = new();
        _updater.Deaf = true;
        var updates = Wired(_updater);
        var check = updates.Service.CheckNowAsync();
        await _updater.Downloading.Task.WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);

        await Task.Run(updates.Exit, TestContext.Current.CancellationToken)
            .WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);

        Assert.False(check.IsCompleted);
        _updater.DownloadGate.SetResult();
        await check.WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);
    }
}
