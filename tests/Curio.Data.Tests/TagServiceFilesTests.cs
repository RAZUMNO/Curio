using Curio.Core.Search;
using Curio.Core.Tags;
using Curio.Core.Undo;
using Curio.Data.Library;
using Curio.Data.Sql;
using Curio.Data.Tags;
using Curio.Media.Files;

namespace Curio.Data.Tests;

/// <summary>Tags, rating and archive on files, and their undo (plan M2a, Task 9).</summary>
public class TagServiceFilesTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    internal sealed class Lib : IAsyncDisposable
    {
        private readonly TempDir _tmp = new();
        public FakeClock Clock { get; } = new(1_000);
        public LibrarySession Session { get; private set; } = null!;
        public TagService Tags { get; private set; } = null!;
        public TagIndex Index { get; private set; } = null!;
        public SqliteDatabase Db => Session.Db;
        public List<TagsChanged> Events { get; } = [];

        public static async Task<Lib> NewAsync()
        {
            var lib = new Lib();
            lib.Session = await LibrarySession.CreateAsync(lib._tmp.Path, lib.Clock, new FileStore());
            await lib.OpenTagsAsync();
            return lib;
        }

        /// <summary>Opens the service again, as after rules were seeded behind its back.</summary>
        public async Task OpenTagsAsync()
        {
            Index = new TagIndex(Db);
            Tags = await TagService.OpenAsync(Db, Index, Clock);
            Tags.Changed += e => { lock (Events) Events.Add(e); };
        }

        public long[] Files(int count) => [.. SearchSeed.InsertMany(Db, count, (_, _) => { })];

        public List<string> Query(string sql)
        {
            using var c = Db.OpenReader();
            using var cmd = c.Cmd(sql);
            using var r = cmd.ExecuteReader();
            var lines = new List<string>();
            while (r.Read())
                lines.Add(string.Join(',', Enumerable.Range(0, r.FieldCount).Select(i => r.IsDBNull(i) ? "-" : r.GetValue(i).ToString())));
            return lines;
        }

        public void Execute(string sql) => Db.Writer.RunAsync((c, tx) =>
        {
            using var cmd = c.Cmd(sql, tx);
            return cmd.ExecuteNonQuery();
        }).GetAwaiter().GetResult();

        public List<string> Rows() => Query("SELECT tag_id, file_id, origin_id, added_at FROM file_tags ORDER BY 1, 2, 3");
        public List<string> Rejections() => Query("SELECT file_id, tag_id, rejected_at FROM tag_rejections ORDER BY 1, 2");
        public long Id(string name) => long.Parse(Assert.Single(Query($"SELECT id FROM tags WHERE name = '{name}'")), System.Globalization.CultureInfo.InvariantCulture);

        public async Task<int[]> Indexed(long tag) => (await Index.GetAsync([new SetKey.Tag(tag)], Ct))[new SetKey.Tag(tag)].ToArray();

        public async ValueTask DisposeAsync()
        {
            await Session.DisposeAsync();
            _tmp.Dispose();
        }
    }

    private sealed class Progress(Action<int>? then = null) : IProgress<int>
    {
        public List<int> Reports { get; } = [];

        public void Report(int value)
        {
            Reports.Add(value);
            then?.Invoke(value);
        }
    }

    private static TagRequest Req(string name, string group = "") => new(new TagRef(group, name), name);

    private static int[] Ints(params long[] ids) => [.. ids.Select(i => (int)i)];

    private static Task<EditResult> Add(Lib lib, long[] files, params string[] names) =>
        lib.Tags.AddAsync(files, [.. names.Select(n => Req(n))], null, Ct);

    private static Task<UndoResult> Undo(EditResult result) => result.Undo!.UndoAsync(null, Ct);

    [Fact]
    public async Task Open_reads_groups_and_rules()
    {
        await using var lib = await Lib.NewAsync();
        var (a, b) = (TagSeed.Tag(lib.Db, "a"), TagSeed.Tag(lib.Db, "b"));
        TagSeed.Synonym(lib.Db, a, b);
        await lib.OpenTagsAsync();

        Assert.Equal(["", "artist", "character", "series", "meta"], lib.Tags.Groups.Select(g => g.Name));
        Assert.Equal(new TagGroup(2, "artist", "artist", "red", 1, true), lib.Tags.Groups[1]);
        Assert.Equal(b, lib.Index.Graph.Resolve(a));
    }

    [Fact]
    public async Task Add_creates_tags_and_tells_index_and_listeners()
    {
        await using var lib = await Lib.NewAsync();
        var f = lib.Files(3);
        var tag = await lib.Tags.EnsureTagAsync(Req("sky"), Ct);
        Assert.Empty(await lib.Indexed(tag));   // now cached
        lib.Events.Clear();
        lib.Clock.NowMs = 5_000;

        var result = await lib.Tags.AddAsync([f[0], f[1], f[1]], [Req("sky"), new(new TagRef("artist", "wlop"), "WLOP")], null, Ct);

        var wlop = lib.Id("wlop");
        Assert.Equal((2, false), (result.Changed, result.Cancelled));
        Assert.Equal(("tags_added", 2), (result.Undo!.Kind, result.Undo.Files));
        Assert.Equal(4 * 32 + 200, result.Undo.Bytes);
        Assert.Equal(Ints(f[0], f[1]), await lib.Indexed(tag));
        Assert.Equal([$"{tag},{f[0]},1,5000", $"{tag},{f[1]},1,5000", $"{wlop},{f[0]},1,5000", $"{wlop},{f[1]},1,5000"], lib.Rows());
        Assert.Equal(["artist,wlop,WLOP,2,5000,5000"], lib.Query(
            $"SELECT g.name, t.name, t.display, t.file_count, t.last_used, t.created_at FROM tags t JOIN tag_groups g ON g.id = t.group_id WHERE t.id = {wlop}"));
        var e = Assert.Single(lib.Events);
        Assert.Equal([tag, wlop], e.Tags.Order());
        Assert.False(e.Rules || e.Groups);
        TagSeed.AssertCounts(lib.Db);
    }

    [Fact]
    public async Task Ensure_creates_a_tag_once_and_refuses_what_is_not_canonical()
    {
        await using var lib = await Lib.NewAsync();

        var first = await lib.Tags.EnsureTagAsync(Req("sky"), Ct);

        Assert.Equal(first, await lib.Tags.EnsureTagAsync(Req("sky"), Ct));
        Assert.Single(lib.Events);
        await Assert.ThrowsAsync<ArgumentException>(() => lib.Tags.EnsureTagAsync(Req("Blue Sky"), Ct));
        await Assert.ThrowsAsync<ArgumentException>(() => lib.Tags.EnsureTagAsync(Req("x", "nosuchgroup"), Ct));
        Assert.Equal(["sky"], lib.Query("SELECT name FROM tags"));
    }

    [Fact]
    public async Task Add_and_undo_leave_the_table_as_it_was()
    {
        await using var lib = await Lib.NewAsync();
        var f = lib.Files(3);
        await Add(lib, [f[0]], "old");
        var before = lib.Rows();
        lib.Clock.NowMs = 2_000;

        var result = await Add(lib, f, "old", "fresh");
        var undone = await Undo(result);

        Assert.Equal(new UndoResult(3, 0), undone);
        Assert.Equal(before, lib.Rows());
        Assert.Equal(["old"], lib.Query("SELECT name FROM tags"));
        TagSeed.AssertCounts(lib.Db);
    }

    [Fact]
    public async Task A_tag_the_file_had_survives_undo()
    {
        await using var lib = await Lib.NewAsync();
        var f = lib.Files(2);
        await Add(lib, [f[0]], "a");
        var before = lib.Rows();
        lib.Clock.NowMs = 2_000;

        var again = await Add(lib, [f[0]], "a");
        var both = await Add(lib, f, "a");

        Assert.Equal((0, null), (again.Changed, again.Undo));
        Assert.Equal((1, 1), (both.Changed, both.Undo!.Files));
        await Undo(both);
        Assert.Equal(before, lib.Rows());
    }

    [Fact]
    public async Task Remove_takes_every_synonym_and_origin()
    {
        await using var lib = await Lib.NewAsync();
        var f = lib.Files(2);
        var (fgo, grand, other) = (TagSeed.Tag(lib.Db, "fgo"), TagSeed.Tag(lib.Db, "fate_grand_order"), TagSeed.Tag(lib.Db, "other"));
        TagSeed.Synonym(lib.Db, fgo, grand);
        await lib.OpenTagsAsync();
        TagSeed.Give(lib.Db, fgo, f);
        TagSeed.Give(lib.Db, grand, f[0]);
        TagSeed.Give(lib.Db, other, f[0]);
        lib.Execute($"INSERT INTO file_tags(tag_id, file_id, origin_id, added_at) VALUES ({grand}, {f[0]}, 2, 7)");
        var before = lib.Rows();
        lib.Clock.NowMs = 3_000;

        var result = await lib.Tags.RemoveAsync(f, [grand], null, Ct);

        Assert.Equal((2, "tags_removed"), (result.Changed, result.Undo!.Kind));
        Assert.Equal([$"{other},{f[0]},1,0"], lib.Rows());
        Assert.Equal([$"{f[0]},{grand},3000"], lib.Rejections());
        TagSeed.AssertCounts(lib.Db);
        Assert.Empty(await lib.Indexed(fgo));

        Assert.Equal(new UndoResult(2, 0), await Undo(result));
        Assert.Equal(before, lib.Rows());
        Assert.Empty(lib.Rejections());
        Assert.Equal(Ints(f), await lib.Indexed(fgo));
        TagSeed.AssertCounts(lib.Db);
    }

    [Fact]
    public async Task Removing_a_site_tag_rejects_the_preferred_tag()
    {
        await using var lib = await Lib.NewAsync();
        var f = lib.Files(2);
        var (fgo, grand) = (TagSeed.Tag(lib.Db, "fgo"), TagSeed.Tag(lib.Db, "fate_grand_order"));
        TagSeed.Synonym(lib.Db, fgo, grand);
        await lib.OpenTagsAsync();
        lib.Execute($"INSERT INTO file_tags(tag_id, file_id, origin_id, added_at) VALUES ({fgo}, {f[0]}, 2, 7)");
        lib.Execute($"UPDATE files SET tag_count = 1 WHERE id = {f[0]}");
        lib.Execute($"UPDATE tags SET file_count = 1 WHERE id = {fgo}");
        TagSeed.Give(lib.Db, fgo, f[1]);   // by hand: no rejection

        await lib.Tags.RemoveAsync(f, [fgo], null, Ct);

        Assert.Equal([$"{f[0]},{grand},1000"], lib.Rejections());
    }

    [Fact]
    public async Task Adding_by_hand_clears_the_rejection()
    {
        await using var lib = await Lib.NewAsync();
        var f = lib.Files(2);
        var (fgo, grand, other) = (TagSeed.Tag(lib.Db, "fgo"), TagSeed.Tag(lib.Db, "fate_grand_order"), TagSeed.Tag(lib.Db, "other"));
        TagSeed.Synonym(lib.Db, fgo, grand);
        await lib.OpenTagsAsync();
        lib.Execute($"INSERT INTO tag_rejections(file_id, tag_id, rejected_at) VALUES ({f[0]}, {grand}, 5), ({f[0]}, {other}, 6), ({f[1]}, {grand}, 7)");

        var result = await Add(lib, [f[0]], "fgo");

        Assert.Equal([$"{f[0]},{other},6", $"{f[1]},{grand},7"], lib.Rejections());
        await Undo(result);
        Assert.Equal([$"{f[0]},{grand},5", $"{f[0]},{other},6", $"{f[1]},{grand},7"], lib.Rejections());
        Assert.Empty(lib.Rows());
    }

    [Fact]
    public async Task Undo_deletes_a_tag_it_created_only_if_unused()
    {
        await using var lib = await Lib.NewAsync();
        var f = lib.Files(2);
        var mine = await Add(lib, [f[0]], "onfile", "ruled", "rejected", "unused");
        await Add(lib, [f[1]], "onfile");
        var (onfile, ruled, rejected) = (lib.Id("onfile"), lib.Id("ruled"), lib.Id("rejected"));
        TagSeed.Parent(lib.Db, ruled, onfile);
        lib.Execute($"INSERT INTO tag_rejections(file_id, tag_id, rejected_at) VALUES ({f[1]}, {rejected}, 5)");

        await Undo(mine);

        Assert.Equal(["onfile", "rejected", "ruled"], lib.Query("SELECT name FROM tags ORDER BY name"));
        Assert.Equal([$"{onfile},{f[1]},1,1000"], lib.Rows());
        TagSeed.AssertCounts(lib.Db);
    }

    [Fact]
    public async Task Undo_leaves_what_a_later_step_added()
    {
        await using var lib = await Lib.NewAsync();
        var f = lib.Files(1);
        var first = await Add(lib, f, "a");
        var a = lib.Id("a");
        lib.Clock.NowMs = 2_000;
        await lib.Tags.RemoveAsync(f, [a], null, Ct);
        lib.Clock.NowMs = 3_000;
        await Add(lib, f, "a");

        Assert.Equal(new UndoResult(0, 0), await Undo(first));

        Assert.Equal([$"{a},{f[0]},1,3000"], lib.Rows());
    }

    [Fact]
    public async Task Undo_counts_purged_files()
    {
        await using var lib = await Lib.NewAsync();
        var f = lib.Files(3);
        var added = await Add(lib, f, "a");
        var rated = await lib.Tags.SetRatingAsync(f, FileRating.Explicit, null, Ct);
        lib.Execute($"DELETE FROM files WHERE id = {f[1]}");

        Assert.Equal(new UndoResult(2, 1), await Undo(added));
        Assert.Equal(new UndoResult(2, 1), await Undo(rated));
        TagSeed.AssertCounts(lib.Db);
    }

    [Fact]
    public async Task Undo_after_the_tag_was_deleted_and_made_again()
    {
        await using var lib = await Lib.NewAsync();
        var f = lib.Files(2);
        await Add(lib, f, "a");
        var old = lib.Id("a");
        var removed = await lib.Tags.RemoveAsync(f, [old], null, Ct);
        lib.Execute($"DELETE FROM tags WHERE id = {old}");
        var made = await lib.Tags.EnsureTagAsync(Req("a"), Ct);

        Assert.Equal(new UndoResult(2, 0), await Undo(removed));

        Assert.NotEqual(old, made);
        Assert.Equal([$"{made},{f[0]},1,1000", $"{made},{f[1]},1,1000"], lib.Rows());
        Assert.Equal(Ints(f), await lib.Indexed(made));
        TagSeed.AssertCounts(lib.Db);
    }

    [Fact]
    public async Task Undo_counts_a_tag_that_is_gone()
    {
        await using var lib = await Lib.NewAsync();
        var f = lib.Files(2);
        await Add(lib, f, "a", "b");
        var removed = await lib.Tags.RemoveAsync(f, [lib.Id("a"), lib.Id("b")], null, Ct);
        lib.Execute("DELETE FROM tags WHERE name = 'a'");

        Assert.Equal(new UndoResult(2, 1), await Undo(removed));

        Assert.Equal(2, lib.Rows().Count);
        TagSeed.AssertCounts(lib.Db);
    }

    [Fact]
    public async Task Large_edits_run_in_chunks_and_cancel_keeps_the_finished_part()
    {
        await using var lib = await Lib.NewAsync();
        var f = lib.Files(6_000);
        using var cancel = new CancellationTokenSource();
        var progress = new Progress(done =>
        {
            if (done > 2_500) cancel.Cancel();
        });

        var result = await lib.Tags.AddAsync(f, [Req("a"), Req("b")], progress, cancel.Token);

        Assert.Equal([2_500, 5_000], progress.Reports);
        Assert.Equal((5_000, true, 5_000), (result.Changed, result.Cancelled, result.Undo!.Files));
        Assert.Equal(["10000"], lib.Query("SELECT count(*) FROM file_tags"));
        Assert.Equal(Ints(f[..5_000]), await lib.Indexed(lib.Id("a")));
        TagSeed.AssertCounts(lib.Db);

        var undo = new Progress();
        Assert.Equal(new UndoResult(5_000, 0), await result.Undo.UndoAsync(undo, Ct));
        Assert.Equal([2_500, 5_000], undo.Reports);
        Assert.Empty(lib.Rows());
        Assert.Empty(lib.Query("SELECT name FROM tags"));
        TagSeed.AssertCounts(lib.Db);
    }

    [Fact]
    public async Task A_cancelled_undo_can_be_run_again()
    {
        await using var lib = await Lib.NewAsync();
        var f = lib.Files(12_000);
        var added = await Add(lib, f, "a");
        var a = lib.Id("a");
        using var cancel = new CancellationTokenSource();
        lib.Events.Clear();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => added.Undo!.UndoAsync(new Progress(_ => cancel.Cancel()), cancel.Token));

        Assert.Equal(["7000"], lib.Query("SELECT count(*) FROM file_tags"));
        Assert.Equal(Ints(f[5_000..]), await lib.Indexed(a));
        Assert.Single(lib.Events);
        TagSeed.AssertCounts(lib.Db);
        Assert.Equal(new UndoResult(7_000, 0), await Undo(added));
        Assert.Empty(lib.Query("SELECT name FROM tags"));
    }

    [Fact]
    public async Task Cancelled_before_the_start_changes_nothing()
    {
        await using var lib = await Lib.NewAsync();
        var f = lib.Files(1);

        var result = await lib.Tags.AddAsync(f, [Req("a")], null, new CancellationToken(canceled: true));

        Assert.Equal(new EditResult(0, true, null), result);
        Assert.Empty(lib.Query("SELECT name FROM tags"));
        Assert.Empty(lib.Events);
    }

    [Fact]
    public async Task A_failing_chunk_still_tells_the_index()
    {
        await using var lib = await Lib.NewAsync();
        var f = lib.Files(6_000);
        var a = await lib.Tags.EnsureTagAsync(Req("a"), Ct);
        Assert.Empty(await lib.Indexed(a));   // cached
        lib.Events.Clear();
        lib.Execute($"CREATE TRIGGER boom BEFORE INSERT ON file_tags WHEN new.file_id = {f[5_500]} BEGIN SELECT RAISE(ABORT, 'boom'); END");

        var result = await Add(lib, f, "a");

        Assert.NotNull(result.Error);
        Assert.Equal(Ints(f[..5_000]), await lib.Indexed(a));
        Assert.Equal([a], Assert.Single(lib.Events).Tags);
        TagSeed.AssertCounts(lib.Db);
    }

    [Fact]
    public async Task A_listener_that_throws_does_not_lose_the_step()
    {
        await using var lib = await Lib.NewAsync();
        var f = lib.Files(1);
        lib.Tags.Changed += _ => throw new InvalidOperationException("listener");

        var result = await Add(lib, f, "a");

        Assert.NotNull(result.Undo);
    }

    [Fact]
    public async Task A_listener_that_throws_does_not_silence_the_others()
    {
        await using var lib = await Lib.NewAsync();
        var f = lib.Files(1);
        lib.Tags.Changed += _ => throw new InvalidOperationException("listener");
        var heard = 0;
        lib.Tags.Changed += _ => heard++;

        await Add(lib, f, "a");

        Assert.Equal(1, heard);
    }

    [Fact]
    public async Task A_later_failure_keeps_a_step_for_the_committed_part()
    {
        await using var lib = await Lib.NewAsync();
        var f = lib.Files(6_000);
        lib.Execute($"CREATE TRIGGER boom BEFORE INSERT ON file_tags WHEN new.file_id = {f[5_500]} BEGIN SELECT RAISE(ABORT, 'boom'); END");

        var result = await Add(lib, f, "a");

        Assert.IsType<Microsoft.Data.Sqlite.SqliteException>(result.Error);
        Assert.Equal((5_000, false, 5_000), (result.Changed, result.Cancelled, result.Undo!.Files));
        Assert.Equal(5_000 * 32 + 200, result.Undo.Bytes);   // 5,000 rows and the created tag
        Assert.Equal([lib.Id("a")], Assert.Single(lib.Events).Tags);
        Assert.Equal(new UndoResult(5_000, 0), await Undo(result));
        Assert.Empty(lib.Rows());
        Assert.Empty(lib.Query("SELECT name FROM tags"));
        TagSeed.AssertCounts(lib.Db);
    }

    [Fact]
    public async Task A_failure_before_anything_is_committed_throws_and_tells_no_listener()
    {
        await using var lib = await Lib.NewAsync();
        var f = lib.Files(10);
        lib.Execute($"CREATE TRIGGER boom BEFORE INSERT ON file_tags WHEN new.file_id = {f[5]} BEGIN SELECT RAISE(ABORT, 'boom'); END");

        await Assert.ThrowsAsync<Microsoft.Data.Sqlite.SqliteException>(() => Add(lib, f, "fresh"));

        Assert.Empty(lib.Events);
        Assert.Empty(lib.Query("SELECT name FROM tags"));
    }

    [Fact]
    public async Task A_progress_that_throws_does_not_lose_the_step()
    {
        await using var lib = await Lib.NewAsync();
        var f = lib.Files(6_000);

        var result = await lib.Tags.AddAsync(f, [Req("a")], new Progress(_ => throw new InvalidOperationException("progress")), Ct);

        Assert.Equal("progress", result.Error?.Message);
        Assert.Equal((5_000, 5_000), (result.Changed, result.Undo!.Files));
        await Undo(result);
        Assert.Empty(lib.Rows());
    }

    [Fact]
    public async Task Undo_puts_last_used_back_unless_it_was_used_since()
    {
        await using var lib = await Lib.NewAsync();
        var f = lib.Files(3);
        await Add(lib, [f[0]], "a", "b");
        lib.Clock.NowMs = 2_000;
        var second = await Add(lib, [f[1]], "a", "b");
        lib.Clock.NowMs = 3_000;
        await Add(lib, [f[2]], "b");

        await Undo(second);

        Assert.Equal(["a,1000", "b,3000"], lib.Query("SELECT name, last_used FROM tags ORDER BY name"));
    }

    [Fact]
    public async Task Rating_and_archive_round_trip()
    {
        await using var lib = await Lib.NewAsync();
        var f = lib.Files(3);
        lib.Execute($"UPDATE files SET rating = 1 WHERE id = {f[0]}; UPDATE files SET rating = 2, status = 'archived' WHERE id = {f[1]}");
        List<string> State() => lib.Query("SELECT id, rating, status FROM files ORDER BY id");
        var before = State();
        var rated = new SetKey.Query(SetSource.Ratings, "SELECT id FROM files WHERE rating = CAST($v AS INTEGER) ORDER BY id", "2");
        var archived = new SetKey.Query(SetSource.Status, "SELECT id FROM files WHERE status = $v ORDER BY id", "archived");
        async Task<int[]> Set(SetKey key) => (await lib.Index.GetAsync([key], Ct))[key].ToArray();
        await Set(rated);
        await Set(archived);

        var rating = await lib.Tags.SetRatingAsync(f, FileRating.Questionable, null, Ct);
        var archive = await lib.Tags.SetArchivedAsync(f, true, null, Ct);

        Assert.Equal((2, "rating", 2), (rating.Changed, rating.Undo!.Kind, rating.Undo.Files));
        Assert.Equal((2, "archived"), (archive.Changed, archive.Undo!.Kind));
        Assert.Equal([$"{f[0]},2,archived", $"{f[1]},2,archived", $"{f[2]},2,archived"], State());
        Assert.Equal(Ints(f), await Set(rated));
        Assert.Equal(Ints(f), await Set(archived));
        Assert.Equal(2, lib.Events.Count);

        Assert.Equal(new UndoResult(2, 0), await Undo(archive));
        Assert.Equal(new UndoResult(2, 0), await Undo(rating));
        Assert.Equal(before, State());
        Assert.Equal(Ints(f[1]), await Set(rated));
        Assert.Equal(Ints(f[1]), await Set(archived));

        var cleared = await lib.Tags.SetRatingAsync(f, null, null, Ct);
        Assert.Equal(2, cleared.Changed);
        Assert.Equal([$"{f[0]},-,inbox", $"{f[1]},-,archived", $"{f[2]},-,inbox"], State());
        var back = await lib.Tags.SetArchivedAsync(f, false, null, Ct);
        Assert.Equal((1, "unarchived"), (back.Changed, back.Undo!.Kind));
        var nothing = await lib.Tags.SetArchivedAsync(f, false, null, Ct);
        Assert.Equal((0, null), (nothing.Changed, nothing.Undo));
    }

    [Fact]
    public async Task Undo_keeps_a_rating_and_state_changed_since()
    {
        await using var lib = await Lib.NewAsync();
        var f = lib.Files(2);
        var rating = await lib.Tags.SetRatingAsync(f, FileRating.General, null, Ct);
        var archive = await lib.Tags.SetArchivedAsync(f, true, null, Ct);
        lib.Execute($"UPDATE files SET rating = 3, status = 'trashed' WHERE id = {f[0]}");

        Assert.Equal(new UndoResult(1, 0), await Undo(rating));
        Assert.Equal(new UndoResult(1, 0), await Undo(archive));

        Assert.Equal([$"{f[0]},3,trashed", $"{f[1]},-,inbox"], lib.Query("SELECT id, rating, status FROM files ORDER BY id"));
    }

    [Fact]
    public async Task Archive_skips_trashed_files()
    {
        await using var lib = await Lib.NewAsync();
        var f = lib.Files(2);
        lib.Execute($"UPDATE files SET status = 'trashed' WHERE id = {f[0]}");

        var archive = await lib.Tags.SetArchivedAsync(f, true, null, Ct);
        var back = await lib.Tags.SetArchivedAsync([f[0]], false, null, Ct);

        Assert.Equal((1, 0), (archive.Changed, back.Changed));
        Assert.Equal(["trashed", "archived"], lib.Query("SELECT status FROM files ORDER BY id"));
    }

    [Fact]
    public async Task Edits_at_once_do_not_interleave()
    {
        await using var lib = await Lib.NewAsync();
        var f = lib.Files(6_000);
        var order = new List<string>();
        using var secondReported = new ManualResetEventSlim();
        Task<EditResult>? second = null;
        var first = new Progress(done =>
        {
            lock (order) order.Add("first");
            if (done != 5_000) return;
            second = lib.Tags.AddAsync(f, [Req("b")], new Progress(_ =>
            {
                lock (order) order.Add("second");
                secondReported.Set();
            }), Ct);
            // Without the gate the second edit's chunk goes to the writer now, ahead of the first's next one.
            secondReported.Wait(TimeSpan.FromMilliseconds(500), Ct);
        });

        await lib.Tags.AddAsync(f, [Req("a")], first, Ct);
        await second!;

        Assert.Equal(["first", "first", "second", "second"], order);
        TagSeed.AssertCounts(lib.Db);
    }
}
