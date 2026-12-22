using System.Runtime.CompilerServices;
using Microsoft.Data.Sqlite;
using SQLitePCL;
using Curio.Core.Search;
using Curio.Data.Sql;

namespace Curio.Data.Search;

/// <summary>
/// Finds file ids for the grid (spec §11). <see cref="StreamIdsAsync"/> reads the ids in sort order in chunks, each by a keyset
/// seek on <c>(sort key, id)</c> from the last row of the one before (never <c>OFFSET</c>, which rereads every skipped row).
/// Each chunk is one statement on its own pooled connection and no transaction is kept open between chunks, so a writer is
/// never held up by a grid that is not being scrolled, and the library can be closed while a stream is paused. The sort keys
/// are the expressions the indexes of migration 0002 are declared with (<see cref="SqlCompiler.SortExpression"/>).
/// </summary>
public sealed class SearchEngine(SqliteDatabase db) : ISearchEngine
{
    /// <summary>The first chunk is small so the grid paints at once.</summary>
    public const int FirstChunk = 512;

    /// <summary>Every later chunk.</summary>
    public const int Chunk = 32_768;

    public async IAsyncEnumerable<long[]> StreamIdsAsync(SearchRequest request, [EnumeratorCancellation] CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var (firstSql, parameters) = BuildStatement(request, seek: false);
        var (seekSql, _) = BuildStatement(request, seek: true);
        var limit = FirstChunk;
        long? lastKey = null, lastId = null;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var chunkParameters = new List<SqliteParameter>(parameters) { new("$limit", limit) };
            if (lastKey is { } key)
            {
                chunkParameters.Add(new SqliteParameter("$k", key));
                chunkParameters.Add(new SqliteParameter("$id", lastId));
            }

            var sql = lastKey is null ? firstSql : seekSql;
            var rows = await Task.Run(() => ReadChunk(db, sql, chunkParameters, ct), ct).ConfigureAwait(false);
            if (rows.Count == 0) yield break;
            var ids = new long[rows.Count];
            for (var i = 0; i < ids.Length; i++) ids[i] = rows[i].Id;
            (lastKey, lastId) = (rows[^1].Key, rows[^1].Id);
            var more = rows.Count == limit;
            limit = Chunk;
            yield return ids;
            if (!more) yield break;
        }
    }

    /// <summary>
    /// The statement of one chunk and the parameters of the query (<c>$p0</c>…); the chunk adds <c>$limit</c> and, for a seek,
    /// <c>$k</c> and <c>$id</c> (the last row's sort key and id). Descending: the rows before them; ascending: the rows after.
    /// </summary>
    internal static (string Sql, IReadOnlyList<SqliteParameter> Parameters) BuildStatement(SearchRequest request, bool seek)
    {
        var (where, parameters) = SqlCompiler.Compile(request.Query, request.View, request.Sort.Key);
        var key = SqlCompiler.SortExpression(request.Sort.Key);
        var (direction, comparison) = request.Sort.Descending ? ("DESC", "<") : ("ASC", ">");
        var select = $"SELECT id, {key} AS k FROM files WHERE {where}";
        var order = $"ORDER BY {key} {direction}, id {direction} LIMIT $limit";
        if (!seek) return ($"{select} {order}", parameters);

        // A list-driven search (a name, a hash) sorts its matches anyway: one condition, so the list is built once.
        if (SqlCompiler.IsListDriven(request.Query))
            return ($"{select} AND {key} {comparison}= $k AND ({key}, id) {comparison} ($k, $id) {order}", parameters);

        // The rows after ($k, $id) in two parts: those with the same key and a later id, then those with a later key. Each
        // part seeks both its columns in the index. One condition, (key, id) < ($k, $id), seeks by the key alone on an
        // expression index, and reads a run of equal keys (every picture has no duration) again for every chunk. SQLite
        // runs the parts of a UNION ALL without an outer ORDER BY one after the other and stops at the limit. The order of the
        // result rests on that branch order (SearchStreamTests.Keyset_order_matches_full_sort guards it).
        return ($"""
            SELECT * FROM ({select} AND {key} = $k AND id {comparison} $id ORDER BY id {direction} LIMIT $limit)
            UNION ALL
            SELECT * FROM ({select} AND {key} {comparison} $k {order})
            LIMIT $limit
            """, parameters);
    }

    /// <summary>
    /// Runs one statement that returns <c>(key, id)</c> rows on a connection of its own and returns them, closing it again.
    /// Cancelling interrupts the statement while it runs (<c>sqlite3_interrupt</c>; <see cref="SqliteCommand.Cancel"/> does
    /// nothing in Microsoft.Data.Sqlite) and throws <see cref="OperationCanceledException"/>.
    /// </summary>
    internal static List<(long Key, long Id)> ReadChunk(SqliteDatabase db, string sql, IReadOnlyList<SqliteParameter> parameters, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var rows = new List<(long, long)>();
        using var c = db.OpenReader();
        using var cmd = c.Cmd(sql);
        foreach (var p in parameters) cmd.P(p.ParameterName, p.Value);   // a parameter object belongs to one command
        // Disposed before the command and the connection (declared after them), and its dispose waits for a running callback,
        // so the interrupt never meets a closed connection. An interrupt with no statement running is a no-op.
        using var registration = ct.Register(static state => raw.sqlite3_interrupt(((SqliteConnection)state!).Handle), c);
        try
        {
            ct.ThrowIfCancellationRequested();
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                ct.ThrowIfCancellationRequested();
                rows.Add((r.GetInt64(1), r.GetInt64(0)));
            }
        }
        catch (SqliteException) when (ct.IsCancellationRequested)
        {
            throw new OperationCanceledException(ct);   // the interrupt surfaces as "interrupted"
        }

        return rows;
    }

    public Task<IReadOnlyList<DeletedHashNotice>> DeletedHashesAsync(SearchNode? query, CancellationToken ct)
    {
        var hashes = new List<HashPredicate>();
        if (query is not null) CollectHashes(query, hashes);
        if (hashes.Count == 0) return Task.FromResult<IReadOnlyList<DeletedHashNotice>>([]);
        return Task.Run<IReadOnlyList<DeletedHashNotice>>(() =>
        {
            var notices = new List<DeletedHashNotice>();
            using var c = db.OpenReader();
            foreach (var h in hashes)
            {
                ct.ThrowIfCancellationRequested();
                using var cmd = c.Cmd(DeletedHashSql(h.Algo)).P("$h", h.Hash);
                using var r = cmd.ExecuteReader();
                if (r.Read()) notices.Add(new DeletedHashNotice(h.Algo, r.GetString(0) == "ignored", r.GetInt64OrNull(1)));
            }

            return notices;
        }, ct);
    }

    /// <summary>The remembered-hash lookup of one algorithm, with the hash as <c>$h</c>. The text comes from the enum, never from the query.</summary>
    internal static string DeletedHashSql(HashAlgoFilter algo)
    {
        var (_, name) = SqlCompiler.HashSource(algo);
        return $"""
            SELECT status, status_changed_at FROM known_hashes
             WHERE algo = '{name}' AND hash = $h AND status IN ('deleted', 'ignored')
               AND NOT EXISTS ({SqlCompiler.OwnHashIds(algo, "$h")})
            """;
    }

    private static void CollectHashes(SearchNode node, List<HashPredicate> into)
    {
        switch (node)
        {
            case AndNode and:
                foreach (var t in and.Terms) CollectHashes(t, into);
                break;
            case OrNode or:
                foreach (var t in or.Terms) CollectHashes(t, into);
                break;
            case NotNode not: CollectHashes(not.Term, into); break;
            case PredicateNode { Predicate: HashPredicate h }: into.Add(h); break;
        }
    }
}
