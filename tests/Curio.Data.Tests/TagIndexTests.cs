using Curio.Core.Search;
using Curio.Data.Library;
using Curio.Data.Sql;
using Curio.Data.Tags;
using Curio.Media.Files;

namespace Curio.Data.Tests;

/// <summary>The cache of file sets (plan M2a, Task 8). A set still holding its old content shows it came from the cache.</summary>
public class TagIndexTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Task<LibrarySession> NewLibrary(TempDir tmp) => LibrarySession.CreateAsync(tmp.Path, new FakeClock(1_000), new FileStore());

    private static long[] Files(SqliteDatabase db, int count) => [.. SearchSeed.InsertMany(db, count, (_, _) => { })];

    private static int[] Ints(params long[] ids) => [.. ids.Select(i => (int)i)];

    private static async Task<int[]> Ids(TagIndex index, SetKey key) => (await index.GetAsync([key], Ct))[key].ToArray();

    private static SetKey.Query Rated(long rating) =>
        new(SetSource.Ratings, "SELECT id FROM files WHERE rating = CAST($v AS INTEGER) ORDER BY id", rating.ToString(System.Globalization.CultureInfo.InvariantCulture));

    private static Task<int> Execute(SqliteDatabase db, string sql, long a, long b = 0) => db.Writer.RunAsync((c, tx) =>
    {
        using var cmd = c.Cmd(sql, tx).P("$a", a).P("$b", b);
        return cmd.ExecuteNonQuery();
    }, Ct);

    private static Task<int> Move(SqliteDatabase db, long file, long from, long to) => db.Writer.RunAsync((c, tx) =>
    {
        using var cmd = c.Cmd("UPDATE file_tags SET tag_id = $to WHERE tag_id = $from AND file_id = $file", tx)
            .P("$to", to).P("$from", from).P("$file", file);
        return cmd.ExecuteNonQuery();
    }, Ct);

    [Fact]
    public async Task Sets_equal_the_table()
    {
        using var tmp = new TempDir();
        await using var s = await NewLibrary(tmp);
        var f = Files(s.Db, 200);
        var (a, b, none) = (TagSeed.Tag(s.Db, "a"), TagSeed.Tag(s.Db, "b"), TagSeed.Tag(s.Db, "none"));
        TagSeed.Give(s.Db, a, f[..150]);
        TagSeed.Give(s.Db, b, f[3], f[70], f[199]);
        await Execute(s.Db, "INSERT INTO file_tags(tag_id, file_id, origin_id, added_at) VALUES ($a, $b, 2, 0)", b, f[70]);   // a second origin
        await Execute(s.Db, "UPDATE files SET rating = 2 WHERE id IN ($a, $b)", f[9], f[4]);
        var index = new TagIndex(s.Db);

        var sets = await index.GetAsync([new SetKey.Tag(a), new SetKey.Tag(b), new SetKey.Tag(none), Rated(2), new SetKey.Tag(a)], Ct);

        Assert.Equal(4, sets.Count);
        Assert.Equal(Ints(f[..150]), sets[new SetKey.Tag(a)].ToArray());
        Assert.Equal(Ints(f[3], f[70], f[199]), sets[new SetKey.Tag(b)].ToArray());
        Assert.Empty(sets[new SetKey.Tag(none)].ToArray());
        Assert.Equal(Ints(f[4], f[9]), sets[Rated(2)].ToArray());
        Assert.Equal(sets.Values.Sum(x => x.Bytes), index.Bytes);
    }

    [Fact]
    public async Task A_change_during_a_load_is_seen()
    {
        using var tmp = new TempDir();
        await using var s = await NewLibrary(tmp);
        var f = Files(s.Db, 2);
        var tag = TagSeed.Tag(s.Db, "a");
        TagSeed.Give(s.Db, tag, f[0]);
        var index = new TagIndex(s.Db);
        using var loaded = new SemaphoreSlim(0);
        using var release = new ManualResetEventSlim();
        index.Loaded = () =>
        {
            loaded.Release();
            Assert.True(release.Wait(TimeSpan.FromSeconds(30)));
        };

        var reading = Ids(index, new SetKey.Tag(tag));
        Assert.True(await loaded.WaitAsync(TimeSpan.FromSeconds(30), Ct));
        TagSeed.Give(s.Db, tag, f[1]);   // committed after the load's snapshot
        index.Changed([tag]);
        release.Set();

        Assert.Equal(Ints(f), await reading);
        Assert.Equal(Ints(f), await Ids(index, new SetKey.Tag(tag)));
    }

    [Fact]
    public async Task All_sets_come_from_one_moment()
    {
        using var tmp = new TempDir();
        await using var s = await NewLibrary(tmp);
        var f = Files(s.Db, 1)[0];
        var (a, b) = (TagSeed.Tag(s.Db, "a"), TagSeed.Tag(s.Db, "b"));
        TagSeed.Give(s.Db, a, f);
        var index = new TagIndex(s.Db);
        SetKey[] keys = [new SetKey.Tag(a), new SetKey.Tag(b)];
        using var done = new CancellationTokenSource();
        var reads = 0;

        async Task Read()
        {
            while (!done.IsCancellationRequested)
            {
                var sets = await index.GetAsync(keys, Ct);
                Assert.Equal(1, sets[keys[0]].Count + sets[keys[1]].Count);
                Interlocked.Increment(ref reads);
            }
        }

        Task[] readers = [Task.Run(Read, Ct), Task.Run(Read, Ct)];
        try
        {
            for (var i = 0; i < 500; i++)
            {
                var (from, to) = i % 2 == 0 ? (a, b) : (b, a);
                await Move(s.Db, f, from, to);
                index.Changed([from, to]);
                var now = await index.GetAsync(keys, Ct);   // told: never the set from before
                Assert.Equal(to == a ? 1 : 0, now[keys[0]].Count);
                Assert.Equal(to == b ? 1 : 0, now[keys[1]].Count);
            }
        }
        finally
        {
            done.Cancel();
        }

        await Task.WhenAll(readers).WaitAsync(TimeSpan.FromSeconds(60), Ct);
        Assert.True(reads > 0);
    }

    [Fact]
    public async Task Readers_finish_under_constant_change()
    {
        using var tmp = new TempDir();
        await using var s = await NewLibrary(tmp);
        var f = Files(s.Db, 1);
        var tag = TagSeed.Tag(s.Db, "a");
        TagSeed.Give(s.Db, tag, f);
        var index = new TagIndex(s.Db);
        var loads = 0;
        index.Loaded = () =>
        {
            loads++;
            index.Changed([tag]);   // every load off the writer is out of date when it ends
        };

        Assert.Equal(Ints(f), await Ids(index, new SetKey.Tag(tag)).WaitAsync(TimeSpan.FromSeconds(30), Ct));

        Assert.Equal(3, loads);   // the fourth try read on the writer
    }

    [Fact]
    public async Task Least_recently_used_goes_first()
    {
        using var tmp = new TempDir();
        await using var s = await NewLibrary(tmp);
        var f = Files(s.Db, 2);
        var tags = new[] { TagSeed.Tag(s.Db, "a"), TagSeed.Tag(s.Db, "b"), TagSeed.Tag(s.Db, "c") };
        foreach (var tag in tags) TagSeed.Give(s.Db, tag, f[0]);
        var (a, b, c) = (new SetKey.Tag(tags[0]), new SetKey.Tag(tags[1]), new SetKey.Tag(tags[2]));
        var index = new TagIndex(s.Db, 150);   // room for two sets of 68 bytes

        await Ids(index, a);
        await Ids(index, b);
        await Ids(index, a);   // b is now the least recently used
        await Ids(index, c);
        Assert.Equal(136, index.Bytes);
        foreach (var tag in tags) TagSeed.Give(s.Db, tag, f[1]);   // not told: a cached set stays as it was

        Assert.Equal(Ints(f[0]), await Ids(index, a));
        Assert.Equal(Ints(f[0]), await Ids(index, c));
        Assert.Equal(Ints(f), await Ids(index, b));
        Assert.True(index.Bytes <= 150);
    }

    [Fact]
    public async Task A_set_above_the_cap_is_not_kept()
    {
        using var tmp = new TempDir();
        await using var s = await NewLibrary(tmp);
        var f = Files(s.Db, 40);
        var (small, big) = (TagSeed.Tag(s.Db, "small"), TagSeed.Tag(s.Db, "big"));
        TagSeed.Give(s.Db, small, f[0]);
        TagSeed.Give(s.Db, big, f[..39]);
        var index = new TagIndex(s.Db, 68);
        await Ids(index, new SetKey.Tag(small));

        Assert.Equal(Ints(f[..39]), await Ids(index, new SetKey.Tag(big)));

        Assert.Equal(68, index.Bytes);   // the small one stayed
        TagSeed.Give(s.Db, big, f[39]);
        Assert.Equal(Ints(f), await Ids(index, new SetKey.Tag(big)));
    }

    [Fact]
    public async Task Query_sets_drop_with_their_source()
    {
        using var tmp = new TempDir();
        await using var s = await NewLibrary(tmp);
        var f = Files(s.Db, 2);
        await Execute(s.Db, "UPDATE files SET rating = 1 WHERE id = $a", f[0]);
        var index = new TagIndex(s.Db);
        Assert.Equal(Ints(f[0]), await Ids(index, Rated(1)));
        await Execute(s.Db, "UPDATE files SET rating = 1 WHERE id = $a", f[1]);

        index.Changed([], SetSource.Tags, SetSource.Counts, SetSource.Status);
        Assert.Equal(Ints(f[0]), await Ids(index, Rated(1)));   // another source: kept

        index.Changed([], SetSource.Ratings);
        Assert.Equal(0, index.Bytes);
        Assert.Equal(Ints(f), await Ids(index, Rated(1)));
    }

    [Fact]
    public async Task Cancel_leaves_the_index_usable()
    {
        using var tmp = new TempDir();
        await using var s = await NewLibrary(tmp);
        var f = Files(s.Db, 1);
        var tag = TagSeed.Tag(s.Db, "a");
        TagSeed.Give(s.Db, tag, f);
        var index = new TagIndex(s.Db);
        // Far more rows than can be read before the cancel; without a check between rows the load would end and return them.
        var slow = new SetKey.Query(SetSource.Tags,
            "WITH RECURSIVE n(i) AS (SELECT CAST($v AS INTEGER) UNION ALL SELECT i + 1 FROM n LIMIT 5000000) SELECT i FROM n", "1");
        using var cancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => index.GetAsync([slow], cancel.Token));

        Assert.Equal(0, index.Bytes);
        Assert.Equal(Ints(f), await Ids(index, new SetKey.Tag(tag)));
    }
}
