using System.Numerics;
using System.Security.Cryptography;
using System.Text.Json;
using TagSystem.Core.Files;
using TagSystem.Core.Hashing;
using TagSystem.Core.Import;
using TagSystem.Core.Jobs;
using TagSystem.Data.Import;
using TagSystem.Data.Repositories;
using TagSystem.Data.Sql;
using TagSystem.Media.Files;

namespace TagSystem.Data.Tests;

public class ImportPipelineTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Hash256 Sha(string path) => Hash256.FromBytes(SHA256.HashData(File.ReadAllBytes(path)));

    private static ulong PHashOf(PipelineFixture f, string table, long? id = null)
    {
        using var c = f.Session.Db.OpenReader();
        var sql = id is null ? $"SELECT phash FROM {table}" : $"SELECT phash FROM {table} WHERE id=$id";
        return unchecked((ulong)(long)c.Cmd(sql).P("$id", id).ExecuteScalar()!);
    }

    /// <summary>An analyzer hook that holds each analysis until <paramref name="parties"/> analyses have finished decoding.</summary>
    private static Func<string, ImageAnalysis, CancellationToken, Task<ImageAnalysis>> Rendezvous(int parties)
    {
        var arrived = 0;
        var all = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        return async (_, a, ct) =>
        {
            if (Interlocked.Increment(ref arrived) == parties) all.TrySetResult();
            await all.Task.WaitAsync(ct);
            return a;
        };
    }

    [Fact]
    public async Task Imports_then_recognizes_bytes_and_pixels()
    {
        await using var f = await PipelineFixture.CreateAsync();
        using var img = PipelineFixture.Photoish(120, 80, 1);
        img.WriteToFile(f.Src("a.png"));
        var first = await f.Import(f.Src("a.png"));
        Assert.Equal(ImportOutcomeKind.Imported, first.Kind);
        Assert.NotNull(first.FileId);
        Assert.True(File.Exists(f.Session.Layout.StoredPath(Sha(f.Src("a.png")), "png")));
        Assert.Equal(1, f.Count("SELECT count(*) FROM files WHERE ext='png' AND mime='image/png' AND width=120 AND height=80"));
        Assert.Equal(1, f.Count("SELECT count(*) FROM file_names WHERE name='a.png'"));
        Assert.Equal(3, f.Count("SELECT count(*) FROM known_hashes WHERE status='in_library'"));
        Assert.Empty(f.Staging());

        File.Copy(f.Src("a.png"), f.Src("renamed.png"));
        var again = await f.Import(f.Src("renamed.png"));
        Assert.Equal(ImportOutcomeKind.AlreadyInLibrary, again.Kind);
        Assert.Equal(first.FileId, again.FileId);
        Assert.Equal(1, f.Count("SELECT count(*) FROM files"));
        Assert.Equal(2, f.Count("SELECT count(*) FROM file_names"));
        Assert.Empty(f.Staging());

        img.Pngsave(f.Src("resaved.png"), compression: 1);   // other compression: other bytes, same pixels
        Assert.NotEqual(Sha(f.Src("a.png")), Sha(f.Src("resaved.png")));
        var same = await f.Import(f.Src("resaved.png"));
        Assert.Equal(ImportOutcomeKind.SamePixels, same.Kind);
        Assert.Equal(first.FileId, same.FileId);
        Assert.Equal(1, f.Count("SELECT count(*) FROM files"));
        Assert.Equal(3, f.Count("SELECT count(*) FROM file_names"));
        Assert.Equal(1, f.Count("SELECT count(*) FROM known_hashes WHERE status='same_pixels' AND algo='sha256'"));
        Assert.Equal(1, f.Count("SELECT count(*) FROM known_hashes WHERE status='same_pixels' AND algo='md5'"));
        Assert.Empty(f.Staging());

        File.Copy(f.Src("resaved.png"), f.Src("resaved again.png"));   // its SHA-256 is now known as same_pixels
        var sameAgain = await f.Import(f.Src("resaved again.png"));
        Assert.Equal((ImportOutcomeKind.SamePixels, first.FileId), (sameAgain.Kind, sameAgain.FileId));
        Assert.Equal(4, f.Count("SELECT count(*) FROM file_names"));
    }

    [Fact]
    public async Task Near_match_is_held_with_its_zone_and_low_detail_is_not()
    {
        await using var f = await PipelineFixture.CreateAsync();
        using var img = PipelineFixture.Photoish(400, 300, 4);
        img.WriteToFile(f.Src("orig.png"));
        var orig = await f.Import(f.Src("orig.png"));
        using (var half = img.Resize(0.5)) half.Jpegsave(f.Src("small.jpg"), q: 75);
        var smallSha = Sha(f.Src("small.jpg"));
        f.Motw.Zone = 3;
        var held = await f.Import(f.Src("small.jpg"), deleteOriginal: true);
        Assert.Equal((ImportOutcomeKind.HeldForReview, "near_match", orig.FileId), (held.Kind, held.Reason, held.FileId));
        Assert.Equal(OriginalAction.Recycled, held.Original);   // its bytes are staged
        Assert.Equal(1, f.Count("SELECT count(*) FROM import_review WHERE kind='near_match' AND distance <= 8 AND motw_zone=3 AND decode_state='ok' AND width=200"));
        Assert.Equal(orig.FileId, f.Count("SELECT match_file_id FROM import_review"));
        Assert.Equal([f.Session.Layout.StagedPath(smallSha, "jpg")], f.Staging());
        Assert.Equal(1, f.Count("SELECT count(*) FROM files"));
        f.Motw.Zone = null;

        using var flat1 = PipelineFixture.Flat(64, 64, 200);
        using var flat2 = PipelineFixture.Flat(64, 64, 205);
        flat1.WriteToFile(f.Src("f1.png"));
        flat2.WriteToFile(f.Src("f2.png"));
        var f1 = await f.Import(f.Src("f1.png"));
        var f2 = await f.Import(f.Src("f2.png"));
        Assert.Equal((ImportOutcomeKind.Imported, ImportOutcomeKind.Imported), (f1.Kind, f2.Kind));
        // The two flat pHashes are near each other: only the low-detail rule lets the second one through.
        Assert.True(BitOperations.PopCount(PHashOf(f, "files", f1.FileId) ^ PHashOf(f, "files", f2.FileId)) <= 8);
    }

    [Fact]
    public async Task Parallel_duplicates_resolve_cleanly()
    {
        await using var f = await PipelineFixture.CreateAsync();
        using var img = PipelineFixture.Photoish(200, 150, 7);
        img.WriteToFile(f.Src("x.png"));
        var paths = Enumerable.Range(0, 10).Select(i =>
        {
            var p = f.Src($"x{i}.png");
            File.Copy(f.Src("x.png"), p);
            return p;
        }).ToList();
        var outcomes = await Task.WhenAll(paths.Select(p => Task.Run(() => f.Import(p), Ct))).WaitAsync(Timeout, Ct);
        Assert.Equal(1, outcomes.Count(o => o.Kind == ImportOutcomeKind.Imported));
        Assert.Equal(9, outcomes.Count(o => o.Kind == ImportOutcomeKind.AlreadyInLibrary));
        Assert.Single(outcomes.Select(o => o.FileId).Distinct());
        Assert.Equal(1, f.Count("SELECT count(*) FROM files"));
        Assert.Equal(10, f.Count("SELECT count(*) FROM file_names"));
        Assert.Empty(f.Staging());

        Assert.SkipWhen(Environment.ProcessorCount < 2, "the near-twin race needs two decode slots");
        using var img2 = PipelineFixture.Photoish(200, 150, 8);
        img2.WriteToFile(f.Src("y.png"));
        using (var half2 = img2.Resize(0.5)) half2.Jpegsave(f.Src("ytwin.jpg"), q: 80);
        f.Analyzer.After = Rendezvous(2);   // both finish decoding before either reaches the near-match step
        var pair = await Task.WhenAll(Task.Run(() => f.Import(f.Src("y.png")), Ct), Task.Run(() => f.Import(f.Src("ytwin.jpg")), Ct))
            .WaitAsync(Timeout, Ct);
        Assert.Single(pair, o => o.Kind == ImportOutcomeKind.Imported);
        Assert.Single(pair, o => o.Kind == ImportOutcomeKind.HeldForReview);
        Assert.Equal(2, f.Count("SELECT count(*) FROM files"));
        Assert.Single(f.Staging());
    }

    [Fact]
    public async Task Parallel_same_pixels_wait_for_each_other()
    {
        Assert.SkipWhen(Environment.ProcessorCount < 2, "needs two decode slots");
        await using var f = await PipelineFixture.CreateAsync();
        using var img = PipelineFixture.Photoish(160, 120, 9);
        img.WriteToFile(f.Src("p6.png"));
        img.Pngsave(f.Src("p1.png"), compression: 1);
        Assert.NotEqual(Sha(f.Src("p6.png")), Sha(f.Src("p1.png")));
        f.Analyzer.After = Rendezvous(2);   // both have their pixel hash before either looks it up
        var pair = await Task.WhenAll(Task.Run(() => f.Import(f.Src("p6.png")), Ct), Task.Run(() => f.Import(f.Src("p1.png")), Ct))
            .WaitAsync(Timeout, Ct);
        Assert.Single(pair, o => o.Kind == ImportOutcomeKind.Imported);
        Assert.Single(pair, o => o.Kind == ImportOutcomeKind.SamePixels);
        Assert.Equal(1, f.Count("SELECT count(*) FROM files"));
        Assert.Equal(2, f.Count("SELECT count(*) FROM file_names"));
        Assert.Empty(f.Staging());
    }

    [Fact]
    public async Task Executables_are_stored_as_bin_with_motw()
    {
        await using var f = await PipelineFixture.CreateAsync();
        await File.WriteAllBytesAsync(f.Src("tool.exe"), [0x4D, 0x5A, 0x90, 0, 3, 0, 0, 0], Ct);
        f.Motw.Zone = 3;
        var o = await f.Import(f.Src("tool.exe"));
        Assert.Equal(ImportOutcomeKind.Imported, o.Kind);
        Assert.Equal(1, f.Count("SELECT count(*) FROM files WHERE ext='bin' AND motw_zone=3 AND decode_state='unsupported'"));
        Assert.Equal(1, f.Count("SELECT count(*) FROM file_names WHERE name='tool.exe'"));
        Assert.Single(Directory.GetFiles(f.Session.Layout.FilesRoot, "*.bin", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task Svg_is_stored_without_being_decoded()
    {
        await using var f = await PipelineFixture.CreateAsync();
        await File.WriteAllTextAsync(f.Src("logo.svg"),
            """<?xml version="1.0"?><svg xmlns="http://www.w3.org/2000/svg" width="10" height="10"><rect width="10" height="10"/></svg>""", Ct);
        var o = await f.Import(f.Src("logo.svg"));
        Assert.Equal(ImportOutcomeKind.Imported, o.Kind);
        Assert.Equal(0, f.Analyzer.Calls);
        Assert.Equal(1, f.Count("SELECT count(*) FROM files WHERE mime='image/svg+xml' AND ext='svg' AND phash IS NULL AND pixel_hash IS NULL"));
        Assert.Equal(2, f.Count("SELECT count(*) FROM known_hashes"));   // SHA-256 and MD5, no pixel hash
    }

    [Fact]
    public async Task An_unknown_type_keeps_its_arrival_extension_and_is_unsupported()
    {
        await using var f = await PipelineFixture.CreateAsync();
        await File.WriteAllBytesAsync(f.Src("data.Foo"), [0, 1, 2, 3, 4], Ct);
        var o = await f.Import(f.Src("data.Foo"));
        Assert.Equal(ImportOutcomeKind.Imported, o.Kind);
        Assert.Equal(0, f.Analyzer.Calls);
        Assert.Equal(1, f.Count("SELECT count(*) FROM files WHERE ext='foo' AND mime='application/octet-stream' AND decode_state='unsupported'"));
    }

    [Fact]
    public async Task A_quarantined_staged_file_is_stored_without_decoding()
    {
        await using var f = await PipelineFixture.CreateAsync();
        using (var img = PipelineFixture.Photoish(120, 80, 14)) img.WriteToFile(f.Src("a.png"));
        f.Quarantined.Add(f.Session.Layout.StagedPath(Sha(f.Src("a.png")), "png"));
        var o = await f.Import(f.Src("a.png"));
        Assert.Equal(ImportOutcomeKind.Imported, o.Kind);
        Assert.Equal(0, f.Analyzer.Calls);
        Assert.Equal(1, f.Count("SELECT count(*) FROM files WHERE decode_state='quarantined' AND phash IS NULL AND pixel_hash IS NULL AND mime='image/png'"));
    }

    [Fact]
    public async Task Originals_are_recycled_only_when_the_library_keeps_their_bytes()
    {
        await using var f = await PipelineFixture.CreateAsync();
        await File.WriteAllTextAsync(f.Src("a.txt"), "hello", Ct);
        var a = await f.Import(f.Src("a.txt"), deleteOriginal: true);
        Assert.Equal((ImportOutcomeKind.Imported, OriginalAction.Recycled), (a.Kind, a.Original));
        Assert.False(File.Exists(f.Src("a.txt")));

        await File.WriteAllTextAsync(f.Src("a copy.txt"), "hello", Ct);
        var dup = await f.Import(f.Src("a copy.txt"), deleteOriginal: true);
        Assert.Equal((ImportOutcomeKind.AlreadyInLibrary, OriginalAction.Recycled), (dup.Kind, dup.Original));

        f.Bin.Result = RecycleResult.NoRecycleBin;
        await File.WriteAllTextAsync(f.Src("b.txt"), "world", Ct);
        var b = await f.Import(f.Src("b.txt"), deleteOriginal: true);
        Assert.Equal((ImportOutcomeKind.Imported, OriginalAction.KeptNoRecycleBin), (b.Kind, b.Original));
        Assert.True(File.Exists(f.Src("b.txt")));

        f.Bin.Result = RecycleResult.Failed;
        await File.WriteAllTextAsync(f.Src("c.txt"), "in use", Ct);
        var c = await f.Import(f.Src("c.txt"), deleteOriginal: true);
        Assert.Equal((ImportOutcomeKind.Imported, OriginalAction.KeptNoRecycleBin), (c.Kind, c.Original));
        Assert.True(File.Exists(f.Src("c.txt")));

        f.Bin.Result = RecycleResult.Recycled;
        await File.WriteAllTextAsync(f.Src("ignored.txt"), "skip me", Ct);
        await File.WriteAllTextAsync(f.Src("replaced.txt"), "old version", Ct);
        await File.WriteAllTextAsync(f.Src("kept.txt"), "not asked", Ct);
        await f.Session.Db.Writer.RunAsync((cn, tx) =>
        {
            KnownHashesRepository.Upsert(cn, tx, new KnownHash(HashAlgo.Sha256, Sha(f.Src("ignored.txt")).ToArray(), KnownHashStatus.Ignored, null, null, null, false), 1);
            KnownHashesRepository.Upsert(cn, tx, new KnownHash(HashAlgo.Sha256, Sha(f.Src("replaced.txt")).ToArray(), KnownHashStatus.Replaced, null, a.FileId, null, false), 1);
            return 0;
        }, Ct);
        var skipped = await f.Import(f.Src("ignored.txt"), deleteOriginal: true);
        Assert.Equal((ImportOutcomeKind.Skipped, "ignored", OriginalAction.None), (skipped.Kind, skipped.Reason, skipped.Original));
        var exists = await f.Import(f.Src("replaced.txt"), deleteOriginal: true);
        Assert.Equal((ImportOutcomeKind.OriginalExists, a.FileId, OriginalAction.None), (exists.Kind, exists.FileId, exists.Original));
        var failed = await f.Import(f.Src("missing.txt"), deleteOriginal: true);
        Assert.Equal((ImportOutcomeKind.Failed, OriginalAction.None), (failed.Kind, failed.Original));
        var notAsked = await f.Import(f.Src("kept.txt"));
        Assert.Equal((ImportOutcomeKind.Imported, OriginalAction.None), (notAsked.Kind, notAsked.Original));

        Assert.Equal([f.Src("a.txt"), f.Src("a copy.txt"), f.Src("b.txt"), f.Src("c.txt")], f.Bin.Requests);
        Assert.True(File.Exists(f.Src("ignored.txt")));
        Assert.True(File.Exists(f.Src("replaced.txt")));
        Assert.True(File.Exists(f.Src("kept.txt")));
        Assert.Empty(f.Staging());
    }

    [Fact]
    public async Task Importing_a_held_file_again_keeps_one_review_row()
    {
        await using var f = await PipelineFixture.CreateAsync();
        using var img = PipelineFixture.Photoish(400, 300, 5);
        img.WriteToFile(f.Src("orig.png"));
        await f.Import(f.Src("orig.png"));
        using (var half = img.Resize(0.5)) half.Jpegsave(f.Src("small.jpg"), q: 75);
        Assert.Equal(ImportOutcomeKind.HeldForReview, (await f.Import(f.Src("small.jpg"))).Kind);
        Assert.Equal(2, (await f.NearMatch.GetAsync()).Count);

        File.Copy(f.Src("small.jpg"), f.Src("small again.jpg"));
        var again = await f.Import(f.Src("small again.jpg"), deleteOriginal: true);
        Assert.Equal((ImportOutcomeKind.HeldForReview, "already_held"), (again.Kind, again.Reason));
        Assert.Equal(OriginalAction.Recycled, again.Original);   // its bytes are staged
        Assert.Equal(1, f.Count("SELECT count(*) FROM import_review"));
        Assert.Single(f.Staging());
        var index = await f.NearMatch.GetAsync();
        Assert.Equal(2, index.Count);                            // the held item's entry was not removed...
        Assert.True(index.Remove(Sha(f.Src("small.jpg"))));     // ...and is its own hash-only entry (nothing below reads the index)

        await File.WriteAllTextAsync(f.Src("old.txt"), "deleted before", Ct);
        var sha = Sha(f.Src("old.txt"));
        await f.Session.Db.Writer.RunAsync((c, tx) =>
        {
            KnownHashesRepository.Upsert(c, tx, new KnownHash(HashAlgo.Sha256, sha.ToArray(), KnownHashStatus.Deleted, null, null, null, true), 1);
            return 0;
        }, Ct);
        f.Motw.Zone = 2;
        var deleted = await f.Import(f.Src("old.txt"));
        Assert.Equal((ImportOutcomeKind.HeldForReview, "previously_deleted"), (deleted.Kind, deleted.Reason));
        Assert.Equal(1, f.Count("SELECT count(*) FROM import_review WHERE kind='previously_deleted' AND motw_zone=2 AND decode_state='unsupported' AND ext='txt'"));
        Assert.Equal("already_held", (await f.Import(f.Src("old.txt"))).Reason);

        File.Copy(f.Src("old.txt"), f.Src("old copy.md"));      // same bytes, staged under another extension
        Assert.Equal("already_held", (await f.Import(f.Src("old copy.md"))).Reason);
        Assert.Equal(1, f.Count("SELECT count(*) FROM import_review WHERE kind='previously_deleted'"));
        Assert.Equal(2, f.Staging().Length);
        Assert.True(File.Exists(f.Session.Layout.StagedPath(sha, "txt")));
        Assert.False(File.Exists(f.Session.Layout.StagedPath(sha, "md")));
    }

    [Fact]
    public async Task A_forgotten_deleted_file_is_imported_again_not_held_as_its_own_near_match()
    {
        await using var f = await PipelineFixture.CreateAsync();
        using (var img = PipelineFixture.Photoish(400, 300, 15)) img.WriteToFile(f.Src("a.png"));
        var first = await f.Import(f.Src("a.png"));
        var phash = PHashOf(f, "files", first.FileId);
        var sha = Sha(f.Src("a.png"));
        // Purged with "Remember deleted files" off: the row is gone and its hashes are deleted without do_not_reimport.
        await f.Session.Db.Writer.RunAsync((c, tx) =>
        {
            c.Cmd("DELETE FROM files WHERE id=$id", tx).P("$id", first.FileId).ExecuteNonQuery();
            return c.Cmd("UPDATE known_hashes SET status='deleted', file_id=NULL", tx).ExecuteNonQuery();
        }, Ct);
        File.Delete(f.Session.Layout.StoredPath(sha, "png"));
        f.Clock.NowMs += 300_000;
        Assert.True(f.NearMatch.DropIfIdle());
        Assert.Equal(new PHashRef(null, sha), (await f.NearMatch.GetAsync()).FindNearest(phash, 0)!.Value.Ref);

        // A failed attempt leaves the remembered hash in the index (the DB still has it).
        await f.Session.Db.Writer.RunAsync((c, tx) => c.Cmd("CREATE TRIGGER boom BEFORE INSERT ON files BEGIN INSERT INTO no_such_table VALUES(1); END;", tx).ExecuteNonQuery(), Ct);
        Assert.Equal(ImportOutcomeKind.Failed, (await f.Import(f.Src("a.png"))).Kind);
        Assert.Equal(new PHashRef(null, sha), (await f.NearMatch.GetAsync()).FindNearest(phash, 0)!.Value.Ref);
        await f.Session.Db.Writer.RunAsync((c, tx) => c.Cmd("DROP TRIGGER boom", tx).ExecuteNonQuery(), Ct);

        var again = await f.Import(f.Src("a.png"));
        Assert.Equal(ImportOutcomeKind.Imported, again.Kind);
        var index = await f.NearMatch.GetAsync();
        Assert.Equal(1, index.Count);
        Assert.Equal(new PHashRef(again.FileId, null), index.FindNearest(phash, 0)!.Value.Ref);
    }

    [Fact]
    public async Task A_failed_import_leaves_nothing_staged_and_frees_its_hashes()
    {
        await using var f = await PipelineFixture.CreateAsync();
        using (var img = PipelineFixture.Photoish(160, 120, 12)) img.WriteToFile(f.Src("a.png"));
        await f.Session.Db.Writer.RunAsync((c, tx) => c.Cmd("CREATE TRIGGER boom BEFORE INSERT ON files BEGIN INSERT INTO no_such_table VALUES(1); END;", tx).ExecuteNonQuery(), Ct);
        var failed = await f.Import(f.Src("a.png"), deleteOriginal: true);
        Assert.Equal((ImportOutcomeKind.Failed, OriginalAction.None), (failed.Kind, failed.Original));
        Assert.Contains("no_such_table", failed.Reason);
        Assert.True(File.Exists(f.Src("a.png")));
        Assert.Empty(f.Staging());
        Assert.Equal(0, (await f.NearMatch.GetAsync()).Count);   // its hash-only near-match entry was removed again

        await f.Session.Db.Writer.RunAsync((c, tx) => c.Cmd("DROP TRIGGER boom", tx).ExecuteNonQuery(), Ct);
        Assert.Equal(ImportOutcomeKind.Imported, (await f.Import(f.Src("a.png"))).Kind);   // SHA-256 and pixel claims were released
        Assert.Equal(1, (await f.NearMatch.GetAsync()).Count);
    }

    [Fact]
    public async Task A_duplicate_found_at_commit_is_resolved_and_drops_its_index_entry()
    {
        await using var f = await PipelineFixture.CreateAsync();
        using (var img = PipelineFixture.Photoish(160, 120, 13)) img.WriteToFile(f.Src("a.png"));
        var sha = Sha(f.Src("a.png"));
        long otherId = 0;
        // While this import analyses, another writer stores the same bytes: its commit then hits the unique index.
        f.Analyzer.After = async (_, a, ct) =>
        {
            otherId = await f.Session.Db.Writer.RunAsync((c, tx) =>
            {
                var file = new NewFile(sha, new Md5Hash(1, 2), "png", 1, "image/png", null, null, null, null, null, null, null, null, DecodeState.Ok, 0, null);
                var id = FilesRepository.Insert(c, tx, file, 1);
                KnownHashesRepository.Upsert(c, tx, new KnownHash(HashAlgo.Sha256, sha.ToArray(), KnownHashStatus.InLibrary, id, null, null, false), 1);
                return id;
            }, ct);
            return a;
        };
        var o = await f.Import(f.Src("a.png"));
        Assert.Equal((ImportOutcomeKind.AlreadyInLibrary, otherId), (o.Kind, o.FileId));
        Assert.Equal(1, f.Count("SELECT count(*) FROM files"));
        Assert.Equal(1, f.Count("SELECT count(*) FROM file_names WHERE name='a.png'"));
        Assert.Empty(f.Staging());
        Assert.Equal(0, (await f.NearMatch.GetAsync()).Count);   // the hash-only entry from the near-match step is gone
    }

    [Fact]
    public async Task Cancellation_propagates_and_leaves_nothing_behind()
    {
        await using var f = await PipelineFixture.CreateAsync();
        using (var img = PipelineFixture.Photoish(120, 80, 2)) img.WriteToFile(f.Src("a.png"));
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        f.Analyzer.After = async (_, a, ct) =>
        {
            await cts.CancelAsync();
            ct.ThrowIfCancellationRequested();
            return a;
        };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => f.ImportWith(f.Src("a.png"), cts.Token));
        Assert.Empty(f.Staging());
        Assert.Equal(0, f.Count("SELECT count(*) FROM files"));

        f.Analyzer.After = null;
        Assert.Equal(ImportOutcomeKind.Imported, (await f.Import(f.Src("a.png"))).Kind);   // the claims were released
    }

    [Fact]
    public async Task A_duplicate_waiting_for_the_first_import_can_be_cancelled()
    {
        var copier = new HookedCopier(new StagingCopier(new FileStore()));
        await using var f = await PipelineFixture.CreateAsync(copier);
        using (var img = PipelineFixture.Photoish(120, 80, 3)) img.WriteToFile(f.Src("a.png"));
        File.Copy(f.Src("a.png"), f.Src("b.png"));
        var firstInAnalysis = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondCopied = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        f.Analyzer.After = async (_, a, ct) =>
        {
            firstInAnalysis.TrySetResult();
            await releaseFirst.Task.WaitAsync(ct);
            return a;
        };
        copier.AfterCopy = src =>
        {
            if (src == f.Src("b.png")) secondCopied.TrySetResult();
            return Task.CompletedTask;
        };

        var first = Task.Run(() => f.Import(f.Src("a.png")), Ct);
        await firstInAnalysis.Task.WaitAsync(Timeout, Ct);           // the first import holds the SHA-256 claim
        using var cts = new CancellationTokenSource();
        var second = Task.Run(() => f.ImportWith(f.Src("b.png"), cts.Token), Ct);
        await secondCopied.Task.WaitAsync(Timeout, Ct);              // the second can only wait for that claim now
        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => second.WaitAsync(Timeout, Ct));

        releaseFirst.TrySetResult();
        Assert.Equal(ImportOutcomeKind.Imported, (await first.WaitAsync(Timeout, Ct)).Kind);
        Assert.Empty(f.Staging());                                    // the cancelled copy's temp file is gone
    }

    [Fact]
    public async Task A_resumed_job_whose_original_is_gone_is_skipped()
    {
        await using var f = await PipelineFixture.CreateAsync();
        var store = new JobStore(f.Session.Db, f.Session.Clock);
        var payload = JsonSerializer.Serialize(new ImportJobPayload(f.Src("gone.txt"), "gone.txt", true), JobJson.Default.ImportJobPayload);
        var interrupted = await store.AddAsync("import", payload, 0, null);
        await store.SetStateAsync(interrupted, JobState.Running);        // the app stopped while this job ran

        await using var jobs = new JobScheduler(store, 1);
        jobs.Register("import", f.Pipeline.AsJobHandler());
        await jobs.ResumeAsync();
        await jobs.WhenIdleAsync().WaitAsync(Timeout, Ct);
        var fresh = await jobs.EnqueueAsync("import", payload);          // never started: a missing source is a failure
        await jobs.WhenIdleAsync().WaitAsync(Timeout, Ct);

        using var c = f.Session.Db.OpenReader();
        string Outcome(long id) => (string)c.Cmd("SELECT outcome FROM jobs WHERE id=$id").P("$id", id).ExecuteScalar()!;
        Assert.Equal("Skipped", Outcome(interrupted));
        Assert.Equal("Failed", Outcome(fresh));
    }

    [Fact]
    public async Task Low_free_space_pauses_before_copying()
    {
        await using var f = await PipelineFixture.CreateAsync();
        await File.WriteAllTextAsync(f.Src("a.txt"), "hello", Ct);   // 5 bytes
        var layout = f.Session.Layout;
        f.Space.ByDirectory[layout.FilesRoot] = DiskFull.ReserveBytes + 4;   // one byte short of size + reserve
        var e = await Assert.ThrowsAsync<PauseQueueException>(() => f.Import(f.Src("a.txt")));
        Assert.Equal("disk_full", e.Reason);
        Assert.Empty(f.Staging());

        f.Space.ByDirectory[layout.FilesRoot] = long.MaxValue;
        f.Space.ByDirectory[layout.LibraryRoot] = DiskFull.ReserveBytes - 1;  // too little beside library.db
        e = await Assert.ThrowsAsync<PauseQueueException>(() => f.Import(f.Src("a.txt")));
        Assert.Equal("disk_full", e.Reason);
        Assert.Empty(f.Staging());

        f.Space.ByDirectory[layout.FilesRoot] = DiskFull.ReserveBytes + 5;   // exactly enough on both volumes
        f.Space.ByDirectory[layout.LibraryRoot] = DiskFull.ReserveBytes;
        Assert.Equal(ImportOutcomeKind.Imported, (await f.Import(f.Src("a.txt"))).Kind);
    }

    [Fact]
    public async Task Disk_full_while_copying_pauses_the_import_queue()
    {
        await using var f = await PipelineFixture.CreateAsync(new FullDiskCopier());
        await File.WriteAllTextAsync(f.Src("a.txt"), "hello", Ct);
        var e = await Assert.ThrowsAsync<PauseQueueException>(() => f.Import(f.Src("a.txt")));
        Assert.Equal("disk_full", e.Reason);
        Assert.Empty(f.Staging());                                   // the partial .part is gone

        var store = new JobStore(f.Session.Db, f.Session.Clock);
        await using var jobs = new JobScheduler(store, 1);
        jobs.Register("import", f.Pipeline.AsJobHandler());
        var payload = JsonSerializer.Serialize(new ImportJobPayload(f.Src("a.txt"), "a.txt", false), JobJson.Default.ImportJobPayload);
        var id = await jobs.EnqueueAsync("import", payload);
        await jobs.WhenIdleAsync().WaitAsync(Timeout, Ct);
        Assert.True(jobs.IsPaused("import"));
        Assert.Equal(JobState.Queued, (await store.LoadUnfinishedAsync()).Single(j => j.Id == id).State);
    }

    [Fact]
    public async Task Disk_full_at_commit_keeps_the_staged_file_for_the_resumed_job()
    {
        await using var f = await PipelineFixture.CreateAsync();
        await File.WriteAllTextAsync(f.Src("a.txt"), "hello", Ct);
        var sha = Sha(f.Src("a.txt"));
        await f.Session.Db.Writer.RunAsync((c, tx) => c.Cmd("""
            CREATE TABLE filler(b BLOB);
            CREATE TRIGGER fill BEFORE INSERT ON files BEGIN INSERT INTO filler VALUES(zeroblob(100000)); END;
            """, tx).ExecuteNonQuery(), Ct);
        await f.Session.Db.Writer.RunAsync((c, tx) =>   // the database may not grow: the trigger's blob needs new pages
            c.Cmd($"PRAGMA max_page_count = {(long)c.Cmd("PRAGMA page_count", tx).ExecuteScalar()!}", tx).ExecuteScalar(), Ct);

        var e = await Assert.ThrowsAsync<PauseQueueException>(() => f.Import(f.Src("a.txt")));
        Assert.Equal("disk_full", e.Reason);
        Assert.Equal([f.Session.Layout.StagedPath(sha, "txt")], f.Staging());   // kept for the resumed job, no .part
        Assert.Equal(0, f.Count("SELECT count(*) FROM files"));

        await f.Session.Db.Writer.RunAsync((c, tx) =>
        {
            c.Cmd("PRAGMA max_page_count = 1073741823", tx).ExecuteScalar();
            return c.Cmd("DROP TRIGGER fill", tx).ExecuteNonQuery();
        }, Ct);
        var resumed = await f.Import(f.Src("a.txt"));
        Assert.Equal(ImportOutcomeKind.Imported, resumed.Kind);
        Assert.Empty(f.Staging());
        Assert.True(File.Exists(f.Session.Layout.StoredPath(sha, "txt")));
    }
}
