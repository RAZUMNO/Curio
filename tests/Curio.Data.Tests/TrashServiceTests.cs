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

public class TrashServiceTests
{
    private const long Day = 24L * 3600 * 1000;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Hash256 Sha(string path) => Hash256.FromBytes(SHA256.HashData(File.ReadAllBytes(path)));

    private static string Hex(Hash256 h) => Convert.ToHexString(h.ToArray());

    private static FileRow Row(PipelineFixture f, long id)
    {
        using var c = f.Session.Db.OpenReader();
        return FilesRepository.GetById(c, null, id)!;
    }

    private static string Stored(PipelineFixture f, FileRow r) => f.Session.Layout.StoredPath(r.Sha256, r.Ext);

    private static string Trashed(PipelineFixture f, FileRow r) => f.Session.Layout.TrashPath(r.Sha256, r.Ext);

    /// <summary>The file holding the <c>in_library</c> pixel-hash row of <paramref name="px"/>, or null.</summary>
    private static long? PixelHolder(PipelineFixture f, Hash256 px)
    {
        using var c = f.Session.Db.OpenReader();
        var k = KnownHashesRepository.Get(c, null, HashAlgo.Pixel, px.ToArray());
        return k is { Status: KnownHashStatus.InLibrary } ? k.FileId : null;
    }

    /// <summary>
    /// The loaded near-match index holds what a fresh load from the DB holds: as many entries, and the same nearest entry
    /// for every pHash the DB knows (the tie rule does not depend on insertion order, so equal contents give equal answers).
    /// </summary>
    private static async Task AssertIndexLikeReloadAsync(PipelineFixture f)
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

    private static Task RememberDeletedAsync(PipelineFixture f, string path) =>
        f.Session.Db.Writer.RunAsync((c, tx) =>
        {
            KnownHashesRepository.Upsert(c, tx, new KnownHash(HashAlgo.Sha256, Sha(path).ToArray(), KnownHashStatus.Deleted, null, null, null, true), 1);
            return 0;
        }, Ct);

    /// <summary>
    /// Two live library files with the same pixels and other bytes: <c>A</c> (a.png, stored first, holds the pixel-hash row)
    /// and <c>T</c> (x.png, stored by Import anyway of a previously deleted hold, which leaves the row with A). The near-match
    /// index is loaded. <paramref name="afterA"/> runs once A is stored, before x.png arrives.
    /// </summary>
    internal static async Task<(long A, long T, Hash256 Px)> TwinsAsync(PipelineFixture f, NetVips.Image img, Func<long, Task>? afterA = null)
    {
        img.WriteToFile(f.Src("x.png"));
        await RememberDeletedAsync(f, f.Src("x.png"));
        img.Pngsave(f.Src("a.png"), compression: 1);
        var a = await f.Import(f.Src("a.png"));
        Assert.Equal(ImportOutcomeKind.Imported, a.Kind);
        if (afterA is not null) await afterA(a.FileId!.Value);
        var held = await f.Import(f.Src("x.png"));
        Assert.Equal((ImportOutcomeKind.HeldForReview, "previously_deleted"), (held.Kind, held.Reason));
        long reviewId;
        using (var c = f.Session.Db.OpenReader()) reviewId = Assert.Single(ImportReviewRepository.List(c)).Id;
        var t = await new ImportReviewActions(f.Session, f.NearMatch).ImportAnywayAsync(reviewId);
        Assert.Equal(ImportOutcomeKind.Imported, t.Kind);
        var px = Row(f, a.FileId!.Value).PixelHash!.Value;
        Assert.Equal(px, Row(f, t.FileId!.Value).PixelHash);
        Assert.Equal(a.FileId, PixelHolder(f, px));
        return (a.FileId.Value, t.FileId.Value, px);
    }

    [Fact]
    public async Task Trash_restore_and_purge_tell_the_tags_of_the_file()
    {
        await using var f = await PipelineFixture.CreateAsync();
        await File.WriteAllTextAsync(f.Src("a.txt"), "tagged", Ct);
        var id = (await f.Import(f.Src("a.txt"))).FileId!.Value;
        var (a, b) = (TagSeed.Tag(f.Session.Db, "a"), TagSeed.Tag(f.Session.Db, "b"));
        TagSeed.Give(f.Session.Db, a, id);
        TagSeed.Give(f.Session.Db, b, id);
        var told = new List<string>();
        f.Session.FileStatesChanged += tags => told.Add($"{string.Join(',', tags.Order())} {f.Count("SELECT count(*) FROM files WHERE status='trashed'")}");
        var trash = new TrashService(f.Session, f.NearMatch);

        await trash.TrashAsync(id);
        await trash.RestoreAsync(id);
        await trash.TrashAsync(id);
        f.Clock.NowMs += 31 * Day;
        Assert.Equal(1, await trash.PurgeAsync(Ct));

        // Each after its commit; the purged file's tags were read before its rows went.
        Assert.Equal([$"{a},{b} 1", $"{a},{b} 0", $"{a},{b} 1", $"{a},{b} 0"], told);
    }

    // The listener still has to hear that states changed, or its sets of trashed files stay as they were.
    [Fact]
    public async Task A_change_of_states_is_told_when_its_tags_cannot_be_read()
    {
        await using var f = await PipelineFixture.CreateAsync();
        await f.Session.Db.Writer.RunAsync((c, tx) => c.Cmd("ALTER TABLE file_tags RENAME TO file_tags_gone", tx).RunNonQuery(), Ct);
        var told = new List<int>();
        f.Session.FileStatesChanged += tags => told.Add(tags.Count);

        f.Session.RaiseFileStatesChangedOf([1]);

        Assert.Equal([0], told);
        await f.Session.Db.Writer.RunAsync((c, tx) => c.Cmd("ALTER TABLE file_tags_gone RENAME TO file_tags", tx).RunNonQuery(), Ct);
    }

    [Fact]
    public async Task Trash_restore_purge_cycle()
    {
        await using var f = await PipelineFixture.CreateAsync();
        await File.WriteAllTextAsync(f.Src("a.txt"), "hello trash", Ct);
        var id = (await f.Import(f.Src("a.txt"))).FileId!.Value;
        var trash = new TrashService(f.Session, f.NearMatch);

        await trash.TrashAsync(id);
        Assert.Equal(1, f.Count($"SELECT count(*) FROM files WHERE status='trashed' AND restore_status='inbox' AND trashed_at={f.Clock.NowMs}"));
        Assert.Single(Directory.GetFiles(f.Session.Layout.TrashDir));
        Assert.False(File.Exists(Stored(f, Row(f, id))));

        await trash.RestoreAsync(id);
        Assert.Equal(1, f.Count("SELECT count(*) FROM files WHERE status='inbox' AND trashed_at IS NULL AND restore_status IS NULL"));
        Assert.Empty(Directory.GetFiles(f.Session.Layout.TrashDir));
        Assert.True(File.Exists(Stored(f, Row(f, id))));

        await trash.TrashAsync(id);
        f.Clock.NowMs += 31 * Day;
        Assert.Equal(1, await trash.PurgeAsync(Ct));
        Assert.Equal(0, f.Count("SELECT count(*) FROM files"));
        Assert.Equal(2, f.Count("SELECT count(*) FROM known_hashes WHERE status='deleted' AND do_not_reimport=1 AND file_id IS NULL AND first_seen=1000"));
        Assert.Empty(Directory.GetFiles(f.Session.Layout.TrashDir));

        await File.WriteAllTextAsync(f.Src("b.txt"), "hello trash", Ct);
        var again = await f.Import(f.Src("b.txt"));
        Assert.Equal((ImportOutcomeKind.HeldForReview, "previously_deleted"), (again.Kind, again.Reason));
    }

