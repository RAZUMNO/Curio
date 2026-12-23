using Curio.Core.Folders;
using Curio.Core.Library;
using Curio.Data.Sql;
using Microsoft.Data.Sqlite;

namespace Curio.Data.Tests.Performance;

/// <summary>
/// The folders of the <see cref="SyntheticLibrary"/> option, written straight into the database: <see cref="Folders"/>
/// folders and <see cref="Memberships"/> memberships.
/// <list type="bullet">
/// <item><c>big</c>: one folder with 100,000 files, in an order of its own.</item>
/// <item><c>below</c>: 40 folders in it with 500 files each, 20,000 different files below it.</item>
/// <item><c>removed</c>: 49 folders in it with 50,000 memberships (itself none).</item>
/// <item><c>empty</c>: no files.</item>
/// <item>The rest: 40 folders at the top, the others spread below them, sharing the remaining memberships evenly.</item>
/// </list>
/// </summary>
public static class SyntheticFolders
{
    public const int Folders = 2_000;
    public const int Memberships = 600_000;
    public const int Big = 100_000;
    public const int Below = 20_000;
    public const int Removed = 50_000;

    public static void Write(LibraryLayout layout, int files, int seed, long newestMs)
    {
        var random = new Random(seed + 2);
        var folders = new List<(long Id, long? Parent, string Name, int Position, int Files)>();
        var siblings = new Dictionary<long, int>();
        long Add(string name, long? parent, int holds)
        {
            var position = siblings.GetValueOrDefault(parent ?? 0);
            siblings[parent ?? 0] = position + 1;
            folders.Add((folders.Count + 1, parent, name, position, holds));
            return folders.Count;
        }

        Add("big", null, Big);
        var below = Add("below", null, 0);
        for (var i = 0; i < 40; i++) Add($"below{i:D2}", below, 0);   // given their files apart, so that none is twice
        var removed = Add("removed", null, 0);
        for (var i = 0; i < 49; i++) Add($"removed{i:D2}", removed, Removed / 49 + (i < Removed % 49 ? 1 : 0));
        Add("empty", null, 0);
        var rest = Folders - folders.Count;
        var left = Memberships - Big - Below - Removed;
        var tops = new List<long>();
        for (var i = 0; i < rest; i++)
        {
            var holds = left / rest + (i < left % rest ? 1 : 0);
            if (i < 40) tops.Add(Add($"top{i:D2}", null, holds));
            else Add($"sub{i:D4}", tops[i % 40], holds);
        }

        using var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = layout.LibraryDb, Pooling = false }.ToString());
        c.Open();
        Run(c, "PRAGMA synchronous=OFF");
        Run(c, "PRAGMA cache_size=-262144");
        var indexes = new List<(string Name, string Sql)>();
        using (var cmd = c.Cmd("SELECT name, sql FROM sqlite_master WHERE name IN ('ix_folder_files_file', 'ix_folder_files_order')"))
        using (var r = cmd.ExecuteReader())
        {
            while (r.Read()) indexes.Add((r.GetString(0), r.GetString(1)));
        }

        foreach (var index in indexes) Run(c, $"DROP INDEX {index.Name}");
        var ids = Enumerable.Range(1, files).Select(i => (long)i).ToArray();

        // Different files each time, in a random order: the first part of a shuffle.
        Span<long> Pick(int count)
        {
            for (var i = 0; i < count; i++)
            {
                var other = random.Next(i, ids.Length);
                (ids[i], ids[other]) = (ids[other], ids[i]);
            }

            return ids.AsSpan(0, count);
        }

        using (var tx = c.BeginTransaction())
        {
            using var folder = c.Cmd("""
                INSERT INTO folders(id, kind, parent_id, name, name_key, position, created_at)
                VALUES ($id, 'manual', $parent, $name, $key, $position, $now)
                """, tx).P("$id", 0L).P("$parent", 0L).P("$name", "").P("$key", "").P("$position", 0).P("$now", newestMs);
            using var put = c.Cmd("INSERT INTO folder_files(folder_id, file_id, position, added_at) VALUES ($folder, $file, $position, $now)", tx)
                .P("$folder", 0L).P("$file", 0L).P("$position", 0L).P("$now", newestMs);
            void Put(long id, ReadOnlySpan<long> chosen)
            {
                // In the order of the primary key; the folder's own order is the order they were picked in.
                var rows = chosen.ToArray().Select((file, i) => (File: file, Position: 1024L * (i + 1))).OrderBy(x => x.File);
                put.Parameters["$folder"].Value = id;
                foreach (var (file, position) in rows)
                {
                    put.Parameters["$file"].Value = file;
                    put.Parameters["$position"].Value = position;
                    put.ExecuteNonQuery();
                }
            }

            foreach (var f in folders)
            {
                folder.Parameters["$id"].Value = f.Id;
                folder.Parameters["$parent"].Value = (object?)f.Parent ?? DBNull.Value;
                folder.Parameters["$name"].Value = f.Name;
                folder.Parameters["$key"].Value = FolderName.Key(f.Name);
                folder.Parameters["$position"].Value = f.Position;
                folder.ExecuteNonQuery();
                if (f.Files > 0) Put(f.Id, Pick(f.Files));
            }

            var shared = Pick(Below).ToArray();
            for (var i = 0; i < 40; i++) Put(below + 1 + i, shared.AsSpan(i * (Below / 40), Below / 40));
            tx.Commit();
        }

        foreach (var index in indexes) Run(c, index.Sql);
        Run(c, "PRAGMA wal_checkpoint(TRUNCATE)");
    }

    private static void Run(SqliteConnection c, string sql)
    {
        using var cmd = c.Cmd(sql);
        cmd.ExecuteNonQuery();
    }
}
