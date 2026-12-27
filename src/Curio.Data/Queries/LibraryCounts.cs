using Curio.Core.Folders;
using Curio.Core.Search;
using Curio.Data.Sql;
using Curio.Data.Tags;
using Microsoft.Data.Sqlite;
using SQLitePCL;

namespace Curio.Data.Queries;

/// <summary>The files of the Inbox, of All files and of the Trash, and the tags of the library.</summary>
public sealed record PlaceCounts(int Inbox, int All, int Tags, int Trash);

/// <summary>
/// The numbers and covers of the sidebar. A folder shows what opening it in All files shows: no file of the Trash, each
/// file once. Runs on a worker thread, on a reader; cancelling also interrupts the statement that runs.
/// </summary>
public static class LibraryCounts
{
    public static Task<PlaceCounts> PlacesAsync(SqliteDatabase db, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        return ReadAsync(db, (c, tx) =>
        {
            int Count(string sql)
            {
                ct.ThrowIfCancellationRequested();
                using var cmd = c.Cmd(sql, tx);
                return checked((int)(long)cmd.ExecuteScalar()!);
            }

            var inbox = Count("SELECT count(*) FROM files WHERE status = 'inbox'");
            var all = Count("SELECT count(*) FROM files WHERE status <> 'trashed'");
            var tags = Count("SELECT count(*) FROM tags");
            var trash = Count("SELECT count(*) FROM files WHERE status = 'trashed'");
            return new PlaceCounts(inbox, all, tags, trash);
        }, ct);
    }

    // One reading in its own transaction, as SearchEngine.ReadChunk interrupts it.
    private static Task<T> ReadAsync<T>(SqliteDatabase db, Func<SqliteConnection, SqliteTransaction, T> read, CancellationToken ct) =>
        Task.Run(() =>
        {
            ct.ThrowIfCancellationRequested();
            using var c = db.OpenReader();
            using var tx = c.BeginTransaction(deferred: true);
            // Disposed first, and its dispose waits for a running callback: the interrupt never meets a closed connection.
            using var registration = ct.Register(static state => raw.sqlite3_interrupt(((SqliteConnection)state!).Handle), c);
            try
            {
                ct.ThrowIfCancellationRequested();
                return read(c, tx);
            }
            catch (SqliteException) when (ct.IsCancellationRequested)
            {
                throw new OperationCanceledException(ct);
            }
        }, ct);

    /// <summary>The number of files of every folder of <paramref name="tree"/>, 0 included.</summary>
    public static Task<IReadOnlyDictionary<long, int>> FoldersAsync(SqliteDatabase db, FolderTree tree, bool withSubfolders, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(tree);
        return ReadAsync<IReadOnlyDictionary<long, int>>(db, (c, tx) =>
        {
            var all = Preorder(tree);
            var counts = new Dictionary<long, int>(all.Count);
            foreach (var folder in all) counts[folder] = 0;
            if (withSubfolders && all.Any(f => tree.Children(f).Count > 0)) Unite(c, tx, tree, all, counts, ct);
            else Count(c, tx, counts, ct);
            return counts;
        }, ct);
    }

    /// <summary>
    /// The newest file (by import) of each of <paramref name="folders"/>. A folder that shows none, or is not in
    /// <paramref name="tree"/>, has no entry.
    /// </summary>
    public static Task<IReadOnlyDictionary<long, long>> CoversAsync(
        SqliteDatabase db, FolderTree tree, IReadOnlyList<long> folders, bool withSubfolders, CancellationToken ct) =>
        CoversAsync(db, tree, folders, withSubfolders, WalkAbove, ct);

    /// <summary>With more rows than this a folder's cover is looked for from the newest file on.</summary>
    private const int WalkAbove = 5_000;

