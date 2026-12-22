using Curio.Data.Library;
using Curio.Data.Sql;
using Curio.Data.Tags;
using Curio.Media.Files;
using Microsoft.Data.Sqlite;

namespace Curio.Data.Tests;

public class TagRowsTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Counts_equal_a_recount()
    {
        using var tmp = new TempDir();
        await using var s = await LibrarySession.CreateAsync(tmp.Path, new FakeClock(1_000), new FileStore());
        var files = SearchSeed.InsertMany(s.Db, 12, (_, _) => { }).ToList();
        long[] tags = [.. Enumerable.Range(0, 5).Select(i => TagSeed.Tag(s.Db, $"t{i}"))];
        var random = new Random(9);
        var steps = new List<(List<FileTagRow> Added, List<FileTagRow> Removed)>();

        Task<T> Write<T>(Func<SqliteConnection, SqliteTransaction, T> work) => s.Db.Writer.RunAsync(work, Ct);

        Task<int> Execute(string sql, long id) => Write((c, tx) =>
        {
            using var cmd = c.Cmd(sql, tx).P("$id", id);
            return cmd.ExecuteNonQuery();
        });

        // Includes ids of purged files and of a tag that does not exist: Add must skip them.
        FileTagRow[] Pick() => [.. Enumerable.Range(0, random.Next(1, 10)).Select(_ => new FileTagRow(
            random.Next(20) == 0 ? 9_999 : tags[random.Next(tags.Length)], random.Next(1, 16), random.Next(1, 3), random.Next(100)))];

        var changed = 0;
        for (var step = 0; step < 500; step++)
        {
            var roll = random.Next(100);
            if (roll < 40)
            {
                var rows = Pick();
                var added = await Write((c, tx) => TagRows.Add(c, tx, rows));
                steps.Add((added, []));
                changed += added.Count;
            }
            else if (roll < 65)
            {
                var rows = Pick();
                var removed = await Write((c, tx) => TagRows.Remove(c, tx, rows));
                steps.Add(([], removed));
                changed += removed.Count;
            }
            else if (roll < 75) await Execute("UPDATE files SET status = 'trashed' WHERE id = $id", random.Next(1, 16));
            else if (roll < 85) await Execute("UPDATE files SET status = 'inbox' WHERE id = $id", random.Next(1, 16));
            else if (roll < 87) await Execute("DELETE FROM files WHERE id = $id", random.Next(1, 16));
            else if (steps.Count > 0)
            {
                var at = random.Next(steps.Count);
                var (added, removed) = steps[at];
                steps.RemoveAt(at);
                await Write((c, tx) =>
                {
                    TagRows.Remove(c, tx, added);
                    return TagRows.Add(c, tx, removed);
                });
            }

            TagSeed.AssertCounts(s.Db);
        }

        Assert.True(changed > 300, $"The run changed only {changed} rows.");
        Assert.NotEmpty(files);
    }
}
