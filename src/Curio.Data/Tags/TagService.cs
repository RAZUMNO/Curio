using Curio.Core.Search;
using Curio.Core.Tags;
using Curio.Core.Time;
using Curio.Core.Undo;
using Curio.Data.Sql;
using Microsoft.Data.Sqlite;

namespace Curio.Data.Tags;

/// <summary>A tag group as shown: <paramref name="Color"/> is a <see cref="TagPalette"/> name.</summary>
public sealed record TagGroup(long Id, string Name, string Display, string Color, int Position, bool BuiltIn);

/// <summary>A tag to use or create. <paramref name="Tag"/> is canonical; <paramref name="Display"/> is the name as typed.</summary>
public sealed record TagRequest(TagRef Tag, string Display);

/// <param name="Changed">Files changed.</param>
/// <param name="Undo">Null when nothing changed.</param>
/// <param name="Error">A later transaction failed after an earlier one was committed: <paramref name="Undo"/> then holds the finished part.</param>
public sealed record EditResult(int Changed, bool Cancelled, IUndoStep? Undo, Exception? Error = null);

/// <param name="Tags">Ids of the tags whose files, name or existence may have changed; empty for ratings and archiving.</param>
public sealed record TagsChanged(IReadOnlyCollection<long> Tags, bool Rules, bool Groups);

/// <summary>
/// The only writer of the tag tables, ratings and tag counts. Edits and undos run one at a time; each tells the
/// <see cref="TagIndex"/> after every commit and then raises <see cref="Changed"/>. Safe to call from any thread.
/// </summary>
public sealed partial class TagService : IAsyncDisposable
{
    private readonly SqliteDatabase _db;
    private readonly TagIndex _index;
    private readonly IClock _clock;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly CancellationTokenSource _closing = new();   // never disposed: a late call still links to it
    private volatile IReadOnlyList<TagGroup> _groups = [];
    private volatile bool _rulesBroken;
    // The structure changes of this open library, numbered; those not undone, each with what its undo will need or move.
    // Read and written under the gate.
    private readonly SortedList<long, Footprint> _standing = [];
    private long _structureChanges;
    private long NewestStanding => _standing.Count == 0 ? 0 : _standing.Keys[^1];

    private TagService(SqliteDatabase db, TagIndex index, IClock clock) => (_db, _index, _clock) = (db, index, clock);

