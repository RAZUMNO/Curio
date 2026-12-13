using TagSystem.Core.Files;
using TagSystem.Core.Import;
using TagSystem.Core.Jobs;
using TagSystem.Data.Import;
using TagSystem.Data.Maintenance;
using TagSystem.Data.Repositories;

namespace TagSystem.Data.Tests;

/// <summary>Stops the real code dead at one point, like a power cut (spec §9.2).</summary>
public sealed class CrashAt(string point) : ICrashPoints
{
    public void Hit(string p)
    {
        if (p == point) throw new SimulatedCrashException(p);
    }
}

/// <summary>
/// Spec §9.2: the real write paths are stopped dead at each named crash point, the library is reopened, and start-up
/// repair plus the start-up check must leave it consistent (<see cref="PipelineFixture.AssertConsistent"/>).
/// </summary>
public class CrashSafetyTests
{
    private const long Day = 24L * 3600 * 1000;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(CrashPoint.ImportAfterStage)]
    [InlineData(CrashPoint.ImportAfterCommit)]
    [InlineData(CrashPoint.ImportAfterRename)]
    public async Task Import_crash_then_repair_loses_nothing(string point)
    {
        await using var f = await PipelineFixture.CreateAsync();
        await File.WriteAllTextAsync(f.Src("a.txt"), "content", Ct);
        f.Session.Crash = new CrashAt(point);
        var crash = await Assert.ThrowsAsync<SimulatedCrashException>(() => f.Import(f.Src("a.txt")));
        Assert.Equal(point, crash.Point);

        await f.ReopenAndRepairAsync();
        f.AssertConsistent();
        // Before the commit nothing is stored; from the commit on, the file is.
        Assert.Equal(point == CrashPoint.ImportAfterStage ? 0L : 1L, f.Count("SELECT count(*) FROM files"));

        var again = await f.Import(f.Src("a.txt"));
        Assert.Equal(point == CrashPoint.ImportAfterStage ? ImportOutcomeKind.Imported : ImportOutcomeKind.AlreadyInLibrary, again.Kind);
        f.AssertConsistent();
        Assert.Equal(1L, f.Count("SELECT count(*) FROM files"));
    }

    [Fact]
    public async Task Import_crash_keeps_the_staged_copy_for_its_job_which_then_uses_it()
    {
        await using var f = await PipelineFixture.CreateAsync();
        await File.WriteAllTextAsync(f.Src("a.txt"), "content", Ct);
        var jobs = new JobStore(f.Session.Db, f.Clock);
        var job = await jobs.AddAsync("import", "{}", 0, null);
        await jobs.SetStateAsync(job, JobState.Running);
        f.Session.Crash = new CrashAt(CrashPoint.ImportAfterStage);
        await Assert.ThrowsAsync<SimulatedCrashException>(() => f.Import(f.Src("a.txt")));
        var staged = Assert.Single(f.Staging());

        await f.ReopenAndRepairAsync();

        // The interrupted job is still running in the DB, so it may come back for its staged bytes (spec §8).
        Assert.Equal([staged], f.Staging());
        Assert.Equal(ImportOutcomeKind.Imported, (await f.Import(f.Src("a.txt"))).Kind);
        f.AssertConsistent();
        Assert.Equal(1L, f.Count("SELECT count(*) FROM files"));
    }

    [Fact]
    public async Task Import_anyway_crash_then_repair_loses_nothing()
    {
        await using var f = await PipelineFixture.CreateAsync();
        using (var img = PipelineFixture.Photoish(512, 384, 1)) img.WriteToFile(f.Src("a.png"));
        using (var img = PipelineFixture.Photoish(512, 384, 1))
        using (var half = img.Resize(0.5)) half.WriteToFile(f.Src("b.jpg"), new NetVips.VOption { { "Q", 75 } });
        await f.Import(f.Src("a.png"));
        Assert.Equal(ImportOutcomeKind.HeldForReview, (await f.Import(f.Src("b.jpg"))).Kind);
        var reviewId = f.Count("SELECT id FROM import_review");
        f.Session.Crash = new CrashAt(CrashPoint.ReviewImportAfterCommit);
        await Assert.ThrowsAsync<SimulatedCrashException>(() => new ImportReviewActions(f.Session, f.NearMatch).ImportAnywayAsync(reviewId));

        await f.ReopenAndRepairAsync();
        f.AssertConsistent();
        Assert.Equal(2L, f.Count("SELECT count(*) FROM files"));
        Assert.Equal(0L, f.Count("SELECT count(*) FROM import_review"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Restore_from_trash_crash_then_repair_loses_nothing(bool pixels)
    {
        await using var f = await PipelineFixture.CreateAsync();
        using var img = PipelineFixture.Photoish(160, 120, 2);
        img.WriteToFile(f.Src("a.png"));
        var id = (await f.Import(f.Src("a.png"))).FileId!.Value;
        await new TrashService(f.Session, f.NearMatch).TrashAsync(id);
        if (pixels) img.Pngsave(f.Src("b.png"), compression: 1);   // other bytes, same pixels
        else File.Copy(f.Src("a.png"), f.Src("b.png"));
        var held = await f.Import(f.Src("b.png"));
        Assert.Equal((ImportOutcomeKind.HeldForReview, "in_trash"), (held.Kind, held.Reason));
        var reviewId = f.Count("SELECT id FROM import_review");
        f.Session.Crash = new CrashAt(CrashPoint.RestoreAfterDb);
        var crash = await Assert.ThrowsAsync<SimulatedCrashException>(() => new ImportReviewActions(f.Session, f.NearMatch).RestoreFromTrashAsync(reviewId));
        Assert.Equal(CrashPoint.RestoreAfterDb, crash.Point);

        await f.ReopenAndRepairAsync();

        f.AssertConsistent();
        Assert.Equal(1L, f.Count($"SELECT count(*) FROM files WHERE id={id} AND status='inbox'"));
        Assert.Equal(1L, f.Count($"SELECT count(*) FROM file_names WHERE file_id={id} AND name='b.png'"));
        Assert.Equal(0L, f.Count("SELECT count(*) FROM import_review"));
        Assert.Equal(pixels ? ImportOutcomeKind.SamePixels : ImportOutcomeKind.AlreadyInLibrary, (await f.Import(f.Src("b.png"))).Kind);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Restore_from_trash_of_a_purged_match_crash_then_repair_loses_nothing(bool pixels)
    {
        await using var f = await PipelineFixture.CreateAsync();
        using var img = PipelineFixture.Photoish(160, 120, 3);
        img.WriteToFile(f.Src("a.png"));
        var id = (await f.Import(f.Src("a.png"))).FileId!.Value;
        var trash = new TrashService(f.Session, f.NearMatch);
        await trash.TrashAsync(id);
        if (pixels) img.Pngsave(f.Src("b.png"), compression: 1);   // other bytes, same pixels
        else File.Copy(f.Src("a.png"), f.Src("b.png"));
        Assert.Equal("in_trash", (await f.Import(f.Src("b.png"))).Reason);
        f.Clock.NowMs += 31 * Day;
        Assert.Equal(1, await trash.PurgeAsync(Ct));   // nothing left to restore: Restore now stores the held copy (Import anyway)
        var reviewId = f.Count("SELECT id FROM import_review");
        f.Session.Crash = new CrashAt(CrashPoint.ReviewImportAfterCommit);
        var crash = await Assert.ThrowsAsync<SimulatedCrashException>(() => new ImportReviewActions(f.Session, f.NearMatch).RestoreFromTrashAsync(reviewId));
        Assert.Equal(CrashPoint.ReviewImportAfterCommit, crash.Point);

        await f.ReopenAndRepairAsync();

        f.AssertConsistent();
        Assert.Equal(1L, f.Count("SELECT count(*) FROM files"));
        Assert.Equal(1L, f.Count($"SELECT count(*) FROM files WHERE id<>{id} AND status='inbox'"));
        Assert.Equal(1L, f.Count("SELECT count(*) FROM file_names WHERE name='b.png'"));
        Assert.Equal(0L, f.Count("SELECT count(*) FROM import_review"));
    }

    [Theory]
    [InlineData(CrashPoint.TrashAfterDb)]
    [InlineData(CrashPoint.RestoreAfterDb)]
    [InlineData(CrashPoint.PurgeAfterCommit)]
    public async Task Trash_crash_then_repair_loses_nothing(string point)
    {
        await using var f = await PipelineFixture.CreateAsync();
        await File.WriteAllTextAsync(f.Src("a.txt"), "content", Ct);
        var id = (await f.Import(f.Src("a.txt"))).FileId!.Value;
        var trash = new TrashService(f.Session, f.NearMatch);
        if (point != CrashPoint.TrashAfterDb) await trash.TrashAsync(id);
        if (point == CrashPoint.PurgeAfterCommit) f.Clock.NowMs += 31 * Day;

        f.Session.Crash = new CrashAt(point);
        Func<Task> act = point switch
        {
            CrashPoint.TrashAfterDb => () => trash.TrashAsync(id),
            CrashPoint.RestoreAfterDb => () => trash.RestoreAsync(id),
            _ => () => trash.PurgeAsync(Ct),
        };
        await Assert.ThrowsAsync<SimulatedCrashException>(act);

        await f.ReopenAndRepairAsync();
        f.AssertConsistent();
        string? status;
        using (var c = f.Session.Db.OpenReader()) status = FilesRepository.GetById(c, null, id)?.Status;
        Assert.Equal(point switch
        {
            CrashPoint.TrashAfterDb => "trashed",
            CrashPoint.RestoreAfterDb => "inbox",
            _ => null,   // purged
        }, status);
        Assert.Equal(point == CrashPoint.PurgeAfterCommit ? 1L : 0L,
            f.Count("SELECT count(*) FROM known_hashes WHERE algo='sha256' AND status='deleted'"));
    }

    [Fact]
    public async Task Purge_crash_after_a_trash_that_never_moved_its_file_holds_the_leftover_for_review()
    {
        // The trash move never happened (a crash at TrashAfterDb, and no start-up since), the purge then commits and the
        // app dies before its file step: the bytes are still in the store with no row, and their SHA-256 is "deleted".
        await using var f = await PipelineFixture.CreateAsync();
        await File.WriteAllTextAsync(f.Src("a.txt"), "content", Ct);
        var id = (await f.Import(f.Src("a.txt"))).FileId!.Value;
        var trash = new TrashService(f.Session, f.NearMatch);
        f.Session.Crash = new CrashAt(CrashPoint.TrashAfterDb);
        await Assert.ThrowsAsync<SimulatedCrashException>(() => trash.TrashAsync(id));
        f.Clock.NowMs += 31 * Day;
        f.Session.Crash = new CrashAt(CrashPoint.PurgeAfterCommit);
        await Assert.ThrowsAsync<SimulatedCrashException>(() => trash.PurgeAsync(Ct));

        await f.ReopenAndRepairAsync();

        // Never stored again as a live file, never deleted: the user decides in Import review.
        f.AssertConsistent();
        Assert.Equal(0L, f.Count("SELECT count(*) FROM files"));
        Assert.Equal(1L, f.Count("SELECT count(*) FROM import_review WHERE kind='previously_deleted'"));
        Assert.Equal(1L, f.Count("SELECT count(*) FROM known_hashes WHERE algo='sha256' AND status='deleted' AND do_not_reimport=1"));
    }
}
