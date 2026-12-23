using Curio.Core.Folders;
using Curio.Core.Search;
using Curio.Core.Undo;
using Curio.Data.Sql;
using Microsoft.Data.Sqlite;

namespace Curio.Data.Folders;

/// <summary>A saved search: the text as typed, the view and the sort.</summary>
public sealed record SmartSearch(string Text, LibraryView View, SortOrder Sort);

public sealed record SmartFolder(long Id, string Name, SmartSearch Search, int Position);

/// <summary>A whole row of <c>folders</c> of kind smart, with the words as they are stored.</summary>
internal readonly record struct SmartRow(
    long Id, string Name, string Key, int Position, string Query, string? View, string? SortKey, long? Descending, long CreatedAt)
{
    /// <summary>What an undo compares and puts back: the text, view and sort.</summary>
    public (string, string?, string?, long?) Saved => (Query, View, SortKey, Descending);
}

/// <summary>The smart folders: each edit is one transaction and one undo step.</summary>
public sealed partial class FolderService
{
    private volatile IReadOnlyList<SmartFolder> _smart = [];
    private long _publishedSmart;

    /// <summary>The smart folders in their order, as of the last change.</summary>
    public IReadOnlyList<SmartFolder> Smart => _smart;

    /// <summary>Saves a search under a name, the last of the smart folders.</summary>
    public Task<FolderChange> SaveSmartAsync(string name, SmartSearch search, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(search);
        return ChangeAsync(UndoKinds.SmartSaved, (c, tx, _, step) =>
        {
            if (FolderName.Clean(name) is not { } shown) return Refused(FolderRefusal.NameInvalid);
            var key = FolderName.Key(shown);
            var rows = SmartRows(c, tx);
            if (rows.Exists(s => s.Key == key)) return Refused(FolderRefusal.NameTaken);
            var (view, sort, descending) = Words(search);
            using var cmd = c.Cmd("""
                INSERT INTO folders(kind, name, name_key, position, query, view, sort_key, descending, created_at)
                VALUES ('smart', $name, $key, $position, $query, $view, $sort, $descending, $now)
                RETURNING id
                """, tx)
                .P("$name", shown).P("$key", key).P("$position", rows.Count).P("$query", search.Text).P("$view", view)
                .P("$sort", sort).P("$descending", descending).P("$now", _clock.NowMs);
            var id = (long)cmd.ExecuteScalar()!;
            step.SmartCreated = SmartRowOf(c, tx, id);
            return (null, id);
        }, ct);
    }

    /// <summary>Gives a smart folder another search.</summary>
    public Task<FolderChange> UpdateSmartAsync(long id, SmartSearch search, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(search);
        return ChangeAsync(UndoKinds.SmartUpdated, (c, tx, _, step) =>
        {
            if (SmartRowOf(c, tx, id) is not { } old) return Refused(FolderRefusal.Gone);
            var (view, sort, descending) = Words(search);
            var updated = old with { Query = search.Text, View = view, SortKey = sort, Descending = descending };
            if (updated == old) return (null, id);
            SetSearch(c, tx, updated);
            step.SmartChanged = (old, updated);
            return (null, id);
        }, ct);
    }

    public Task<FolderChange> RenameSmartAsync(long id, string name, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(name);
        return ChangeAsync(UndoKinds.SmartRenamed, (c, tx, _, step) =>
        {
            if (FolderName.Clean(name) is not { } shown) return Refused(FolderRefusal.NameInvalid);
            if (SmartRowOf(c, tx, id) is not { } old) return Refused(FolderRefusal.Gone);
            if (old.Name == shown) return (null, id);
            var renamed = old with { Name = shown, Key = FolderName.Key(shown) };
            if (SmartRows(c, tx).Exists(s => s.Id != id && s.Key == renamed.Key)) return Refused(FolderRefusal.NameTaken);
            SetName(c, tx, id, renamed.Name, renamed.Key);
            step.SmartChanged = (old, renamed);
            return (null, id);
        }, ct);
    }