    /// <summary>Reads the groups and rules, and gives the index its <see cref="TagIndex.Graph"/>.</summary>
    public static Task<TagService> OpenAsync(SqliteDatabase db, TagIndex index, IClock clock)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(index);
        ArgumentNullException.ThrowIfNull(clock);
        return Task.Run(() =>
        {
            var service = new TagService(db, index, clock);
            using var c = db.OpenReader();
            using var tx = c.BeginTransaction(deferred: true);
            service._groups = LoadGroups(c, tx);
            service.Use(LoadRules(c, tx));
            return service;
        });
    }

    /// <summary>
    /// Closing the library: edits and changes still running or waiting are cancelled (what they committed stays), a running
    /// undo is finished, and the task ends when none of them writes any more. Later calls are cancelled.
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        _closing.Cancel();   // not CancelAsync: the linked tokens must be cancelled before this goes on
        await _gate.WaitAsync().ConfigureAwait(false);
        _gate.Release();
    }

    private CancellationTokenSource UntilClosed(CancellationToken ct) => CancellationTokenSource.CreateLinkedTokenSource(ct, _closing.Token);

    /// <summary>An edit, a change or an undo holds the service now: a change asked for would wait for it.</summary>
    public bool IsBusy => _gate.CurrentCount == 0;

    /// <summary>
    /// A change of names, rules or groups holds the service now, so it no longer waits. The token is the one its caller
    /// passed, which tells the changes apart. Raised on a worker thread.
    /// </summary>
    public event Action<CancellationToken>? ChangeBegun;

    /// <summary>The groups in their order, as of the last change.</summary>
    public IReadOnlyList<TagGroup> Groups => _groups;

    /// <summary>
    /// The stored rules hold a loop, so none is applied (<see cref="TagIndex.Graph"/> is empty); removing the rule that
    /// closes it turns them on again.
    /// </summary>
    public bool RulesBroken => _rulesBroken;

    /// <summary>The rules as of the last change.</summary>
    internal TagGraph Graph => _index.Graph;

    private void Use((TagGraph Graph, bool Broken) rules) => (_index.Graph, _rulesBroken) = (rules.Graph, rules.Broken);

    /// <summary>Raised on a worker thread after the index was told.</summary>
    public event Action<TagsChanged>? Changed;

    /// <summary>
    /// A change of tag names, or its undo, wrote saved searches anew (the argument is true) and is committed: whoever shows
    /// the smart folders reads them again. Raised on a worker thread.
    /// </summary>
    public Action<bool>? SmartFoldersRewritten { get; set; }

    /// <summary>Tests only: runs inside the transaction of a change after it rewrote saved searches.</summary>
    internal Action? AfterRewrite { get; set; }

    /// <summary>The id of the tag, which is created without a file when it is new.</summary>
    /// <exception cref="ArgumentException">The name is not canonical or there is no such group.</exception>
    public Task<long> EnsureTagAsync(TagRequest tag, CancellationToken ct)
    {
        Check(tag);
        return Task.Run(async () =>
        {
            using var linked = UntilClosed(ct);
            await _gate.WaitAsync(linked.Token).ConfigureAwait(false);
            long id;
            var created = false;
            try
            {
                try
                {
                    id = await _db.Writer.RunAsync((c, tx) =>
                    {
                        var (found, record) = Ensure(c, tx, tag, _clock.NowMs);
                        created = record is not null;
                        return found;
                    }, linked.Token).ConfigureAwait(false);
                }
                finally
                {
                    _index.Changed([], SetSource.Tags);
                }
            }
            finally
            {
                _gate.Release();
            }

            if (created) Raise(new TagsChanged([id], false, false));
            return id;
        });
    }

    private void Raise(TagsChanged change) => Listeners.Raise(Changed, change, "tag");

    private static void Check(TagRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Tag.Name);
        if (TagName.Canonical(request.Tag.Name) != request.Tag.Name)
            throw new ArgumentException($"'{request.Tag.Name}' is not a canonical tag name.", nameof(request));
    }

    private static (long Id, TagRecord? Created) Ensure(SqliteConnection c, SqliteTransaction tx, TagRequest request, long now)
    {
        var (group, name) = (request.Tag.Group, request.Tag.Name);
        if (Find(c, tx, group, name) is { } found) return (found, null);
        var display = TagName.Display(request.Display);
        if (display.Length == 0) display = name;
        using var cmd = c.Cmd("""
            INSERT INTO tags(group_id, name, sort_key, display, created_at)
            SELECT id, $name, $key, $display, $now FROM tag_groups WHERE name = $group RETURNING id
            """, tx).P("$group", group).P("$name", name).P("$key", TagName.SortKey(name)).P("$display", display).P("$now", now);
        var id = (long)(cmd.ExecuteScalar() ?? throw new ArgumentException($"There is no tag group '{group}'.", nameof(request)));
        return (id, new TagRecord(id, group, name, display, null, null, now));
    }

    private static long? Find(SqliteConnection c, SqliteTransaction tx, string group, string name)
    {
        using var cmd = c.Cmd("SELECT t.id FROM tags t JOIN tag_groups g ON g.id = t.group_id WHERE g.name = $group AND t.name = $name", tx)
            .P("$group", group).P("$name", name);
        return (long?)cmd.ExecuteScalar();
    }

    private static List<TagGroup> LoadGroups(SqliteConnection c, SqliteTransaction tx)
    {
        using var cmd = c.Cmd("SELECT id, name, display, color, position, built_in FROM tag_groups ORDER BY position, id", tx);
        using var r = cmd.ExecuteReader();
        var groups = new List<TagGroup>();
        while (r.Read())
            groups.Add(new TagGroup(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetInt32(4), r.GetInt64(5) != 0));
        return groups;
    }

    private static (TagGraph Graph, bool Broken) LoadRules(SqliteConnection c, SqliteTransaction tx)
    {
        var graph = RuleSet.TryBuild(
            Pairs(c, tx, "SELECT tag_id, target_id FROM tag_aliases"), Pairs(c, tx, "SELECT child_id, parent_id FROM tag_parents"));
        return (graph ?? TagGraph.Empty, graph is null);
    }

    private static List<(long, long)> Pairs(SqliteConnection c, SqliteTransaction tx, string sql)
    {
        using var cmd = c.Cmd(sql, tx);
        using var r = cmd.ExecuteReader();
        var pairs = new List<(long, long)>();
        while (r.Read()) pairs.Add((r.GetInt64(0), r.GetInt64(1)));
        return pairs;
    }
}
