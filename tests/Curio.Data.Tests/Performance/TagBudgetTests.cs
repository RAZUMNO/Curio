using System.Diagnostics;
using Curio.Core.Hashing;
using Curio.Core.Search;
using Curio.Core.Tags;
using Curio.Core.Time;
using Curio.Core.Undo;
using Curio.Data.Import;
using Curio.Data.Library;
using Curio.Data.Maintenance;
using Curio.Data.Search;
using Curio.Data.Sql;
using Curio.Data.Tags;
using Curio.Media.Files;

namespace Curio.Data.Tests.Performance;

/// <summary>
/// M2a tag budgets on 500,000 files with 100,000 tags and 15 million tag rows (spec M2 §11,
/// docs/benchmarks/m2-tags.md). Budgets are on the median of 9 with the sets loaded and the database pages warm.
/// Everything a benchmark changes it undoes, so the library is the same for the next one.
/// </summary>
[Collection(TagBenchmarkCollection.Name)]
[Trait("Category", "Performance")]
public class TagBudgetTests(TagBenchmarkLibrary library, ITestOutputHelper output)
{
    private const int Runs = 9;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string Db => Path.Combine(library.Root, "library.db");

    [Fact]
    public async Task The_library_is_built_in_under_three_minutes()
    {
        await using var session = await Open();
        using var c = session.Db.OpenReader();
        long Count(string sql)
        {
            using var cmd = c.Cmd(sql);
            return (long)cmd.ExecuteScalar()!;
        }

        Header();
        var rows = Count("SELECT count(*) FROM file_tags");
        output.WriteLine($"generated in {library.GeneratedSeconds:F1} s; {rows:N0} tag rows, {Count("SELECT count(*) FROM tags"):N0} tags, " +
                         $"{Count("SELECT count(*) FROM files WHERE rating IS NOT NULL"):N0} rated, " +
                         $"most used generated tag on {Count("SELECT max(file_count) FROM tags WHERE id > 240"):N0} files; " +
                         $"library.db {new FileInfo(Db).Length / 1e6:F0} MB");
        Assert.Equal(TagBenchmarkLibrary.Files * (long)SyntheticTags.PerFile, rows);
        Assert.Equal(SyntheticTags.Tags, Count("SELECT count(*) FROM tags"));
        Assert.Equal(200, Count("SELECT count(*) FROM tag_parents p JOIN tags t ON t.id = p.parent_id WHERE t.name = 'parent200'"));
        Assert.Equal(0, Count("SELECT count(*) FROM files WHERE tag_count <> 30"));
        Assert.True(library.GeneratedSeconds < 180, $"generated in {library.GeneratedSeconds:F0} s");
    }

    [Fact]
    public async Task First_page_of_tag_searches()
    {
        Header();
        await using var session = await Open();
        var engine = await Engine(session);
        var misses = new List<string>();
        (string Query, double? Budget)[] queries =
        [
            ("common1 width:>10000", 40), ("common1 width:>99999", 40), ("mid width:99999", null),
            ("common1 common2 common3", 30), ("common1 medium rare", 30), ("parent200 common1 common2", 30), ("parent200 parent20 common1", 30),
        ];
        foreach (var (query, budget) in queries)
        {
            // The newest-first All view has the budget; the other sorts are measured against it too.
            foreach (var key in Enum.GetValues<SortKey>().Where(k => k != SortKey.FolderOrder))
            foreach (var descending in new[] { true, false })
            {
                var (median, worst, rows) = await FirstPage(engine, query, new SortOrder(key, descending));
                var line = $"{query,-28} {key,-10} {(descending ? "desc" : "asc "),-4} median {Measure.Format(median),7} ms  worst {Measure.Format(worst),7} ms  rows {rows}" +
                           (budget is { } b ? $"  budget {b}" : "");
                output.WriteLine(line);
                if (median >= budget) misses.Add(line);
            }
        }

        Assert.True(misses.Count == 0, "Over budget:\n" + string.Join('\n', misses));
    }

    [Fact]
    public async Task First_page_with_every_match_at_the_far_end()
    {
        Header();
        await using var session = await Open();
        var engine = await Engine(session);
        var misses = new List<string>();
        foreach (var size in SyntheticTags.Sizes.Where(s => s != 5_000 && s != 20_000))
        {
            var budget = size > 50_000 ? 100 : 30;
            var (median, worst, rows) = await FirstPage(engine, $"far{size}", SortOrder.Default);
            var line = $"far{size,-7} median {Measure.Format(median),7} ms  worst {Measure.Format(worst),7} ms  rows {rows}  budget {budget}";
            output.WriteLine(line);
            if (median >= budget) misses.Add(line);
        }

        Assert.True(misses.Count == 0, "Over budget:\n" + string.Join('\n', misses));
    }