    /// <param name="index">The place among the smart folders, the moved one not counted.</param>
    public Task<FolderChange> MoveSmartAsync(long id, int index, CancellationToken ct) =>
        ChangeAsync(UndoKinds.SmartMoved, (c, tx, _, step) =>
        {
            var rows = SmartRows(c, tx);
            var at = rows.FindIndex(s => s.Id == id);
            if (at < 0) return Refused(FolderRefusal.Gone);
            var place = Math.Clamp(index, 0, rows.Count - 1);
            if (place == at) return (null, id);
            PlaceSmart(c, tx, rows, id, place);
            step.SmartChanged = (rows[at], rows[at] with { Position = place });
            return (null, id);
        }, ct);

    public Task<FolderChange> DeleteSmartAsync(long id, CancellationToken ct) =>
        ChangeAsync(UndoKinds.SmartDeleted, (c, tx, _, step) =>
        {
            if (SmartRowOf(c, tx, id) is not { } old) return Refused(FolderRefusal.Gone);
            DeleteSmart(c, tx, id);
            step.SmartDeleted = old;
            return (null, id);
        }, ct);

    // A delete, a save or an edit of a smart folder put back, as far as it still can be.
    private static (UndoResult, FoldersChanged?) PutSmart(SqliteConnection c, SqliteTransaction tx, FolderDelta step)
    {
        var done = (new UndoResult(0, 0), new FoldersChanged(false, true, []));
        if (step.SmartCreated is { } created)
        {
            if (SmartRowOf(c, tx, created.Id) is not { } saved) return (new UndoResult(0, 1), null);
            // Renamed or given another search since: that would be lost with it.
            if (saved.Name != created.Name || saved.Saved != created.Saved) return (new UndoResult(0, 0, Kept: true), null);
            DeleteSmart(c, tx, created.Id);
            return done;
        }

        var rows = SmartRows(c, tx);
        if (step.SmartDeleted is { } deleted)
        {
            if (rows.Exists(s => s.Id == deleted.Id)) return (new UndoResult(0, 0), null);   // it is back already
            if (rows.Exists(s => s.Key == deleted.Key)) return (new UndoResult(0, 0, NameTaken: true), null);
            using var cmd = c.Cmd("""
                INSERT INTO folders(id, kind, name, name_key, position, query, view, sort_key, descending, created_at)
                VALUES ($id, 'smart', $name, $key, $position, $query, $view, $sort, $descending, $created)
                """, tx)
                .P("$id", deleted.Id).P("$name", deleted.Name).P("$key", deleted.Key).P("$position", deleted.Position)
                .P("$query", deleted.Query).P("$view", deleted.View).P("$sort", deleted.SortKey)
                .P("$descending", deleted.Descending).P("$created", deleted.CreatedAt);
            cmd.ExecuteNonQuery();
            PlaceSmart(c, tx, rows, deleted.Id, deleted.Position);
            return done;
        }

        // Only what the step set, and only where the folder still has it.
        var (old, set) = step.SmartChanged!.Value;
        var at = rows.FindIndex(s => s.Id == old.Id);
        if (at < 0) return (new UndoResult(0, 1), null);
        var now = rows[at];
        if (old.Name != set.Name)
        {
            if (now.Name != set.Name) return (new UndoResult(0, 0), null);
            if (rows.Exists(s => s.Id != old.Id && s.Key == old.Key)) return (new UndoResult(0, 0, NameTaken: true), null);
            SetName(c, tx, old.Id, old.Name, old.Key);
        }
        else if (old.Saved != set.Saved)
        {
            if (now.Saved != set.Saved) return (new UndoResult(0, 0), null);
            SetSearch(c, tx, old);
        }
        else
        {
            if (now.Position != set.Position) return (new UndoResult(0, 0), null);
            PlaceSmart(c, tx, rows, old.Id, old.Position);
        }

        return done;
    }

