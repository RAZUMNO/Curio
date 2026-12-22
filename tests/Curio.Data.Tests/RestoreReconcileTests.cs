using Curio.Core.Files;
using Curio.Core.Hashing;
using Curio.Core.Import;
using Curio.Core.Jobs;
using Curio.Core.Library;
using Curio.Data.Import;
using Curio.Data.Library;
using Curio.Data.Maintenance;
using Curio.Data.Repositories;
using Curio.Data.Sql;
using Curio.Media.Files;
using NetVips;

namespace Curio.Data.Tests;

/// <summary>
/// "Restore newest backup" puts an older database over newer files. Nothing the older database does not know, or believes
/// wrongly, may be deleted by anything that runs by itself (final review J-C1).
/// </summary>
public class RestoreReconcileTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Picture(PipelineFixture f, string name, int seed)
    {
        using var img = PipelineFixture.Photoish(400, 300, seed);
        var path = f.Src(name);
        img.WriteToFile(path);
        return path;
    }

    private static async Task<long> Stored(PipelineFixture f, string path)
    {
        var o = await f.Import(path);
        Assert.Equal(ImportOutcomeKind.Imported, o.Kind);
        return o.FileId!.Value;
    }

    private static TrashService Trash(PipelineFixture f) => new(f.Session, f.NearMatch);

    private static void Backup(PipelineFixture f) => new BackupService(f.Session.Layout, f.Session.Db, f.Clock, f.Session.Files).Create("daily");

    private static Task Restore(PipelineFixture f, Func<PipelineFixture, Task>? beforeRepair = null) =>
        f.ReopenAndRepairAsync(beforeRepair, whileClosed: root => LibraryRestore.RestoreNewestAsync(root, f.Session.Files, f.Clock));

    private static Hash256 Sha(string path)
    {
        using var s = File.OpenRead(path);
        return Hash256.FromBytes(System.Security.Cryptography.SHA256.HashData(s));
    }

    /// <summary>Where under the files root a file of these bytes is, whatever its name says of its place.</summary>
    private static List<string> Copies(PipelineFixture f, Hash256 sha) =>
        [.. Directory.GetFiles(f.Session.Layout.FilesRoot, sha.ToHex() + ".*", SearchOption.AllDirectories)
            .Select(p => Path.GetRelativePath(f.Session.Layout.FilesRoot, p).Replace('\\', '/'))];

    /// <summary>Everything that runs by itself, long after: two opens, the checks, and a purge past the Trash period.</summary>
    private static async Task LongAfter(PipelineFixture f)
    {
        f.Clock.NowMs += 40L * 24 * 3600 * 1000;
        await Trash(f).PurgeAsync(Ct);
        await f.ReopenAndRepairAsync();
        await Trash(f).PurgeAsync(Ct);
    }

    private static List<ReviewItem> Held(PipelineFixture f)
    {
        using var c = f.Session.Db.OpenReader();
        return [.. ImportReviewRepository.List(c)];
    }

    private static FileRow Row(PipelineFixture f, long id)
    {
        using var c = f.Session.Db.OpenReader();
        return FilesRepository.GetById(c, null, id)!;
    }

    [Fact]
    public async Task A_copy_held_since_the_backup_is_offered_in_Import_review_and_never_deleted()
    {
        await using var f = await PipelineFixture.CreateAsync();
        var original = Picture(f, "a.png", 11);
        await Stored(f, original);
        Backup(f);
        using (var img = Image.NewFromFile(original))
        using (var half = img.Resize(0.5))
            half.Jpegsave(f.Src("small.jpg"), q: 75);
        var sha = Sha(f.Src("small.jpg"));
        Assert.Equal(ImportOutcomeKind.HeldForReview, (await f.Import(f.Src("small.jpg"))).Kind);
        File.Delete(f.Src("small.jpg"));   // the only copy is the held one

        await Restore(f);
        await LongAfter(f);

        var item = Assert.Single(Held(f));
        Assert.Equal((ImportReasons.NearMatch, (int?)null, sha), (item.Kind, item.Distance, item.File.Sha256));
        Assert.Equal([$".staging/{sha.ToHex()}.jpg"], Copies(f, sha));
        var imported = await new ImportReviewActions(f.Session, f.NearMatch).ImportAnywayAsync(item.Id);
        Assert.Equal(ImportOutcomeKind.Imported, imported.Kind);
    }

    [Fact]
    public async Task A_file_brought_back_from_the_Trash_since_the_backup_is_live_again_and_is_not_purged()
    {
        await using var f = await PipelineFixture.CreateAsync();
        var path = Picture(f, "b.png", 31);
        var id = await Stored(f, path);
        var tag = TagSeed.Tag(f.Session.Db, "sky");
        TagSeed.Give(f.Session.Db, tag, id);
        await Trash(f).TrashAsync(id);
        f.Clock.NowMs += 29L * 24 * 3600 * 1000;
        Backup(f);
        await Trash(f).RestoreAsync(id);
        f.Clock.NowMs += 24L * 3600 * 1000;
        var told = new List<string>();

        await Restore(f, reopened =>
        {
            reopened.Session.FileStatesChanged += tags => told.Add(string.Join(',', tags));
            return Task.CompletedTask;
        });
        Assert.Equal([tag.ToString(System.Globalization.CultureInfo.InvariantCulture)], told);
        await LongAfter(f);

        Assert.Equal("inbox", Row(f, id).Status);
        Assert.Equal([$"{LibraryLayout.Shard(Sha(path))}/{Sha(path).ToHex()}.png"], Copies(f, Sha(path)));
    }

    [Fact]
    public async Task A_file_in_the_Trash_gets_the_whole_period_again()
    {
        await using var f = await PipelineFixture.CreateAsync();
        var id = await Stored(f, Picture(f, "b.png", 31));
        await Trash(f).TrashAsync(id);
        Backup(f);
        f.Clock.NowMs += 45L * 24 * 3600 * 1000;

        await Restore(f);

        Assert.Equal(f.Clock.NowMs, Row(f, id).TrashedAt);
        Assert.Equal(0, await Trash(f).PurgeAsync(Ct));
        f.Clock.NowMs += 31L * 24 * 3600 * 1000;
        Assert.Equal(1, await Trash(f).PurgeAsync(Ct));
    }

    [Fact]
    public async Task A_file_purged_before_the_backup_imported_again_and_trashed_after_it_is_not_swept()
    {
        await using var f = await PipelineFixture.CreateAsync();
        var path = Picture(f, "c.png", 41);
        var id = await Stored(f, path);
        await Trash(f).TrashAsync(id);
        f.Clock.NowMs += 31L * 24 * 3600 * 1000;
        Assert.Equal(1, await Trash(f).PurgeAsync(Ct));
        Backup(f);
        var again = await f.Import(path);
        var newId = again.Kind == ImportOutcomeKind.Imported
            ? again.FileId!.Value
            : (await new ImportReviewActions(f.Session, f.NearMatch).ImportAnywayAsync(Assert.Single(Held(f)).Id)).FileId!.Value;
        await Trash(f).TrashAsync(newId);
        File.Delete(path);

        await Restore(f);
        await LongAfter(f);

        var item = Assert.Single(Held(f));
        Assert.Equal(item.File.Sha256, Sha(Path.Combine(f.Session.Layout.StagingDir, item.StagedName)));
        Assert.Single(Copies(f, item.File.Sha256));
    }

    [Theory]
    [InlineData(CrashPoint.RestoreReconcileAfterRevive)]
    [InlineData(CrashPoint.RestoreReconcileAfterStray)]
    [InlineData(CrashPoint.RestoreReconcileBeforeDone)]
    public async Task A_crash_while_the_two_are_brought_together_repeats_it(string point)
    {
        await using var f = await PipelineFixture.CreateAsync();
        var trashedAtBackup = Picture(f, "b.png", 31);
        var id = await Stored(f, trashedAtBackup);
        var other = Picture(f, "c.png", 41);
        var otherId = await Stored(f, other);
        await Trash(f).TrashAsync(id);
        Backup(f);
        await Trash(f).RestoreAsync(id);
        // Two files the backup does not know: one in .staging (held since), one in .trash (imported and trashed since).
        using (var img = Image.NewFromFile(other))
        using (var half = img.Resize(0.5))
            half.Jpegsave(f.Src("small.jpg"), q: 75);
        var held = Sha(f.Src("small.jpg"));
        Assert.Equal(ImportOutcomeKind.HeldForReview, (await f.Import(f.Src("small.jpg"))).Kind);
        var later = Picture(f, "d.png", 51);
        await Trash(f).TrashAsync(await Stored(f, later));

        await Assert.ThrowsAsync<SimulatedCrashException>(() => Restore(f, fx =>
        {
            fx.Session.Crash = new CrashAt(point);
            return Task.CompletedTask;
        }));
        Assert.Equal(1L, f.Count("SELECT count(*) FROM settings WHERE key = 'restored_at'"));
        f.Clock.NowMs += 40L * 24 * 3600 * 1000;
        Assert.Equal(0, await Trash(f).PurgeAsync(Ct));   // nothing is purged while the mark is there
        await f.ReopenAndRepairAsync();

        Assert.Equal(0L, f.Count("SELECT count(*) FROM settings WHERE key = 'restored_at'"));
        Assert.Equal("inbox", Row(f, id).Status);
        Assert.Equal("inbox", Row(f, otherId).Status);
        Assert.Equal(new[] { held, Sha(later) }.OrderBy(s => s.ToHex()), Held(f).Select(i => i.File.Sha256).OrderBy(s => s.ToHex()));
        foreach (var item in Held(f))
            Assert.Equal(item.File.Sha256, Sha(Path.Combine(f.Session.Layout.StagingDir, item.StagedName)));
    }

    [Theory]
    [InlineData("deleted")]
    [InlineData("ignored")]
    [InlineData("unknown")]
    public async Task A_stored_file_the_backup_does_not_know_is_taken_back_or_held_never_deleted(string before)
    {
        await using var f = await PipelineFixture.CreateAsync();
        await Stored(f, Picture(f, "other.png", 21));
        var path = Picture(f, "e.png", 61);
        var sha = Sha(path);
        if (before == "deleted")
        {
            var id = await Stored(f, path);
            await Trash(f).TrashAsync(id);
            f.Clock.NowMs += 31L * 24 * 3600 * 1000;
            Assert.Equal(1, await Trash(f).PurgeAsync(Ct));
        }
        else if (before == "ignored")
        {
            await f.Session.Db.Writer.RunAsync((c, tx) =>
            {
                KnownHashesRepository.Upsert(c, tx, new KnownHash(HashAlgo.Sha256, sha.ToArray(), KnownHashStatus.Ignored, null, null, null, false), 1);
                return 0;
            }, Ct);
        }

        Backup(f);
        // Stored since the backup, over what it remembers (Import anyway, or a fresh import).
        await f.Session.Db.Writer.RunAsync((c, tx) =>
        {
            using var cmd = c.Cmd("DELETE FROM known_hashes WHERE hash = $h", tx).P("$h", sha.ToArray());
            return cmd.ExecuteNonQuery();
        }, Ct);
        await Stored(f, path);
        File.Delete(path);

        await Restore(f);
        await LongAfter(f);

        Assert.Single(Copies(f, sha));
        if (before == "unknown") Assert.Equal(1L, f.Count($"SELECT count(*) FROM files WHERE sha256 = x'{sha.ToHex()}'"));
        else Assert.Equal(ImportReasons.PreviouslyDeleted, Assert.Single(Held(f)).Kind);
    }

    [Fact]
    public async Task A_held_item_whose_copy_was_imported_since_gets_the_copy_back_and_nothing_goes()
    {
        await using var f = await PipelineFixture.CreateAsync();
        var original = Picture(f, "a.png", 11);
        await Stored(f, original);
        using (var img = Image.NewFromFile(original))
        using (var half = img.Resize(0.5))
            half.Jpegsave(f.Src("small.jpg"), q: 75);
        var sha = Sha(f.Src("small.jpg"));
        Assert.Equal(ImportOutcomeKind.HeldForReview, (await f.Import(f.Src("small.jpg"))).Kind);
        File.Delete(f.Src("small.jpg"));
        Backup(f);
        Assert.Equal(ImportOutcomeKind.Imported, (await new ImportReviewActions(f.Session, f.NearMatch).ImportAnywayAsync(Held(f)[0].Id)).Kind);

        await Restore(f);
        await LongAfter(f);

        Assert.Equal([$".staging/{sha.ToHex()}.jpg"], Copies(f, sha));
        Assert.Equal(sha, Assert.Single(Held(f)).File.Sha256);
    }

    [Fact]
    public async Task A_stray_that_does_not_hold_its_names_bytes_is_set_aside_and_reported()
    {
        await using var f = await PipelineFixture.CreateAsync();
        await Stored(f, Picture(f, "a.png", 11));
        Backup(f);
        var name = new string('a', 64) + ".png";
        File.WriteAllText(Path.Combine(f.Session.Layout.TrashDir, name), "not those bytes");

        await Restore(f);
        await LongAfter(f);

        var kept = Path.Combine(f.Session.Layout.FilesRoot, LibraryCheck.SetAsideFolder, name);
        Assert.Equal("not those bytes", File.ReadAllText(kept));
        Assert.Contains(new LibraryCheck(f.Session, f.Pipeline).ListFindings(),
            x => x.Path == kept && x.Detail == LibraryCheck.SetAsideAfterRestore);
    }

    [Fact]
    public async Task The_backups_waiting_jobs_are_cancelled_and_its_unfinished_move_is_dropped()
    {
        await using var f = await PipelineFixture.CreateAsync();
        await Stored(f, Picture(f, "a.png", 11));
        var jobs = new JobStore(f.Session.Db, f.Session.Clock);
        await f.Session.Db.Writer.RunAsync((c, tx) =>
        {
            using var cmd = c.Cmd("INSERT INTO jobs(type, payload, state, created_at, updated_at) VALUES('import', '{}', 'queued', 1, 1), ('import', '{}', 'running', 1, 1)", tx);
            cmd.ExecuteNonQuery();
            var target = f.Src("target");
            using var move = c.Cmd("""
                INSERT INTO settings(key, value) VALUES ('files_root_move_pending', $t), ('files_root_move_id', 'x'),
                    ('files_root_move_abandon', '1'), ('files_root_move_cleanup', $t), ('files_root_move_cleanup_id', 'y')
                """, tx).P("$t", target);
            return move.ExecuteNonQuery();
        }, Ct);
        Directory.CreateDirectory(Path.Combine(f.Src("target"), ".trash"));
        var there = Path.Combine(f.Src("target"), ".trash", new string('b', 64) + ".png");
        File.WriteAllText(there, "x");
        Backup(f);
        StagingRepairResult? result = null;

        await f.ReopenAndRepairAsync(async fx =>
        {
            result = await new LibraryCheck(fx.Session, fx.Pipeline).RepairStagingAsync();
        }, whileClosed: root => LibraryRestore.RestoreNewestAsync(root, f.Session.Files, f.Clock));

        Assert.Equal(f.Src("target"), result!.Restored!.MoveTarget);
        Assert.True(result.Restored.Complete);
        Assert.Equal(0L, f.Count("SELECT count(*) FROM jobs WHERE state IN ('queued', 'running')"));
        Assert.Equal(2L, f.Count("SELECT count(*) FROM jobs WHERE state = 'cancelled'"));
        Assert.Equal(0L, f.Count("SELECT count(*) FROM settings WHERE key LIKE 'files_root_move%' OR key = 'restored_move'"));
        Assert.True(File.Exists(there));
    }

    [Fact]
    public async Task While_the_files_are_away_the_mark_stays_and_nothing_is_purged()
    {
        await using var f = await PipelineFixture.CreateAsync();
        var id = await Stored(f, Picture(f, "a.png", 11));
        await Trash(f).TrashAsync(id);
        Backup(f);
        var root = f.Session.Layout.FilesRoot;
        Directory.Move(root, root + "-away");

        await Restore(f);

        Assert.False(f.Session.FilesRootAvailable);
        Assert.Equal(1L, f.Count("SELECT count(*) FROM settings WHERE key = 'restored_at'"));
        f.Clock.NowMs += 20L * 24 * 3600 * 1000;
        Directory.Move(root + "-away", root);
        Assert.True(await f.Session.AttachFilesRootAsync(async () => await new LibraryCheck(f.Session, f.Pipeline).RepairStagingAsync()));
        Assert.Equal(0L, f.Count("SELECT count(*) FROM settings WHERE key = 'restored_at'"));
        Assert.Equal(0, await Trash(f).PurgeAsync(Ct));   // the period starts at the restore, not at the trash
        f.Clock.NowMs += 11L * 24 * 3600 * 1000;
        Assert.Equal(1, await Trash(f).PurgeAsync(Ct));
    }

    [Fact]
    public async Task A_restored_library_pointed_at_another_folder_is_looked_at_again_before_anything_there_goes()
    {
        await using var f = await PipelineFixture.CreateAsync();
        await Stored(f, Picture(f, "a.png", 11));
        Backup(f);
        await Restore(f);
        var copy = f.Src("moved");
        var root = f.Session.Layout.FilesRoot;
        foreach (var path in Directory.GetFiles(root, "*", SearchOption.AllDirectories))
        {
            var to = Path.Combine(copy, Path.GetRelativePath(root, path));
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Copy(path, to);
        }

        var stray = Picture(f, "s.png", 71);
        var name = $"{Sha(stray).ToHex()}.png";
        Directory.CreateDirectory(Path.Combine(copy, ".staging"));
        File.Copy(stray, Path.Combine(copy, ".staging", name));

        var report = await new RelocateFilesRoot(f.Session).RunAsync(copy, verifyAll: false, new Progress<double>(), Ct);
        Assert.Equal(RelocateResult.Switched, report.Result);
        await f.ReopenAndRepairAsync();

        Assert.Equal(Sha(stray), Assert.Single(Held(f)).File.Sha256);
        Assert.True(File.Exists(Path.Combine(copy, ".staging", name)));
    }

    /// <summary>A store that cannot open one file, as a bad sector or a denied permission would.</summary>
    private sealed class Unreadable : IFileStore
    {
        private readonly FileStore _inner = new();
        public string? Bad;
        public Stream OpenRead(string path) => Bad is { } b && path.Contains(b) ? throw new IOException("bad sector") : _inner.OpenRead(path);
        public Stream CreateNew(string path) => _inner.CreateNew(path);
        public void Flush(Stream stream) => _inner.Flush(stream);
        public void MoveAtomic(string from, string to) => _inner.MoveAtomic(from, to);
        public void Delete(string path) => _inner.Delete(path);
        public bool Exists(string path) => _inner.Exists(path);
        public FileStat? Stat(string path) => _inner.Stat(path);
        public IEnumerable<FileStat> Enumerate(string directory) => _inner.Enumerate(directory);
        public IEnumerable<string> EnumerateEntries(string directory) => _inner.EnumerateEntries(directory);
        public bool IsLink(string path) => _inner.IsLink(path);
        public void EnsureDirectory(string directory) => _inner.EnsureDirectory(directory);
    }

    private sealed class Reports : IProgress<double>
    {
        public List<double> Values { get; } = [];
        public void Report(double value) => Values.Add(value);
    }

    // Final review L-3.
    [Fact]
    public async Task One_unreadable_stray_is_reported_and_the_check_does_not_claim_to_have_finished()
    {
        var store = new Unreadable();
        await using var f = await PipelineFixture.CreateAsync(files: store);
        await Stored(f, Picture(f, "a.png", 11));
        Backup(f);
        var name = new string('b', 64) + ".png";
        var stray = Path.Combine(f.Session.Layout.TrashDir, name);
        await File.WriteAllTextAsync(stray, "x", Ct);
        store.Bad = name;
        var after = Picture(f, "after.png", 31);
        await Stored(f, after);

        await Restore(f);
        var check = new LibraryCheck(f.Session, f.Pipeline);
        await check.RunStartupSlicesAsync(Ct);

        var finding = Assert.Single(check.ListFindings(), x => x.Path == stray);
        Assert.Equal((LibraryCheck.CheckFailed, "bad sector"), (finding.Kind, finding.Detail));
        Assert.True(f.Session.RestorePending);
        // The file imported after the backup is back all the same.
        Assert.Equal(2, f.Count("SELECT count(*) FROM files"));
        var progress = new Reports();
        await Assert.ThrowsAsync<RestorePendingException>(() => check.VerifyAllAsync(progress, Ct));
        Assert.DoesNotContain(1.0, progress.Values);

        store.Bad = null;
        await check.VerifyAllAsync(progress, Ct);

        Assert.Equal(1.0, progress.Values[^1]);
        Assert.False(f.Session.RestorePending);
        Assert.DoesNotContain(check.ListFindings(), x => x.Path == stray && x.Kind == LibraryCheck.CheckFailed);
    }
}
