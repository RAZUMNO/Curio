using System.Security.Cryptography;
using System.Text;
using TagSystem.Core.Hashing;
using TagSystem.Core.Import;
using TagSystem.Core.Jobs;
using TagSystem.Data.Import;
using TagSystem.Data.Maintenance;
using TagSystem.Data.Repositories;
using TagSystem.Data.Sql;

namespace TagSystem.Data.Tests;

/// <summary>Start-up repair and the library check (spec §8) on hand-built states.</summary>
public class LibraryCheckTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Hash256 ShaOf(byte[] bytes) => Hash256.FromBytes(SHA256.HashData(bytes));

    private static Hash256 ShaOf(string text) => ShaOf(Encoding.UTF8.GetBytes(text));

    private static byte Shard(Hash256 sha) => (byte)(sha.A >> 56);

    private static LibraryCheck Check(PipelineFixture f) => new(f.Session, f.Pipeline);

    private static FileRow Row(PipelineFixture f, long id)
    {
        using var c = f.Session.Db.OpenReader();
        return FilesRepository.GetById(c, null, id)!;
    }

    private static FileRow? RowBySha(PipelineFixture f, Hash256 sha)
    {
        using var c = f.Session.Db.OpenReader();
        return FilesRepository.GetBySha(c, null, sha);
    }

    private static async Task<FileRow> ImportText(PipelineFixture f, string name, string text)
    {
        await File.WriteAllTextAsync(f.Src(name), text, Ct);
        var o = await f.Import(f.Src(name));
        Assert.Equal(ImportOutcomeKind.Imported, o.Kind);
        return Row(f, o.FileId!.Value);
    }

    private static string Stored(PipelineFixture f, FileRow r) => f.Session.Layout.StoredPath(r.Sha256, r.Ext);

    private static string Trashed(PipelineFixture f, FileRow r) => f.Session.Layout.TrashPath(r.Sha256, r.Ext);

    private static string Staged(PipelineFixture f, FileRow r) => f.Session.Layout.StagedPath(r.Sha256, r.Ext);

    private static Task Sql(PipelineFixture f, string sql, long id) =>
        f.Session.Db.Writer.RunAsync((c, tx) => c.Cmd(sql, tx).P("$id", id).ExecuteNonQuery(), Ct);

    private static void SetMtime(string path, long unixMs) => File.SetLastWriteTimeUtc(path, DateTimeOffset.FromUnixTimeMilliseconds(unixMs).UtcDateTime);

    private static string? Text(PipelineFixture f, string sql, long id)
    {
        using var c = f.Session.Db.OpenReader();
        return c.Cmd(sql).P("$id", id).ExecuteScalar() as string;
    }

    /// <summary>Writes bytes into the store under their own name, as an older library or a restored backup leaves them.</summary>
    private static async Task<string> PutInStore(PipelineFixture f, byte[] bytes, string ext)
    {
        var path = f.Session.Layout.StoredPath(ShaOf(bytes), ext);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllBytesAsync(path, bytes, Ct);
        return path;
    }

    private static byte[] PngBytes(PipelineFixture f, int seed)
    {
        var src = f.Src($"seed{seed}.png");
        using (var img = PipelineFixture.Photoish(320, 240, seed)) img.WriteToFile(src);
        return File.ReadAllBytes(src);
    }

    /// <summary>Two texts whose SHA-256 values start with the same byte (they share a shard), found by counting up.</summary>
    private static (string First, string Second) TwoTextsInOneShard()
    {
        var byShard = new Dictionary<byte, string>();
        for (var i = 0; ; i++)
        {
            var text = $"text {i}";
            var shard = Shard(ShaOf(text));
            if (byShard.TryGetValue(shard, out var first)) return (first, text);
            byShard[shard] = text;
        }
    }

    /// <summary>A near-match hold: a.png is stored, b.jpg (its half-size JPEG) waits in Import review.</summary>
    private static async Task<(long ReviewId, string StagedPath, Hash256 Sha)> HoldAsync(PipelineFixture f)
    {
        using (var img = PipelineFixture.Photoish(512, 384, 1)) img.WriteToFile(f.Src("a.png"));
        using (var img = PipelineFixture.Photoish(512, 384, 1))
        using (var half = img.Resize(0.5)) half.WriteToFile(f.Src("b.jpg"), new NetVips.VOption { { "Q", 75 } });
        Assert.Equal(ImportOutcomeKind.Imported, (await f.Import(f.Src("a.png"))).Kind);
        Assert.Equal(ImportOutcomeKind.HeldForReview, (await f.Import(f.Src("b.jpg"))).Kind);
        using var c = f.Session.Db.OpenReader();
        var item = Assert.Single(ImportReviewRepository.List(c));
        return (item.Id, Path.Combine(f.Session.Layout.StagingDir, item.StagedName), item.File.Sha256);
    }

    /// <summary>The loaded near-match index holds what a fresh load from the DB holds (as in TrashServiceTests).</summary>
    private static async Task AssertIndexLikeReloadAsync(PipelineFixture f)
    {
        Assert.True(f.NearMatch.IsLoaded);
        var live = await f.NearMatch.GetAsync();
        using var fresh = await new NearMatchIndex(f.Session.Db, f.Clock).GetAsync();
        Assert.Equal(fresh.Count, live.Count);
        List<ulong> probes;
        using (var c = f.Session.Db.OpenReader()) probes = KnownHashesRepository.LoadPHashes(c).Select(e => e.PHash).ToList();
        Assert.NotEmpty(probes);
        Assert.All(probes, ph => Assert.Equal(fresh.FindNearest(ph, 0), live.FindNearest(ph, 0)));
    }

    // ---------------------------------------------------------------- start-up repair of .staging (spec §8, ST-M1-1)

    [Fact]
    public async Task Interrupted_commit_is_finished_by_staging_repair()
    {
        await using var f = await PipelineFixture.CreateAsync();
        var row = await ImportText(f, "a.txt", "content");
        File.Move(Stored(f, row), Staged(f, row));

        var result = await Check(f).RepairStagingAsync();

        Assert.Equal(new StagingRepairResult(1, 0, 0), result);
        Assert.Equal("content", await File.ReadAllTextAsync(Stored(f, row), Ct));
        Assert.False(File.Exists(Staged(f, row)));
        f.AssertConsistent();
    }

    [Fact]
    public async Task Staged_copy_of_a_trashed_row_is_finished_into_the_trash()
    {
        await using var f = await PipelineFixture.CreateAsync();
        var row = await ImportText(f, "a.txt", "content");
        await f.Session.Db.Writer.RunAsync((c, tx) => { FilesRepository.SetStatus(c, tx, row.Id, "trashed", "inbox", 1, 1); return 0; }, Ct);
        File.Move(Stored(f, row), Staged(f, row));

        var result = await Check(f).RepairStagingAsync();

        Assert.Equal(new StagingRepairResult(1, 0, 0), result);
        Assert.True(File.Exists(Trashed(f, row)));
        Assert.False(File.Exists(Stored(f, row)));
        Assert.False(File.Exists(Staged(f, row)));
    }

    [Fact]
    public async Task Both_names_left_by_a_link_then_unlink_move_resolve_to_the_stored_file()
    {
        // NativeMove's Linux fallback (link, then unlink) can stop between its steps: both names hold the same bytes.
        await using var f = await PipelineFixture.CreateAsync();
        var row = await ImportText(f, "a.txt", "content");
        File.Copy(Stored(f, row), Staged(f, row));

        var result = await Check(f).RepairStagingAsync();

        Assert.Equal(new StagingRepairResult(0, 1, 0), result);
        Assert.Equal("content", await File.ReadAllTextAsync(Stored(f, row), Ct));
        Assert.False(File.Exists(Staged(f, row)));
        f.AssertConsistent();
    }

    [Fact]
    public async Task Staged_copy_stays_when_the_stored_file_holds_other_bytes()
    {
        await using var f = await PipelineFixture.CreateAsync();
        var row = await ImportText(f, "a.txt", "content");
        File.Copy(Stored(f, row), Staged(f, row));
        await File.WriteAllTextAsync(Stored(f, row), "corrupt", Ct);

        var result = await Check(f).RepairStagingAsync();

        Assert.Equal(new StagingRepairResult(0, 0, 1), result);
        Assert.Equal("content", await File.ReadAllTextAsync(Staged(f, row), Ct));   // perhaps the only good copy
        Assert.Equal("corrupt", await File.ReadAllTextAsync(Stored(f, row), Ct));
        var finding = Assert.Single(Check(f).ListFindings());
        Assert.Equal(("hash_mismatch", (long?)row.Id, Stored(f, row), ShaOf("corrupt").ToHex()), (finding.Kind, finding.FileId, finding.Path, finding.Detail));
    }

    [Fact]
    public async Task Unreferenced_staged_files_and_part_files_are_deleted()
    {
        await using var f = await PipelineFixture.CreateAsync();
        var layout = f.Session.Layout;
        var bytes = "orphan"u8.ToArray();
        var orphan = layout.StagedPath(ShaOf(bytes), "txt");
        await File.WriteAllBytesAsync(orphan, bytes, Ct);
        var part = layout.StagingTempPath(Guid.NewGuid());
        await File.WriteAllTextAsync(part, "half", Ct);

        var result = await Check(f).RepairStagingAsync();

        Assert.Equal(new StagingRepairResult(0, 2, 0), result);
        Assert.False(File.Exists(orphan));
        Assert.False(File.Exists(part));
    }

    [Theory]
    [InlineData("import", JobState.Queued, true)]    // also a paused import queue: its jobs are stored as queued
    [InlineData("import", JobState.Running, true)]
    [InlineData("import", JobState.Done, false)]
    [InlineData("import", JobState.Failed, false)]
    [InlineData("thumbnail", JobState.Queued, false)]
    public async Task Unreferenced_staged_file_is_kept_while_an_import_job_may_still_need_it(string type, JobState state, bool kept)
    {
        await using var f = await PipelineFixture.CreateAsync();
        var jobs = new JobStore(f.Session.Db, f.Clock);
        var job = await jobs.AddAsync(type, "{}", 0, null);
        await jobs.SetStateAsync(job, state);
        var bytes = "orphan"u8.ToArray();
        var orphan = f.Session.Layout.StagedPath(ShaOf(bytes), "txt");
        await File.WriteAllBytesAsync(orphan, bytes, Ct);
        var part = f.Session.Layout.StagingTempPath(Guid.NewGuid());
        await File.WriteAllTextAsync(part, "half", Ct);

        var result = await Check(f).RepairStagingAsync();

        Assert.Equal(kept, File.Exists(orphan));
        Assert.False(File.Exists(part));   // a .part file is never resumed
        Assert.Equal(kept ? new StagingRepairResult(0, 1, 1) : new StagingRepairResult(0, 2, 0), result);
    }

    [Fact]
    public async Task Staged_copy_under_another_extension_than_its_row_is_deleted()
    {
        await using var f = await PipelineFixture.CreateAsync();
        var row = await ImportText(f, "a.txt", "content");
        var other = f.Session.Layout.StagedPath(row.Sha256, "dat");
        File.Copy(Stored(f, row), other);

        var result = await Check(f).RepairStagingAsync();

        Assert.Equal(new StagingRepairResult(0, 1, 0), result);
        Assert.False(File.Exists(other));
        Assert.Equal("content", await File.ReadAllTextAsync(Stored(f, row), Ct));
    }

    [Fact]
    public async Task Held_review_file_survives_repair()
    {
        await using var f = await PipelineFixture.CreateAsync();
        var (_, staged, _) = await HoldAsync(f);

        var result = await Check(f).RepairStagingAsync();

        Assert.Equal(new StagingRepairResult(0, 0, 1), result);
        Assert.True(File.Exists(staged));
        f.AssertConsistent();
    }

    [Fact]
    public async Task Files_whose_names_are_not_store_names_are_left_alone_everywhere()
    {
        await using var f = await PipelineFixture.CreateAsync();
        var layout = f.Session.Layout;
        var row = await ImportText(f, "a.txt", "content");
        var shardDir = Path.GetDirectoryName(Stored(f, row))!;
        var misplacedText = Enumerable.Range(0, 1000).Select(i => $"misplaced {i}").First(t => Shard(ShaOf(t)) != Shard(row.Sha256));
        var odd = new Dictionary<string, string>
        {
            [Path.Combine(layout.StagingDir, "notes.txt")] = "notes",
            [Path.Combine(layout.StagingDir, ShaOf("upper").ToHex().ToUpperInvariant() + ".txt")] = "upper",
            [Path.Combine(shardDir, "desktop.ini")] = "ini",
            [Path.Combine(shardDir, ShaOf("upper2").ToHex().ToUpperInvariant() + ".txt")] = "upper2",
            [Path.Combine(shardDir, ShaOf("badext").ToHex() + ".TXT")] = "badext",
            [Path.Combine(shardDir, ShaOf(misplacedText).ToHex() + ".txt")] = misplacedText,   // a store name in the wrong shard
            [Path.Combine(layout.TrashDir, "thumbs.db")] = "thumbs",
            [Path.Combine(layout.TrashDir, ShaOf("noext").ToHex())] = "noext",
            [Path.Combine(layout.FilesRoot, ShaOf("root").ToHex() + ".txt")] = "root",           // not inside a shard
        };
        foreach (var (path, text) in odd) await File.WriteAllTextAsync(path, text, Ct);

        var check = Check(f);
        var result = await check.RepairStagingAsync();
        await check.RunStartupSlicesAsync(Ct);
        await check.VerifyAllAsync(new ProgressRecorder(), Ct);

        Assert.Equal(new StagingRepairResult(0, 0, 2), result);
        foreach (var (path, text) in odd) Assert.Equal(text, await File.ReadAllTextAsync(path, Ct));
        Assert.Equal(1L, f.Count("SELECT count(*) FROM files"));
        Assert.Equal(0L, f.Count("SELECT count(*) FROM import_review"));
        Assert.Empty(check.ListFindings());
    }

    // ---------------------------------------------------------------- the shard check

    [Fact]
    public async Task Trashed_row_with_its_file_still_in_the_store_is_moved_to_trash()
    {
        await using var f = await PipelineFixture.CreateAsync();
        var row = await ImportText(f, "a.txt", "content");
        await f.Session.Db.Writer.RunAsync((c, tx) => { FilesRepository.SetStatus(c, tx, row.Id, "trashed", "inbox", 1, 1); return 0; }, Ct);

        await Check(f).CheckShardAsync(Shard(row.Sha256), Ct);

        Assert.True(File.Exists(Trashed(f, row)));
        Assert.False(File.Exists(Stored(f, row)));
        f.AssertConsistent();
    }

    [Fact]
    public async Task Restored_row_with_its_file_still_in_the_trash_is_moved_back()
    {
        await using var f = await PipelineFixture.CreateAsync();
        var row = await ImportText(f, "a.txt", "content");
        File.Move(Stored(f, row), Trashed(f, row));

        await Check(f).CheckShardAsync(Shard(row.Sha256), Ct);

        Assert.True(File.Exists(Stored(f, row)));
        Assert.False(File.Exists(Trashed(f, row)));
        f.AssertConsistent();
    }

    [Fact]
    public async Task Trashed_row_whose_two_copies_differ_is_reported_and_both_are_kept()
    {
        await using var f = await PipelineFixture.CreateAsync();
        var row = await ImportText(f, "a.txt", "content");
        await f.Session.Db.Writer.RunAsync((c, tx) => { FilesRepository.SetStatus(c, tx, row.Id, "trashed", "inbox", 1, 1); return 0; }, Ct);
        await File.WriteAllTextAsync(Trashed(f, row), "CONTENT", Ct);   // same size and time: only its hash tells
        SetMtime(Trashed(f, row), row.DiskMtime);

        await Check(f).CheckShardAsync(Shard(row.Sha256), Ct);

        Assert.Equal("content", await File.ReadAllTextAsync(Stored(f, row), Ct));
        Assert.Equal("CONTENT", await File.ReadAllTextAsync(Trashed(f, row), Ct));
        var finding = Assert.Single(Check(f).ListFindings());
        Assert.Equal(("hash_mismatch", (long?)row.Id, Trashed(f, row), ShaOf("CONTENT").ToHex()), (finding.Kind, finding.FileId, finding.Path, finding.Detail));
    }

    [Fact]
    public async Task Trashed_row_whose_two_copies_match_keeps_the_trash_copy()
    {
        await using var f = await PipelineFixture.CreateAsync();
        var row = await ImportText(f, "a.txt", "content");
        await f.Session.Db.Writer.RunAsync((c, tx) => { FilesRepository.SetStatus(c, tx, row.Id, "trashed", "inbox", 1, 1); return 0; }, Ct);
        File.Copy(Stored(f, row), Trashed(f, row));

        await Check(f).CheckShardAsync(Shard(row.Sha256), Ct);

        Assert.False(File.Exists(Stored(f, row)));
        Assert.Equal("content", await File.ReadAllTextAsync(Trashed(f, row), Ct));
        f.AssertConsistent();
    }

    [Fact]
    public async Task Row_without_a_file_is_reported_missing_until_the_file_returns()
    {
        await using var f = await PipelineFixture.CreateAsync();
        var row = await ImportText(f, "a.txt", "content");
        File.Delete(Stored(f, row));
        var check = Check(f);

        await check.CheckShardAsync(Shard(row.Sha256), Ct);
        var finding = Assert.Single(check.ListFindings());
        Assert.Equal(("missing", (long?)row.Id, Stored(f, row)), (finding.Kind, finding.FileId, finding.Path));

        await File.WriteAllTextAsync(Stored(f, row), "content", Ct);
        SetMtime(Stored(f, row), row.DiskMtime);
        await check.CheckShardAsync(Shard(row.Sha256), Ct);
        Assert.Empty(check.ListFindings());
    }

    [Fact]
    public async Task Row_whose_rename_into_the_store_is_pending_is_not_reported_missing()
    {
        await using var f = await PipelineFixture.CreateAsync();
        var row = await ImportText(f, "a.txt", "content");
        File.Move(Stored(f, row), Staged(f, row));   // committed, not yet renamed (an import in progress, or start-up repair's job)

        await Check(f).CheckShardAsync(Shard(row.Sha256), Ct);

        Assert.Empty(Check(f).ListFindings());
        Assert.True(File.Exists(Staged(f, row)));
    }

    [Fact]
    public async Task Changed_bytes_are_reported_mtime_only_is_not()
    {
        await using var f = await PipelineFixture.CreateAsync();
        var row = await ImportText(f, "a.txt", "aaaa");
        var stored = Stored(f, row);
        var check = Check(f);

        var later = row.DiskMtime + 5 * 60_000;
        SetMtime(stored, later);
        await check.CheckShardAsync(Shard(row.Sha256), Ct);
        Assert.Empty(check.ListFindings());
        Assert.Equal(later, Row(f, row.Id).DiskMtime);

        await File.WriteAllTextAsync(stored, "bbbb", Ct);
        await check.CheckShardAsync(Shard(row.Sha256), Ct);
        var finding = Assert.Single(check.ListFindings());
        Assert.Equal(("hash_mismatch", (long?)row.Id, stored, ShaOf("bbbb").ToHex()), (finding.Kind, finding.FileId, finding.Path, finding.Detail));
    }

    [Fact]
    public async Task Rechecking_keeps_one_finding_with_the_time_it_was_first_found()
    {
        await using var f = await PipelineFixture.CreateAsync();
        var row = await ImportText(f, "a.txt", "aaaa");
        await File.WriteAllTextAsync(Stored(f, row), "bbbb", Ct);
        var check = Check(f);

        f.Clock.NowMs = 5_000;
        await check.CheckShardAsync(Shard(row.Sha256), Ct);
        f.Clock.NowMs = 9_000;
        await check.CheckShardAsync(Shard(row.Sha256), Ct);

        Assert.Single(check.ListFindings());
        Assert.Equal(5_000L, f.Count("SELECT found_at FROM findings"));
    }

    [Fact]
    public async Task VerifyAll_rehashes_what_the_slices_trust_and_a_flagged_file_stays_flagged_until_fixed()
    {
        await using var f = await PipelineFixture.CreateAsync();
        var row = await ImportText(f, "a.txt", "aaaa");
        var stored = Stored(f, row);
        await File.WriteAllTextAsync(stored, "bbbb", Ct);   // same size
        SetMtime(stored, row.DiskMtime);                     // same time: only a full re-hash sees it
        var check = Check(f);

        await check.CheckShardAsync(Shard(row.Sha256), Ct);
        Assert.Empty(check.ListFindings());

        var progress = new ProgressRecorder();
        await check.VerifyAllAsync(progress, Ct);
        Assert.Equal("hash_mismatch", Assert.Single(check.ListFindings()).Kind);
        Assert.Equal(1.0, progress.Values[^1]);
        Assert.Equal(progress.Values.Order(), progress.Values);

        await check.CheckShardAsync(Shard(row.Sha256), Ct);   // a flagged file is re-hashed by every slice
        Assert.Equal("hash_mismatch", Assert.Single(check.ListFindings()).Kind);

        await File.WriteAllTextAsync(stored, "aaaa", Ct);
        SetMtime(stored, row.DiskMtime);
        await check.CheckShardAsync(Shard(row.Sha256), Ct);
        Assert.Empty(check.ListFindings());
    }

    [Fact]
    public async Task Unreadable_file_is_reported_and_the_slice_goes_on()
    {
        var (first, second) = TwoTextsInOneShard();
        string? failing = null;
        await using var f = await PipelineFixture.CreateAsync(files: new OpenReadHookStore(path =>
        {
            if (path == failing) throw new UnauthorizedAccessException("injected: access denied");
        }));
        var a = await ImportText(f, "a.txt", first);
        var b = await ImportText(f, "b.txt", second);
        SetMtime(Stored(f, a), a.DiskMtime + 60_000);   // both are re-hashed
        SetMtime(Stored(f, b), b.DiskMtime + 60_000);
        failing = Stored(f, a);

        await Check(f).CheckShardAsync(Shard(a.Sha256), Ct);

        var finding = Assert.Single(Check(f).ListFindings());
        Assert.Equal(("check_failed", (long?)a.Id, Stored(f, a)), (finding.Kind, finding.FileId, finding.Path));
        Assert.Contains("injected", finding.Detail);
        Assert.Equal(b.DiskMtime + 60_000, Row(f, b.Id).DiskMtime);
        Assert.Equal(a.DiskMtime, Row(f, a.Id).DiskMtime);
    }

    [Fact]
    public async Task Check_library_stops_between_two_files_when_cancelled()
    {
        var (first, second) = TwoTextsInOneShard();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var opened = new System.Collections.Concurrent.ConcurrentQueue<string>();
        await using var f = await PipelineFixture.CreateAsync(files: new OpenReadHookStore(opened.Enqueue));
        var a = await ImportText(f, "a.txt", first);
        await ImportText(f, "b.txt", second);
        opened.Clear();

        // Check library reports progress after each file: cancel right after the first one.
        var progress = new ProgressRecorder(_ => cts.Cancel());
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Check(f).VerifyAllAsync(progress, cts.Token));

        Assert.Equal([Stored(f, a)], opened);
        Assert.Single(progress.Values);
    }

    [Fact]
    public async Task Shard_check_gives_up_on_the_file_it_is_hashing_when_cancelled()
    {
        var (first, second) = TwoTextsInOneShard();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        string? cancelAt = null;
        await using var f = await PipelineFixture.CreateAsync(files: new OpenReadHookStore(path =>
        {
            if (path == cancelAt) cts.Cancel();
        }));
        var a = await ImportText(f, "a.txt", first);
        var b = await ImportText(f, "b.txt", second);
        SetMtime(Stored(f, a), a.DiskMtime + 60_000);
        SetMtime(Stored(f, b), b.DiskMtime + 60_000);
        cancelAt = Stored(f, a);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Check(f).CheckShardAsync(Shard(a.Sha256), cts.Token));

        Assert.Equal(b.DiskMtime, Row(f, b.Id).DiskMtime);
    }

    [Fact]
    public async Task Startup_slices_hold_the_maintenance_gate_one_shard_at_a_time()
    {
        PipelineFixture? fixture = null;
        Task<IDisposable>? move = null;
        var granted = 0;
        bool? waitedDuringShard05 = null;
        bool? grantedBeforeShard06 = null;
        await using var f = await PipelineFixture.CreateAsync(files: new EnumerateHookStore(dir =>
        {
            if (fixture is null || Path.GetDirectoryName(dir) != fixture.Session.Layout.FilesRoot) return;
            if (Path.GetFileName(dir) == "05")
            {
                // A files-root move asks for the gate while shard 05 is checked: it must wait for that slice only.
                move = fixture.Session.Maintenance.EnterExclusiveAsync(Ct);
                waitedDuringShard05 = !move.IsCompleted;
                _ = move.ContinueWith(t =>
                {
                    Volatile.Write(ref granted, 1);
                    t.Result.Dispose();
                }, CancellationToken.None, TaskContinuationOptions.OnlyOnRanToCompletion, TaskScheduler.Default);
            }
            else if (Path.GetFileName(dir) == "06")
            {
                grantedBeforeShard06 = Volatile.Read(ref granted) == 1;
            }
        }));
        fixture = f;

        await Check(f).RunStartupSlicesAsync(Ct);

        Assert.True(waitedDuringShard05);
        Assert.True(grantedBeforeShard06);
    }

    // ---------------------------------------------------------------- stored files without a row

    [Fact]
    public async Task Stored_file_without_a_row_is_adopted_with_its_hashes()
    {
        await using var f = await PipelineFixture.CreateAsync();
        f.Motw.Zone = 3;   // the zone of the original source is not known any more
        var row = await ImportText(f, "a.txt", "content");
        await Sql(f, "DELETE FROM files WHERE id=$id", row.Id);

        await Check(f).CheckShardAsync(Shard(row.Sha256), Ct);

        var adopted = RowBySha(f, row.Sha256);
        Assert.NotNull(adopted);
        Assert.True(adopted.Id > row.Id);
        Assert.Equal((row.Ext, row.Size, row.DiskMtime, "inbox"), (adopted.Ext, adopted.Size, adopted.DiskMtime, adopted.Status));
        Assert.Equal(Convert.ToHexStringLower(MD5.HashData("content"u8)), Text(f, "SELECT lower(hex(md5)) FROM files WHERE id=$id", adopted.Id));
        Assert.Equal(1L, f.Count($"SELECT count(*) FROM files WHERE id={adopted.Id} AND motw_zone IS NULL"));
        Assert.Equal(row.Sha256.ToHex() + ".txt", Text(f, "SELECT name FROM file_names WHERE file_id=$id", adopted.Id));
        Assert.Equal(2L, f.Count($"SELECT count(*) FROM known_hashes WHERE file_id={adopted.Id} AND status='in_library' AND algo IN ('sha256','md5')"));
        Assert.Empty(Check(f).ListFindings());
        f.AssertConsistent();
    }

    [Fact]
    public async Task Stored_file_whose_content_is_not_its_name_is_reported_and_left_alone()
    {
        await using var f = await PipelineFixture.CreateAsync();
        var path = f.Session.Layout.StoredPath(ShaOf("expected"), "txt");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(path, "other", Ct);
        var check = Check(f);

        await check.CheckShardAsync(Shard(ShaOf("expected")), Ct);

        var finding = Assert.Single(check.ListFindings());
        Assert.Equal(("hash_mismatch", (long?)null, path), (finding.Kind, finding.FileId, finding.Path));
        Assert.Equal("other", await File.ReadAllTextAsync(path, Ct));
        Assert.Equal(0L, f.Count("SELECT count(*) FROM files"));

        File.Delete(path);
        await check.CheckShardAsync(Shard(ShaOf("expected")), Ct);
        Assert.Empty(check.ListFindings());
    }

    [Fact]
    public async Task Unreadable_stored_file_without_a_row_is_reported()
    {
        var bytes = "locked"u8.ToArray();
        string? failing = null;
        await using var f = await PipelineFixture.CreateAsync(files: new OpenReadHookStore(path =>
        {
            if (path == failing) throw new IOException("injected: in use");
        }));
        failing = await PutInStore(f, bytes, "txt");

        await Check(f).CheckShardAsync(Shard(ShaOf(bytes)), Ct);

        var finding = Assert.Single(Check(f).ListFindings());
        Assert.Equal(("check_failed", (long?)null, failing), (finding.Kind, finding.FileId, finding.Path));
        Assert.Contains("injected", finding.Detail);
        Assert.Equal(0L, f.Count("SELECT count(*) FROM files"));
        Assert.True(File.Exists(failing));
    }

    [Fact]
    public async Task Adoption_takes_only_store_paths_named_by_their_hash()
    {
        await using var f = await PipelineFixture.CreateAsync();
        var bytes = "staged"u8.ToArray();
        var staged = f.Session.Layout.StagedPath(ShaOf(bytes), "txt");
        await File.WriteAllBytesAsync(staged, bytes, Ct);

        await Assert.ThrowsAsync<ArgumentException>(() => f.Pipeline.AdoptStoredAsync(staged, Ct));
        await Assert.ThrowsAsync<ArgumentException>(() => f.Pipeline.AdoptStoredAsync(f.Src("a.txt"), Ct));
        Assert.Equal(0L, f.Count("SELECT count(*) FROM files"));
    }

    [Theory]
    [InlineData(KnownHashStatus.Deleted, true)]
    [InlineData(KnownHashStatus.Deleted, false)]
    [InlineData(KnownHashStatus.Ignored, false)]
    public async Task Stored_file_of_bytes_the_library_let_go_is_held_for_review_not_stored(KnownHashStatus status, bool doNotReimport)
    {
        await using var f = await PipelineFixture.CreateAsync();
        var bytes = "let go"u8.ToArray();
        var sha = ShaOf(bytes);
        var path = await PutInStore(f, bytes, "txt");
        await f.Session.Db.Writer.RunAsync((c, tx) =>
        {
            KnownHashesRepository.Upsert(c, tx, new KnownHash(HashAlgo.Sha256, sha.ToArray(), status, null, null, null, doNotReimport), 1);
            return 0;
        }, Ct);

        await Check(f).CheckShardAsync(Shard(sha), Ct);

        Assert.Equal(0L, f.Count("SELECT count(*) FROM files"));
        using (var c = f.Session.Db.OpenReader())
        {
            Assert.Equal(status, KnownHashesRepository.Get(c, null, HashAlgo.Sha256, sha.ToArray())!.Status);
            var item = Assert.Single(ImportReviewRepository.List(c));
            Assert.Equal(("previously_deleted", sha.ToHex() + ".txt", sha.ToHex() + ".txt"), (item.Kind, item.StagedName, item.ArrivalName));
            Assert.Equal(sha.ToArray(), item.MatchHash);
        }

        Assert.False(File.Exists(path));
        Assert.Equal(bytes, await File.ReadAllBytesAsync(f.Session.Layout.StagedPath(sha, "txt"), Ct));
        f.AssertConsistent();
    }

    [Fact]
    public async Task Stored_file_with_a_dangerous_extension_is_reported_not_adopted()
    {
        await using var f = await PipelineFixture.CreateAsync();
        byte[] bytes = [0x4D, 0x5A, 0x90, 0, 3, 0, 0, 0];
        var path = await PutInStore(f, bytes, "exe");
        var check = Check(f);

        await check.CheckShardAsync(Shard(ShaOf(bytes)), Ct);

        Assert.Equal(0L, f.Count("SELECT count(*) FROM files"));
        Assert.True(File.Exists(path));
        var finding = Assert.Single(check.ListFindings());
        Assert.Equal(("check_failed", (long?)null, path, "dangerous_extension"), (finding.Kind, finding.FileId, finding.Path, finding.Detail));
    }

    [Fact]
    public async Task Stored_file_under_another_safe_extension_than_its_type_is_adopted_under_its_name()
    {
        await using var f = await PipelineFixture.CreateAsync();
        var bytes = PngBytes(f, 3);
        var path = await PutInStore(f, bytes, "jpg");

        await Check(f).CheckShardAsync(Shard(ShaOf(bytes)), Ct);

        var row = RowBySha(f, ShaOf(bytes));
        Assert.NotNull(row);
        Assert.Equal("jpg", row.Ext);
        Assert.Equal("image/png", Text(f, "SELECT mime FROM files WHERE id=$id", row.Id));
        Assert.True(File.Exists(path));
        f.AssertConsistent();
    }

    [Fact]
    public async Task Adopted_image_gets_its_hashes_and_joins_the_loaded_near_match_index()
    {
        await using var f = await PipelineFixture.CreateAsync();
        await f.NearMatch.GetAsync();
        var bytes = PngBytes(f, 4);
        await PutInStore(f, bytes, "png");

        await Check(f).CheckShardAsync(Shard(ShaOf(bytes)), Ct);

        var row = RowBySha(f, ShaOf(bytes));
        Assert.NotNull(row);
        Assert.NotNull(row.PHash);
        Assert.NotNull(row.PixelHash);
        Assert.Equal(1L, f.Count($"SELECT count(*) FROM known_hashes WHERE algo='pixel' AND status='in_library' AND file_id={row.Id}"));
        Assert.Equal(1L, f.Count($"SELECT count(*) FROM files WHERE id={row.Id} AND width=320 AND height=240 AND decode_state='ok'"));
        await AssertIndexLikeReloadAsync(f);
    }

    [Fact]
    public async Task Held_image_joins_the_loaded_near_match_index_like_a_reload()
    {
        await using var f = await PipelineFixture.CreateAsync();
        await f.NearMatch.GetAsync();
        var bytes = PngBytes(f, 5);
        var sha = ShaOf(bytes);
        await PutInStore(f, bytes, "png");
        await f.Session.Db.Writer.RunAsync((c, tx) =>
        {
            KnownHashesRepository.Upsert(c, tx, new KnownHash(HashAlgo.Sha256, sha.ToArray(), KnownHashStatus.Ignored, null, null, null, false), 1);
            return 0;
        }, Ct);

        await Check(f).CheckShardAsync(Shard(sha), Ct);

        Assert.Equal(1L, f.Count("SELECT count(*) FROM import_review WHERE phash IS NOT NULL"));
        await AssertIndexLikeReloadAsync(f);
    }

    [Fact]
    public async Task Quarantined_stored_file_is_adopted_without_decoding()
    {
        await using var f = await PipelineFixture.CreateAsync();
        var bytes = PngBytes(f, 6);
        var path = await PutInStore(f, bytes, "png");
        f.Quarantined.Add(path);

        await Check(f).CheckShardAsync(Shard(ShaOf(bytes)), Ct);

        var row = RowBySha(f, ShaOf(bytes));
        Assert.NotNull(row);
        Assert.Equal("quarantined", Text(f, "SELECT decode_state FROM files WHERE id=$id", row.Id));
        Assert.Null(row.PHash);
        Assert.Equal(0, f.Analyzer.Calls);
    }

    [Fact]
    public async Task Adoption_commits_no_row_for_a_file_removed_after_it_was_read()
    {
        // The purge removes a leftover store copy of purged bytes under LibrarySession.TrashMoves; here it happens while the
        // check analyses the file. Adoption checks the file again under that lock before it commits.
        await using var f = await PipelineFixture.CreateAsync();
        var bytes = PngBytes(f, 7);
        var path = await PutInStore(f, bytes, "png");
        f.Analyzer.After = (p, a, _) =>
        {
            if (p == path) File.Delete(path);
            return Task.FromResult(a);
        };

        await Check(f).CheckShardAsync(Shard(ShaOf(bytes)), Ct);

        Assert.Equal(0L, f.Count("SELECT count(*) FROM files"));
        Assert.Empty(Check(f).ListFindings());
    }

    [Fact]
    public async Task Held_bytes_get_their_missing_staged_copy_back_from_the_store()
    {
        await using var f = await PipelineFixture.CreateAsync();
        var (_, staged, sha) = await HoldAsync(f);
        var leftover = f.Session.Layout.StoredPath(sha, Path.GetExtension(staged).TrimStart('.'));
        Directory.CreateDirectory(Path.GetDirectoryName(leftover)!);
        File.Move(staged, leftover);   // e.g. a hold made by the check, interrupted between its commit and its move

        await Check(f).CheckShardAsync(Shard(sha), Ct);

        Assert.True(File.Exists(staged));
        Assert.False(File.Exists(leftover));
        Assert.Null(RowBySha(f, sha));
        f.AssertConsistent();
    }

    // ---------------------------------------------------------------- .trash

    [Fact]
    public async Task Trash_orphans_are_deleted_after_a_committed_purge_and_reported_otherwise()
    {
        await using var f = await PipelineFixture.CreateAsync();
        var layout = f.Session.Layout;
        var purgedBytes = "purged"u8.ToArray();
        var purged = layout.TrashPath(ShaOf(purgedBytes), "txt");
        await File.WriteAllBytesAsync(purged, purgedBytes, Ct);
        await f.Session.Db.Writer.RunAsync((c, tx) =>
        {
            KnownHashesRepository.Upsert(c, tx, new KnownHash(HashAlgo.Sha256, ShaOf(purgedBytes).ToArray(), KnownHashStatus.Deleted, null, null, null, false), 1);
            return 0;
        }, Ct);
        var unknownBytes = "unknown"u8.ToArray();
        var unknown = layout.TrashPath(ShaOf(unknownBytes), "txt");
        await File.WriteAllBytesAsync(unknown, unknownBytes, Ct);
        var check = Check(f);

        await check.CheckTrashAsync(Ct);

        Assert.False(File.Exists(purged));
        Assert.True(File.Exists(unknown));
        var finding = Assert.Single(check.ListFindings());
        Assert.Equal(("unknown_in_trash", (long?)null, unknown), (finding.Kind, finding.FileId, finding.Path));

        File.Delete(unknown);
        await check.CheckTrashAsync(Ct);
        Assert.Empty(check.ListFindings());
    }

    [Fact]
    public async Task Trash_copy_of_a_live_file_goes_once_the_stored_copy_is_confirmed()
    {
        await using var f = await PipelineFixture.CreateAsync();
        var row = await ImportText(f, "a.txt", "content");
        File.Copy(Stored(f, row), Trashed(f, row));

        await Check(f).CheckTrashAsync(Ct);

        Assert.False(File.Exists(Trashed(f, row)));
        Assert.Equal("content", await File.ReadAllTextAsync(Stored(f, row), Ct));
        f.AssertConsistent();
    }

    [Fact]
    public async Task Trash_sweep_puts_a_live_file_back_in_the_store()
    {
        await using var f = await PipelineFixture.CreateAsync();
        var row = await ImportText(f, "a.txt", "content");
        File.Move(Stored(f, row), Trashed(f, row));

        await Check(f).CheckTrashAsync(Ct);

        Assert.True(File.Exists(Stored(f, row)));
        Assert.False(File.Exists(Trashed(f, row)));
        f.AssertConsistent();
    }

    // ---------------------------------------------------------------- Import review and the database

    [Fact]
    public async Task Review_item_whose_staged_file_is_missing_is_reported_until_it_is_skipped()
    {
        await using var f = await PipelineFixture.CreateAsync();
        var (reviewId, staged, _) = await HoldAsync(f);
        File.Delete(staged);
        var check = Check(f);

        await check.RunStartupSlicesAsync(Ct);
        var finding = Assert.Single(check.ListFindings());
        Assert.Equal(("missing", (long?)null, staged, $"import_review:{reviewId}"), (finding.Kind, finding.FileId, finding.Path, finding.Detail));

        await new ImportReviewActions(f.Session, f.NearMatch).SkipAsync(reviewId);
        await check.RunStartupSlicesAsync(Ct);
        Assert.Empty(check.ListFindings());
    }

    [Fact]
    public async Task Database_check_reports_a_failed_quick_check_until_it_passes()
    {
        await using var f = await PipelineFixture.CreateAsync();
        using (var c = f.Session.Db.OpenReader())
        {
            c.Cmd("""
                PRAGMA ignore_check_constraints = ON;
                INSERT INTO jobs(type, payload, state, created_at, updated_at) VALUES('x', '{}', 'bogus', 1, 1);
                PRAGMA ignore_check_constraints = OFF;
                """).ExecuteNonQuery();
        }

        var check = Check(f);

        await check.RunStartupSlicesAsync(Ct);
        var finding = Assert.Single(check.ListFindings());
        Assert.Equal(("check_failed", (long?)null, (string?)null), (finding.Kind, finding.FileId, finding.Path));
        Assert.Contains("jobs", finding.Detail);

        using (var c = f.Session.Db.OpenReader()) c.Cmd("DELETE FROM jobs WHERE state='bogus'").ExecuteNonQuery();
        await check.RunStartupSlicesAsync(Ct);
        Assert.Empty(check.ListFindings());
    }

    [Fact]
    public void Store_names_are_lowercase_sha256_hex_a_dot_and_a_valid_extension()
    {
        var hex = ShaOf("x").ToHex();
        Assert.True(LibraryCheck.TryParseStoreName(hex + ".png", out var sha, out var ext));
        Assert.Equal((ShaOf("x"), "png"), (sha, ext));
        Assert.False(LibraryCheck.TryParseStoreName(hex.ToUpperInvariant() + ".png", out _, out _));
        Assert.False(LibraryCheck.TryParseStoreName(hex + ".PNG", out _, out _));
        Assert.False(LibraryCheck.TryParseStoreName(hex + ".", out _, out _));
        Assert.False(LibraryCheck.TryParseStoreName(hex, out _, out _));
        Assert.False(LibraryCheck.TryParseStoreName(hex + ".abcdefghijk", out _, out _));   // 11 characters
        Assert.False(LibraryCheck.TryParseStoreName(hex[1..] + "g.png", out _, out _));
        Assert.False(LibraryCheck.TryParseStoreName(hex + ".tar.gz", out _, out _));
    }

    /// <summary>Records progress synchronously (Progress&lt;T&gt; posts to a context, which would make the order racy).</summary>
    private sealed class ProgressRecorder(Action<double>? onReport = null) : IProgress<double>
    {
        private readonly List<double> _values = [];

        public IReadOnlyList<double> Values
        {
            get { lock (_values) return [.. _values]; }
        }

        public void Report(double value)
        {
            lock (_values) _values.Add(value);
            onReport?.Invoke(value);
        }
    }
}
