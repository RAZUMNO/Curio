using Curio.Core.Folders;
using Curio.Data.Sql;
using Curio.Data.Tags;
using Microsoft.Data.Sqlite;

namespace Curio.Data.Folders;

/// <summary>A whole row of <c>folders</c> of kind manual.</summary>
internal readonly record struct FolderRow(long Id, long? Parent, string Name, string Key, int Position, long CreatedAt);

/// <summary>A whole row of <c>folder_files</c>.</summary>
internal readonly record struct MembershipRow(long Folder, long File, long Position, long AddedAt);

/// <summary>
/// The rows of folders and their files, inside the caller's transaction. Besides <see cref="FolderService"/> the import
/// commits write through here; whoever does tells <see cref="FolderService.Committed"/> afterwards.
/// </summary>
internal static class FolderRows
{
    public static FolderTree Load(SqliteConnection c, SqliteTransaction tx)
    {
        using var cmd = c.Cmd("SELECT id, parent_id, name, name_key, position FROM folders WHERE kind = 'manual'", tx);
        using var r = cmd.ExecuteReader();
        var nodes = new List<FolderNode>();
        while (r.Read())
            nodes.Add(new FolderNode(r.GetInt64(0), r.GetInt64OrNull(1), r.GetString(2), r.GetString(3), r.GetInt32(4)));
        return new FolderTree(nodes);
    }

    /// <summary>
    /// The folder of <paramref name="target"/>, made where it is missing: below its parent, or from the top when it has
    /// none or the parent is gone. Folders there are reused by their key.
    /// </summary>
    /// <returns>0, which is no folder's id, when the target is only a parent that is gone.</returns>
    public static long Ensure(SqliteConnection c, SqliteTransaction tx, FolderTarget target, long now, out bool created)
    {
        created = false;
        long? at = target.ParentFolderId is { } parent && Exists(c, tx, parent) ? parent : null;
        foreach (var part in target.Path)
        {
            var name = FolderName.FromDisk(part);
            var key = FolderName.Key(name);
            if (Child(c, tx, at, key) is { } found)
            {
                at = found;
                continue;
            }

            using var cmd = c.Cmd("""
                INSERT INTO folders(kind, parent_id, name, name_key, position, created_at)
                VALUES ('manual', $parent, $name, $key,
                        (SELECT ifnull(max(position) + 1, 0) FROM folders WHERE kind = 'manual' AND parent_id IS $parent), $now)
                RETURNING id
                """, tx).P("$parent", at).P("$name", name).P("$key", key).P("$now", now);
            at = (long)cmd.ExecuteScalar()!;
            created = true;
        }

        return at ?? 0;
    }

    /// <summary>Puts the file at the end of the folder; nothing when it is in it already or there is no such folder.</summary>
    public static void Append(SqliteConnection c, SqliteTransaction tx, long folder, long file, long now)
    {
        using var cmd = c.Cmd("""
            INSERT INTO folder_files(folder_id, file_id, position, added_at)
            SELECT id, $file, (SELECT ifnull(max(position), 0) + 1024 FROM folder_files WHERE folder_id = $folder), $now
              FROM folders WHERE id = $folder AND kind = 'manual'
            ON CONFLICT DO NOTHING
            """, tx).P("$folder", folder).P("$file", file).P("$now", now);
        cmd.ExecuteNonQuery();
    }

    /// <summary>The files of the folder in its own order, with their places.</summary>
    public static List<(long File, long Position)> Order(SqliteConnection c, SqliteTransaction tx, long folder)
    {
        using var cmd = c.Cmd("SELECT file_id, position FROM folder_files WHERE folder_id = $folder ORDER BY position, file_id", tx)
            .P("$folder", folder);
        using var r = cmd.ExecuteReader();
        var order = new List<(long, long)>();
        while (r.Read()) order.Add((r.GetInt64(0), r.GetInt64(1)));
        return order;
    }

