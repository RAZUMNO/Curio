using System.Security.Cryptography;
using Curio.Core.Files;
using Curio.Core.Hashing;
using Curio.Core.Import;
using Curio.Data.Import;
using Curio.Data.Library;
using Curio.Data.Maintenance;
using Curio.Data.Repositories;
using Curio.Data.Sql;

namespace Curio.Data.Tests;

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

    /// <summary>
    /// A library whose orig.png is in the Trash (moved there by <see cref="TrashService"/>), and again.png arriving from zone 3:
    /// a copy of orig.png's bytes, or (<paramref name="pixels"/>) other bytes with its pixels. It is held for review as
    /// in_trash, its pHash in the loaded index as a reload has it.
    /// </summary>
    private static async Task<(PipelineFixture F, ReviewItem Item, long Trashed)> InTrashAsync(bool pixels, IFileStore? files = null)
    {
        var f = await PipelineFixture.CreateAsync(files: files);
        try
        {
            using var img = PipelineFixture.Photoish(160, 120, 23);
            img.WriteToFile(f.Src("orig.png"));
            var orig = await f.Import(f.Src("orig.png"));
            Assert.Equal(ImportOutcomeKind.Imported, orig.Kind);
            await Trash(f).TrashAsync(orig.FileId!.Value);
            if (pixels) img.Pngsave(f.Src("again.png"), compression: 1);
            else File.Copy(f.Src("orig.png"), f.Src("again.png"));
            f.Motw.Zone = 3;
            var held = await f.Import(f.Src("again.png"));
            f.Motw.Zone = null;
            Assert.Equal((ImportOutcomeKind.HeldForReview, "in_trash", orig.FileId), (held.Kind, held.Reason, held.FileId));
            ReviewItem item;
            using (var r = f.Session.Db.OpenReader()) item = Assert.Single(ImportReviewRepository.List(r));
            Assert.Equal(("in_trash", orig.FileId, 3), (item.Kind, item.MatchFileId, item.File.MotwZone));
            await AssertIndexMatchesReloadAsync(f);
            return (f, item, orig.FileId.Value);
        }
        catch
        {
            await f.DisposeAsync();
            throw;
        }
    }

    private static ImportReviewActions Actions(PipelineFixture f) => new(f.Session, f.NearMatch);

    private static TrashService Trash(PipelineFixture f) => new(f.Session, f.NearMatch);

    private static FileRow Row(PipelineFixture f, long id)
    {
        using var c = f.Session.Db.OpenReader();
        return FilesRepository.GetById(c, null, id)!;
    }

    private static string StagedPath(PipelineFixture f, ReviewItem item) => Path.Combine(f.Session.Layout.StagingDir, item.StagedName);

    private static string StoredPath(PipelineFixture f, ReviewItem item) => f.Session.Layout.StoredPath(item.File.Sha256, item.File.Ext);

    /// <summary>The loaded near-match index holds what a fresh load from the DB holds: as many entries, and a hash-only entry for these bytes in both or in neither.</summary>
    private static async Task AssertIndexLikeReloadAsync(PipelineFixture f, Hash256 sha)
    {
        Assert.True(f.NearMatch.IsLoaded);
        var live = await f.NearMatch.GetAsync();
        await using var near = new NearMatchIndex(f.Session.Db, f.Clock);
        using var fresh = await near.GetAsync();
        Assert.Equal(fresh.Count, live.Count);
        Assert.Equal(fresh.Remove(sha), live.Remove(sha));
    }

    /// <summary>
    /// As <see cref="AssertIndexLikeReloadAsync"/>, without changing the loaded index (for use before more actions): as many
    /// entries, and the same nearest entry for every pHash the DB knows.
    /// </summary>
    private static async Task AssertIndexMatchesReloadAsync(PipelineFixture f)
    {
        Assert.True(f.NearMatch.IsLoaded);
        var live = await f.NearMatch.GetAsync();
        await using var near = new NearMatchIndex(f.Session.Db, f.Clock);
        using var fresh = await near.GetAsync();
        Assert.Equal(fresh.Count, live.Count);
        List<ulong> probes;
        using (var c = f.Session.Db.OpenReader()) probes = KnownHashesRepository.LoadPHashes(c).Select(e => e.PHash).ToList();
        Assert.All(probes, ph => Assert.Equal(fresh.FindNearest(ph, 0), live.FindNearest(ph, 0)));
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
    public async Task Skip_sets_status_changed_at()
    {
        var (f, item) = await HeldAsync();
        await using var _ = f;
        f.Clock.NowMs = 4_321;

        await Actions(f).SkipAsync(item.Id);

        Assert.Equal(1, f.Count("SELECT count(*) FROM known_hashes WHERE algo='sha256' AND status='ignored' AND status_changed_at=4321"));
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
    public async Task Import_anyway_puts_the_held_copy_in_place_for_a_stored_row_without_its_file()
    {
        var (f, item) = await HeldAsync();
        await using var _ = f;
        var other = await StoreMeanwhileAsync(f, item);   // committed, but its move into the store has not happened

        var o = await Actions(f).ImportAnywayAsync(item.Id);

        Assert.Equal((ImportOutcomeKind.AlreadyInLibrary, (long?)other), (o.Kind, o.FileId));
        Assert.Equal(0, f.Count("SELECT count(*) FROM import_review"));
        Assert.Empty(f.Staging());                       // the held copy is the row's file now, not deleted
        Assert.True(File.Exists(StoredPath(f, item)));
    }

    [Fact]
    public async Task Import_anyway_of_bytes_stored_meanwhile_and_trashed_restores_them()
    {
        var (f, item) = await HeldAsync();
        await using var _ = f;
        var other = await StoreMeanwhileAsync(f, item);
        CopyIntoStore(f, item);
        await new TrashService(f.Session, f.NearMatch).TrashAsync(other);

        var o = await Actions(f).ImportAnywayAsync(item.Id);

        Assert.Equal((ImportOutcomeKind.AlreadyInLibrary, (long?)other, (string?)null), (o.Kind, o.FileId, o.Reason));   // never left in the Trash
        Assert.Equal(1, f.Count($"SELECT count(*) FROM files WHERE id={other} AND status='inbox'"));
        Assert.Equal(1, f.Count($"SELECT count(*) FROM file_names WHERE file_id={other} AND name='small.jpg'"));
        Assert.Equal(0, f.Count("SELECT count(*) FROM import_review"));
        Assert.Empty(f.Staging());
        Assert.True(File.Exists(StoredPath(f, item)));
        await AssertIndexLikeReloadAsync(f, item.File.Sha256);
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
    public async Task Skip_of_previously_deleted_keeps_phash()
    {
        var (f, item) = await PreviouslyDeletedAsync();
        await using var _ = f;
        Assert.Equal(1, (await f.NearMatch.GetAsync()).Count);   // the held newcomer's hash-only entry

        await Actions(f).SkipAsync(item.Id);

        Assert.Equal(1, f.Count("SELECT count(*) FROM known_hashes WHERE algo='sha256' AND status='ignored' AND do_not_reimport=0 AND phash IS NOT NULL"));
        Assert.Equal(0, f.Count("SELECT count(*) FROM known_hashes WHERE status='deleted'"));
        var index = await f.NearMatch.GetAsync();
        Assert.Equal(1, index.Count);
        Assert.Equal((new PHashRef(null, item.File.Sha256), 0), index.FindNearest(item.File.PHash!.Value, 0));
        await AssertIndexLikeReloadAsync(f, item.File.Sha256);
        Assert.Empty(f.Staging());
        var again = await f.Import(f.Src("x.png"));
        Assert.Equal((ImportOutcomeKind.Skipped, "ignored"), (again.Kind, again.Reason));
    }

    [Fact]
    public async Task Skip_keeps_hash_only_entry()
    {
        var (f, item) = await HeldAsync();
        await using var _ = f;
        Assert.Equal(2, (await f.NearMatch.GetAsync()).Count);   // orig.png's file entry and the held newcomer's hash-only entry

        await Actions(f).SkipAsync(item.Id);

        var index = await f.NearMatch.GetAsync();   // the index loaded before the Skip: no restart, no reload
        Assert.Equal(2, index.Count);
        Assert.Equal(1, f.Count("SELECT count(*) FROM known_hashes WHERE algo='sha256' AND status='ignored' AND phash IS NOT NULL"));
        await AssertIndexMatchesReloadAsync(f);
        // A hash-only entry under the skipped SHA-256 (FindNearest cannot show it: orig.png's file entry wins a tie).
        Assert.True(index.Remove(item.File.Sha256));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Near_copy_of_skipped_file_is_held(bool reopen)
    {
        // An empty library: the skipped x.png's pHash is the only entry a look-alike can match.
        var (f, item) = await PreviouslyDeletedAsync();
        await using var _ = f;
        await Actions(f).SkipAsync(item.Id);
        if (reopen)
        {
            await f.ReopenAndRepairAsync();
            Assert.False(f.NearMatch.IsLoaded);
        }

        using (var x = NetVips.Image.NewFromFile(f.Src("x.png"))) x.Jpegsave(f.Src("x-copy.jpg"), q: 85);
        var near = await f.Import(f.Src("x-copy.jpg"));

        Assert.Equal((ImportOutcomeKind.HeldForReview, "near_match", (long?)null), (near.Kind, near.Reason, near.FileId));
        using var r = f.Session.Db.OpenReader();
        var held = Assert.Single(ImportReviewRepository.List(r));
        Assert.Equal("near_match", held.Kind);
        Assert.Null(held.MatchFileId);
        Assert.Equal(item.File.Sha256.ToArray(), held.MatchHash);
        Assert.InRange(held.Distance!.Value, 0, 8);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Exact_skipped_bytes_are_skipped_not_held(bool reopen)
    {
        var (f, item) = await HeldAsync();
        await using var _ = f;
        await Actions(f).SkipAsync(item.Id);
        if (reopen) await f.ReopenAndRepairAsync();

        File.Copy(f.Src("small.jpg"), f.Src("again.jpg"));
        var again = await f.Import(f.Src("again.jpg"));

        Assert.Equal((ImportOutcomeKind.Skipped, "ignored"), (again.Kind, again.Reason));
        Assert.Equal(0, f.Count("SELECT count(*) FROM import_review"));
        Assert.Empty(f.Staging());
        // The skipped pHash stays in the scan: the exact bytes never joined the index or replaced its entry.
        if (!f.NearMatch.IsLoaded) await f.NearMatch.GetAsync();
        await AssertIndexMatchesReloadAsync(f);
        Assert.Equal(2, (await f.NearMatch.GetAsync()).Count);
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

    // ---------------------------------------------------------------- in_trash holds: Restore now / Discard / Later

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Restore_from_trash_restores_the_file_and_adds_the_name(bool pixels)
    {
        var (f, item, id) = await InTrashAsync(pixels);
        await using var _ = f;
        var told = 0;
        f.Session.FileStatesChanged += _ => told++;

        var o = await Actions(f).RestoreFromTrashAsync(item.Id);

        Assert.Equal(1, told);
        var kind = pixels ? ImportOutcomeKind.SamePixels : ImportOutcomeKind.AlreadyInLibrary;
        Assert.Equal((kind, (long?)id, (string?)null), (o.Kind, o.FileId, o.Reason));
        Assert.Equal(1, f.Count($"SELECT count(*) FROM files WHERE id={id} AND status='inbox' AND trashed_at IS NULL AND restore_status IS NULL"));
        Assert.Equal(1, f.Count($"SELECT count(*) FROM file_names WHERE file_id={id} AND name='again.png'"));
        Assert.Equal(0, f.Count("SELECT count(*) FROM import_review"));
        Assert.Empty(f.Staging());
        Assert.Empty(Directory.GetFiles(f.Session.Layout.TrashDir));
        var row = Row(f, id);
        Assert.True(File.Exists(f.Session.Layout.StoredPath(row.Sha256, row.Ext)));
        // Other bytes with these pixels are recorded as the pipeline's step 7 records them: SHA-256 and MD5 as same_pixels.
        Assert.Equal(pixels ? 2 : 0, f.Count($"SELECT count(*) FROM known_hashes WHERE status='same_pixels' AND file_id={id}"));
        await AssertIndexLikeReloadAsync(f, item.File.Sha256);
        f.AssertConsistent();

        var second = await Actions(f).RestoreFromTrashAsync(item.Id);   // a second action finds the item gone
        Assert.Equal((ImportOutcomeKind.Skipped, "review_item_gone"), (second.Kind, second.Reason));
        var again = await f.Import(f.Src("again.png"));
        Assert.Equal((kind, (long?)id), (again.Kind, again.FileId));   // resolved, not held again
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Restore_of_a_file_restored_meanwhile_adds_the_name_and_drops_the_copy(bool pixels)
    {
        var (f, item, id) = await InTrashAsync(pixels);
        await using var _ = f;
        await Trash(f).RestoreAsync(id);   // from the Trash view, while the item waits

        var o = await Actions(f).RestoreFromTrashAsync(item.Id);

        // Other bytes find their live match through the item's match_file_id, and are recorded as its same_pixels.
        Assert.Equal((pixels ? ImportOutcomeKind.SamePixels : ImportOutcomeKind.AlreadyInLibrary, (long?)id), (o.Kind, o.FileId));
        Assert.Equal("inbox", Row(f, id).Status);
        Assert.Equal(pixels ? 2 : 0, f.Count($"SELECT count(*) FROM known_hashes WHERE status='same_pixels' AND file_id={id}"));
        Assert.Equal(1, f.Count($"SELECT count(*) FROM file_names WHERE file_id={id} AND name='again.png'"));
        Assert.Equal(0, f.Count("SELECT count(*) FROM import_review"));
        Assert.Empty(f.Staging());
        await AssertIndexLikeReloadAsync(f, item.File.Sha256);
        f.AssertConsistent();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Restore_of_a_file_purged_meanwhile_imports_the_held_copy(bool pixels)
    {
        var (f, item, id) = await InTrashAsync(pixels);
        await using var _ = f;
        f.Clock.NowMs += 31L * 24 * 3600 * 1000;
        Assert.Equal(1, await Trash(f).PurgeAsync(Ct));

        var o = await Actions(f).RestoreFromTrashAsync(item.Id);

        Assert.Equal(ImportOutcomeKind.Imported, o.Kind);
        var newId = Assert.IsType<long>(o.FileId);
        Assert.NotEqual(id, newId);
        var stored = StoredPath(f, item);
        Assert.True(File.Exists(stored));
        var mtime = f.Session.Files.Stat(stored)!.Value.LastWriteMs;
        Assert.Equal(1, f.Count($"SELECT count(*) FROM files WHERE id={newId} AND status='inbox' AND motw_zone=3 AND disk_mtime={mtime}"));
        Assert.Equal(1, f.Count("SELECT count(*) FROM files"));
        Assert.Equal(1, f.Count($"SELECT count(*) FROM file_names WHERE file_id={newId} AND name='again.png'"));
        Assert.Equal(1, f.Count($"SELECT count(*) FROM known_hashes WHERE algo='sha256' AND status='in_library' AND file_id={newId}"));
        Assert.Equal(0, f.Count("SELECT count(*) FROM import_review"));
        Assert.Empty(f.Staging());
        await AssertIndexLikeReloadAsync(f, item.File.Sha256);
        f.AssertConsistent();
    }

    [Fact]
    public async Task A_failed_move_during_restore_keeps_the_db_change_and_the_held_copy_for_repair()
    {
        string? trashDir = null;   // armed once the hold is set up: moves out of .trash then fail
        var store = new MoveFaultStore((from, _) =>
            trashDir is not null && from.StartsWith(trashDir, StringComparison.Ordinal) ? new IOException("injected move failure") : null);
        var (f, item, id) = await InTrashAsync(pixels: false, store);
        await using var _ = f;
        var row = Row(f, id);
        trashDir = f.Session.Layout.TrashDir;

        var e = await Assert.ThrowsAsync<IOException>(() => Actions(f).RestoreFromTrashAsync(item.Id));

        Assert.Equal("injected move failure", e.Message);
        // DB first (spec §9.2): the restore and the name stand, and the review row is gone.
        Assert.Equal("inbox", Row(f, id).Status);
        Assert.Equal(1, f.Count($"SELECT count(*) FROM file_names WHERE file_id={id} AND name='again.png'"));
        Assert.Equal(0, f.Count("SELECT count(*) FROM import_review"));
        Assert.Equal([StagedPath(f, item)], f.Staging());   // the held copy stays
        Assert.True(File.Exists(f.Session.Layout.TrashPath(row.Sha256, row.Ext)));

        trashDir = null;
        await f.ReopenAndRepairAsync();   // start-up repair puts the file where the row says
        f.AssertConsistent();
        Assert.True(File.Exists(StoredPath(f, item)));
    }

    [Fact]
    public async Task Restore_and_import_anyway_are_refused_while_the_library_is_busy()
    {
        var (f, item, id) = await InTrashAsync(pixels: false);
        await using var _ = f;

        using (await f.Session.Maintenance.EnterExclusiveAsync(Ct))
        {
            await Assert.ThrowsAsync<LibraryBusyException>(() => Actions(f).RestoreFromTrashAsync(item.Id));
            await Assert.ThrowsAsync<LibraryBusyException>(() => Actions(f).ImportAnywayAsync(item.Id));
        }

        Assert.Equal("trashed", Row(f, id).Status);
        Assert.Equal(1, f.Count("SELECT count(*) FROM import_review"));
        Assert.Equal([StagedPath(f, item)], f.Staging());
        Assert.Equal(ImportOutcomeKind.AlreadyInLibrary, (await Actions(f).RestoreFromTrashAsync(item.Id)).Kind);   // and works afterwards
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Restore_and_discard_of_the_same_item_end_cleanly(bool discardFirst)
    {
        var (f, item, id) = await InTrashAsync(pixels: false);
        await using var _ = f;
        var actions = Actions(f);
        var release = BlockWriter(f, out var blocker);
        Task discard;
        Task<ImportOutcome> restore;
        try
        {
            if (discardFirst)
            {
                discard = actions.DiscardAsync(item.Id);
                restore = actions.RestoreFromTrashAsync(item.Id);
            }
            else
            {
                restore = actions.RestoreFromTrashAsync(item.Id);
                discard = actions.DiscardAsync(item.Id);
            }
        }
        finally
        {
            release.SetResult();
        }

        await blocker;
        await discard;
        var o = await restore;

        Assert.Equal(0, f.Count("SELECT count(*) FROM import_review"));
        Assert.Empty(f.Staging());
        Assert.Equal(discardFirst ? ImportOutcomeKind.Skipped : ImportOutcomeKind.AlreadyInLibrary, o.Kind);
        Assert.Equal(discardFirst ? "trashed" : "inbox", Row(f, id).Status);
        Assert.Equal(discardFirst ? 0 : 1, f.Count("SELECT count(*) FROM file_names WHERE name='again.png'"));
        await AssertIndexLikeReloadAsync(f, item.File.Sha256);
        f.AssertConsistent();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Discard_drops_the_hold_and_records_nothing(bool pixels)
    {
        var (f, item, id) = await InTrashAsync(pixels);
        await using var _ = f;
        var hashes = f.Count("SELECT count(*) FROM known_hashes");

        await Actions(f).DiscardAsync(item.Id);

        Assert.Equal(0, f.Count("SELECT count(*) FROM import_review"));
        Assert.Empty(f.Staging());
        Assert.Equal("trashed", Row(f, id).Status);
        Assert.Equal(0, f.Count("SELECT count(*) FROM file_names WHERE name='again.png'"));
        Assert.Equal(hashes, f.Count("SELECT count(*) FROM known_hashes"));
        Assert.Equal(0, f.Count("SELECT count(*) FROM known_hashes WHERE status IN ('ignored', 'same_pixels')"));
        await AssertIndexLikeReloadAsync(f, item.File.Sha256);
        f.AssertConsistent();
        var again = await f.Import(f.Src("again.png"));
        Assert.Equal((ImportOutcomeKind.HeldForReview, "in_trash"), (again.Kind, again.Reason));   // held again
    }

    [Fact]
    public async Task Discard_puts_the_held_copy_in_the_trash_when_the_trashed_file_has_no_other()
    {
        var (f, item, id) = await InTrashAsync(pixels: false);
        await using var _ = f;
        var row = Row(f, id);
        File.Delete(f.Session.Layout.TrashPath(row.Sha256, row.Ext));   // the trashed row's own copy is lost

        await Actions(f).DiscardAsync(item.Id);

        Assert.Equal(0, f.Count("SELECT count(*) FROM import_review"));
        Assert.Empty(f.Staging());   // these bytes were the trashed file's last copy: they are in the Trash now, where the row says
        Assert.True(File.Exists(f.Session.Layout.TrashPath(row.Sha256, row.Ext)));
        f.AssertConsistent();
    }

    [Fact]
    public async Task Restore_puts_the_held_copy_in_the_store_when_the_restored_file_has_no_other()
    {
        var (f, item, id) = await InTrashAsync(pixels: false);
        await using var _ = f;
        var row = Row(f, id);
        File.Delete(f.Session.Layout.TrashPath(row.Sha256, row.Ext));   // the trashed row's own copy is lost

        var o = await Actions(f).RestoreFromTrashAsync(item.Id);

        Assert.Equal((ImportOutcomeKind.AlreadyInLibrary, (long?)id), (o.Kind, o.FileId));
        Assert.Empty(f.Staging());   // the restored file's only copy became its stored file
        Assert.True(File.Exists(StoredPath(f, item)));
        f.AssertConsistent();
    }

    /// <summary>
    /// a.txt (an unknown type, stored under its arrival extension) is in the Trash, and its bytes arrive again as a.dat: held
    /// as in_trash under <c>&lt;sha&gt;.dat</c>. Then the trashed row's own copy is lost, so the held copy is its last one.
    /// </summary>
    private static async Task<(ReviewItem Item, FileRow Row)> LastCopyHeldUnderAnotherExtensionAsync(PipelineFixture f)
    {
        await File.WriteAllTextAsync(f.Src("a.txt"), "the only copy", Ct);
        var id = (await f.Import(f.Src("a.txt"))).FileId!.Value;
        await Trash(f).TrashAsync(id);
        File.Copy(f.Src("a.txt"), f.Src("a.dat"));
        Assert.Equal("in_trash", (await f.Import(f.Src("a.dat"))).Reason);
        ReviewItem item;
        using (var r = f.Session.Db.OpenReader()) item = Assert.Single(ImportReviewRepository.List(r));
        Assert.Equal("dat", item.File.Ext);
        var row = Row(f, id);
        Assert.Equal("txt", row.Ext);
        File.Delete(f.Session.Layout.TrashPath(row.Sha256, row.Ext));
        return (item, row);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_held_copy_under_another_extension_becomes_the_file_its_row_lost(bool discard)
    {
        await using var f = await PipelineFixture.CreateAsync();
        var (item, row) = await LastCopyHeldUnderAnotherExtensionAsync(f);

        if (discard) await Actions(f).DiscardAsync(item.Id);
        else Assert.Equal(ImportOutcomeKind.AlreadyInLibrary, (await Actions(f).RestoreFromTrashAsync(item.Id)).Kind);

        // The held bytes are the row's last copy: they become its file, under the row's extension, where its status says.
        var place = discard ? f.Session.Layout.TrashPath(row.Sha256, "txt") : f.Session.Layout.StoredPath(row.Sha256, "txt");
        Assert.True(File.Exists(place), "the row's file is gone");
        Assert.Equal("the only copy", await File.ReadAllTextAsync(place, Ct));
        Assert.Empty(f.Staging());
        Assert.Equal(0, f.Count("SELECT count(*) FROM import_review"));
        f.AssertConsistent();
    }

    [Fact]
    public async Task Discard_during_a_files_root_move_is_refused_and_keeps_a_last_copy_where_it_is()
    {
        await using var f = await PipelineFixture.CreateAsync();
        var (item, row) = await LastCopyHeldUnderAnotherExtensionAsync(f);

        using (await f.Session.Maintenance.EnterExclusiveAsync(Ct))
        {
            await Assert.ThrowsAsync<LibraryBusyException>(() => Actions(f).DiscardAsync(item.Id));
        }

        Assert.Equal(1, f.Count("SELECT count(*) FROM import_review"));
        Assert.Equal([StagedPath(f, item)], f.Staging());
        await Actions(f).DiscardAsync(item.Id);   // afterwards the held copy becomes the file its row lost
        Assert.True(File.Exists(f.Session.Layout.TrashPath(row.Sha256, row.Ext)));
        f.AssertConsistent();
    }

    /// <summary>
    /// Every action takes the maintenance gate before it reads the files root and keeps it until its file step is done, so a
    /// files-root move never runs between its DB step and its file step (ts-ahp.14 re-review).
    /// </summary>
    [Theory]
    [InlineData("import_anyway")]
    [InlineData("skip")]
    [InlineData("discard")]
    [InlineData("restore")]
    public async Task Every_review_action_is_refused_while_a_files_root_move_holds_the_library(string action)
    {
        var (f, item) = await HeldAsync();
        await using var _ = f;
        Task Act() => action switch
        {
            "import_anyway" => Actions(f).ImportAnywayAsync(item.Id),
            "skip" => Actions(f).SkipAsync(item.Id),
            "discard" => Actions(f).DiscardAsync(item.Id),
            _ => Actions(f).RestoreFromTrashAsync(item.Id),
        };

        var move = await f.Session.Maintenance.EnterExclusiveAsync(Ct);
        await Assert.ThrowsAsync<LibraryBusyException>(Act);
        move.Dispose();

        Assert.Equal(1, f.Count("SELECT count(*) FROM import_review"));
        Assert.Equal([StagedPath(f, item)], f.Staging());
        Assert.Equal(1, f.Count("SELECT count(*) FROM files"));
        Assert.Equal(0, f.Count("SELECT count(*) FROM known_hashes WHERE status='ignored'"));
    }

    [Fact]
    public async Task Skip_of_an_in_trash_item_discards_it_without_ignoring_the_hash()
    {
        var (f, item, id) = await InTrashAsync(pixels: true);
        await using var _ = f;

        await Actions(f).SkipAsync(item.Id);

        Assert.Equal(0, f.Count("SELECT count(*) FROM import_review"));
        Assert.Equal(0, f.Count("SELECT count(*) FROM known_hashes WHERE status='ignored'"));
        Assert.Empty(f.Staging());
        Assert.Equal("trashed", Row(f, id).Status);
        await AssertIndexLikeReloadAsync(f, item.File.Sha256);
        Assert.Equal("in_trash", (await f.Import(f.Src("again.png"))).Reason);   // held again, not skipped as ignored
    }

    [Fact]
    public async Task Import_anyway_of_an_in_trash_item_restores_the_file()
    {
        var (f, item, id) = await InTrashAsync(pixels: true);
        await using var _ = f;

        var o = await Actions(f).ImportAnywayAsync(item.Id);

        Assert.Equal((ImportOutcomeKind.SamePixels, (long?)id), (o.Kind, o.FileId));
        Assert.Equal("inbox", Row(f, id).Status);
        Assert.Equal(1, f.Count("SELECT count(*) FROM files"));   // the trashed file came back; no second copy of its pixels
        Assert.Equal(1, f.Count($"SELECT count(*) FROM file_names WHERE file_id={id} AND name='again.png'"));
        Assert.Equal(0, f.Count("SELECT count(*) FROM import_review"));
        Assert.Empty(f.Staging());
        await AssertIndexLikeReloadAsync(f, item.File.Sha256);
        f.AssertConsistent();
    }

    [Fact]
    public async Task Restore_from_trash_of_another_kind_of_hold_changes_nothing()
    {
        var (f, item) = await HeldAsync();
        await using var _ = f;

        var o = await Actions(f).RestoreFromTrashAsync(item.Id);

        Assert.Equal((ImportOutcomeKind.Skipped, "not_in_trash"), (o.Kind, o.Reason));
        Assert.Equal(1, f.Count("SELECT count(*) FROM import_review"));
        Assert.Equal(1, f.Count("SELECT count(*) FROM files"));
        Assert.Equal([StagedPath(f, item)], f.Staging());
    }

    /// <summary>Stops the real code dead at one point, like a power cut (spec §9.2).</summary>
    private sealed class CrashAtPoint(string point) : ICrashPoints
    {
        public void Hit(string p)
        {
            if (p == point) throw new SimulatedCrashException(p);
        }
    }

    // T19-a: the check tells the user to remove an item whose held copy is gone with Skip or Discard: both must work then.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Skip_and_Discard_work_when_the_held_copy_is_missing(bool discard)
    {
        await using var f = await PipelineFixture.CreateAsync();
        await File.WriteAllTextAsync(f.Src("a.txt"), "trashed bytes", Ct);
        var id = (await f.Import(f.Src("a.txt"))).FileId!.Value;
        await new TrashService(f.Session, f.NearMatch).TrashAsync(id);
        await File.WriteAllTextAsync(f.Src("b.txt"), "trashed bytes", Ct);
        Assert.Equal(ImportOutcomeKind.HeldForReview, (await f.Import(f.Src("b.txt"))).Kind);
        long item;
        using (var c = f.Session.Db.OpenReader()) item = Assert.Single(ImportReviewRepository.List(c)).Id;
        File.Delete(Assert.Single(f.Staging()));
        var actions = new ImportReviewActions(f.Session, f.NearMatch);

        if (discard) await actions.DiscardAsync(item);
        else await actions.SkipAsync(item);

        Assert.Equal(0, f.Count("SELECT count(*) FROM import_review"));
        Assert.Equal(1, f.Count("SELECT count(*) FROM files WHERE status='trashed'"));
    }
}