    [Fact]
    public async Task Trash_and_restore_keep_an_archived_status()
    {
        await using var f = await PipelineFixture.CreateAsync();
        await File.WriteAllTextAsync(f.Src("a.txt"), "archived", Ct);
        var id = (await f.Import(f.Src("a.txt"))).FileId!.Value;
        await f.Session.Db.Writer.RunAsync((c, tx) => c.Cmd($"UPDATE files SET status='archived' WHERE id={id}", tx).RunNonQuery(), Ct);
        var trash = new TrashService(f.Session, f.NearMatch);

        await trash.RestoreAsync(id);   // not in the Trash: nothing changes
        Assert.Equal(1, f.Count("SELECT count(*) FROM files WHERE status='archived' AND restore_status IS NULL"));

        await trash.TrashAsync(id);
        Assert.Equal(1, f.Count("SELECT count(*) FROM files WHERE status='trashed' AND restore_status='archived'"));
        await trash.RestoreAsync(id);
        Assert.Equal(1, f.Count("SELECT count(*) FROM files WHERE status='archived' AND restore_status IS NULL AND trashed_at IS NULL"));
        Assert.True(File.Exists(Stored(f, Row(f, id))));
    }

    [Fact]
    public async Task Trashing_twice_keeps_the_first_trash_time()
    {
        await using var f = await PipelineFixture.CreateAsync();
        await File.WriteAllTextAsync(f.Src("a.txt"), "twice", Ct);
        var id = (await f.Import(f.Src("a.txt"))).FileId!.Value;
        var trash = new TrashService(f.Session, f.NearMatch);
        await trash.TrashAsync(id);
        f.Clock.NowMs += 5 * Day;

        await trash.TrashAsync(id);

        Assert.Equal(1, f.Count("SELECT count(*) FROM files WHERE status='trashed' AND restore_status='inbox' AND trashed_at=1000"));
        Assert.True(File.Exists(Trashed(f, Row(f, id))));
    }

    [Fact]
    public async Task Unknown_files_cannot_be_trashed_or_restored()
    {
        await using var f = await PipelineFixture.CreateAsync();
        var trash = new TrashService(f.Session, f.NearMatch);

        await Assert.ThrowsAsync<KeyNotFoundException>(() => trash.TrashAsync(42));
        await Assert.ThrowsAsync<KeyNotFoundException>(() => trash.RestoreAsync(42));
    }

    [Fact]
    public async Task Trash_of_a_file_missing_from_the_store_still_records_it()
    {
        await using var f = await PipelineFixture.CreateAsync();
        await File.WriteAllTextAsync(f.Src("a.txt"), "gone", Ct);
        var id = (await f.Import(f.Src("a.txt"))).FileId!.Value;
        File.Delete(Stored(f, Row(f, id)));   // the library check reports it as missing

        await new TrashService(f.Session, f.NearMatch).TrashAsync(id);

        Assert.Equal("trashed", Row(f, id).Status);
        Assert.Empty(Directory.GetFiles(f.Session.Layout.TrashDir));
    }

    [Fact]
    public async Task Purge_takes_only_files_trashed_longer_than_the_trash_period()
    {
        await using var f = await PipelineFixture.CreateAsync();
        await File.WriteAllTextAsync(f.Src("old.txt"), "old", Ct);
        await File.WriteAllTextAsync(f.Src("new.txt"), "new", Ct);
        var old = (await f.Import(f.Src("old.txt"))).FileId!.Value;
        var young = (await f.Import(f.Src("new.txt"))).FileId!.Value;
        var trash = new TrashService(f.Session, f.NearMatch);
        await trash.TrashAsync(old);
        f.Clock.NowMs += 2 * Day;
        await trash.TrashAsync(young);
        f.Clock.NowMs += 29 * Day;   // old: 31 days in the Trash, young: 29

        Assert.Equal(1, await trash.PurgeAsync(Ct));
        Assert.Equal(0, f.Count($"SELECT count(*) FROM files WHERE id={old}"));
        Assert.Equal("trashed", Row(f, young).Status);
        Assert.Equal(0, await trash.PurgeAsync(Ct));

        await f.Session.SaveSettingsAsync(f.Session.Settings with { TrashDays = 7 });
        Assert.Equal(1, await trash.PurgeAsync(Ct));
        Assert.Equal(0, f.Count("SELECT count(*) FROM files"));
        Assert.Empty(Directory.GetFiles(f.Session.Layout.TrashDir));
    }

    [Fact]
    public async Task Purge_works_through_a_backlog_in_batches()
    {
        await using var f = await PipelineFixture.CreateAsync();
        var trash = new TrashService(f.Session, f.NearMatch) { PurgeBatchSize = 2 };
        for (var i = 0; i < 5; i++)
        {
            await File.WriteAllTextAsync(f.Src($"{i}.txt"), $"backlog {i}", Ct);
            await trash.TrashAsync((await f.Import(f.Src($"{i}.txt"))).FileId!.Value);
        }

        f.Clock.NowMs += 31 * Day;

        Assert.Equal(5, await trash.PurgeAsync(Ct));
        Assert.Equal(0, f.Count("SELECT count(*) FROM files"));
        Assert.Equal(10, f.Count("SELECT count(*) FROM known_hashes WHERE status='deleted'"));
        Assert.Empty(Directory.GetFiles(f.Session.Layout.TrashDir));
    }

    [Fact]
    public async Task Purging_the_newest_file_does_not_free_its_id()
    {
        await using var f = await PipelineFixture.CreateAsync();
        await f.Session.SaveSettingsAsync(f.Session.Settings with { RememberDeleted = false });
        await File.WriteAllTextAsync(f.Src("a.txt"), "first", Ct);
        await File.WriteAllTextAsync(f.Src("b.txt"), "newest", Ct);
        var first = (await f.Import(f.Src("a.txt"))).FileId!.Value;
        var newest = (await f.Import(f.Src("b.txt"))).FileId!.Value;
        var trash = new TrashService(f.Session, f.NearMatch);
        await trash.TrashAsync(newest);
        f.Clock.NowMs += 31 * Day;
        Assert.Equal(1, await trash.PurgeAsync(Ct));

        await File.WriteAllTextAsync(f.Src("c.txt"), "next", Ct);
        var next = (await f.Import(f.Src("c.txt"))).FileId!.Value;
        var back = (await f.Import(f.Src("b.txt"))).FileId!.Value;   // the purged bytes themselves, imported anew

        Assert.True(newest > first);
        Assert.Equal(newest + 1, next);   // a selection, job outcome or thumbnail of the purged file never names another file
        Assert.Equal(newest + 2, back);
    }

