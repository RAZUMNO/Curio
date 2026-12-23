using Curio.Core.Folders;
using Curio.Core.Search;
using Curio.Core.Tags;
using Curio.Data.Sql;
using Microsoft.Data.Sqlite;

namespace Curio.Data.Tags;

/// <summary>What a set in the index holds: a tag's files, a folder's own files, or the files a term's own SQL finds (a pattern, a rating, a count).</summary>
public abstract record SetKey
{
    public sealed record Tag(long Id) : SetKey;

    public sealed record Folder(long Id) : SetKey;

    /// <param name="Sql">Returns ascending distinct file ids; built from enums only, values are in <paramref name="Value"/> ($v).</param>
    public sealed record Query(SetSource Source, string Sql, string Value) : SetKey;
}

/// <summary>What a query set is made from, and so which change drops it.</summary>
public enum SetSource { Tags, Counts, Ratings, Status, Folders }

/// <summary>
/// The file sets the search reads, cached up to <paramref name="capBytes"/>. Safe from any thread. Whoever commits a change
/// tells it through <see cref="Changed"/>.
/// </summary>
public sealed class TagIndex(SqliteDatabase db, long capBytes = 64L << 20)
{
    private const int Tries = 4;
    private readonly Lock _gate = new();
    private readonly Dictionary<SetKey, LinkedListNode<(SetKey Key, FileSet Set)>> _sets = [];
    private readonly LinkedList<(SetKey Key, FileSet Set)> _recent = new();   // most recently used first
    private readonly Dictionary<SetKey, long> _keyChanged = [];               // tag or folder → the change that touched it last
    private readonly long[] _sourceChanged = new long[Enum.GetValues<SetSource>().Length];
    private long _change;
    private long _bytes;
    private volatile TagGraph _graph = TagGraph.Empty;
    private volatile FolderTree _folders = FolderTree.Empty;

    /// <summary>Tests only: runs after a load off the writer has read its rows, before they are stored.</summary>
    internal Action? Loaded { get; set; }

    public TagGraph Graph
    {
        get => _graph;
        set => _graph = value;
    }

    /// <summary>
    /// The folders, as <c>FolderService</c> last read them. Setting it drops no set: a set made from the tree must have the
    /// folder ids it took from it in its key.
    /// </summary>
    public FolderTree Folders
    {
        get => _folders;
        set => _folders = value;
    }

    public long Bytes { get { lock (_gate) return _bytes; } }

    /// <summary>The sets of <paramref name="keys"/> as of one moment: no committed change that was told to the index lies between them.</summary>
    /// <remarks>Never call it from inside <see cref="WriteQueue.RunAsync"/>: its last try reads on the writer and would wait for itself.</remarks>
    public Task<IReadOnlyDictionary<SetKey, FileSet>> GetAsync(IReadOnlyCollection<SetKey> keys, CancellationToken ct) =>
        GetAsync(keys, keep: true, ct);

    /// <summary>
    /// As <see cref="GetAsync(IReadOnlyCollection{SetKey}, CancellationToken)"/> for background work: uses cached sets,
    /// but neither adds a set to the cache nor counts as a use of one, so that it pushes out nothing the search needs.
    /// </summary>
    internal Task<IReadOnlyDictionary<SetKey, FileSet>> ReadAsync(IReadOnlyCollection<SetKey> keys, CancellationToken ct) =>
        GetAsync(keys, keep: false, ct);

    private async Task<IReadOnlyDictionary<SetKey, FileSet>> GetAsync(IReadOnlyCollection<SetKey> keys, bool keep, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(keys);
        for (var attempt = 1; ; attempt++)
        {
            var found = new Dictionary<SetKey, FileSet>();
            var missing = new List<SetKey>();
            long since;
            lock (_gate)
            {
                since = _change;
                foreach (var key in keys)
                {
                    if (!_sets.TryGetValue(key, out var node)) missing.Add(key);
                    else
                    {
                        found[key] = node.Value.Set;
                        if (!keep) continue;
                        _recent.Remove(node);
                        _recent.AddFirst(node);
                    }
                }
            }

            if (missing.Count == 0) return found;
            // The last try reads all of them on the writer, where no commit can come between, so changes cannot put it off again.
            if (attempt == Tries)
            {
                return await db.Writer.RunAsync((c, tx) =>
                {
                    foreach (var (key, set) in Load(c, tx, keys, ct)) found[key] = set;
                    return found;
                }, ct).ConfigureAwait(false);
            }

            var loaded = await Task.Run(() =>
            {
                using var c = db.OpenReader();
                using var tx = c.BeginTransaction(deferred: true);   // one snapshot for all of them
                var sets = Load(c, tx, missing, ct);
                Loaded?.Invoke();
                return sets;
            }, ct).ConfigureAwait(false);
            lock (_gate)
            {
                if (keys.Any(k => ChangedSince(k, since))) continue;
                foreach (var (key, set) in loaded)
                {
                    found[key] = set;
                    if (keep) Store(key, set);
                }

                return found;
            }
        }
    }