    // "My order" belongs to the open folder, which a saved search does not have: it is saved as "Imported, newest first".
    private static (string View, string Sort, long Descending) Words(SmartSearch search) => (
        search.View switch { LibraryView.Inbox => "inbox", LibraryView.Trash => "trash", _ => "all" },
        search.Sort.Key switch
        {
            SortKey.Size => "size",
            SortKey.Resolution => "resolution",
            SortKey.Duration => "duration",
            _ => "imported",
        },
        search.Sort.Key == SortKey.FolderOrder || search.Sort.Descending ? 1 : 0);

    // A word this version does not know, from a newer one: "All files" / "Imported, newest first".
    private static SmartSearch Read(SmartRow row)
    {
        var view = row.View switch { "inbox" => LibraryView.Inbox, "trash" => LibraryView.Trash, _ => LibraryView.All };
        SortKey? key = row.SortKey switch
        {
            "imported" => SortKey.Imported,
            "size" => SortKey.Size,
            "resolution" => SortKey.Resolution,
            "duration" => SortKey.Duration,
            _ => null,
        };
        return new SmartSearch(row.Query, view, key is { } known ? new SortOrder(known, row.Descending != 0) : SortOrder.Default);
    }

    private static IReadOnlyList<SmartFolder> LoadSmart(SqliteConnection c, SqliteTransaction tx) =>
        [.. SmartRows(c, tx).Select(s => new SmartFolder(s.Id, s.Name, Read(s), s.Position))];

    private const string SmartColumns = "id, name, name_key, position, query, view, sort_key, descending, created_at";

    private static List<SmartRow> SmartRows(SqliteConnection c, SqliteTransaction tx)
    {
        using var cmd = c.Cmd($"SELECT {SmartColumns} FROM folders WHERE kind = 'smart' ORDER BY position, id", tx);
        using var r = cmd.ExecuteReader();
        var rows = new List<SmartRow>();
        while (r.Read())
        {
            rows.Add(new SmartRow(
                r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetInt32(3), r.GetString(4),
                r.IsDBNull(5) ? null : r.GetString(5), r.IsDBNull(6) ? null : r.GetString(6), r.GetInt64OrNull(7), r.GetInt64(8)));
        }

        return rows;
    }

    private static SmartRow? SmartRowOf(SqliteConnection c, SqliteTransaction tx, long id)
    {
        foreach (var row in SmartRows(c, tx))
        {
            if (row.Id == id) return row;
        }

        return null;
    }

    private static void SetSearch(SqliteConnection c, SqliteTransaction tx, SmartRow row)
    {
        using var cmd = c.Cmd("UPDATE folders SET query = $query, view = $view, sort_key = $sort, descending = $descending WHERE id = $id", tx)
            .P("$query", row.Query).P("$view", row.View).P("$sort", row.SortKey).P("$descending", row.Descending).P("$id", row.Id);
        cmd.ExecuteNonQuery();
    }

    // Numbers the smart folders again with this one at that place; rows are those in their order, with it or without.
    private static void PlaceSmart(SqliteConnection c, SqliteTransaction tx, List<SmartRow> rows, long id, int index)
    {
        List<long> ids = [.. rows.Select(s => s.Id).Where(s => s != id)];
        ids.Insert(Math.Clamp(index, 0, ids.Count), id);
        FolderRows.Number(c, tx, ids);
    }

    private static void DeleteSmart(SqliteConnection c, SqliteTransaction tx, long id)
    {
        using (var cmd = c.Cmd("DELETE FROM folders WHERE id = $id AND kind = 'smart'", tx).P("$id", id))
            cmd.ExecuteNonQuery();
        FolderRows.Number(c, tx, [.. SmartRows(c, tx).Select(s => s.Id)]);
    }
}
