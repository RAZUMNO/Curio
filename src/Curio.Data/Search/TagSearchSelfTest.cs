using Microsoft.Data.Sqlite;
using Curio.Core.Search;
using Curio.Data.Sql;

namespace Curio.Data.Search;

/// <summary>
/// Proof that SQLite can call <see cref="InSet"/> back in this build: run by the app's <c>--self-test-tag-search</c> on the
/// published NativeAOT app, where the callback is native code the trimmer could lose.
/// </summary>
public static class TagSearchSelfTest
{
    private const int Ids = 1_000;

    /// <summary>Walks an in-memory table with a set of every third id, then makes one call that must be refused.</summary>
    /// <returns><c>tag search ok: 334 of 1000</c>.</returns>
    /// <exception cref="InvalidOperationException">The count is wrong, or the call that had to be refused was answered.</exception>
    /// <exception cref="SqliteException">That call failed for another reason.</exception>
    public static string Run() => Run(static (c, sets) => new InSet(c, sets));

    // register: what puts in_set on the connection and takes it off again (tests give one that does it wrongly).
    internal static string Run(Func<SqliteConnection, IReadOnlyList<FileSet>, IDisposable> register)
    {
        using var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = ":memory:", Pooling = false }.ToString());
        c.Open();
        using (var cmd = c.Cmd("""
                   CREATE TABLE t(id INTEGER PRIMARY KEY);
                   WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i + 1 FROM n WHERE i < $n) INSERT INTO t SELECT i FROM n
                   """).P("$n", Ids))
            cmd.ExecuteNonQuery();

        long matches;
        using (register(c, [FileSet.FromSorted([.. Enumerable.Range(0, (Ids + 2) / 3).Select(i => (3L * i) + 1)])]))
        using (var cmd = c.Cmd("SELECT count(*) FROM t WHERE in_set(0, id)"))
            matches = (long)cmd.ExecuteScalar()!;
        const int Expected = (Ids + 2) / 3;
        if (matches != Expected) throw new InvalidOperationException($"in_set matched {matches} rows, not {Expected}.");

        using var refused = c.Cmd("SELECT in_set(0, id) FROM t LIMIT 1");
        try
        {
            refused.ExecuteScalar();
        }
        catch (SqliteException e) when (e.Message.Contains(InSet.NoSets, StringComparison.Ordinal))
        {
            return $"tag search ok: {matches} of {Ids}";
        }

        throw new InvalidOperationException("in_set answered after its sets were gone.");
    }
}