    /// <summary>
    /// Loads the sets of the tags used last, then of those on most files, while they fit into <paramref name="bytes"/>.
    /// Awaits <paramref name="between"/> before each tag: the App waits there while imports or searches run.
    /// </summary>
    public Task WarmUpAsync(long bytes, Func<CancellationToken, Task> between, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(between);
        return Task.Run(async () =>
        {
            var tags = new List<(long Id, long Files)>();
            long dense;
            using (var c = db.OpenReader())
            {
                using (var cmd = c.Cmd("SELECT ifnull(max(id), 0) / 8 + 8 FROM files")) dense = (long)cmd.ExecuteScalar()!;
                using (var cmd = c.Cmd("""
                    SELECT id, file_count FROM tags WHERE file_count > 0
                     ORDER BY last_used IS NULL, last_used DESC, file_count DESC, id
                    """))
                using (var r = cmd.ExecuteReader())
                {
                    while (r.Read()) tags.Add((r.GetInt64(0), r.GetInt64(1)));
                }
            }

            var loaded = 0L;
            foreach (var (id, files) in tags)
            {
                if (64 + Math.Min(files * 4, dense) > bytes - loaded) continue;   // the most its set can take; a smaller one may still fit
                await between(ct).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                var key = new SetKey.Tag(id);
                loaded += (await GetAsync([key], ct).ConfigureAwait(false))[key].Bytes;
            }
        }, ct);
    }

    /// <summary>Tests only: whether the set of <paramref name="key"/> is in the cache.</summary>
    internal bool IsCached(SetKey key)
    {
        lock (_gate) return _sets.ContainsKey(key);
    }

    /// <summary>Told after every commit that touched tag rows, counts, ratings or states. In any order, from any thread.</summary>
    public void Changed(IReadOnlyCollection<long> tags, params ReadOnlySpan<SetSource> sources)
    {
        ArgumentNullException.ThrowIfNull(tags);
        lock (_gate)
        {
            _change++;
            foreach (var tag in tags) Touch(new SetKey.Tag(tag));
            foreach (var source in sources) Touch(source);
        }
    }

    /// <summary>
    /// Told after every commit that changed which files are in these folders, or the folders themselves (an empty list:
    /// only what is made from all folders). In any order, from any thread.
    /// </summary>
    public void FoldersChanged(IReadOnlyCollection<long> folders)
    {
        ArgumentNullException.ThrowIfNull(folders);
        lock (_gate)
        {
            _change++;
            foreach (var folder in folders) Touch(new SetKey.Folder(folder));
            Touch(SetSource.Folders);
        }
    }

    private void Touch(SetKey key)
    {
        _keyChanged[key] = _change;
        Drop(key);
    }

    private void Touch(SetSource source)
    {
        _sourceChanged[(int)source] = _change;
        foreach (var key in _sets.Keys.Where(k => k is SetKey.Query q && q.Source == source).ToList()) Drop(key);
    }

    private bool ChangedSince(SetKey key, long since) => key is SetKey.Query query
        ? _sourceChanged[(int)query.Source] > since
        : _keyChanged.TryGetValue(key, out var at) && at > since;

    private void Store(SetKey key, FileSet set)
    {
        Drop(key);
        if (set.Bytes > capBytes) return;
        _sets[key] = _recent.AddFirst((key, set));
        _bytes += set.Bytes;
        while (_bytes > capBytes) Drop(_recent.Last!.Value.Key);
    }

    private void Drop(SetKey key)
    {
        if (!_sets.Remove(key, out var node)) return;
        _recent.Remove(node);
        _bytes -= node.Value.Set.Bytes;
    }

    private static List<(SetKey, FileSet)> Load(SqliteConnection c, SqliteTransaction tx, IReadOnlyCollection<SetKey> keys, CancellationToken ct)
    {
        var loaded = new List<(SetKey, FileSet)>();
        var ids = new List<long>();
        foreach (var key in keys)
        {
            ct.ThrowIfCancellationRequested();
            ids.Clear();
            var (sql, value) = key switch
            {
                SetKey.Tag tag => ("SELECT DISTINCT file_id FROM file_tags WHERE tag_id = $v ORDER BY file_id", (object)tag.Id),
                SetKey.Folder folder => ("SELECT file_id FROM folder_files WHERE folder_id = $v ORDER BY file_id", folder.Id),
                SetKey.Query query => (query.Sql, query.Value),
                _ => throw new ArgumentException($"Unknown set {key.GetType().Name}.", nameof(keys)),
            };
            using var cmd = c.Cmd(sql, tx).P("$v", value);
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                if ((ids.Count & 0xFFFF) == 0xFFFF) ct.ThrowIfCancellationRequested();
                ids.Add(r.GetInt64(0));
            }

            loaded.Add((key, FileSet.FromSorted(ids)));
        }

        return loaded;
    }
}
