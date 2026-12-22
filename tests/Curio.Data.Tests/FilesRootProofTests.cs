using Curio.Data.Library;
using Curio.Data.Maintenance;

namespace Curio.Data.Tests;

/// <summary>A files folder that goes away while the library is open (batch-3 finding T21-a): nothing is taken for missing.</summary>
public class FilesRootProofTests
{
    private const long Day = 24L * 3600 * 1000;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<(PipelineFixture F, List<long> Ids)> TrashedAsync(int count)
    {
        var f = await PipelineFixture.CreateAsync();
        var trash = new TrashService(f.Session, f.NearMatch);
        var ids = new List<long>();
        for (var i = 0; i < count; i++)
        {
            await File.WriteAllTextAsync(f.Src($"{i}.txt"), "kept " + i, Ct);
            ids.Add((await f.Import(f.Src($"{i}.txt"))).FileId!.Value);
            await trash.TrashAsync(ids[^1]);
        }

        f.Clock.NowMs += 400L * Day;
        return (f, ids);
    }

    // The drive is pulled and an empty folder structure is left at its path.
    private static string SwapAway(PipelineFixture f)
    {
        var root = f.Session.Layout.FilesRoot;
        var away = root + "-away";
        Directory.Move(root, away);
        Directory.CreateDirectory(Path.Combine(root, ".staging"));
        Directory.CreateDirectory(Path.Combine(root, ".trash"));
        return away;
    }

    [Fact]
    public async Task A_root_swapped_in_the_middle_of_a_purge_forgets_nothing_more()
    {
        var (f, _) = await TrashedAsync(6);
        await using var _f = f;
        var batches = 0;
        var lost = 0;
        f.Session.FilesRootLost += () => lost++;
        var trash = new TrashService(f.Session, f.NearMatch)
        {
            PurgeBatchSize = 2,
            AfterFileChecksForTests = () =>
            {
                if (++batches == 2) SwapAway(f);
            },
        };

        Assert.Equal(2, await trash.PurgeAsync(Ct));

        Assert.Equal(4, f.Count("SELECT count(*) FROM files"));
        Assert.False(f.Session.FilesRootAvailable);
        Assert.Equal(1, lost);
    }

    [Fact]
    public async Task A_purge_after_the_root_went_away_forgets_nothing()
    {
        var (f, _) = await TrashedAsync(5);
        await using var _f = f;
        SwapAway(f);

        Assert.Equal(0, await new TrashService(f.Session, f.NearMatch).PurgeAsync(Ct));

        Assert.Equal(5, f.Count("SELECT count(*) FROM files"));
        Assert.False(f.Session.FilesRootAvailable);
    }

    [Fact]
    public async Task The_startup_check_reports_nothing_missing_once_the_root_went_away()
    {
        var (f, _) = await TrashedAsync(5);
        await using var _f = f;
        SwapAway(f);

        await new LibraryCheck(f.Session, f.Pipeline).RunStartupSlicesAsync(Ct);

        Assert.Equal(0, f.Count("SELECT count(*) FROM findings"));
        Assert.False(f.Session.FilesRootAvailable);
    }

    [Fact]
    public async Task A_root_swapped_in_the_middle_of_a_check_slice_records_nothing()
    {
        var (f, _) = await TrashedAsync(5);
        await using var _f = f;
        var gone = Directory.GetFiles(f.Session.Layout.TrashDir)[0];   // something to report
        File.Delete(gone);
        var check = new LibraryCheck(f.Session, f.Pipeline);
        var swapped = false;
        check.BeforeSliceCommitForTests = () =>
        {
            swapped = true;
            SwapAway(f);
        };

        // The slice of the deleted file's row: the only one with something to write.
        await check.CheckShardAsync(Convert.ToByte(Path.GetFileName(gone)[..2], 16), Ct);

        Assert.True(swapped);
        Assert.Equal(0, f.Count("SELECT count(*) FROM findings"));
    }

    [Fact]
    public async Task Check_library_says_the_folder_is_gone_instead_of_reporting_every_file()
    {
        var (f, _) = await TrashedAsync(5);
        await using var _f = f;
        SwapAway(f);

        await Assert.ThrowsAsync<FilesRootUnavailableException>(() =>
            new LibraryCheck(f.Session, f.Pipeline).VerifyAllAsync(new Progress<double>(), Ct));

        Assert.Equal(0, f.Count("SELECT count(*) FROM findings"));
    }

    [Fact]
    public async Task Start_up_repair_leaves_the_folder_alone_once_it_is_not_the_librarys()
    {
        var (f, _) = await TrashedAsync(5);
        await using var _f = f;
        SwapAway(f);
        var temp = f.Session.Layout.StagingTempPath(Guid.NewGuid());
        await File.WriteAllTextAsync(temp, "someone's", Ct);

        Assert.Equal(new StagingRepairResult(0, 0, 0), await new LibraryCheck(f.Session, f.Pipeline).RepairStagingAsync());

        Assert.True(File.Exists(temp));
    }

    [Fact]
    public async Task Trash_and_restore_refuse_once_the_files_are_gone_and_change_no_row()
    {
        await using var f = await PipelineFixture.CreateAsync();
        var ids = new List<long>();
        for (var i = 0; i < 5; i++)
        {
            await File.WriteAllTextAsync(f.Src($"{i}.txt"), "live " + i, Ct);
            ids.Add((await f.Import(f.Src($"{i}.txt"))).FileId!.Value);
        }

        var trash = new TrashService(f.Session, f.NearMatch);
        await trash.TrashAsync(ids[0]);
        SwapAway(f);

        await Assert.ThrowsAsync<FilesRootUnavailableException>(() => trash.TrashAsync(ids[1]));
        await Assert.ThrowsAsync<FilesRootUnavailableException>(() => trash.RestoreAsync(ids[0]));

        Assert.Equal(1, f.Count("SELECT count(*) FROM files WHERE status='trashed'"));
    }
}