    // What the three constants of SearchEngine are set from. No budget.
    [Fact]
    public async Task List_and_walk_times()
    {
        Header();
        await using var session = await Open();
        var engine = await Engine(session);
        var (listUpTo, giveUpUpTo, giveUpAfter) = (engine.ListUpTo, engine.GiveUpUpTo, engine.GiveUpAfter);
        output.WriteLine($"constants: ListUpTo {listUpTo:N0}, GiveUpUpTo {giveUpUpTo:N0}, GiveUpAfter {giveUpAfter:N0}");
        output.WriteLine($"{"matches",8} {"list spread",12} {"walk spread",12} {"list far",12} {"walk far",12} {"as set spread",14} {"as set far",12}  (median ms)");
        foreach (var size in SyntheticTags.Sizes)
        {
            var cells = new List<double>();
            foreach (var query in new[] { $"spread{size}", $"far{size}" })
            foreach (var list in new[] { true, false })
            {
                (engine.ListUpTo, engine.GiveUpUpTo, engine.GiveUpAfter) = list ? (int.MaxValue, 0, long.MaxValue) : (0, 0, long.MaxValue);
                cells.Add((await FirstPage(engine, query, SortOrder.Default)).Median);
            }

            (engine.ListUpTo, engine.GiveUpUpTo, engine.GiveUpAfter) = (listUpTo, giveUpUpTo, giveUpAfter);
            cells.Add((await FirstPage(engine, $"spread{size}", SortOrder.Default)).Median);
            cells.Add((await FirstPage(engine, $"far{size}", SortOrder.Default)).Median);
            output.WriteLine($"{size,8:N0} " + string.Join(' ', cells.Select((m, i) => Measure.Format(m).PadLeft(i == 4 ? 14 : 12))));
        }
    }

    [Fact]
    public async Task Suggestions_per_keystroke()
    {
        Header();
        await using var session = await Open();
        var tags = await TagService.OpenAsync(session.Db, new TagIndex(session.Db), SystemClock.Instance);
        var suggest = new TagSuggest(session.Db, tags);
        var misses = new List<string>();
        foreach (var typed in new[] { "b", "bl", "blu", "blue", "少女" })
        {
            var list = new double[Runs];
            var all = new double[Runs];
            var found = 0;
            var closest = false;
            long starting;
            using (var c = session.Db.OpenReader())
            {
                using var cmd = c.Cmd("SELECT count(*) FROM tags WHERE name >= $p AND name < $p || char(1114111)").P("$p", typed);
                starting = (long)cmd.ExecuteScalar()!;
            }

            await Once();   // warm
            for (var i = 0; i < Runs; i++) (list[i], all[i]) = await Once();

            // As TagBoxViewModel does for one keystroke: the list, and for a name no tag has, the close one.
            async Task<(double List, double All)> Once()
            {
                var sw = Stopwatch.StartNew();
                found = (await suggest.SuggestAsync(typed, 10, Ct)).Count;
                var listed = sw.Elapsed.TotalMilliseconds;
                closest = await suggest.FindAsync(null, typed, Ct) is null;
                if (closest) await suggest.ClosestAsync(typed, Ct);
                return (listed, sw.Elapsed.TotalMilliseconds);
            }

            var (listMedian, listWorst) = Measure.Summary(list);
            var (median, worst) = Measure.Summary(all);
            var line = $"{typed,-5} list median {Measure.Format(listMedian),6} ms (worst {Measure.Format(listWorst),6}), whole keystroke median " +
                       $"{Measure.Format(median),6} ms (worst {Measure.Format(worst),6}){(closest ? ", looks for a close name" : "")}, {found} suggestions, {starting:N0} names start so";
            output.WriteLine(line);
            if (median >= 10) misses.Add(line);
        }

        Assert.True(misses.Count == 0, "Over the 10 ms budget:\n" + string.Join('\n', misses));
    }

    [Fact]
    public async Task One_tag_added_to_ten_thousand_files_and_undone()
    {
        Header();
        await using var session = await Open();
        var service = await TagService.OpenAsync(session.Db, new TagIndex(session.Db), SystemClock.Instance);
        long[] files = [.. Enumerable.Range(0, 10_000).Select(i => 1L + i * 50L)];
        var add = new double[Runs];
        var undo = new double[Runs];
        for (var i = 0; i < Runs; i++)
        {
            var sw = Stopwatch.StartNew();
            var result = await service.AddAsync(files, [new TagRequest(new TagRef("", "rare"), "rare")], null, Ct);
            add[i] = sw.Elapsed.TotalMilliseconds;
            Assert.InRange(result.Changed, 10_000 - 300, 10_000);
            sw.Restart();
            await result.Undo!.UndoAsync(null, Ct);
            undo[i] = sw.Elapsed.TotalMilliseconds;
        }

        Report("add to 10,000 files", add);
        Report("undo", undo);
        Assert.True(Measure.Summary(add).Median < 1_000, "adding takes 1 s or more");
        Assert.True(Measure.Summary(undo).Median < 1_000, "undoing takes 1 s or more");
    }

