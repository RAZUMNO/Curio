using System.Text;
using Microsoft.Data.Sqlite;
using Curio.Data.Sql;

namespace Curio.Data.Tests;

/// <summary>Seeds folders, smart folders and their files directly, without <c>FolderService</c>.</summary>
public static class FolderSeed
{
    /// <summary>Inserts a folder below <paramref name="parent"/> (null = the top), after its siblings, and returns its id.</summary>
    public static long Folder(SqliteDatabase db, string name, long? parent = null) => Write(db, (c, tx) =>
    {
        using var cmd = c.Cmd("""
            INSERT INTO folders(kind, parent_id, name, name_key, position, created_at)
            VALUES ('manual', $parent, $name, $key,
                    (SELECT ifnull(max(position) + 1, 0) FROM folders WHERE kind = 'manual' AND parent_id IS $parent), 0)
            RETURNING id
            """, tx).P("$parent", parent).P("$name", name).P("$key", Key(name));
        return (long)cmd.ExecuteScalar()!;
    });

    /// <summary>Inserts a smart folder (all files, newest first) after the others and returns its id.</summary>
    public static long Smart(SqliteDatabase db, string name, string query) => Write(db, (c, tx) =>
    {
        using var cmd = c.Cmd("""
            INSERT INTO folders(kind, name, name_key, position, query, view, sort_key, descending, created_at)
            VALUES ('smart', $name, $key, (SELECT ifnull(max(position) + 1, 0) FROM folders WHERE kind = 'smart'),
                    $query, 'all', 'imported', 1, 0)
            RETURNING id
            """, tx).P("$name", name).P("$key", Key(name)).P("$query", query);
        return (long)cmd.ExecuteScalar()!;
    });

    /// <summary>Puts the files at the end of the folder, 1024 apart; a file that is in it already stays where it is.</summary>
    public static void Put(SqliteDatabase db, long folder, params long[] files) => Write(db, (c, tx) =>
    {
        foreach (var file in files)
        {
            using var cmd = c.Cmd("""
                INSERT OR IGNORE INTO folder_files(folder_id, file_id, position, added_at)
                VALUES ($folder, $file, (SELECT ifnull(max(position), 0) + 1024 FROM folder_files WHERE folder_id = $folder), 0)
                """, tx).P("$folder", folder).P("$file", file);
            cmd.ExecuteNonQuery();
        }

        return 0;
    });

    private static string Key(string name) => name.Normalize(NormalizationForm.FormKC).Trim().ToLowerInvariant();

    private static T Write<T>(SqliteDatabase db, Func<SqliteConnection, SqliteTransaction, T> work) =>
        db.Writer.RunAsync(work).GetAwaiter().GetResult();
}
