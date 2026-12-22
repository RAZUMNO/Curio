using System.Security.Cryptography;
using System.Text;
using Curio.Core.Files;
using Curio.Core.Hashing;
using Curio.Core.Import;
using Curio.Core.Jobs;
using Curio.Data.Import;
using Curio.Data.Maintenance;
using Curio.Data.Repositories;
using Curio.Data.Sql;

namespace Curio.Data.Tests;

/// <summary>Start-up repair and the library check (spec §8) on hand-built states.</summary>
public class LibraryCheckTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Hash256 ShaOf(byte[] bytes) => Hash256.FromBytes(SHA256.HashData(bytes));

    private sealed class Block(Action onFirst) : IProgress<double>
    {
        private int _done;

        public void Report(double value)
        {
            if (Interlocked.Exchange(ref _done, 1) == 0) onFirst();
        }
    }

    // Both checks hold the maintenance gate shared, which does not keep them apart: a shard checked by two at once can adopt
    // a file under one of them while the other hashes it, and report it as failed.
    [Fact]
    public async Task Check_library_and_the_start_up_check_take_turns()
    {
        await using var f = await PipelineFixture.CreateAsync();
        await ImportText(f, "a.txt", "one");
        var check = Check(f);
        using var inside = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var verify = Task.Run(() => check.VerifyAllAsync(new Block(() =>
        {
            inside.Set();
            release.Wait(Ct);
        }), Ct), Ct);
        Assert.True(inside.Wait(TimeSpan.FromSeconds(30), Ct));

        var other = Task.Run(() => check.CheckShardAsync(0, Ct), Ct);
        var first = await Task.WhenAny(other, Task.Delay(500, Ct));   // only gives a wrong implementation the time to show it

        Assert.NotSame(other, first);
        release.Set();
        await Task.WhenAll(verify, other);
    }

    [Fact]
    public async Task Startup_slices_call_back_between_slices_and_stop_when_the_callback_cancels()
    {
        await using var f = await PipelineFixture.CreateAsync();
        var check = new LibraryCheck(f.Session, f.Pipeline);
        var calls = 0;
        await check.RunStartupSlicesAsync(_ =>
        {
            calls++;
            return Task.CompletedTask;
        }, Ct);
        Assert.Equal(257, calls);   // after each of the 256 shards and after .trash

        using var cts = new CancellationTokenSource();
        var seen = 0;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => check.RunStartupSlicesAsync(ct =>
        {
            if (++seen == 3) cts.Cancel();
            ct.ThrowIfCancellationRequested();
            return Task.CompletedTask;
        }, cts.Token));
        Assert.Equal(3, seen);
    }

    [Fact]
    public async Task Check_library_repairs_wrong_tag_counts_and_lists_it()
    {
        await using var f = await PipelineFixture.CreateAsync();
        var file = (await ImportText(f, "a.txt", "one")).Id;
        var tag = TagSeed.Tag(f.Session.Db, "sky");
        TagSeed.Give(f.Session.Db, tag, file);
        await f.Session.Db.Writer.RunAsync((c, tx) => c.Cmd("UPDATE files SET tag_count = 4; UPDATE tags SET file_count = 4", tx).RunNonQuery(), Ct);
        var check = Check(f);
        var slices = 0;
        var told = 0;
        check.BetweenSlices = _ =>
        {
            slices++;
            return Task.CompletedTask;
        };
        check.CountsRepaired = () => told++;
        var counting = new List<int>();
        check.CountingTags = () => counting.Add(slices);

        await check.VerifyAllAsync(new Progress<double>(), Ct);

        Assert.Equal([0], counting);   // said once, before the first slice of the recount
        TagSeed.AssertCounts(f.Session.Db);
        var finding = Assert.Single(check.ListFindings());
        Assert.Equal((LibraryCheck.TagCountsWrong, "1,1", null, null), (finding.Kind, finding.Detail, finding.FileId, finding.Path));
        Assert.True(slices > 0);
        Assert.Equal(1, told);

        check.CountingTags = null;
        await check.VerifyAllAsync(new Progress<double>(), Ct);
        Assert.Empty(check.ListFindings());   // nothing wrong any more
    }

    [Fact]
    public async Task Check_library_can_be_stopped_during_the_recount()
    {
        await using var f = await PipelineFixture.CreateAsync();
        await ImportText(f, "a.txt", "one");
        var check = Check(f);
        using var stop = new CancellationTokenSource();
        var told = 0;
        var calls = 0;
        check.BetweenSlices = ct =>
        {
            if (++calls == 2) stop.Cancel();   // the first is before the recount begins
            ct.ThrowIfCancellationRequested();
            return Task.CompletedTask;
        };
        check.CountsRepaired = () => told++;

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => check.VerifyAllAsync(new Progress<double>(), stop.Token));

        Assert.Equal(1, told);   // the slices done before the stop may have changed counts
    }

    private static Hash256 ShaOf(string text) => ShaOf(Encoding.UTF8.GetBytes(text));

    private static byte Shard(Hash256 sha) => (byte)(sha.A >> 56);

    [Fact]
    public async Task Check_library_stopped_part_way_lists_what_it_had_repaired()
    {
        await using var f = await PipelineFixture.CreateAsync();
        var file = (await ImportText(f, "a.txt", "one")).Id;
        var tag = TagSeed.Tag(f.Session.Db, "sky");
        TagSeed.Give(f.Session.Db, tag, file);
        await f.Session.Db.Writer.RunAsync((c, tx) => c.Cmd("UPDATE files SET tag_count = 4; UPDATE tags SET file_count = 4", tx).RunNonQuery(), Ct);
        var check = Check(f);
        using var stop = new CancellationTokenSource();
        var told = 0;
        check.BetweenSlices = ct =>
        {
            using var c = f.Session.Db.OpenReader();
            using var cmd = c.Cmd("SELECT tag_count FROM files");
            if ((long)cmd.ExecuteScalar()! == 1) stop.Cancel();   // the files are repaired, the tags not yet
            ct.ThrowIfCancellationRequested();
            return Task.CompletedTask;
        };
        check.CountsRepaired = () => told++;

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => check.VerifyAllAsync(new Progress<double>(), stop.Token));

        var finding = Assert.Single(check.ListFindings());
        Assert.Equal((LibraryCheck.TagCountsWrong, "1,0"), (finding.Kind, finding.Detail));
        Assert.Equal(1, told);
    }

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
        f.Session.Db.Writer.RunAsync((c, tx) => c.Cmd(sql, tx).P("$id", id).RunNonQuery(), Ct);

    private static void SetMtime(string path, long unixMs) => File.SetLastWriteTimeUtc(path, DateTimeOffset.FromUnixTimeMilliseconds(unixMs).UtcDateTime);

    private static string? Text(PipelineFixture f, string sql, long id)
    {
        using var c = f.Session.Db.OpenReader();
        return c.Cmd(sql).P("$id", id).RunScalar() as string;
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
        await using var near = new NearMatchIndex(f.Session.Db, f.Clock);
        using var fresh = await near.GetAsync();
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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Staged_copy_that_cannot_be_placed_is_reported_on_its_row_until_it_is_placed(bool trashed)
    {
        string? failing = null;
        await using var f = await PipelineFixture.CreateAsync(files: new MoveFaultStore((from, _) =>
            from == failing ? new UnauthorizedAccessException("injected: access denied") : null));
        var row = await ImportText(f, "a.txt", "content");
        if (trashed) await f.Session.Db.Writer.RunAsync((c, tx) => { FilesRepository.SetStatus(c, tx, row.Id, "trashed", "inbox", 1, 1); return 0; }, Ct);
        File.Move(Stored(f, row), Staged(f, row));   // committed, never renamed, and the rename keeps failing
        failing = Path.GetFullPath(Staged(f, row));
        var check = Check(f);

        Assert.Equal(new StagingRepairResult(0, 0, 1), await check.RepairStagingAsync());
        await check.RunStartupSlicesAsync(Ct);

        var finding = Assert.Single(check.ListFindings());
        Assert.Equal(("check_failed", (long?)row.Id, Staged(f, row)), (finding.Kind, finding.FileId, finding.Path));
        Assert.Contains("injected", finding.Detail);
        Assert.Equal("content", await File.ReadAllTextAsync(Staged(f, row), Ct));

        failing = null;
        Assert.Equal(new StagingRepairResult(1, 0, 0), await check.RepairStagingAsync());
        await check.RunStartupSlicesAsync(Ct);
        Assert.Empty(check.ListFindings());
        f.AssertConsistent();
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
    public async Task Staged_copy_under_another_extension_is_kept_and_reported_while_its_rows_file_is_missing()
    {
        await using var f = await PipelineFixture.CreateAsync();
        var row = await ImportText(f, "a.txt", "content");
        var other = f.Session.Layout.StagedPath(row.Sha256, "dat");
        File.Move(Stored(f, row), other);   // the row's file is gone; these bytes are left in .staging under another name
        var check = Check(f);

        Assert.Equal(new StagingRepairResult(0, 0, 1), await check.RepairStagingAsync());
        await check.RunStartupSlicesAsync(Ct);

        Assert.Equal("content", await File.ReadAllTextAsync(other, Ct));
        var finding = Assert.Single(check.ListFindings());
        Assert.Equal(("check_failed", (long?)row.Id, other, "staged_under_another_extension"), (finding.Kind, finding.FileId, finding.Path, finding.Detail));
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

    /// <summary>Final review M3: a file whose type cannot be sniffed keeps its arrival extension, which may be <c>part</c>.</summary>
    [Fact]
    public async Task Held_review_file_with_extension_part_survives_repair()
    {
        await using var f = await PipelineFixture.CreateAsync();
        var row = await ImportText(f, "backup.part", "unsniffable");
        Assert.Equal("part", row.Ext);
        await new TrashService(f.Session, f.NearMatch).TrashAsync(row.Id);
        File.Copy(f.Src("backup.part"), f.Src("again.part"));
        var held = await f.Import(f.Src("again.part"));
        Assert.Equal((ImportOutcomeKind.HeldForReview, "in_trash"), (held.Kind, held.Reason));

        var result = await Check(f).RepairStagingAsync();

        Assert.Equal(new StagingRepairResult(0, 0, 1), result);
        Assert.Equal("unsniffable", await File.ReadAllTextAsync(Staged(f, row), Ct));
        f.AssertConsistent();
    }

    /// <summary>Final review M3: a committed row's <c>&lt;sha256&gt;.part</c> waiting for its rename is placed, not deleted as a temp file.</summary>
    [Fact]
    public async Task Committed_copy_with_extension_part_waiting_in_staging_is_placed_by_repair()
    {
        await using var f = await PipelineFixture.CreateAsync();
        var row = await ImportText(f, "backup.part", "unsniffable");
        Assert.Equal("part", row.Ext);
        File.Move(Stored(f, row), Staged(f, row));

        var result = await Check(f).RepairStagingAsync();

        Assert.Equal(new StagingRepairResult(1, 0, 0), result);
        Assert.Equal("unsniffable", await File.ReadAllTextAsync(Stored(f, row), Ct));
        Assert.False(File.Exists(Staged(f, row)));
        f.AssertConsistent();
    }

    [Fact]
    public async Task In_trash_review_file_is_kept_by_repair_and_the_check()
    {
        await using var f = await PipelineFixture.CreateAsync();
        var row = await ImportText(f, "a.txt", "content");
        await new TrashService(f.Session, f.NearMatch).TrashAsync(row.Id);
        File.Copy(f.Src("a.txt"), f.Src("b.txt"));
        var held = await f.Import(f.Src("b.txt"));
        Assert.Equal((ImportOutcomeKind.HeldForReview, "in_trash"), (held.Kind, held.Reason));
        var staged = Staged(f, row);   // the held copy has the staged name of the trashed row's bytes

        var result = await Check(f).RepairStagingAsync();
        await Check(f).RunStartupSlicesAsync(Ct);

        Assert.Equal(new StagingRepairResult(0, 0, 1), result);   // not taken for an unfinished commit of that row
        Assert.Equal("content", await File.ReadAllTextAsync(staged, Ct));
        Assert.Equal("content", await File.ReadAllTextAsync(Trashed(f, row), Ct));
        Assert.Empty(Check(f).ListFindings());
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
    public async Task Rechecking_refreshes_the_detail_of_a_finding_and_keeps_its_first_time()
    {
        await using var f = await PipelineFixture.CreateAsync();
        var row = await ImportText(f, "a.txt", "aaaa");
        var check = Check(f);
        await File.WriteAllTextAsync(Stored(f, row), "bbbb", Ct);
        f.Clock.NowMs = 5_000;
        await check.CheckShardAsync(Shard(row.Sha256), Ct);

        await File.WriteAllTextAsync(Stored(f, row), "cccc", Ct);   // other wrong bytes: the detail names them now
        f.Clock.NowMs = 9_000;
        await check.CheckShardAsync(Shard(row.Sha256), Ct);

        var finding = Assert.Single(check.ListFindings());
        Assert.Equal(("hash_mismatch", ShaOf("cccc").ToHex()), (finding.Kind, finding.Detail));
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

    [Theory]
    [InlineData("shard")]
    [InlineData("trash")]
    [InlineData("staging")]
    public async Task Folder_that_cannot_be_listed_is_reported_and_the_check_goes_on(string which)
    {
        string? failing = null;
        await using var f = await PipelineFixture.CreateAsync(files: new EnumerateHookStore(dir =>
        {
            if (dir == failing) throw new IOException("injected: folder unreadable");
        }));
        var text = Enumerable.Range(0, 1000).Select(i => $"text {i}").First(t => Shard(ShaOf(t)) != 0);
        var row = await ImportText(f, "a.txt", text);
        SetMtime(Stored(f, row), row.DiskMtime + 60_000);   // a slice after shard 00 updates it
        var layout = f.Session.Layout;
        failing = which switch
        {
            "shard" => Path.Combine(layout.FilesRoot, "00"),
            "trash" => layout.TrashDir,
            _ => layout.StagingDir,
        };
        var check = Check(f);

        await check.RepairStagingAsync();
        await check.RunStartupSlicesAsync(Ct);

        var finding = Assert.Single(check.ListFindings());
        Assert.Equal(("check_failed", (long?)null, failing), (finding.Kind, finding.FileId, finding.Path));
        Assert.Contains("injected", finding.Detail);
        Assert.Equal(row.DiskMtime + 60_000, Row(f, row.Id).DiskMtime);

        failing = null;
        await check.RepairStagingAsync();
        await check.RunStartupSlicesAsync(Ct);
        Assert.Empty(check.ListFindings());
    }

    /// <summary>
    /// Final review M2: a files root that cannot be reached (a drive unplugged; here renamed away) makes every folder look
    /// missing. One finding on the files root says so; rows, <c>.trash</c> and Import review keep their findings.
    /// </summary>
    [Fact]
    public async Task Unreachable_files_root_is_one_finding_and_leaves_the_folders_findings_alone()
    {
        await using var f = await PipelineFixture.CreateAsync();
        var stored = await ImportText(f, "a.txt", "stored");
        var trashed = await ImportText(f, "b.txt", "trashed");
        await new TrashService(f.Session, f.NearMatch).TrashAsync(trashed.Id);
        File.Copy(f.Src("b.txt"), f.Src("b2.txt"));
        Assert.Equal(ImportOutcomeKind.HeldForReview, (await f.Import(f.Src("b2.txt"))).Kind);   // in_trash: held in .staging
        var unknownBytes = "unknown"u8.ToArray();
        var layout = f.Session.Layout;
        await File.WriteAllBytesAsync(layout.TrashPath(ShaOf(unknownBytes), "txt"), unknownBytes, Ct);
        var check = Check(f);
        await check.RepairStagingAsync();
        await check.RunStartupSlicesAsync(Ct);
        var before = check.ListFindings().Select(x => (x.Kind, x.FileId, x.Path, x.Detail)).ToList();
        Assert.Equal("unknown_in_trash", Assert.Single(before).Kind);

        Directory.Move(layout.FilesRoot, layout.FilesRoot + "-away");
        await check.RepairStagingAsync();
        await check.RunStartupSlicesAsync(Ct);

        var root = layout.FilesRoot + Path.DirectorySeparatorChar;
        Assert.Equal([.. before, ("check_failed", (long?)null, (string?)root, (string?)LibraryCheck.FilesRootUnreachable)],
            check.ListFindings().Select(x => (x.Kind, x.FileId, x.Path, x.Detail)));
        Assert.Equal((stored.Size, stored.DiskMtime), (Row(f, stored.Id).Size, Row(f, stored.Id).DiskMtime));

        Directory.Move(layout.FilesRoot + "-away", layout.FilesRoot);
        await check.RepairStagingAsync();
        await check.RunStartupSlicesAsync(Ct);
        Assert.Equal(before, check.ListFindings().Select(x => (x.Kind, x.FileId, x.Path, x.Detail)));
        Assert.True(File.Exists(Stored(f, stored)) && File.Exists(Trashed(f, trashed)));
    }

    /// <summary>
    /// Final review M2: with the real file store, a shard or <c>.trash</c> that cannot be listed is one folder finding; the
    /// findings inside it stay, and no row whose file is in it is reported (round 2: a trashed row, and a live row whose
    /// file a restore left in <c>.trash</c>, are not <c>missing</c>).
    /// </summary>
    [Theory]
    [InlineData("shard")]
    [InlineData("trash")]
    public async Task Unlistable_folder_keeps_the_findings_inside_it(string which)
    {
        await using var f = await PipelineFixture.CreateAsync();
        var row = await ImportText(f, "a.txt", "stored");
        var unknownBytes = "unknown"u8.ToArray();
        var layout = f.Session.Layout;
        var unknown = which == "trash" ? layout.TrashPath(ShaOf(unknownBytes), "txt") : Stored(f, row);
        FileRow? restored = null;
        if (which == "trash")
        {
            await File.WriteAllBytesAsync(unknown, unknownBytes, Ct);
            var trashed = await ImportText(f, "b.txt", "trashed");
            await new TrashService(f.Session, f.NearMatch).TrashAsync(trashed.Id);
            restored = await ImportText(f, "c.txt", "restored");
        }
        else
        {
            await File.WriteAllTextAsync(unknown, "STORED", Ct);   // a hash_mismatch on the row
        }

        var check = Check(f);
        await check.VerifyAllAsync(new Progress<double>(), Ct);
        var before = check.ListFindings().Select(x => (x.Kind, x.FileId, x.Path, x.Detail)).ToList();
        Assert.Single(before);
        var folder = Path.GetDirectoryName(unknown)!;
        if (restored is not null) File.Move(Stored(f, restored), Trashed(f, restored));   // a restore whose file step never ran

        using (UnlistableFolder.Lock(folder))
        {
            await check.VerifyAllAsync(new Progress<double>(), Ct);
            var found = check.ListFindings().Select(x => (x.Kind, x.FileId, x.Path, x.Detail)).ToList();
            Assert.Equal([.. before.Select(x => (x.Kind, x.FileId, x.Path)), ("check_failed", (long?)null, (string?)folder)],
                found.Select(x => (x.Kind, x.FileId, x.Path)));
            Assert.Equal(before, found.Take(1));
        }

        await check.VerifyAllAsync(new Progress<double>(), Ct);
        Assert.Equal(before, check.ListFindings().Select(x => (x.Kind, x.FileId, x.Path, x.Detail)));
        if (restored is not null) Assert.True(File.Exists(Stored(f, restored)));   // put back once .trash could be seen
    }

    /// <summary>
    /// Final review M2 round 2: while <c>.trash</c> cannot be listed, start-up repair keeps a copy of a trashed row's bytes left
    /// in <c>.staging</c> under another extension, but does not report the row (its file may be in <c>.trash</c>, unseen):
    /// the folder is reported instead.
    /// </summary>
    [Fact]
    public async Task Repair_reports_the_folder_not_the_row_while_the_rows_folder_cannot_be_listed()
    {
        await using var f = await PipelineFixture.CreateAsync();
        var row = await ImportText(f, "a.txt", "content");
        await new TrashService(f.Session, f.NearMatch).TrashAsync(row.Id);
        var other = f.Session.Layout.StagedPath(row.Sha256, "dat");
        File.Copy(Trashed(f, row), other);
        var trash = f.Session.Layout.TrashDir;
        var check = Check(f);

        using (UnlistableFolder.Lock(trash))
        {
            Assert.Equal(new StagingRepairResult(0, 0, 1), await check.RepairStagingAsync());
            Assert.Equal([("check_failed", (long?)null, (string?)trash)], check.ListFindings().Select(x => (x.Kind, x.FileId, x.Path)));
        }

        Assert.True(File.Exists(other));
        Assert.Equal(new StagingRepairResult(0, 1, 0), await check.RepairStagingAsync());   // the row's file is there: not needed
        await check.CheckTrashAsync(Ct);
        Assert.Empty(check.ListFindings());
    }

    /// <summary>
    /// Final review M2-b: while <c>.staging</c> cannot be listed, no held Import review item is reported missing (the panel
    /// would offer Skip for a held copy that is there): the folder is one finding, and the items' findings stay.
    /// </summary>
    [Fact]
    public async Task Unlistable_staging_is_one_finding_and_leaves_the_review_items_alone()
    {
        await using var f = await PipelineFixture.CreateAsync();
        var (_, held, _) = await HoldAsync(f);   // its held copy is there
        var trashed = await ImportText(f, "c.txt", "trashed");
        await new TrashService(f.Session, f.NearMatch).TrashAsync(trashed.Id);
        File.Copy(f.Src("c.txt"), f.Src("c2.txt"));
        Assert.Equal(ImportOutcomeKind.HeldForReview, (await f.Import(f.Src("c2.txt"))).Kind);   // in_trash
        File.Delete(Staged(f, trashed));   // this one's held copy is gone: reported missing
        var check = Check(f);
        await check.VerifyAllAsync(new Progress<double>(), Ct);
        var before = check.ListFindings().Select(x => (x.Kind, x.FileId, x.Path, x.Detail)).ToList();
        Assert.Equal(("missing", Staged(f, trashed)), Assert.Single(before) is var b ? (b.Kind, b.Path) : default);
        var staging = f.Session.Layout.StagingDir;

        using (UnlistableFolder.Lock(staging))
        {
            await check.VerifyAllAsync(new Progress<double>(), Ct);
            var found = check.ListFindings().Select(x => (x.Kind, x.FileId, x.Path, x.Detail)).ToList();
            Assert.Equal([.. before.Select(x => (x.Kind, x.FileId, x.Path)), ("check_failed", (long?)null, (string?)staging)],
                found.Select(x => (x.Kind, x.FileId, x.Path)));
            Assert.Equal(before, found.Take(1));
        }

        Assert.True(File.Exists(held));
        await check.VerifyAllAsync(new Progress<double>(), Ct);
        Assert.Equal(before, check.ListFindings().Select(x => (x.Kind, x.FileId, x.Path, x.Detail)));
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

        Assert.Equal([Stored(f, a)], opened.Where(p => Path.GetFileName(p) != ".curio-library"));   // the folder's mark is read too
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
    public async Task Stored_video_without_a_row_is_adopted_with_its_duration_and_audio()
    {
        byte[] png;
        using (var frame = PipelineFixture.Flat(64, 48, 90)) png = frame.WriteToBuffer(".png");
        var info = new VideoInfo(1000, 64, 48, HasAudio: true, FrameCount: 10, VideoCodec: "h264");
        await using var f = await PipelineFixture.CreateAsync(video: new Curio.TestSupport.FakeVideoProbe(info, png));
        var bytes = await File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "fixtures", "video", "tiny.mp4"), Ct);
        await PutInStore(f, bytes, "mp4");

        await Check(f).CheckShardAsync(Shard(ShaOf(bytes)), Ct);

        var adopted = RowBySha(f, ShaOf(bytes));
        Assert.NotNull(adopted);
        Assert.Equal(1L, f.Count($"""
            SELECT count(*) FROM files WHERE id={adopted.Id} AND width=64 AND height=48 AND duration_ms=1000 AND frame_count=10
               AND has_audio=1 AND phash IS NOT NULL AND pixel_hash IS NULL AND decode_state='ok'
            """));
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
    public async Task Stored_file_of_replaced_bytes_is_held_and_keeps_its_replacement_link()
    {
        await using var f = await PipelineFixture.CreateAsync();
        var replacement = await ImportText(f, "new.txt", "new version");
        var bytes = "old version"u8.ToArray();
        var sha = ShaOf(bytes);
        var path = await PutInStore(f, bytes, "txt");
        await f.Session.Db.Writer.RunAsync((c, tx) =>
        {
            KnownHashesRepository.Upsert(c, tx, new KnownHash(HashAlgo.Sha256, sha.ToArray(), KnownHashStatus.Replaced, null, replacement.Id, null, false), 1);
            return 0;
        }, Ct);

        await Check(f).CheckShardAsync(Shard(sha), Ct);

        Assert.Null(RowBySha(f, sha));
        using (var c = f.Session.Db.OpenReader())
        {
            var item = Assert.Single(ImportReviewRepository.List(c));
            Assert.Equal(("previously_deleted", (long?)null), (item.Kind, item.MatchFileId));   // the hold does not carry the link
            Assert.Equal(sha.ToArray(), item.MatchHash);
            var known = KnownHashesRepository.Get(c, null, HashAlgo.Sha256, sha.ToArray())!;
            Assert.Equal((KnownHashStatus.Replaced, (long?)replacement.Id), (known.Status, known.ReplacedByFileId));   // known_hashes keeps it
        }

        Assert.False(File.Exists(path));
        Assert.Equal(bytes, await File.ReadAllBytesAsync(f.Session.Layout.StagedPath(sha, "txt"), Ct));
        f.AssertConsistent();
    }

    [Fact]
    public async Task Stored_file_of_same_pixels_bytes_is_adopted_as_a_file_of_its_own()
    {
        await using var f = await PipelineFixture.CreateAsync();
        using (var img = PipelineFixture.Photoish(320, 240, 8))
        {
            img.WriteToFile(f.Src("a.png"));
            img.Pngsave(f.Src("b.png"), compression: 1);   // other bytes, same pixels
        }

        var holder = (await f.Import(f.Src("a.png"))).FileId!.Value;
        Assert.Equal(ImportOutcomeKind.SamePixels, (await f.Import(f.Src("b.png"))).Kind);
        var bytes = await File.ReadAllBytesAsync(f.Src("b.png"), Ct);
        var sha = ShaOf(bytes);
        await PutInStore(f, bytes, "png");

        await Check(f).CheckShardAsync(Shard(sha), Ct);

        var adopted = RowBySha(f, sha);
        Assert.NotNull(adopted);
        Assert.NotEqual(holder, adopted.Id);
        using (var c = f.Session.Db.OpenReader())
        {
            var known = KnownHashesRepository.Get(c, null, HashAlgo.Sha256, sha.ToArray())!;
            Assert.Equal((KnownHashStatus.InLibrary, (long?)adopted.Id), (known.Status, known.FileId));   // same_pixels before
            var pixel = KnownHashesRepository.Get(c, null, HashAlgo.Pixel, adopted.PixelHash!.Value.ToArray())!;
            Assert.Equal((KnownHashStatus.InLibrary, (long?)holder), (pixel.Status, pixel.FileId));     // the holder keeps the pixel hash
        }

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

    [Fact]
    public async Task Second_store_name_for_bytes_that_have_a_row_is_reported_and_left_alone()
    {
        await using var f = await PipelineFixture.CreateAsync();
        var row = await ImportText(f, "a.txt", "content");
        var duplicate = f.Session.Layout.StoredPath(row.Sha256, "dat");
        File.Copy(Stored(f, row), duplicate);

        await Check(f).CheckShardAsync(Shard(row.Sha256), Ct);

        var finding = Assert.Single(Check(f).ListFindings());
        Assert.Equal(("check_failed", (long?)null, duplicate, $"duplicate_of:{row.Id}"), (finding.Kind, finding.FileId, finding.Path, finding.Detail));
        Assert.True(File.Exists(duplicate));
        Assert.True(File.Exists(Stored(f, row)));
        Assert.Equal(1L, f.Count("SELECT count(*) FROM files"));
    }

    /// <summary>Final review M4: <c>.trash</c> reports a second name for bytes that have a row as the shard sweep does.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Second_trash_name_for_bytes_that_have_a_row_is_reported_and_left_alone(bool rowTrashed)
    {
        await using var f = await PipelineFixture.CreateAsync();
        var row = await ImportText(f, "a.txt", "content");
        if (rowTrashed) await new TrashService(f.Session, f.NearMatch).TrashAsync(row.Id);
        var duplicate = f.Session.Layout.TrashPath(row.Sha256, "dat");
        await File.WriteAllTextAsync(duplicate, "content", Ct);

        await Check(f).CheckTrashAsync(Ct);

        var finding = Assert.Single(Check(f).ListFindings());
        Assert.Equal(("check_failed", (long?)null, duplicate, $"duplicate_of:{row.Id}"), (finding.Kind, finding.FileId, finding.Path, finding.Detail));
        Assert.True(File.Exists(duplicate));
        Assert.True(File.Exists(rowTrashed ? Trashed(f, row) : Stored(f, row)));

        File.Delete(duplicate);
        await Check(f).CheckTrashAsync(Ct);
        Assert.Empty(Check(f).ListFindings());
    }

    [Fact]
    public async Task Store_copy_of_held_bytes_is_reported_and_left_alone_while_their_held_copy_is_there()
    {
        await using var f = await PipelineFixture.CreateAsync();
        var (_, staged, sha) = await HoldAsync(f);
        var stray = f.Session.Layout.StoredPath(sha, Path.GetExtension(staged).TrimStart('.'));
        Directory.CreateDirectory(Path.GetDirectoryName(stray)!);
        File.Copy(staged, stray);

        await Check(f).CheckShardAsync(Shard(sha), Ct);

        var finding = Assert.Single(Check(f).ListFindings());
        Assert.Equal(("check_failed", (long?)null, stray, "already_held"), (finding.Kind, finding.FileId, finding.Path, finding.Detail));
        Assert.True(File.Exists(stray));
        Assert.True(File.Exists(staged));
        Assert.Null(RowBySha(f, sha));
    }

    [Fact]
    public async Task Held_copy_is_not_restored_for_a_hold_skipped_after_the_check_looked()
    {
        string? leftover = null;
        var stats = 0;
        Func<Task>? skip = null;
        await using var f = await PipelineFixture.CreateAsync(files: new StatHookStore(path =>
        {
            // The adoption looks at the file before hashing it and again before restoring the held copy: the user skips
            // the item in between.
            if (path == leftover && ++stats == 2) skip!().GetAwaiter().GetResult();
        }));
        var (reviewId, staged, sha) = await HoldAsync(f);
        skip = () => new ImportReviewActions(f.Session, f.NearMatch).SkipAsync(reviewId);
        leftover = f.Session.Layout.StoredPath(sha, Path.GetExtension(staged).TrimStart('.'));
        Directory.CreateDirectory(Path.GetDirectoryName(leftover)!);
        File.Move(staged, leftover);

        await Check(f).CheckShardAsync(Shard(sha), Ct);

        Assert.Equal(2, stats);
        Assert.Equal(0L, f.Count("SELECT count(*) FROM import_review"));
        Assert.True(File.Exists(leftover));   // not moved into .staging, where nothing would reference it any more
        Assert.False(File.Exists(staged));

        await Check(f).CheckShardAsync(Shard(sha), Ct);   // the next check holds the skipped bytes again
        Assert.Equal(1L, f.Count("SELECT count(*) FROM import_review WHERE kind='previously_deleted'"));
        f.AssertConsistent();
    }

    // ---------------------------------------------------------------- .trash

    [Fact]
    public async Task Trash_leftover_of_purged_bytes_becomes_the_held_copy_when_that_is_lost()
    {
        await using var f = await PipelineFixture.CreateAsync();
        await File.WriteAllTextAsync(f.Src("a.txt"), "content", Ct);
        var row = Row(f, (await f.Import(f.Src("a.txt"))).FileId!.Value);
        var trash = new TrashService(f.Session, f.NearMatch);
        await trash.TrashAsync(row.Id);
        f.Clock.NowMs += 31L * 24 * 3600 * 1000;
        f.Session.Crash = new CrashAt(CrashPoint.PurgeAfterCommit);   // the purge commits; its .trash file stays
        await Assert.ThrowsAsync<SimulatedCrashException>(() => trash.PurgeAsync(Ct));
        f.Session.Crash = new CrashAt("none");
        Assert.Equal(ImportOutcomeKind.HeldForReview, (await f.Import(f.Src("a.txt"))).Kind);   // previously deleted
        var held = Assert.Single(f.Staging());
        File.Delete(held);   // the held copy is lost: the .trash leftover is the last copy of these bytes

        await Check(f).CheckTrashAsync(Ct);

        Assert.Equal("content", await File.ReadAllTextAsync(held, Ct));
        Assert.False(File.Exists(Trashed(f, row)));
        Assert.Empty(Check(f).ListFindings());
        f.AssertConsistent();
    }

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
    public async Task Findings_about_paths_under_an_old_files_root_are_dropped_by_the_startup_check()
    {
        await using var f = await PipelineFixture.CreateAsync();
        var oldBytes = "old root"u8.ToArray();
        var oldUnknown = f.Session.Layout.TrashPath(ShaOf(oldBytes), "txt");
        await File.WriteAllBytesAsync(oldUnknown, oldBytes, Ct);
        var check = Check(f);
        await check.RunStartupSlicesAsync(Ct);
        Assert.Equal(oldUnknown, Assert.Single(check.ListFindings()).Path);

        // The files root moves elsewhere (Task 17 moves the files and their findings; here only the setting changes).
        var newRoot = Path.Combine(Path.GetDirectoryName(f.Session.Layout.LibraryRoot)!, "files2");
        Directory.CreateDirectory(Path.Combine(newRoot, ".trash"));   // as a move leaves it
        await f.PointFilesRootAsync(newRoot);
        check = Check(f);
        var newBytes = "new root"u8.ToArray();
        var newUnknown = f.Session.Layout.TrashPath(ShaOf(newBytes), "txt");
        Directory.CreateDirectory(Path.GetDirectoryName(newUnknown)!);
        await File.WriteAllBytesAsync(newUnknown, newBytes, Ct);
        await check.RunStartupSlicesAsync(Ct);

        var finding = Assert.Single(check.ListFindings());
        Assert.Equal(("unknown_in_trash", newUnknown), (finding.Kind, finding.Path));
        Assert.True(File.Exists(oldUnknown));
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
                """).RunNonQuery();
        }

        var check = Check(f);

        await check.RunStartupSlicesAsync(Ct);
        var finding = Assert.Single(check.ListFindings());
        Assert.Equal(("check_failed", (long?)null, (string?)null), (finding.Kind, finding.FileId, finding.Path));
        Assert.Contains("jobs", finding.Detail);

        using (var c = f.Session.Db.OpenReader()) c.Cmd("DELETE FROM jobs WHERE state='bogus'").RunNonQuery();
        await check.RunStartupSlicesAsync(Ct);
        Assert.Empty(check.ListFindings());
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