    // The order is that of the grid's default sort, so the cover is the first tile. A small folder is read and sorted;
    // for a large one the files are walked newest first until one is in it, which is soon when it holds many of them.
    internal static Task<IReadOnlyDictionary<long, long>> CoversAsync(
        SqliteDatabase db, FolderTree tree, IReadOnlyList<long> folders, bool withSubfolders, int walkAbove, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(tree);
        ArgumentNullException.ThrowIfNull(folders);
        return ReadAsync<IReadOnlyDictionary<long, long>>(db, (c, tx) =>
        {
            var covers = new Dictionary<long, long>();
            using var size = c.Cmd("SELECT count(*) FROM folder_files WHERE folder_id IN (SELECT value FROM json_each($folders))", tx)
                .P("$folders", "");
            using var read = c.Cmd("""
                SELECT f.id FROM folder_files ff CROSS JOIN files f ON f.id = ff.file_id
                 WHERE ff.folder_id IN (SELECT value FROM json_each($folders)) AND f.status <> 'trashed'
                 ORDER BY f.imported_at DESC, f.id DESC LIMIT 1
                """, tx).P("$folders", "");
            using var walk = c.Cmd("""
                SELECT id FROM files
                 WHERE status <> 'trashed' AND EXISTS (SELECT 1 FROM folder_files ff
                        WHERE ff.file_id = files.id AND ff.folder_id IN (SELECT value FROM json_each($folders)))
                 ORDER BY imported_at DESC, id DESC LIMIT 1
                """, tx).P("$folders", "");
            foreach (var folder in folders)
            {
                ct.ThrowIfCancellationRequested();
                if (tree.Get(folder) is null) continue;
                var shown = TagRows.Json(withSubfolders ? tree.WithDescendants(folder) : [folder]);
                size.Parameters["$folders"].Value = shown;
                var rows = (long)size.ExecuteScalar()!;
                if (rows == 0) continue;   // a walk would look at every file for nothing
                var cmd = rows > walkAbove ? walk : read;
                cmd.Parameters["$folders"].Value = shown;
                ct.ThrowIfCancellationRequested();
                if (cmd.ExecuteScalar() is long file) covers[folder] = file;
            }

            return covers;
        }, ct);
    }

    // Every folder before those in it.
    private static List<long> Preorder(FolderTree tree)
    {
        var all = new List<long>(tree.Count);
        foreach (var top in tree.Children(null)) all.AddRange(tree.WithDescendants(top.Id));
        return all;
    }

    // Without subfolders a folder holds a file once: its rows, less those of files in the Trash, which are few.
    private static void Count(SqliteConnection c, SqliteTransaction tx, Dictionary<long, int> counts, CancellationToken ct)
    {
        void Add(string sql, int sign)
        {
            ct.ThrowIfCancellationRequested();
            using var cmd = c.Cmd(sql, tx);
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                var folder = r.GetInt64(0);
                if (counts.TryGetValue(folder, out var count)) counts[folder] = count + sign * r.GetInt32(1);
            }
        }

        Add("SELECT folder_id, count(*) FROM folder_files GROUP BY folder_id", 1);
        Add("""
            SELECT ff.folder_id, count(*) FROM files f CROSS JOIN folder_files ff ON ff.file_id = f.id
             WHERE f.status = 'trashed' GROUP BY ff.folder_id
            """, -1);
    }

    // With subfolders a file in two of them counts once: the files of each folder as a set, united from the bottom up.
    private static void Unite(
        SqliteConnection c, SqliteTransaction tx, FolderTree tree, List<long> all, Dictionary<long, int> counts, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var trashed = new List<long>();
        using (var cmd = c.Cmd("SELECT id FROM files WHERE status = 'trashed' ORDER BY id", tx))
        using (var r = cmd.ExecuteReader())
        {
            while (r.Read()) trashed.Add(r.GetInt64(0));
        }

        var gone = FileSet.FromSorted(trashed);
        var own = new Dictionary<long, FileSet>();
        var files = new List<long>();
        var at = 0L;   // no folder's id
        void Keep()
        {
            if (files.Count > 0) own[at] = FileSet.FromSorted(files).AndNot(gone);
            files.Clear();
        }

        ct.ThrowIfCancellationRequested();
        // Stepped directly: half a million rows through a reader alone would take most of the 200 ms there are.
        Check(c, raw.sqlite3_prepare_v2(c.Handle, "SELECT folder_id, file_id FROM folder_files ORDER BY folder_id, file_id", out var read));
        using (read)
        {
            var rows = 0;
            int step;
            while ((step = raw.sqlite3_step(read)) == raw.SQLITE_ROW)
            {
                if ((++rows & 0xFFFF) == 0) ct.ThrowIfCancellationRequested();
                var folder = raw.sqlite3_column_int64(read, 0);
                if (folder != at)
                {
                    Keep();
                    at = folder;
                }

                files.Add(raw.sqlite3_column_int64(read, 1));
            }

            if (step != raw.SQLITE_DONE) Check(c, step);
        }

        Keep();
        var united = new Dictionary<long, FileSet>(all.Count);
        for (var i = all.Count - 1; i >= 0; i--)
        {
            ct.ThrowIfCancellationRequested();
            var folder = all[i];
            var parts = new List<FileSet> { own.GetValueOrDefault(folder) ?? FileSet.Empty };
            foreach (var child in tree.Children(folder))
            {
                parts.Add(united[child.Id]);
                united.Remove(child.Id);   // no one else reads it
            }

            var set = FileSet.Union(parts);
            united[folder] = set;
            counts[folder] = set.Count;
        }
    }

    private static void Check(SqliteConnection c, int code)
    {
        if (code != raw.SQLITE_OK) throw new SqliteException(raw.sqlite3_errmsg(c.Handle).utf8_to_string(), code);
    }
}