    /// <summary>
    /// Brings the folder from <paramref name="current"/> (its <see cref="Order"/>) into the order <paramref name="target"/>,
    /// in which only the <paramref name="moved"/> files stand elsewhere. They are spread over the free places between their
    /// new neighbours; when one gap is too small, the whole folder is numbered again, 1024 apart.
    /// </summary>
    public static void Arrange(
        SqliteConnection c, SqliteTransaction tx, long folder, IReadOnlyList<(long File, long Position)> current,
        IReadOnlyList<long> target, HashSet<long> moved)
    {
        var positions = current.ToDictionary(e => e.File, e => e.Position);
        var placed = new List<(long File, long Position)>(moved.Count);
        var before = 0L;   // the position of the last file that stays; places are above 0
        for (var i = 0; i < target.Count;)
        {
            if (!moved.Contains(target[i]))
            {
                before = positions[target[i++]];
                continue;
            }

            var end = i;
            while (end < target.Count && moved.Contains(target[end])) end++;
            var count = end - i;
            long? after = end < target.Count ? positions[target[end]] : null;
            if (after - before <= count)
            {
                Renumber(c, tx, folder, target);
                return;
            }

            for (var k = 1; k <= count; k++, i++)
                placed.Add((target[i], after is { } next ? before + (next - before) * k / (count + 1) : before + 1024L * k));
        }

        using var cmd = c.Cmd("UPDATE folder_files SET position = $position WHERE folder_id = $folder AND file_id = $file", tx)
            .P("$folder", folder).P("$file", 0L).P("$position", 0L);
        foreach (var (file, position) in placed)
        {
            cmd.Parameters["$file"].Value = file;
            cmd.Parameters["$position"].Value = position;
            cmd.ExecuteNonQuery();
        }
    }

    private static void Renumber(SqliteConnection c, SqliteTransaction tx, long folder, IReadOnlyList<long> order)
    {
        using var cmd = c.Cmd("""
            UPDATE folder_files SET position = 1024 * (j.key + 1)
              FROM json_each($files) j
             WHERE folder_files.folder_id = $folder AND folder_files.file_id = j.value
            """, tx).P("$folder", folder).P("$files", TagRows.Json(order));
        cmd.ExecuteNonQuery();
    }

    public static bool Exists(SqliteConnection c, SqliteTransaction tx, long folder)
    {
        using var cmd = c.Cmd("SELECT EXISTS (SELECT 1 FROM folders WHERE id = $id AND kind = 'manual')", tx).P("$id", folder);
        return (long)cmd.ExecuteScalar()! != 0;
    }

    /// <summary>The folder of this key in <paramref name="parent"/> (null: at the top).</summary>
    public static long? Child(SqliteConnection c, SqliteTransaction tx, long? parent, string key)
    {
        // ifnull as in ux_folders_sibling, so that the index finds it.
        using var cmd = c.Cmd("SELECT id FROM folders WHERE kind = 'manual' AND ifnull(parent_id, 0) = ifnull($parent, 0) AND name_key = $key", tx)
            .P("$parent", parent).P("$key", key);
        return (long?)cmd.ExecuteScalar();
    }

    public static FolderRow? Row(SqliteConnection c, SqliteTransaction tx, long folder)
    {
        using var cmd = c.Cmd("SELECT id, parent_id, name, name_key, position, created_at FROM folders WHERE id = $id AND kind = 'manual'", tx)
            .P("$id", folder);
        using var r = cmd.ExecuteReader();
        return r.Read()
            ? new FolderRow(r.GetInt64(0), r.GetInt64OrNull(1), r.GetString(2), r.GetString(3), r.GetInt32(4), r.GetInt64(5))
            : null;
    }

    public static void Insert(SqliteConnection c, SqliteTransaction tx, FolderRow row)
    {
        using var cmd = c.Cmd("""
            INSERT INTO folders(id, kind, parent_id, name, name_key, position, created_at)
            VALUES ($id, 'manual', $parent, $name, $key, $position, $created)
            """, tx)
            .P("$id", row.Id).P("$parent", row.Parent).P("$name", row.Name).P("$key", row.Key).P("$position", row.Position)
            .P("$created", row.CreatedAt);
        cmd.ExecuteNonQuery();
    }

    /// <summary>The folders in <paramref name="parent"/> (null: at the top), in their order.</summary>
    public static List<long> Siblings(SqliteConnection c, SqliteTransaction tx, long? parent)
    {
        using var cmd = c.Cmd("SELECT id FROM folders WHERE kind = 'manual' AND ifnull(parent_id, 0) = ifnull($parent, 0) ORDER BY position, id", tx)
            .P("$parent", parent);
        using var r = cmd.ExecuteReader();
        var ids = new List<long>();
        while (r.Read()) ids.Add(r.GetInt64(0));
        return ids;
    }

    /// <summary>Numbers these folders 0, 1, 2 … as listed.</summary>
    public static void Number(SqliteConnection c, SqliteTransaction tx, IReadOnlyList<long> folders)
    {
        using var cmd = c.Cmd("UPDATE folders SET position = $position WHERE id = $id AND position <> $position", tx)
            .P("$id", 0L).P("$position", 0L);
        for (var i = 0; i < folders.Count; i++)
        {
            cmd.Parameters["$id"].Value = folders[i];
            cmd.Parameters["$position"].Value = (long)i;
            cmd.ExecuteNonQuery();
        }
    }
}