    [Fact]
    public async Task Purge_lets_a_waiting_files_root_move_go_first_between_batches()
    {
        await using var f = await PipelineFixture.CreateAsync();
        var trash = new TrashService(f.Session, f.NearMatch) { PurgeBatchSize = 2 };
        for (var i = 0; i < 5; i++)
        {
            await File.WriteAllTextAsync(f.Src($"{i}.txt"), $"backlog {i}", Ct);
            await trash.TrashAsync((await f.Import(f.Src($"{i}.txt"))).FileId!.Value);
        }

        f.Clock.NowMs += 31 * Day;
        Task<IDisposable>? move = null;
        // A files-root move asks for the gate while the first batch is purged; it waits for the purge's shared lease.
        f.Session.Crash = new HookAt(CrashPoint.PurgeAfterCommit, () => move = f.Session.Maintenance.EnterExclusiveAsync(Ct));

        Assert.Equal(2, await trash.PurgeAsync(Ct));   // the first batch only

        Assert.Equal(3, f.Count("SELECT count(*) FROM files WHERE status='trashed'"));
        Assert.Equal(3, Directory.GetFiles(f.Session.Layout.TrashDir).Length);
        var lease = await move!.WaitAsync(TimeSpan.FromSeconds(30), Ct);   // released by the purge, not by a timer
        await Assert.ThrowsAsync<LibraryBusyException>(() => trash.PurgeAsync(Ct));
        lease.Dispose();
        Assert.Equal(3, await trash.PurgeAsync(Ct));   // the job runs again later for the rest
        Assert.Equal(0, f.Count("SELECT count(*) FROM files"));
    }

    [Fact]
    public async Task Purge_without_remember_deleted_lets_the_bytes_come_back()
    {
        await using var f = await PipelineFixture.CreateAsync();
        await f.Session.SaveSettingsAsync(f.Session.Settings with { RememberDeleted = false });
        await File.WriteAllTextAsync(f.Src("a.txt"), "forget me", Ct);
        var id = (await f.Import(f.Src("a.txt"))).FileId!.Value;
        var trash = new TrashService(f.Session, f.NearMatch);
        await trash.TrashAsync(id);
        f.Clock.NowMs += 31 * Day;

        Assert.Equal(1, await trash.PurgeAsync(Ct));

        Assert.Equal(2, f.Count("SELECT count(*) FROM known_hashes WHERE status='deleted' AND do_not_reimport=0"));
        var again = await f.Import(f.Src("a.txt"));
        Assert.Equal(ImportOutcomeKind.Imported, again.Kind);
        Assert.Equal(1, f.Count("SELECT count(*) FROM files WHERE status='inbox'"));
    }

    [Fact]
    public async Task Purged_image_still_near_matches()
    {
        await using var f = await PipelineFixture.CreateAsync();
        using var img = PipelineFixture.Photoish(400, 300, 11);
        img.WriteToFile(f.Src("p.png"));
        var id = (await f.Import(f.Src("p.png"))).FileId!.Value;   // loads the index
        var sha = Sha(f.Src("p.png"));
        var trash = new TrashService(f.Session, f.NearMatch);
        await trash.TrashAsync(id);
        await AssertIndexLikeReloadAsync(f);   // trash does not change the index
        f.Clock.NowMs += 31 * Day;
        Assert.Equal(1, await trash.PurgeAsync(Ct));
        Assert.True(f.NearMatch.IsLoaded);
        await AssertIndexLikeReloadAsync(f);

        using (var half = img.Resize(0.5)) half.Jpegsave(f.Src("p-small.jpg"), q: 75);
        Assert.Equal(ImportOutcomeKind.HeldForReview, (await f.Import(f.Src("p-small.jpg"))).Kind);
        using var c = f.Session.Db.OpenReader();
        var item = ImportReviewRepository.List(c).Single();
        Assert.Equal("near_match", item.Kind);
        Assert.Null(item.MatchFileId);
        Assert.Equal(sha.ToArray(), item.MatchHash);
    }

