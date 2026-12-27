using Curio.App.Services;
using Curio.Data.Tests;
using Curio.Online.Updates;

namespace Curio.App.Tests;

/// <summary>
/// Two open windows are two programs: each has its own <see cref="UpdateService"/>, over one settings file and one
/// packages folder. What the other one did counts when this one closes, restarts or has its hourly turn.
/// </summary>
public sealed partial class VelopackUpdaterTests
{
    private readonly List<UpdateService> _windows = [];

    private AppSettingsStore SharedSettings() => new(Path.Combine(_root, "settings.json"));

    // A window that was open before anything was downloaded, unless the test says otherwise.
    private UpdateService OpenWindow(HandDelay? delay = null)
    {
        var window = new UpdateService(Updater(), SharedSettings(), new FakeClock(1_700_000_000_000),
            ImmediateUiDispatcher.Instance, (delay ?? new HandDelay()).Delay);
        _windows.Add(window);
        return window;
    }

    private async Task CloseWindows()
    {
        foreach (var window in _windows) await window.DisposeAsync();
    }

    [Fact]
    public async Task Updates_switched_off_in_one_window_count_when_the_other_one_closes()
    {
        await Download(Updater());
        var a = OpenWindow();
        var b = OpenWindow();
        await b.CheckNowAsync();

        await a.SetAutomaticAsync(false);

        Assert.Equal(UpdateProblem.NotInstalled, await b.InstallAsync(restart: false, Ct));
        Assert.Empty(_process.Started);
        Assert.False(b.Automatic);
        await CloseWindows();
    }

    [Fact]
    public async Task A_version_that_one_window_downloaded_is_installed_by_the_last_one()
    {
        var a = OpenWindow();
        var b = OpenWindow();

        await a.CheckNowAsync();

        Assert.True(b.MayInstallOnClose);
        Assert.Null(await b.InstallAsync(restart: false, Ct));
        Assert.Single(_process.Started);
        await CloseWindows();
    }

    [Fact]
    public async Task A_version_that_one_window_discarded_is_not_ready_in_the_other_before_a_restart()
    {
        var a = OpenWindow();
        await a.CheckNowAsync();
        var b = OpenWindow();
        await b.CheckNowAsync();
        Assert.NotNull(b.Ready);
        _github.Releases();
        await a.CheckNowAsync();

        Assert.Equal(UpdateProblem.Damaged, await b.CheckReadyAsync());

        Assert.Null(b.Ready);
        Assert.Equal(new UpdateState(UpdatePhase.Idle), b.State);
        Assert.False(b.MayInstallOnClose);
        await CloseWindows();
    }

    [Fact]
    public async Task A_version_that_one_window_tried_is_not_tried_again_by_the_other_one_on_close()
    {
        var a = OpenWindow();
        var b = OpenWindow();
        await a.CheckNowAsync();
        SharedSettings().Update(s => s with { UpdateTried = "0.2.0" });

        Assert.Equal(UpdateProblem.NotInstalled, await b.InstallAsync(restart: false, Ct));
        Assert.Empty(_process.Started);

        // Restart now still does.
        Assert.Null(await b.InstallAsync(restart: true, Ct));
        Assert.Single(_process.Started);
        await CloseWindows();
    }

    [Fact]
    public async Task The_hourly_turn_of_one_window_sees_what_the_other_one_did()
    {
        var delay = new HandDelay();
        var a = OpenWindow();
        await a.CheckNowAsync();
        var b = OpenWindow(delay);
        b.Start();
        var (_, wait) = await delay.NextAsync();
        wait.SetResult();
        (_, wait) = await delay.NextAsync();
        Assert.NotNull(b.Ready);

        await a.SetAutomaticAsync(false);
        _github.Releases();
        await a.CheckNowAsync();
        wait.SetResult();
        await delay.NextAsync();

        Assert.False(b.Automatic);
        Assert.Null(b.Ready);
        Assert.Equal(new UpdateState(UpdatePhase.Idle), b.State);
        await CloseWindows();
    }
}