    // Reported, no budget.
    [Fact]
    public async Task First_use_of_a_tag_with_a_cold_disk()
    {
        Header();
        foreach (var name in new[] { "spread50000", "everywhere" })
        {
            var times = new double[3];
            var files = 0;
            for (var i = 0; i < times.Length; i++)
            {
                await using var session = await Open();
                var id = TagId(session, name);
                Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
                Measure.DropFromCache(Db, Db + "-wal");
                var index = new TagIndex(session.Db);
                var sw = Stopwatch.StartNew();
                var sets = await index.GetAsync([new SetKey.Tag(id)], Ct);
                times[i] = sw.Elapsed.TotalMilliseconds;
                files = sets[new SetKey.Tag(id)].Count;
            }

            Report($"cold load, {files:N0} files", times);
        }
    }

    // Reported, no budget.
    [Fact]
    public async Task First_search_after_a_tag_was_added_to_a_common_tag()
    {
        Header();
        await using var session = await Open();
        var index = new TagIndex(session.Db);
        var service = await TagService.OpenAsync(session.Db, index, SystemClock.Instance);
        var engine = new SearchEngine(session.Db, index);
        long file;
        using (var c = session.Db.OpenReader())
        {
            using var cmd = c.Cmd("""
                SELECT id FROM files WHERE status <> 'trashed'
                   AND NOT EXISTS (SELECT 1 FROM file_tags WHERE file_id = files.id AND tag_id = $tag) ORDER BY id DESC LIMIT 1
                """).P("$tag", TagId(session, "common1"));
            file = (long)cmd.ExecuteScalar()!;
        }

        var request = Request("common1", SortOrder.Default);
        await Page(engine, request);
        var times = new double[Runs];
        for (var i = 0; i < Runs; i++)
        {
            var result = await service.AddAsync([file], [new TagRequest(new TagRef("", "common1"), "common1")], null, Ct);
            times[i] = (await Page(engine, request)).Ms;
            await result.Undo!.UndoAsync(null, Ct);
            await Page(engine, request);
        }

        Report("first search after the add (common1, 200,000)", times);
    }

    // Reported, no budget.
    [Fact]
    public async Task Merge_and_delete_of_a_tag_on_200_000_files()
    {
        Header();
        await using var session = await Open();
        var service = await TagService.OpenAsync(session.Db, new TagIndex(session.Db), SystemClock.Instance);
        var (from, into) = (TagId(session, "common1"), TagId(session, "common2"));
        const int Times = 3;
        var merge = new double[Times];
        var mergeUndo = new double[Times];
        var delete = new double[Times];
        var deleteUndo = new double[Times];
        for (var i = 0; i < Times; i++)
        {
            (merge[i], mergeUndo[i]) = await Once(() => service.MergeAsync(from, into, keepSynonym: false, Ct));
            (delete[i], deleteUndo[i]) = await Once(() => service.DeleteAsync([from], Ct));
        }

        Report("merge 200,000 into 150,000", merge);
        Report("undo the merge", mergeUndo);
        Report("delete a tag of 200,000", delete);
        Report("undo the delete", deleteUndo);
        TagSeed.AssertCounts(session.Db);

        async Task<(double Change, double Undo)> Once(Func<Task<TagChange>> change)
        {
            var sw = Stopwatch.StartNew();
            var done = await change();
            var changed = sw.Elapsed.TotalMilliseconds;
            Assert.Null(done.Refusal);
            sw.Restart();
            var undone = await done.Undo!.UndoAsync(null, Ct);
            Assert.False(undone.Blocked || undone.NameTaken);
            return (changed, sw.Elapsed.TotalMilliseconds);
        }
    }

    // Reported, no budget.
    [Fact]
    public async Task Ids_of_the_Tags_page()
    {
        Header();
        await using var session = await Open();
        foreach (var (sort, descending) in new[] { (TagSort.Name, false), (TagSort.LastUsed, true) })
        {
            var times = new double[Runs];
            var count = 0;
            await TagPageQueries.IdsAsync(session.Db, "", null, sort, descending, Ct);   // warm
            for (var i = 0; i < Runs; i++)
            {
                var sw = Stopwatch.StartNew();
                count = (await TagPageQueries.IdsAsync(session.Db, "", null, sort, descending, Ct)).Length;
                times[i] = sw.Elapsed.TotalMilliseconds;
            }

            Report($"ids of {count:N0} tags by {sort}", times);
        }
    }

