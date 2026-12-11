using System.Security.Cryptography;
using TagSystem.Core.Files;
using TagSystem.Core.Hashing;
using TagSystem.Core.Import;
using TagSystem.Data.Import;
using TagSystem.Data.Repositories;
using TagSystem.Data.Sql;

namespace TagSystem.Data.Tests;

public class ImportReviewActionsTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>
    /// A library holding orig.png, with its half-size JPEG (arrived from zone 3) held for review as a near match. The
    /// near-match index is loaded, so the actions must keep it in step with the DB.
    /// </summary>
    private static async Task<(PipelineFixture F, ReviewItem Item)> HeldAsync(IFileStore? files = null)
    {
        var f = await PipelineFixture.CreateAsync(files: files);
        try
        {
            using var img = PipelineFixture.Photoish(400, 300, 11);
            img.WriteToFile(f.Src("orig.png"));
            Assert.Equal(ImportOutcomeKind.Imported, (await f.Import(f.Src("orig.png"))).Kind);
            using (var half = img.Resize(0.5)) half.Jpegsave(f.Src("small.jpg"), q: 75);
            f.Motw.Zone = 3;
            Assert.Equal(ImportOutcomeKind.HeldForReview, (await f.Import(f.Src("small.jpg"))).Kind);
            f.Motw.Zone = null;
            Assert.True(f.NearMatch.IsLoaded);
            using var c = f.Session.Db.OpenReader();
            return (f, Assert.Single(ImportReviewRepository.List(c)));
        }
        catch
        {
            await f.DisposeAsync();
            throw;
        }
    }

    /// <summary>
    /// A library that remembers x.png as deleted with "do not re-import" (a purge with "Remember deleted files" on), and
    /// x.png arriving again: held for review as previously_deleted, its pHash in the loaded index as a hash-only entry.
    /// <paramref name="before"/> runs after the deletion is remembered and before x.png arrives.
    /// </summary>
    private static async Task<(PipelineFixture F, ReviewItem Item)> PreviouslyDeletedAsync(Func<PipelineFixture, NetVips.Image, Task>? before = null)
    {
        var f = await PipelineFixture.CreateAsync();
        try
        {
            using var img = PipelineFixture.Photoish(160, 120, 21);
            img.WriteToFile(f.Src("x.png"));
            var sha = Hash256.FromBytes(SHA256.HashData(File.ReadAllBytes(f.Src("x.png"))));
            await f.Session.Db.Writer.RunAsync((c, tx) =>
            {
                KnownHashesRepository.Upsert(c, tx, new KnownHash(HashAlgo.Sha256, sha.ToArray(), KnownHashStatus.Deleted, null, null, null, true), 1);
                return 0;
            }, Ct);
            if (before is not null) await before(f, img);
            var held = await f.Import(f.Src("x.png"));
            Assert.Equal((ImportOutcomeKind.HeldForReview, "previously_deleted"), (held.Kind, held.Reason));
            Assert.True(f.NearMatch.IsLoaded);
            using var r = f.Session.Db.OpenReader();
            return (f, Assert.Single(ImportReviewRepository.List(r)));
        }
        catch
        {
            await f.DisposeAsync();
            throw;
        }
    }

    private static Task TrashAsync(PipelineFixture f, long fileId) =>
        f.Session.Db.Writer.RunAsync((c, tx) =>
            c.Cmd("UPDATE files SET status='trashed', trashed_at=2000, restore_status='inbox' WHERE id=$id", tx).P("$id", fileId).ExecuteNonQuery(), Ct);

    private static ImportReviewActions Actions(PipelineFixture f) => new(f.Session, f.NearMatch);

    private static string StagedPath(PipelineFixture f, ReviewItem item) => Path.Combine(f.Session.Layout.StagingDir, item.StagedName);

    private static string StoredPath(PipelineFixture f, ReviewItem item) => f.Session.Layout.StoredPath(item.File.Sha256, item.File.Ext);

    /// <summary>The loaded near-match index holds what a fresh load from the DB holds: as many entries, and a hash-only entry for these bytes in both or in neither.</summary>
    private static async Task AssertIndexLikeReloadAsync(PipelineFixture f, Hash256 sha)
    {
        Assert.True(f.NearMatch.IsLoaded);
        var live = await f.NearMatch.GetAsync();
        var fresh = await new NearMatchIndex(f.Session.Db, f.Clock).GetAsync();
        Assert.Equal(fresh.Count, live.Count);
        Assert.Equal(fresh.Remove(sha), live.Remove(sha));
    }

    /// <summary>Queues a writer item that holds the single writer until the returned source is completed.</summary>
    private static TaskCompletionSource BlockWriter(PipelineFixture f, out Task blocker)
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        blocker = f.Session.Db.Writer.RunAsync((_, _) => release.Task.Wait(TimeSpan.FromSeconds(60)), Ct);
        return release;
    }

    /// <summary>Commits the held bytes as their own library file, as if another writer had stored them meanwhile.</summary>
    private static Task<long> StoreMeanwhileAsync(PipelineFixture f, ReviewItem item) =>
        f.Session.Db.Writer.RunAsync((c, tx) => ImportPipeline.CommitNew(c, tx, item.File with { DiskMtime = 1 }, "elsewhere.jpg", f.Clock.NowMs), Ct);

    /// <summary>Puts a copy of the held bytes where a stored row with them expects its file.</summary>
    private static void CopyIntoStore(PipelineFixture f, ReviewItem item)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(StoredPath(f, item))!);
        File.Copy(StagedPath(f, item), StoredPath(f, item));
    }

    [Fact]
    public async Task Import_anyway_commits_the_staged_file()
    {
        var (f, item) = await HeldAsync();
        await using var _ = f;

        var o = await Actions(f).ImportAnywayAsync(item.Id);

        Assert.Equal(ImportOutcomeKind.Imported, o.Kind);
        var id = Assert.IsType<long>(o.FileId);
        Assert.Equal(0, f.Count("SELECT count(*) FROM import_review"));
        Assert.Equal(2, f.Count("SELECT count(*) FROM files"));
        Assert.Empty(f.Staging());
        var stored = StoredPath(f, item);
        Assert.True(File.Exists(stored));
        var mtime = f.Session.Files.Stat(stored)!.Value.LastWriteMs;
        Assert.NotEqual(0, mtime);
        Assert.Equal(1, f.Count($"SELECT count(*) FROM files WHERE id={id} AND disk_mtime={mtime} AND motw_zone=3 AND decode_state='ok' AND width=200"));
        Assert.Equal(1, f.Count($"SELECT count(*) FROM file_names WHERE file_id={id} AND name='small.jpg'"));
        Assert.Equal(1, f.Count($"SELECT count(*) FROM known_hashes WHERE algo='sha256' AND status='in_library' AND file_id={id}"));
        await AssertIndexLikeReloadAsync(f, item.File.Sha256);
    }

    [Fact]
    public async Task Skip_remembers_the_hash_as_ignored()
    {
        var (f, item) = await HeldAsync();
        await using var _ = f;

        await Actions(f).SkipAsync(item.Id);

        Assert.Equal(0, f.Count("SELECT count(*) FROM import_review"));
        Assert.Equal(1, f.Count("SELECT count(*) FROM known_hashes WHERE status='ignored'"));
        Assert.Empty(f.Staging());
        await AssertIndexLikeReloadAsync(f, item.File.Sha256);
        File.Copy(f.Src("small.jpg"), f.Src("again.jpg"));
        var again = await f.Import(f.Src("again.jpg"));
        Assert.Equal((ImportOutcomeKind.Skipped, "ignored"), (again.Kind, again.Reason));
    }

    [Fact]
    public async Task Skip_keeps_the_first_seen_time_of_a_known_hash()
    {
        var (f, item) = await HeldAsync();
        await using var _ = f;
        await f.Session.Db.Writer.RunAsync((c, tx) =>   // first seen at 7, long before the clock's 1,000
        {
            KnownHashesRepository.Upsert(c, tx, new KnownHash(HashAlgo.Sha256, item.File.Sha256.ToArray(), KnownHashStatus.Deleted, null, null, null, false), 7);
            return 0;
        }, Ct);

        await Actions(f).SkipAsync(item.Id);

        Assert.Equal(1, f.Count("SELECT count(*) FROM known_hashes WHERE algo='sha256' AND status='ignored' AND first_seen=7 AND do_not_reimport=0"));
    }

    [Fact]
    public async Task A_second_import_anyway_of_the_same_item_finds_it_gone()
    {
        var (f, item) = await HeldAsync();
        await using var _ = f;
        var actions = Actions(f);
        var release = BlockWriter(f, out var blocker);
        Task<ImportOutcome> first, second;
        try
        {
            first = actions.ImportAnywayAsync(item.Id);    // both are queued before either reaches the writer
            second = actions.ImportAnywayAsync(item.Id);
        }
        finally
        {
            release.SetResult();
        }

        await blocker;

        Assert.Equal(ImportOutcomeKind.Imported, (await first).Kind);
        var lost = await second;
        Assert.Equal((ImportOutcomeKind.Skipped, "review_item_gone", (long?)null), (lost.Kind, lost.Reason, lost.FileId));
        Assert.Equal(2, f.Count("SELECT count(*) FROM files"));
        Assert.Equal(1, f.Count("SELECT count(*) FROM file_names WHERE name='small.jpg'"));
        Assert.Empty(f.Staging());
        Assert.True(File.Exists(StoredPath(f, item)));
        await AssertIndexLikeReloadAsync(f, item.File.Sha256);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Import_anyway_and_skip_of_the_same_item_end_cleanly(bool skipFirst)
    {
        var (f, item) = await HeldAsync();
        await using var _ = f;
        var actions = Actions(f);
        var release = BlockWriter(f, out var blocker);
        Task skip;
        Task<ImportOutcome> import;
        try
        {
            if (skipFirst)
            {
                skip = actions.SkipAsync(item.Id);
                import = actions.ImportAnywayAsync(item.Id);
            }
            else
            {
                import = actions.ImportAnywayAsync(item.Id);
                skip = actions.SkipAsync(item.Id);
            }
        }
        finally
        {
            release.SetResult();
        }

        await blocker;
        await skip;
        var o = await import;

        Assert.Equal(0, f.Count("SELECT count(*) FROM import_review"));
        Assert.Empty(f.Staging());
        if (skipFirst)
        {
            Assert.Equal((ImportOutcomeKind.Skipped, "review_item_gone"), (o.Kind, o.Reason));
            Assert.Equal(1, f.Count("SELECT count(*) FROM files"));
            Assert.Equal(1, f.Count("SELECT count(*) FROM known_hashes WHERE status='ignored'"));
            Assert.False(File.Exists(StoredPath(f, item)));
        }
        else
        {
            Assert.Equal(ImportOutcomeKind.Imported, o.Kind);
            Assert.Equal(2, f.Count("SELECT count(*) FROM files"));
            Assert.Equal(0, f.Count("SELECT count(*) FROM known_hashes WHERE status='ignored'"));
            Assert.True(File.Exists(StoredPath(f, item)));
        }

        await AssertIndexLikeReloadAsync(f, item.File.Sha256);
    }

    [Fact]
    public async Task Import_anyway_of_bytes_stored_meanwhile_is_already_in_library()
    {
        var (f, item) = await HeldAsync();
        await using var _ = f;
        var other = await StoreMeanwhileAsync(f, item);
        CopyIntoStore(f, item);   // that import finished its move

        var o = await Actions(f).ImportAnywayAsync(item.Id);

        Assert.Equal((ImportOutcomeKind.AlreadyInLibrary, (long?)other), (o.Kind, o.FileId));
        Assert.Equal(0, f.Count("SELECT count(*) FROM import_review"));
        Assert.Equal(2, f.Count("SELECT count(*) FROM files"));
        Assert.Equal(1, f.Count($"SELECT count(*) FROM file_names WHERE file_id={other} AND name='small.jpg'"));
        Assert.Empty(f.Staging());
        await AssertIndexLikeReloadAsync(f, item.File.Sha256);
    }

    [Fact]
    public async Task Import_anyway_keeps_a_staged_copy_whose_stored_row_still_waits_for_it()
    {
        var (f, item) = await HeldAsync();
        await using var _ = f;
        var other = await StoreMeanwhileAsync(f, item);   // committed, but its move into the store has not happened

        var o = await Actions(f).ImportAnywayAsync(item.Id);

        Assert.Equal((ImportOutcomeKind.AlreadyInLibrary, (long?)other), (o.Kind, o.FileId));
        Assert.Equal(0, f.Count("SELECT count(*) FROM import_review"));
        Assert.Equal([StagedPath(f, item)], f.Staging());   // start-up repair moves it into the store
    }

    [Fact]
    public async Task Import_anyway_of_bytes_stored_meanwhile_and_trashed_reports_in_trash()
    {
        var (f, item) = await HeldAsync();
        await using var _ = f;
        var other = await StoreMeanwhileAsync(f, item);
        await TrashAsync(f, other);

        var o = await Actions(f).ImportAnywayAsync(item.Id);

        Assert.Equal((ImportOutcomeKind.AlreadyInLibrary, (long?)other, "in_trash"), (o.Kind, o.FileId, o.Reason));   // as the pipeline reports it
        Assert.Equal(0, f.Count("SELECT count(*) FROM import_review"));
    }

    [Fact]
    public async Task Import_anyway_leaves_a_pixel_hash_with_the_live_file_that_holds_it()
    {
        long holder = 0;
        var (f, item) = await PreviouslyDeletedAsync(async (fx, img) =>
        {
            img.Pngsave(fx.Src("a.png"), compression: 1);   // other bytes, same pixels as x.png: stored while x.png is remembered deleted
            var a = await fx.Import(fx.Src("a.png"));
            Assert.Equal(ImportOutcomeKind.Imported, a.Kind);
            holder = a.FileId!.Value;
        });
        await using var _ = f;
        var px = Convert.ToHexString(item.File.PixelHash!.Value.ToArray());

        var o = await Actions(f).ImportAnywayAsync(item.Id);   // no same-pixels step: the remembered deletion decided the hold

        Assert.Equal(ImportOutcomeKind.Imported, o.Kind);
        Assert.Equal(1, f.Count($"SELECT count(*) FROM known_hashes WHERE algo='pixel' AND hash=x'{px}' AND status='in_library' AND file_id={holder}"));
        Assert.Equal(1, f.Count($"SELECT count(*) FROM files WHERE id={o.FileId} AND pixel_hash=x'{px}'"));
    }

    [Fact]
    public async Task Import_anyway_of_a_previously_deleted_file_brings_it_back()
    {
        var (f, item) = await PreviouslyDeletedAsync();
        await using var _ = f;

        var o = await Actions(f).ImportAnywayAsync(item.Id);

        Assert.Equal(ImportOutcomeKind.Imported, o.Kind);
        Assert.Equal(1, f.Count($"SELECT count(*) FROM known_hashes WHERE algo='sha256' AND status='in_library' AND do_not_reimport=0 AND file_id={o.FileId}"));
        Assert.Equal(0, f.Count("SELECT count(*) FROM known_hashes WHERE status='deleted'"));
        Assert.Empty(f.Staging());
        await AssertIndexLikeReloadAsync(f, item.File.Sha256);
        File.Copy(f.Src("x.png"), f.Src("again.png"));
        var again = await f.Import(f.Src("again.png"));
        Assert.Equal((ImportOutcomeKind.AlreadyInLibrary, o.FileId), (again.Kind, again.FileId));
    }

    [Fact]
    public async Task Skip_of_a_previously_deleted_file_ignores_it_and_drops_its_index_entry()
    {
        var (f, item) = await PreviouslyDeletedAsync();
        await using var _ = f;
        Assert.Equal(1, (await f.NearMatch.GetAsync()).Count);   // the held newcomer's hash-only entry

        await Actions(f).SkipAsync(item.Id);

        Assert.Equal(1, f.Count("SELECT count(*) FROM known_hashes WHERE algo='sha256' AND status='ignored' AND do_not_reimport=0"));
        Assert.Equal(0, f.Count("SELECT count(*) FROM known_hashes WHERE status='deleted'"));
        Assert.Equal(0, (await f.NearMatch.GetAsync()).Count);
        await AssertIndexLikeReloadAsync(f, item.File.Sha256);
        Assert.Empty(f.Staging());
        var again = await f.Import(f.Src("x.png"));
        Assert.Equal((ImportOutcomeKind.Skipped, "ignored"), (again.Kind, again.Reason));
    }

    [Fact]
    public async Task Import_anyway_without_the_staged_file_inserts_nothing()
    {
        var (f, item) = await HeldAsync();
        await using var _ = f;
        File.Delete(StagedPath(f, item));

        var o = await Actions(f).ImportAnywayAsync(item.Id);

        Assert.Equal((ImportOutcomeKind.Failed, "staged_file_missing", (long?)null), (o.Kind, o.Reason, o.FileId));
        Assert.Equal(1, f.Count("SELECT count(*) FROM files"));
        Assert.Equal(1, f.Count("SELECT count(*) FROM import_review"));   // kept: re-importing the source restores the bytes
        await AssertIndexLikeReloadAsync(f, item.File.Sha256);

        await Actions(f).SkipAsync(item.Id);   // and Skip still clears it
        Assert.Equal(0, f.Count("SELECT count(*) FROM import_review"));
        Assert.Equal(1, f.Count("SELECT count(*) FROM known_hashes WHERE status='ignored'"));
    }

    [Fact]
    public async Task Skip_updates_the_database_before_it_deletes_the_staged_file()
    {
        PipelineFixture? fixture = null;
        string? watched = null;
        (long Review, long Ignored)? atDelete = null;
        var store = new DeleteHookStore(path =>
        {
            if (path == watched) atDelete = (fixture!.Count("SELECT count(*) FROM import_review"), fixture.Count("SELECT count(*) FROM known_hashes WHERE status='ignored'"));
        });
        var (f, item) = await HeldAsync(store);
        await using var _ = f;
        fixture = f;
        watched = StagedPath(f, item);

        await Actions(f).SkipAsync(item.Id);

        Assert.Equal((0L, 1L), atDelete);
        Assert.Empty(f.Staging());
    }

    [Fact]
    public async Task Skip_never_forgets_bytes_the_library_holds()
    {
        var (f, item) = await HeldAsync();
        await using var _ = f;
        var other = await StoreMeanwhileAsync(f, item);
        CopyIntoStore(f, item);

        await Actions(f).SkipAsync(item.Id);

        Assert.Equal(0, f.Count("SELECT count(*) FROM import_review"));
        Assert.Equal(1, f.Count($"SELECT count(*) FROM known_hashes WHERE algo='sha256' AND status='in_library' AND file_id={other}"));
        Assert.Equal(0, f.Count("SELECT count(*) FROM known_hashes WHERE status='ignored'"));
        Assert.Empty(f.Staging());
        await AssertIndexLikeReloadAsync(f, item.File.Sha256);
    }

    [Fact]
    public async Task A_crash_after_the_import_anyway_commit_leaves_the_staged_file()
    {
        var (f, item) = await HeldAsync();
        await using var _ = f;
        f.Session.Crash = new CrashAtPoint(CrashPoint.ReviewImportAfterCommit);

        var crash = await Assert.ThrowsAsync<SimulatedCrashException>(() => Actions(f).ImportAnywayAsync(item.Id));

        Assert.Equal(CrashPoint.ReviewImportAfterCommit, crash.Point);
        Assert.Equal(2, f.Count("SELECT count(*) FROM files"));
        Assert.Equal(0, f.Count("SELECT count(*) FROM import_review"));
        Assert.Equal([StagedPath(f, item)], f.Staging());   // start-up repair renames it into place (Task 16)
        Assert.False(File.Exists(StoredPath(f, item)));
    }

    [Fact]
    public async Task A_full_disk_during_the_move_keeps_the_committed_row_and_the_staged_file()
    {
        var failMoves = false;
        var store = new MoveFaultStore((_, _) => failMoves ? new IOException("There is not enough space on the disk.", unchecked((int)0x80070070)) : null);
        var (f, item) = await HeldAsync(store);
        await using var _ = f;
        failMoves = true;

        var o = await Actions(f).ImportAnywayAsync(item.Id);

        Assert.Equal(ImportOutcomeKind.Failed, o.Kind);
        Assert.StartsWith(ImportOutcome.StoredMovePendingPrefix, o.Reason);
        var id = Assert.IsType<long>(o.FileId);
        Assert.Equal(1, f.Count($"SELECT count(*) FROM files WHERE id={id}"));
        Assert.Equal(0, f.Count("SELECT count(*) FROM import_review"));
        Assert.Equal([StagedPath(f, item)], f.Staging());
        await AssertIndexLikeReloadAsync(f, item.File.Sha256);
    }

    /// <summary>Stops the real code dead at one point, like a power cut (spec §9.2).</summary>
    private sealed class CrashAtPoint(string point) : ICrashPoints
    {
        public void Hit(string p)
        {
            if (p == point) throw new SimulatedCrashException(p);
        }
    }
}
