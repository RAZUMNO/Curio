using Curio.Core.Folders;
using Curio.Core.Search;
using Curio.Core.Undo;
using Curio.Data.Folders;
using Curio.Data.Library;
using Curio.Data.Sql;
using Curio.Data.Tags;
using Curio.Media.Files;

namespace Curio.Data.Tests;

/// <summary>A library with a <see cref="FolderService"/> and its index, for the folder tests.</summary>
internal sealed class FolderLib : IAsyncDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly TempDir _tmp = new();
    public FakeClock Clock { get; } = new(1_000);
    public LibrarySession Session { get; private set; } = null!;
    public FolderService Folders { get; private set; } = null!;
    public TagIndex Index { get; private set; } = null!;
    public SqliteDatabase Db => Session.Db;
    public List<FoldersChanged> Events { get; } = [];

    public static async Task<FolderLib> NewAsync()
    {
        var lib = new FolderLib();
        lib.Session = await LibrarySession.CreateAsync(lib._tmp.Path, lib.Clock, new FileStore());
        await lib.OpenAsync();
        return lib;
    }

    public async Task OpenAsync()
    {
        Index = new TagIndex(Db);
        Folders = await FolderService.OpenAsync(Db, Index, Clock);
        Folders.Changed += e => { lock (Events) Events.Add(e); };
    }

    public long[] Files(int count) => [.. SearchSeed.InsertMany(Db, count, (_, _) => { })];

    public async Task<long> Create(string name, long? parent = null)
    {
        var change = await Folders.CreateAsync(parent, name, Ct);
        Assert.Null(change.Refusal);
        return change.Folder!.Value;
    }

    public List<string> Query(string sql)
    {
        using var c = Db.OpenReader();
        using var cmd = c.Cmd(sql);
        using var r = cmd.ExecuteReader();
        var lines = new List<string>();
        while (r.Read())
            lines.Add(string.Join(',', Enumerable.Range(0, r.FieldCount).Select(i => r.IsDBNull(i) ? "-" : r.GetValue(i).ToString())));
        return lines;
    }

    public void Execute(string sql) => Db.Writer.RunAsync((c, tx) =>
    {
        using var cmd = c.Cmd(sql, tx);
        return cmd.ExecuteNonQuery();
    }).GetAwaiter().GetResult();

    /// <summary>Every stored folder row.</summary>
    public List<string> FolderRows() =>
        Query("SELECT id, parent_id, name, name_key, position, created_at FROM folders ORDER BY id");

    /// <summary>Every stored membership row.</summary>
    public List<string> Memberships() =>
        Query("SELECT folder_id, file_id, position, added_at FROM folder_files ORDER BY folder_id, position, file_id");

    public long[] In(long folder) =>
        [.. Query($"SELECT file_id FROM folder_files WHERE folder_id = {folder} ORDER BY position, file_id").Select(long.Parse)];

    public string[] Names(long? parent) => [.. Folders.Tree.Children(parent).Select(f => f.Name)];

    public async Task<long[]> Indexed(long folder) =>
        [.. (await Index.GetAsync([new SetKey.Folder(folder)], Ct))[new SetKey.Folder(folder)].ToArray().Select(i => (long)i)];

    /// <summary>Siblings are numbered 0, 1, 2 … and the service's tree is what the database says.</summary>
    public void AssertSound()
    {
        Assert.Empty(Query("""
            SELECT parent_id FROM folders WHERE kind = 'manual' GROUP BY ifnull(parent_id, 0)
            HAVING count(DISTINCT position) <> count(*) OR min(position) <> 0 OR max(position) <> count(*) - 1
            """));
        var stored = Query("SELECT id, parent_id, name, position FROM folders WHERE kind = 'manual' ORDER BY id");
        var tree = Folders.Tree;
        var shown = new List<FolderNode>();
        var open = new Stack<long?>([null]);
        while (open.TryPop(out var parent))
        {
            foreach (var child in tree.Children(parent))
            {
                shown.Add(child);
                open.Push(child.Id);
            }
        }

        Assert.Equal(stored, shown.OrderBy(n => n.Id).Select(n => $"{n.Id},{n.Parent?.ToString() ?? "-"},{n.Name},{n.Position}"));
        Assert.Same(tree, Index.Folders);
    }

    public static async Task<UndoResult> Undo(IUndoStep? step)
    {
        Assert.NotNull(step);
        return await step.UndoAsync(null, Ct);
    }

    public async ValueTask DisposeAsync()
    {
        await Folders.DisposeAsync();
        await Session.DisposeAsync();
        _tmp.Dispose();
    }
}