    // Reported against the library without tags (TrashBaselineTests).
    [Fact]
    public async Task A_thousand_files_to_the_Trash()
    {
        Header();
        await using var session = await Open();
        await TrashTiming.RunAsync(session, output);
        TagSeed.AssertCounts(session.Db);
    }

    private Task<LibrarySession> Open() => LibrarySession.OpenAsync(library.Root, SystemClock.Instance, new FileStore());

    private void Header() => output.WriteLine(
        $"commit {Measure.Commit()}, {Environment.ProcessorCount} cores, {TagBenchmarkLibrary.Files:N0} files generated in {library.GeneratedSeconds:F1} s");

    private void Report(string what, double[] ms)
    {
        var (median, worst) = Measure.Summary(ms);
        output.WriteLine($"{what}: median {Measure.Format(median)} ms, worst {Measure.Format(worst)} ms of {ms.Length}");
    }

    private static long TagId(LibrarySession session, string name)
    {
        using var c = session.Db.OpenReader();
        using var cmd = c.Cmd("SELECT id FROM tags WHERE name = $n").P("$n", name);
        return (long)cmd.ExecuteScalar()!;
    }

    private static async Task<SearchEngine> Engine(LibrarySession session)
    {
        var index = new TagIndex(session.Db);
        await TagService.OpenAsync(session.Db, index, SystemClock.Instance);   // gives the index its rules
        return new SearchEngine(session.Db, index);
    }

    private static SearchRequest Request(string query, SortOrder sort) =>
        new(SearchParser.Parse(query, DateTimeOffset.Now, TimeZoneInfo.Local).Query, LibraryView.All, sort);

    private static async Task<(double Ms, int Rows)> Page(SearchEngine engine, SearchRequest request)
    {
        var sw = Stopwatch.StartNew();
        var rows = 0;
        await foreach (var chunk in engine.StreamIdsAsync(request, Ct))
        {
            rows = chunk.Length;
            break;
        }

        return (sw.Elapsed.TotalMilliseconds, rows);
    }

    // One run first, which loads the sets and the pages; then the median of 9.
    private static async Task<(double Median, double Worst, int Rows)> FirstPage(SearchEngine engine, string query, SortOrder sort)
    {
        var request = Request(query, sort);
        var (_, rows) = await Page(engine, request);
        var times = new double[Runs];
        for (var i = 0; i < Runs; i++) times[i] = (await Page(engine, request)).Ms;
        var (median, worst) = Measure.Summary(times);
        return (median, worst, rows);
    }
}

/// <summary>1,000 files to the Trash in the M1 library without tags: what the tagged library is compared with.</summary>
[Collection(SearchBenchmarkCollection.Name)]
[Trait("Category", "Performance")]
public class TrashBaselineTests(SearchBenchmarkLibrary library, ITestOutputHelper output)
{
    [Fact]
    public async Task A_thousand_files_to_the_Trash_without_tags()
    {
        await using var session = await LibrarySession.OpenAsync(library.Root, SystemClock.Instance, new FileStore());
        await TrashTiming.RunAsync(session, output);
    }
}

/// <summary>Trashes 1,000 files one by one, as the grid does, and restores them; three times.</summary>
internal static class TrashTiming
{
    public static async Task RunAsync(LibrarySession session, ITestOutputHelper output)
    {
        var ids = new List<long>();
        using (var c = session.Db.OpenReader())
        {
            using var cmd = c.Cmd("SELECT id, sha256, ext FROM files WHERE status <> 'trashed' AND id % 450 = 7 ORDER BY id LIMIT 1000");
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                ids.Add(r.GetInt64(0));
                var path = session.Layout.StoredPath(Hash256.FromBytes((byte[])r.GetValue(1)), r.GetString(2));
                if (File.Exists(path)) continue;
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllBytes(path, []);
            }
        }

        Assert.Equal(1_000, ids.Count);
        await using var near = new NearMatchIndex(session.Db, SystemClock.Instance);
        var trash = new TrashService(session, near);
        var to = new double[3];
        var back = new double[3];
        for (var run = 0; run < 3; run++)
        {
            var sw = Stopwatch.StartNew();
            foreach (var id in ids) await trash.TrashAsync(id);
            to[run] = sw.Elapsed.TotalMilliseconds;
            sw.Restart();
            foreach (var id in ids) await trash.RestoreAsync(id);
            back[run] = sw.Elapsed.TotalMilliseconds;
        }

        var (median, worst) = Measure.Summary(to);
        output.WriteLine($"commit {Measure.Commit()}: 1,000 files to the Trash: median {median:F0} ms, worst {worst:F0} ms of 3; restored: median {Measure.Summary(back).Median:F0} ms");
    }
}
