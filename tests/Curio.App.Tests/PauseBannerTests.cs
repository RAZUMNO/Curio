using Avalonia.Headless.XUnit;
using Curio.App.Resources;
using Curio.App.Services;
using Curio.App.ViewModels;
using Curio.Data.Import;
using Curio.Data.Thumbs;
using Xunit;

namespace Curio.App.Tests;

public class PauseBannerTests
{
    private static async Task<(ImportFixture Fixture, LibraryHost Host)> OpenAsync()
    {
        var f = new ImportFixture();
        await f.OpenAsync();
        return (f, f.Page.Host!);
    }

    private static BannerViewModel Banner(ImportFixture f, string text) => Assert.Single(f.Shell.Banners, b => b.Text == text);

    [AvaloniaTheory]
    [InlineData("disk_full")]
    [InlineData("store_error")]
    public async Task Pause_banner_resumes(string reason)
    {
        var (f, host) = await OpenAsync();
        await using var _ = f;
        var text = reason == "disk_full" ? Strings.BannerPauseDiskFull : Strings.BannerPauseStoreError;

        host.Scheduler.Pause(ImportPipeline.JobType, reason);
        var resume = Assert.Single(Banner(f, text).Actions);
        Assert.Equal(Strings.BannerResume, resume.Label);
        await resume.RunCommand.ExecuteAsync(null);

        Assert.False(host.Scheduler.IsPaused(ImportPipeline.JobType));
        Assert.DoesNotContain(f.Shell.Banners, b => b.Text == text);
    }

    [AvaloniaFact]
    public async Task A_thumbnail_rebuild_paused_by_the_database_has_its_own_banner()
    {
        var (f, host) = await OpenAsync();
        await using var _ = f;

        host.Scheduler.Pause(ThumbnailService.RebuildJobType, "store_error");
        var resume = Assert.Single(Banner(f, Strings.BannerPauseRebuildStoreError).Actions);
        await resume.RunCommand.ExecuteAsync(null);

        Assert.False(host.Scheduler.IsPaused(ThumbnailService.RebuildJobType));
        Assert.DoesNotContain(f.Shell.Banners, b => b.Text == Strings.BannerPauseRebuildStoreError);
    }

    [AvaloniaFact]
    public async Task Preview_loops_paused_by_the_database_have_their_own_banner()
    {
        var (f, host) = await OpenAsync();
        await using var _ = f;

        host.Scheduler.Pause(PreviewLoopJob.JobType, "store_error");
        var resume = Assert.Single(Banner(f, Strings.BannerPauseLoopStoreError).Actions);
        await resume.RunCommand.ExecuteAsync(null);

        Assert.False(host.Scheduler.IsPaused(PreviewLoopJob.JobType));
        Assert.DoesNotContain(f.Shell.Banners, b => b.Text == Strings.BannerPauseLoopStoreError);
    }

    [AvaloniaFact]
    public async Task Banner_goes_when_resumed_elsewhere_and_comes_back_on_the_next_pause()
    {
        var (f, host) = await OpenAsync();
        await using var _ = f;

        host.Scheduler.Pause(ImportPipeline.JobType, "disk_full");
        host.Scheduler.Resume(ImportPipeline.JobType);
        Assert.DoesNotContain(f.Shell.Banners, b => b.Text == Strings.BannerPauseDiskFull);
        host.Scheduler.Pause(ImportPipeline.JobType, "disk_full");

        Banner(f, Strings.BannerPauseDiskFull);
    }

    [AvaloniaFact]
    public async Task A_type_already_paused_when_the_library_opens_has_its_banner()
    {
        await using var f = new ImportFixture();
        var open = f.Shell.OpenForTests!;
        f.Shell.OpenForTests = async (request, progress, ct) =>
        {
            var host = await open(request, progress, ct);
            host.Scheduler.Pause(ImportPipeline.JobType, "disk_full");
            return host;
        };

        await f.OpenAsync();

        Banner(f, Strings.BannerPauseDiskFull);
    }

    [AvaloniaFact]
    public async Task A_stale_pause_notice_adds_no_banner()
    {
        var (f, _) = await OpenAsync();
        await using var __ = f;

        f.Shell.AddBanner(new PauseNotice(ImportPipeline.JobType, "disk_full"));

        Assert.DoesNotContain(f.Shell.Banners, b => b.Actions.Any(a => a.Label == Strings.BannerResume));
    }

    [AvaloniaFact]
    public async Task An_unavailable_files_root_replaces_the_banner_with_none()
    {
        var (f, host) = await OpenAsync();
        await using var _ = f;

        host.Scheduler.Pause(ImportPipeline.JobType, "files_root_unavailable");

        Assert.DoesNotContain(f.Shell.Banners, b => b.Actions.Any(a => a.Label == Strings.BannerResume));
    }
}