    [Fact]
    public async Task Purge_points_a_held_near_match_at_the_deleted_hash()
    {
        await using var f = await PipelineFixture.CreateAsync();
        using var img = PipelineFixture.Photoish(400, 300, 12);
        img.WriteToFile(f.Src("orig.png"));
        var id = (await f.Import(f.Src("orig.png"))).FileId!.Value;
        using (var half = img.Resize(0.5)) half.Jpegsave(f.Src("small.jpg"), q: 75);
        Assert.Equal(ImportOutcomeKind.HeldForReview, (await f.Import(f.Src("small.jpg"))).Kind);
        var trash = new TrashService(f.Session, f.NearMatch);
        await trash.TrashAsync(id);
        f.Clock.NowMs += 31 * Day;

        Assert.Equal(1, await trash.PurgeAsync(Ct));

        using (var c = f.Session.Db.OpenReader())
        {
            var item = ImportReviewRepository.List(c).Single();
            Assert.Null(item.MatchFileId);
            Assert.Equal(Sha(f.Src("orig.png")).ToArray(), item.MatchHash);   // as if it had arrived after the purge
        }

        await AssertIndexLikeReloadAsync(f);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Purge_keeps_an_in_trash_hold_and_points_it_at_the_deleted_hash(bool pixels)
    {
        await using var f = await PipelineFixture.CreateAsync();
        using var img = PipelineFixture.Photoish(160, 120, 39);
        img.WriteToFile(f.Src("p.png"));
        var id = (await f.Import(f.Src("p.png"))).FileId!.Value;
        var sha = Sha(f.Src("p.png"));
        var trash = new TrashService(f.Session, f.NearMatch);
        await trash.TrashAsync(id);
        if (pixels) img.Pngsave(f.Src("held.png"), compression: 1);   // other bytes, same pixels
        else File.Copy(f.Src("p.png"), f.Src("held.png"));
        var held = await f.Import(f.Src("held.png"));
        Assert.Equal((ImportOutcomeKind.HeldForReview, (long?)id, "in_trash"), (held.Kind, held.FileId, held.Reason));
        f.Clock.NowMs += 31 * Day;

        Assert.Equal(1, await trash.PurgeAsync(Ct));

        ReviewItem item;
        using (var c = f.Session.Db.OpenReader()) item = ImportReviewRepository.List(c).Single();
        Assert.Equal(("in_trash", (long?)null), (item.Kind, item.MatchFileId));
        Assert.Equal(sha.ToArray(), item.MatchHash);   // as for a held near match: the deleted hash it matched
        Assert.Equal([Path.Combine(f.Session.Layout.StagingDir, item.StagedName)], f.Staging());   // the held copy stays
        Assert.Equal(0, f.Count("SELECT count(*) FROM files"));
        await AssertIndexLikeReloadAsync(f);
        f.AssertConsistent();
        var again = await f.Import(f.Src("held.png"));
        Assert.Equal((ImportOutcomeKind.HeldForReview, "already_held"), (again.Kind, again.Reason));
    }

    [Fact]
    public async Task Busy_library_refuses_trash_restore_and_purge()
    {
        await using var f = await PipelineFixture.CreateAsync();
        await File.WriteAllTextAsync(f.Src("a.txt"), "x", Ct);
        await File.WriteAllTextAsync(f.Src("b.txt"), "y", Ct);
        var id = (await f.Import(f.Src("a.txt"))).FileId!.Value;
        var other = (await f.Import(f.Src("b.txt"))).FileId!.Value;
        var trash = new TrashService(f.Session, f.NearMatch);
        await trash.TrashAsync(other);
        f.Clock.NowMs += 31 * Day;

        using (await f.Session.Maintenance.EnterExclusiveAsync(Ct))
        {
            await Assert.ThrowsAsync<LibraryBusyException>(() => trash.TrashAsync(id));
            await Assert.ThrowsAsync<LibraryBusyException>(() => trash.RestoreAsync(other));
            await Assert.ThrowsAsync<LibraryBusyException>(() => trash.PurgeAsync(Ct));
        }

        Assert.Equal("inbox", Row(f, id).Status);
        Assert.Equal("trashed", Row(f, other).Status);
        Assert.Equal(1, await trash.PurgeAsync(Ct));   // and all work again afterwards
    }

    [Fact]
    public async Task Trash_is_refused_while_a_files_root_move_waits_for_the_gate()
    {
        await using var f = await PipelineFixture.CreateAsync();
        await File.WriteAllTextAsync(f.Src("a.txt"), "x", Ct);
        var id = (await f.Import(f.Src("a.txt"))).FileId!.Value;
        var trash = new TrashService(f.Session, f.NearMatch);
        var check = f.Session.Maintenance.TryEnterShared()!;   // a library check slice
        var move = f.Session.Maintenance.EnterExclusiveAsync(Ct);

        await Assert.ThrowsAsync<LibraryBusyException>(() => trash.TrashAsync(id));

        check.Dispose();
        (await move.WaitAsync(TimeSpan.FromSeconds(30), Ct)).Dispose();
        await trash.TrashAsync(id);
        Assert.Equal("trashed", Row(f, id).Status);
    }

    [Fact]
    public async Task Trash_hands_the_pixel_row_to_a_live_twin_and_restore_leaves_it_there()
    {
        await using var f = await PipelineFixture.CreateAsync();
        using var img = PipelineFixture.Photoish(160, 120, 31);
        var (a, t, px) = await TwinsAsync(f, img);
        var trash = new TrashService(f.Session, f.NearMatch);

        await trash.TrashAsync(a);
        Assert.Equal(t, PixelHolder(f, px));
        img.Pngsave(f.Src("c.png"), compression: 9);   // other bytes, same pixels
        var c = await f.Import(f.Src("c.png"));
        Assert.Equal((ImportOutcomeKind.SamePixels, (long?)t, (string?)null), (c.Kind, c.FileId, c.Reason));

        await trash.RestoreAsync(a);
        Assert.Equal(t, PixelHolder(f, px));   // the twin still holds it
        await AssertIndexLikeReloadAsync(f);
    }

    [Fact]
    public async Task Trash_without_a_live_twin_keeps_the_pixel_row()
    {
        await using var f = await PipelineFixture.CreateAsync();
        using var img = PipelineFixture.Photoish(160, 120, 32);
        var (a, t, px) = await TwinsAsync(f, img);
        var trash = new TrashService(f.Session, f.NearMatch);
        await trash.TrashAsync(t);

        await trash.TrashAsync(a);

        Assert.Equal(a, PixelHolder(f, px));
        img.Pngsave(f.Src("c.png"), compression: 9);
        var c = await f.Import(f.Src("c.png"));
        Assert.Equal((ImportOutcomeKind.HeldForReview, (long?)a, "in_trash"), (c.Kind, c.FileId, c.Reason));   // held: its pixel match is in the Trash
    }

    [Fact]
    public async Task Purge_hands_the_pixel_row_to_a_live_twin()
    {
        await using var f = await PipelineFixture.CreateAsync();
        using var img = PipelineFixture.Photoish(160, 120, 33);
        var trash = new TrashService(f.Session, f.NearMatch);
        // A is trashed before its twin arrives, so it still holds the row when it is purged.
        var (a, t, px) = await TwinsAsync(f, img, a => trash.TrashAsync(a));
        Assert.Equal(a, PixelHolder(f, px));
        f.Clock.NowMs += 31 * Day;

        Assert.Equal(1, await trash.PurgeAsync(Ct));

        Assert.Equal(t, PixelHolder(f, px));
        Assert.Equal(1, f.Count($"SELECT count(*) FROM known_hashes WHERE algo='pixel' AND hash=x'{Hex(px)}' AND status='in_library' AND do_not_reimport=0"));
        Assert.Equal(2, f.Count("SELECT count(*) FROM known_hashes WHERE status='deleted' AND do_not_reimport=1 AND algo IN ('sha256', 'md5')"));
        img.Pngsave(f.Src("d.png"), compression: 0);
        var d = await f.Import(f.Src("d.png"));
        Assert.Equal((ImportOutcomeKind.SamePixels, (long?)t, (string?)null), (d.Kind, d.FileId, d.Reason));
        await AssertIndexLikeReloadAsync(f);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_newcomer_with_the_pixels_of_a_trashed_holder_resolves_against_its_live_twin(bool knownBytes)
    {
        await using var f = await PipelineFixture.CreateAsync();
        using var img = PipelineFixture.Photoish(160, 120, 37);
        var trash = new TrashService(f.Session, f.NearMatch);
        // A is trashed before its twin T arrives (Import anyway), so A keeps the pixel row and q's same_pixels rows.
        var (a, t, px) = await TwinsAsync(f, img, async a =>
        {
            img.Pngsave(f.Src("q.png"), compression: 9);
            Assert.Equal(ImportOutcomeKind.SamePixels, (await f.Import(f.Src("q.png"))).Kind);
            await trash.TrashAsync(a);
        });
        Assert.Equal(a, PixelHolder(f, px));
        // New bytes with those pixels (step 7), or q's bytes again (step 5: same_pixels of A).
        if (knownBytes) File.Copy(f.Src("q.png"), f.Src("c.png"));
        else img.Pngsave(f.Src("c.png"), compression: 0);
        var sha = Sha(f.Src("c.png"));

        var c = await f.Import(f.Src("c.png"), deleteOriginal: true);

        Assert.Equal((ImportOutcomeKind.SamePixels, (long?)t, (string?)null, OriginalAction.Recycled), (c.Kind, c.FileId, c.Reason, c.Original));
        Assert.Equal(0, f.Count("SELECT count(*) FROM import_review"));
        Assert.Empty(f.Staging());
        Assert.Equal(1, f.Count($"SELECT count(*) FROM file_names WHERE file_id={t} AND name='c.png'"));
        Assert.Equal(1, f.Count($"SELECT count(*) FROM known_hashes WHERE algo='sha256' AND hash=x'{Hex(sha)}' AND status='same_pixels' AND file_id={t}"));
        // As a trash with a live twin leaves them: the pixel row and every same_pixels row of A go to T.
        Assert.Equal(t, PixelHolder(f, px));
        Assert.Equal(0, f.Count($"SELECT count(*) FROM known_hashes WHERE file_id={a} AND status='same_pixels'"));
        Assert.Equal("trashed", Row(f, a).Status);
        await AssertIndexLikeReloadAsync(f);
        f.AssertConsistent();
    }

    [Fact]
    public async Task Purge_after_a_trash_hand_over_still_resolves_against_the_twin()
    {
        await using var f = await PipelineFixture.CreateAsync();
        using var img = PipelineFixture.Photoish(160, 120, 34);
        var (a, t, px) = await TwinsAsync(f, img);
        var trash = new TrashService(f.Session, f.NearMatch);
        await trash.TrashAsync(a);
        f.Clock.NowMs += 31 * Day;

        Assert.Equal(1, await trash.PurgeAsync(Ct));

        Assert.Equal(t, PixelHolder(f, px));
        img.Pngsave(f.Src("d.png"), compression: 0);
        var d = await f.Import(f.Src("d.png"));
        Assert.Equal((ImportOutcomeKind.SamePixels, (long?)t, (string?)null), (d.Kind, d.FileId, d.Reason));
        await AssertIndexLikeReloadAsync(f);
    }

    [Fact]
    public async Task Purge_without_a_live_twin_marks_the_pixel_row_deleted()
    {
        await using var f = await PipelineFixture.CreateAsync();
        using var img = PipelineFixture.Photoish(160, 120, 35);
        var (a, t, px) = await TwinsAsync(f, img);
        var trash = new TrashService(f.Session, f.NearMatch);
        await trash.TrashAsync(t);
        await trash.TrashAsync(a);   // a keeps the row: its twin is in the Trash too
        f.Clock.NowMs += 31 * Day;

        Assert.Equal(2, await trash.PurgeAsync(Ct));

        Assert.Equal(1, f.Count($"SELECT count(*) FROM known_hashes WHERE algo='pixel' AND hash=x'{Hex(px)}' AND status='deleted' AND do_not_reimport=1 AND file_id IS NULL"));
        await AssertIndexLikeReloadAsync(f);
    }

    [Fact]
    public async Task Restore_takes_the_pixel_row_back_when_no_live_file_holds_it()
    {
        await using var f = await PipelineFixture.CreateAsync();
        using var img = PipelineFixture.Photoish(160, 120, 36);
        var (a, t, px) = await TwinsAsync(f, img);
        var trash = new TrashService(f.Session, f.NearMatch);
        await trash.TrashAsync(a);                       // t takes the row
        img.Pngsave(f.Src("q.png"), compression: 9);
        var q = await f.Import(f.Src("q.png"));
        Assert.Equal((ImportOutcomeKind.SamePixels, (long?)t), (q.Kind, q.FileId));
        await trash.TrashAsync(t);                       // no live twin left: t keeps it

        await trash.RestoreAsync(a);

        Assert.Equal(a, PixelHolder(f, px));
        Assert.Equal(2, f.Count($"SELECT count(*) FROM known_hashes WHERE status='same_pixels' AND file_id={a}"));
        File.Copy(f.Src("q.png"), f.Src("q again.png"));
        var again = await f.Import(f.Src("q again.png"));
        Assert.Equal((ImportOutcomeKind.SamePixels, (long?)a, (string?)null), (again.Kind, again.FileId, again.Reason));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Purge_marks_same_pixels_rows_deleted_like_the_file_itself(bool remember)
    {
        await using var f = await PipelineFixture.CreateAsync();
        await f.Session.SaveSettingsAsync(f.Session.Settings with { RememberDeleted = remember });
        using var img = PipelineFixture.Photoish(160, 120, 37);
        img.WriteToFile(f.Src("p.png"));
        var id = (await f.Import(f.Src("p.png"))).FileId!.Value;
        img.Pngsave(f.Src("q.png"), compression: 1);
        Assert.Equal(ImportOutcomeKind.SamePixels, (await f.Import(f.Src("q.png"))).Kind);
        var trash = new TrashService(f.Session, f.NearMatch);
        await trash.TrashAsync(id);
        f.Clock.NowMs += 31 * Day;

        Assert.Equal(1, await trash.PurgeAsync(Ct));

        var dn = remember ? 1 : 0;
        Assert.Equal(0, f.Count("SELECT count(*) FROM known_hashes WHERE status <> 'deleted'"));
        Assert.Equal(5, f.Count($"SELECT count(*) FROM known_hashes WHERE do_not_reimport={dn} AND file_id IS NULL"));   // sha256, md5 and pixel of p; sha256 and md5 of q
        Assert.Equal(1, f.Count($"SELECT count(*) FROM known_hashes WHERE algo='sha256' AND hash=x'{Hex(Sha(f.Src("q.png")))}' AND phash IS NOT NULL"));
        await AssertIndexLikeReloadAsync(f);   // q's pHash is now a remembered deletion, as a reload has it

        File.Copy(f.Src("q.png"), f.Src("q again.png"));
        var again = await f.Import(f.Src("q again.png"));
        Assert.Equal(ImportOutcomeKind.HeldForReview, again.Kind);
        Assert.Equal(remember ? "previously_deleted" : "near_match", again.Reason);   // a deleted copy still near-matches
    }

    [Fact]
    public async Task Purge_sets_status_changed_at()
    {
        await using var f = await PipelineFixture.CreateAsync();
        using var img = PipelineFixture.Photoish(160, 120, 39);
        img.WriteToFile(f.Src("p.png"));
        var id = (await f.Import(f.Src("p.png"))).FileId!.Value;
        img.Pngsave(f.Src("q.png"), compression: 1);
        Assert.Equal(ImportOutcomeKind.SamePixels, (await f.Import(f.Src("q.png"))).Kind);
        Assert.Equal(5, f.Count("SELECT count(*) FROM known_hashes WHERE status_changed_at = 1000"));   // written by the imports
        var trash = new TrashService(f.Session, f.NearMatch);
        await trash.TrashAsync(id);
        f.Clock.NowMs += 31 * Day;
        var purgedAt = f.Clock.NowMs;

        Assert.Equal(1, await trash.PurgeAsync(Ct));

        // The file's own sha256, md5 and pixel rows (Forget) and the other bytes' sha256 and md5 rows (ForgetSamePixels).
        Assert.Equal(5, f.Count($"SELECT count(*) FROM known_hashes WHERE status = 'deleted' AND status_changed_at = {purgedAt}"));
        Assert.Equal(0, f.Count("SELECT count(*) FROM known_hashes WHERE status <> 'deleted'"));
    }

    [Fact]
    public async Task Same_pixels_rows_follow_the_pixel_row_to_a_live_twin()
    {
        await using var f = await PipelineFixture.CreateAsync();
        using var img = PipelineFixture.Photoish(160, 120, 38);
        var (a, t, _) = await TwinsAsync(f, img);
        img.Pngsave(f.Src("q.png"), compression: 9);
        var q = await f.Import(f.Src("q.png"));
        Assert.Equal((ImportOutcomeKind.SamePixels, (long?)a), (q.Kind, q.FileId));
        var trash = new TrashService(f.Session, f.NearMatch);

        await trash.TrashAsync(a);
        Assert.Equal(2, f.Count($"SELECT count(*) FROM known_hashes WHERE status='same_pixels' AND file_id={t}"));
        f.Clock.NowMs += 31 * Day;
        Assert.Equal(1, await trash.PurgeAsync(Ct));

        Assert.Equal(2, f.Count($"SELECT count(*) FROM known_hashes WHERE status='same_pixels' AND file_id={t} AND do_not_reimport=0"));
        File.Copy(f.Src("q.png"), f.Src("q again.png"));
        var again = await f.Import(f.Src("q again.png"));
        Assert.Equal((ImportOutcomeKind.SamePixels, (long?)t, (string?)null), (again.Kind, again.FileId, again.Reason));
        await AssertIndexLikeReloadAsync(f);
    }

    [Fact]
    public async Task Trash_when_the_trash_already_holds_the_bytes_drops_the_store_copy()
    {
        await using var f = await PipelineFixture.CreateAsync();
        await File.WriteAllTextAsync(f.Src("a.txt"), "twice stored", Ct);
        var id = (await f.Import(f.Src("a.txt"))).FileId!.Value;
        var row = Row(f, id);
        Directory.CreateDirectory(f.Session.Layout.TrashDir);
        File.Copy(Stored(f, row), Trashed(f, row));   // a move that already happened, from an earlier run

        await new TrashService(f.Session, f.NearMatch).TrashAsync(id);

        Assert.False(File.Exists(Stored(f, row)));
        Assert.Equal("twice stored", await File.ReadAllTextAsync(Trashed(f, row), Ct));
        Assert.Equal("trashed", Row(f, id).Status);
    }

    [Fact]
    public async Task Restore_when_the_store_already_holds_the_bytes_drops_the_trash_copy()
    {
        await using var f = await PipelineFixture.CreateAsync();
        await File.WriteAllTextAsync(f.Src("a.txt"), "back twice", Ct);
        var id = (await f.Import(f.Src("a.txt"))).FileId!.Value;
        var row = Row(f, id);
        var trash = new TrashService(f.Session, f.NearMatch);
        await trash.TrashAsync(id);
        File.Copy(Trashed(f, row), Stored(f, row));

        await trash.RestoreAsync(id);

        Assert.False(File.Exists(Trashed(f, row)));
        Assert.Equal("back twice", await File.ReadAllTextAsync(Stored(f, row), Ct));
        Assert.Equal("inbox", Row(f, id).Status);
    }

    [Fact]
    public async Task Trash_keeps_both_copies_when_the_trash_holds_other_bytes_under_that_name()
    {
        await using var f = await PipelineFixture.CreateAsync();
        await File.WriteAllTextAsync(f.Src("a.txt"), "the real bytes", Ct);
        var id = (await f.Import(f.Src("a.txt"))).FileId!.Value;
        var row = Row(f, id);
        Directory.CreateDirectory(f.Session.Layout.TrashDir);
        await File.WriteAllTextAsync(Trashed(f, row), "not these", Ct);

        await Assert.ThrowsAsync<IOException>(() => new TrashService(f.Session, f.NearMatch).TrashAsync(id));

        Assert.Equal("the real bytes", await File.ReadAllTextAsync(Stored(f, row), Ct));
        Assert.Equal("not these", await File.ReadAllTextAsync(Trashed(f, row), Ct));
        Assert.Equal("trashed", Row(f, id).Status);   // the DB goes first; the library check sorts out the files
    }

    [Fact]
    public async Task Trash_keeps_both_copies_when_the_trash_holds_other_bytes_of_the_same_size()
    {
        await using var f = await PipelineFixture.CreateAsync();
        await File.WriteAllTextAsync(f.Src("a.txt"), "the real bytes", Ct);
        var id = (await f.Import(f.Src("a.txt"))).FileId!.Value;
        var row = Row(f, id);
        Directory.CreateDirectory(f.Session.Layout.TrashDir);
        await File.WriteAllTextAsync(Trashed(f, row), "bit-rotten one", Ct);   // 14 bytes, like the real ones

        await Assert.ThrowsAsync<IOException>(() => new TrashService(f.Session, f.NearMatch).TrashAsync(id));

        Assert.Equal("the real bytes", await File.ReadAllTextAsync(Stored(f, row), Ct));   // possibly the only good copy
        Assert.Equal("bit-rotten one", await File.ReadAllTextAsync(Trashed(f, row), Ct));
    }

    [Fact]
    public async Task A_crash_after_the_trash_commit_leaves_the_file_and_trashing_again_moves_it()
    {
        await using var f = await PipelineFixture.CreateAsync();
        await File.WriteAllTextAsync(f.Src("a.txt"), "crash", Ct);
        var id = (await f.Import(f.Src("a.txt"))).FileId!.Value;
        var row = Row(f, id);
        var trash = new TrashService(f.Session, f.NearMatch);
        f.Session.Crash = new CrashAt(CrashPoint.TrashAfterDb);

        var crash = await Assert.ThrowsAsync<SimulatedCrashException>(() => trash.TrashAsync(id));

        Assert.Equal(CrashPoint.TrashAfterDb, crash.Point);
        Assert.Equal("trashed", Row(f, id).Status);
        Assert.True(File.Exists(Stored(f, row)));
        Assert.False(File.Exists(Trashed(f, row)));

        f.Session.Crash = NoCrashPoints.Instance;
        f.Clock.NowMs += Day;
        await trash.TrashAsync(id);   // re-running the step finishes it
        Assert.False(File.Exists(Stored(f, row)));
        Assert.True(File.Exists(Trashed(f, row)));
        Assert.Equal(1000, Row(f, id).TrashedAt);
    }

    [Fact]
    public async Task A_crash_after_the_restore_commit_leaves_the_file_and_restoring_again_moves_it()
    {
        await using var f = await PipelineFixture.CreateAsync();
        await File.WriteAllTextAsync(f.Src("a.txt"), "crash", Ct);
        var id = (await f.Import(f.Src("a.txt"))).FileId!.Value;
        var row = Row(f, id);
        var trash = new TrashService(f.Session, f.NearMatch);
        await trash.TrashAsync(id);
        f.Session.Crash = new CrashAt(CrashPoint.RestoreAfterDb);

        var crash = await Assert.ThrowsAsync<SimulatedCrashException>(() => trash.RestoreAsync(id));

        Assert.Equal(CrashPoint.RestoreAfterDb, crash.Point);
        Assert.Equal("inbox", Row(f, id).Status);
        Assert.True(File.Exists(Trashed(f, row)));
        Assert.False(File.Exists(Stored(f, row)));

        f.Session.Crash = NoCrashPoints.Instance;
        await trash.RestoreAsync(id);
        Assert.True(File.Exists(Stored(f, row)));
        Assert.False(File.Exists(Trashed(f, row)));
    }

    [Fact]
    public async Task PlaceFile_finishes_an_interrupted_trash_or_restore_from_the_row()
    {
        await using var f = await PipelineFixture.CreateAsync();
        await File.WriteAllTextAsync(f.Src("a.txt"), "repair me", Ct);
        var id = (await f.Import(f.Src("a.txt"))).FileId!.Value;
        var row = Row(f, id);
        var trash = new TrashService(f.Session, f.NearMatch);
        f.Session.Crash = new CrashAt(CrashPoint.TrashAfterDb);
        await Assert.ThrowsAsync<SimulatedCrashException>(() => trash.TrashAsync(id));

        TrashPlacement.PlaceFile(f.Session, id);   // what start-up repair (Task 16) calls

        Assert.False(File.Exists(Stored(f, row)));
        Assert.True(File.Exists(Trashed(f, row)));

        f.Session.Crash = new CrashAt(CrashPoint.RestoreAfterDb);
        await Assert.ThrowsAsync<SimulatedCrashException>(() => trash.RestoreAsync(id));
        TrashPlacement.PlaceFile(f.Session, id);
        TrashPlacement.PlaceFile(f.Session, id);   // again: already in place
        Assert.True(File.Exists(Stored(f, row)));
        Assert.False(File.Exists(Trashed(f, row)));

        TrashPlacement.PlaceFile(f.Session, id + 1);   // no such row (purged): nothing to do
        Assert.Equal("inbox", Row(f, id).Status);
    }

    [Fact]
    public async Task A_crash_after_the_purge_commit_leaves_the_trash_file_and_a_consistent_index()
    {
        await using var f = await PipelineFixture.CreateAsync();
        using var img = PipelineFixture.Photoish(160, 120, 39);
        img.WriteToFile(f.Src("p.png"));
        var id = (await f.Import(f.Src("p.png"))).FileId!.Value;
        var row = Row(f, id);
        var trash = new TrashService(f.Session, f.NearMatch);
        await trash.TrashAsync(id);
        f.Clock.NowMs += 31 * Day;
        f.Session.Crash = new CrashAt(CrashPoint.PurgeAfterCommit);

        var crash = await Assert.ThrowsAsync<SimulatedCrashException>(() => trash.PurgeAsync(Ct));

        Assert.Equal(CrashPoint.PurgeAfterCommit, crash.Point);
        Assert.Equal(0, f.Count("SELECT count(*) FROM files"));
        Assert.Equal(1, f.Count($"SELECT count(*) FROM known_hashes WHERE algo='sha256' AND hash=x'{Hex(row.Sha256)}' AND status='deleted'"));
        Assert.True(File.Exists(Trashed(f, row)));   // the library check deletes it: its purge committed (Task 16)
        await AssertIndexLikeReloadAsync(f);
    }

    [Fact]
    public async Task Purge_keeps_a_trash_file_that_a_new_row_for_the_same_bytes_needs()
    {
        await using var f = await PipelineFixture.CreateAsync();
        await File.WriteAllTextAsync(f.Src("a.txt"), "back again", Ct);
        var id = (await f.Import(f.Src("a.txt"))).FileId!.Value;
        var row = Row(f, id);
        var trash = new TrashService(f.Session, f.NearMatch);
        await trash.TrashAsync(id);
        f.Clock.NowMs += 31 * Day;
        var bytes = await File.ReadAllBytesAsync(f.Src("a.txt"), Ct);
        long newcomer = 0;
        // Between the purge's commit and its delete, the same bytes come back and are trashed again: the row needs that file.
        f.Session.Crash = new HookAt(CrashPoint.PurgeAfterCommit, () =>
        {
            newcomer = f.Session.Db.Writer.RunAsync((c, tx) =>
            {
                var nid = FilesRepository.Insert(c, tx, new NewFile(row.Sha256, Md5Hash.FromBytes(MD5.HashData(bytes)), "txt", bytes.Length, "text/plain",
                    null, null, null, null, null, null, null, null, DecodeState.Unsupported, row.DiskMtime, null), f.Clock.NowMs);
                FilesRepository.SetStatus(c, tx, nid, "trashed", "inbox", f.Clock.NowMs, f.Clock.NowMs);
                return nid;
            }, Ct).GetAwaiter().GetResult();
        });

        Assert.Equal(1, await trash.PurgeAsync(Ct));

        Assert.Equal(1, f.Count("SELECT count(*) FROM files"));   // the newcomer only
        Assert.True(newcomer > id);                                // with an id of its own, not the purged row's
        Assert.Equal(1000 + 31 * Day, Row(f, newcomer).TrashedAt);
        Assert.True(File.Exists(Trashed(f, row)));
    }

    [Fact]
    public async Task Purge_removes_a_store_copy_left_by_an_interrupted_trash()
    {
        await using var f = await PipelineFixture.CreateAsync();
        await File.WriteAllTextAsync(f.Src("a.txt"), "never moved", Ct);
        var id = (await f.Import(f.Src("a.txt"))).FileId!.Value;
        var row = Row(f, id);
        var trash = new TrashService(f.Session, f.NearMatch);
        f.Session.Crash = new CrashAt(CrashPoint.TrashAfterDb);
        await Assert.ThrowsAsync<SimulatedCrashException>(() => trash.TrashAsync(id));
        f.Session.Crash = NoCrashPoints.Instance;
        Assert.True(File.Exists(Stored(f, row)));   // trashed in the DB, still in the store
        f.Clock.NowMs += 31 * Day;

        Assert.Equal(1, await trash.PurgeAsync(Ct));

        Assert.False(File.Exists(Stored(f, row)));   // else the library check would adopt the purged bytes as a new file
        Assert.False(File.Exists(Trashed(f, row)));
        Assert.Equal(2, f.Count("SELECT count(*) FROM known_hashes WHERE status='deleted' AND do_not_reimport=1 AND file_id IS NULL"));
    }

    [Fact]
    public async Task Purge_removes_both_copies_left_by_a_trash_move_that_failed()
    {
        await using var f = await PipelineFixture.CreateAsync();
        await File.WriteAllTextAsync(f.Src("a.txt"), "the real bytes", Ct);
        var id = (await f.Import(f.Src("a.txt"))).FileId!.Value;
        var row = Row(f, id);
        Directory.CreateDirectory(f.Session.Layout.TrashDir);
        await File.WriteAllTextAsync(Trashed(f, row), "not these", Ct);
        var trash = new TrashService(f.Session, f.NearMatch);
        await Assert.ThrowsAsync<IOException>(() => trash.TrashAsync(id));   // committed; both copies kept
        f.Clock.NowMs += 31 * Day;

        Assert.Equal(1, await trash.PurgeAsync(Ct));

        Assert.False(File.Exists(Stored(f, row)));
        Assert.False(File.Exists(Trashed(f, row)));
    }

    [Fact]
    public async Task Purge_leaves_the_store_copy_of_bytes_imported_again_while_it_looks()
    {
        Action<string>? onExists = null;
        await using var f = await PipelineFixture.CreateAsync(files: new ExistsHookStore(p => onExists?.Invoke(p)));
        await File.WriteAllTextAsync(f.Src("a.txt"), "just imported", Ct);
        var bytes = await File.ReadAllBytesAsync(f.Src("a.txt"), Ct);
        var id = (await f.Import(f.Src("a.txt"))).FileId!.Value;
        var row = Row(f, id);
        var trash = new TrashService(f.Session, f.NearMatch);
        await trash.TrashAsync(id);
        f.Clock.NowMs += 31 * Day;
        long back = 0;
        // Once the purge has committed, an import of these bytes commits its row and renames them into the store just as the
        // purge looks there (imports do not take TrashMoves).
        f.Session.Crash = new HookAt(CrashPoint.PurgeAfterCommit, () => onExists = p =>
        {
            if (p != Stored(f, row)) return;
            onExists = null;
            back = CommitRowFor(f, row, bytes);
            File.WriteAllBytes(Stored(f, row), bytes);
        });

        Assert.Equal(1, await trash.PurgeAsync(Ct));

        Assert.NotEqual(0, back);
        Assert.Equal("inbox", Row(f, back).Status);
        Assert.Equal("just imported", await File.ReadAllTextAsync(Stored(f, row), Ct));
        Assert.False(File.Exists(Trashed(f, row)));
    }

    [Fact]
    public async Task Purge_drops_its_trash_copy_once_the_bytes_are_back_in_the_store()
    {
        await using var f = await PipelineFixture.CreateAsync();
        await f.Session.SaveSettingsAsync(f.Session.Settings with { RememberDeleted = false });
        await File.WriteAllTextAsync(f.Src("a.txt"), "welcome back", Ct);
        var id = (await f.Import(f.Src("a.txt"))).FileId!.Value;
        var row = Row(f, id);
        var trash = new TrashService(f.Session, f.NearMatch);
        await trash.TrashAsync(id);
        f.Clock.NowMs += 31 * Day;
        ImportOutcome? back = null;
        // Between the purge's commit and its file step the same bytes are imported anew ("Remember deleted files" is off).
        f.Session.Crash = new HookAt(CrashPoint.PurgeAfterCommit, () => back = f.Import(f.Src("a.txt")).GetAwaiter().GetResult());

        Assert.Equal(1, await trash.PurgeAsync(Ct));

        Assert.Equal(ImportOutcomeKind.Imported, back?.Kind);
        Assert.Equal("inbox", Row(f, back!.FileId!.Value).Status);
        Assert.Equal("welcome back", await File.ReadAllTextAsync(Stored(f, row), Ct));
        Assert.False(File.Exists(Trashed(f, row)));   // a duplicate of the store copy, which was confirmed first
    }

    /// <summary>Commits an <c>inbox</c> row for <paramref name="bytes"/>, as an import does just before it renames them into the store.</summary>
    private static long CommitRowFor(PipelineFixture f, FileRow like, byte[] bytes) =>
        f.Session.Db.Writer.RunAsync((c, tx) => FilesRepository.Insert(c, tx, new NewFile(like.Sha256, Md5Hash.FromBytes(MD5.HashData(bytes)), like.Ext,
            bytes.Length, "text/plain", null, null, null, null, null, null, null, null, DecodeState.Unsupported, like.DiskMtime, null), f.Clock.NowMs), Ct)
            .GetAwaiter().GetResult();

    [Fact]
    public async Task Trash_and_restore_racing_leave_the_file_where_the_last_commit_says()
    {
        await using var f = await PipelineFixture.CreateAsync();
        await File.WriteAllTextAsync(f.Src("a.txt"), "race", Ct);
        var id = (await f.Import(f.Src("a.txt"))).FileId!.Value;
        var row = Row(f, id);
        var trash = new TrashService(f.Session, f.NearMatch);
        var other = new TrashService(f.Session, f.NearMatch);
        // The restore commits and runs its file step while the trash is between its commit and its file step.
        f.Session.Crash = new HookAt(CrashPoint.TrashAfterDb, () => other.RestoreAsync(id).GetAwaiter().GetResult());

        await trash.TrashAsync(id);

        Assert.Equal("inbox", Row(f, id).Status);
        Assert.True(File.Exists(Stored(f, row)));
        Assert.False(File.Exists(Trashed(f, row)));
    }

    [Fact]
    public async Task Purge_finds_the_hash_rows_of_a_file_through_an_index()
    {
        await using var f = await PipelineFixture.CreateAsync();
        using var c = f.Session.Db.OpenReader();

        // Deleting a files row nulls the known_hashes references to it (ON DELETE SET NULL): a scan per purged file without the indexes.
        var delete = QueryPlan(c, "DELETE FROM files WHERE id=$id");
        Assert.DoesNotContain(delete, d => d.StartsWith("SCAN known_hashes", StringComparison.Ordinal));
        Assert.Contains(delete, d => d.Contains("USING INDEX ix_known_hashes_file ", StringComparison.Ordinal));
        Assert.Contains(delete, d => d.Contains("USING INDEX ix_known_hashes_replaced_by ", StringComparison.Ordinal));
        foreach (var sql in new[] { TrashService.ForgetSamePixelsSql, TrashPlacement.HandOverSql })
            Assert.Equal(["SEARCH known_hashes USING INDEX ix_known_hashes_file (file_id=?)"], QueryPlan(c, sql));
    }

    /// <summary>The detail lines of <c>EXPLAIN QUERY PLAN</c>, every parameter bound to 1.</summary>
    private static List<string> QueryPlan(Microsoft.Data.Sqlite.SqliteConnection c, string sql)
    {
        using var cmd = c.Cmd("EXPLAIN QUERY PLAN " + sql);
        foreach (var p in System.Text.RegularExpressions.Regex.Matches(sql, @"\$\w+").Select(m => m.Value).Distinct()) cmd.P(p, 1);
        using var r = cmd.ExecuteReader();
        var lines = new List<string>();
        while (r.Read()) lines.Add(r.GetString(3));
        return lines;
    }

    /// <summary>Stops the real code dead at one point, like a power cut (spec §9.2).</summary>
    private sealed class CrashAt(string point) : ICrashPoints
    {
        public void Hit(string p)
        {
            if (p == point) throw new SimulatedCrashException(p);
        }
    }

    /// <summary>Runs <paramref name="action"/> once when the code passes <paramref name="point"/>, then lets it go on.</summary>
    private sealed class HookAt(string point, Action action) : ICrashPoints
    {
        private int _done;

        public void Hit(string p)
        {
            if (p == point && Interlocked.Exchange(ref _done, 1) == 0) action();
        }
    }

    [Fact]
    public async Task Purge_deletes_thumbnails()
    {
        await using var f = await PipelineFixture.CreateAsync();
        using (var img = PipelineFixture.Photoish(100, 80, 8)) img.WriteToFile(f.Src("gone.png"));
        using (var img = PipelineFixture.Photoish(100, 80, 9)) img.WriteToFile(f.Src("kept.png"));
        var gone = (await f.Import(f.Src("gone.png"))).FileId!.Value;
        var kept = (await f.Import(f.Src("kept.png"))).FileId!.Value;
        await f.Session.Thumbs.PutAsync(gone, Curio.Core.Thumbs.ThumbKind.T768, new Curio.Core.Thumbs.EncodedThumb([1, 2], 1, 1), "k");
        Assert.NotNull(f.Session.Thumbs.Get(gone, Curio.Core.Thumbs.ThumbKind.T256));
        var trash = new TrashService(f.Session, f.NearMatch);
        await trash.TrashAsync(gone);
        await trash.TrashAsync(kept);
        Assert.NotNull(f.Session.Thumbs.Get(gone, Curio.Core.Thumbs.ThumbKind.T256));   // trashing keeps them
        f.Clock.NowMs += 31 * Day;
        await trash.RestoreAsync(kept);

        Assert.Equal(1, await trash.PurgeAsync(Ct));

        Assert.Null(f.Session.Thumbs.Get(gone, Curio.Core.Thumbs.ThumbKind.T256));
        Assert.Null(f.Session.Thumbs.Get(gone, Curio.Core.Thumbs.ThumbKind.T768));
        Assert.Equal(0L, f.Session.Thumbs.CachedBytes);
        Assert.NotNull(f.Session.Thumbs.Get(kept, Curio.Core.Thumbs.ThumbKind.T256));
    }
}
