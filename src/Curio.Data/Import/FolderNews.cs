using System.Diagnostics;
using Curio.Core.Folders;
using Curio.Data.Folders;
using Microsoft.Data.Sqlite;

namespace Curio.Data.Import;

/// <summary>What a commit did to the folders: whether it made one, and the folders it put the file into.</summary>
internal sealed record Placed(bool Tree, IReadOnlyList<long> Folders)
{
    public static readonly Placed Nowhere = new(false, []);
}

internal static class FolderPlacement
{
    /// <summary>
    /// Puts the file into each of these places, inside the commit that settles it: missing folders are made, and a place
    /// that was only a folder deleted since is passed over. Tell what is returned after the commit.
    /// </summary>
    public static Placed PlaceIn(SqliteConnection c, SqliteTransaction tx, IReadOnlyList<FolderTarget> targets, long file, long now)
    {
        if (targets.Count == 0) return Placed.Nowhere;
        var tree = false;
        var folders = new List<long>(targets.Count);
        foreach (var target in targets)
        {
            var folder = FolderRows.Ensure(c, tx, target, now, out var created);
            tree |= created;
            if (folder == 0) continue;
            FolderRows.Append(c, tx, folder, file, now);
            folders.Add(folder);
        }

        return new Placed(tree, folders);
    }
}

/// <summary>
/// Gathers what a long import did to the folders: the first is told at once, what follows at most once per
/// <see cref="Interval"/>, and <see cref="Flush"/> tells the rest. <paramref name="tell"/> must not block.
/// </summary>
internal sealed class FolderNews(Action<bool, IReadOnlyCollection<long>>? tell, Func<Func<TimeSpan, CancellationToken, Task>> delay)
{
    internal static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(250);

    private readonly Lock _lock = new();
    private readonly Lock _telling = new();   // Flush returns only once a telling under way is over
    private readonly CancellationTokenSource _stop = new();   // never disposed: a late Add still reads it
    private readonly HashSet<long> _folders = [];
    private bool _tree;
    private bool _waiting;
    private bool _stopped;

    /// <summary>Call after the commit that placed, never inside it.</summary>
    public void Add(Placed placed)
    {
        if (tell is null || (!placed.Tree && placed.Folders.Count == 0)) return;
        bool start, direct;
        lock (_lock)
        {
            _tree |= placed.Tree;
            _folders.UnionWith(placed.Folders);
            direct = _stopped;
            start = !direct && !_waiting;
            _waiting |= start;
        }

        if (direct) Tell();
        else if (start) _ = RunAsync();
    }

    public void Flush()
    {
        lock (_lock) _stopped = true;
        _stop.Cancel();
        Tell();
    }

    // Tells, then holds the window open; ends after a window in which nothing came.
    private async Task RunAsync()
    {
        try
        {
            while (true)
            {
                Tell();
                await delay()(Interval, _stop.Token).ConfigureAwait(false);
                lock (_lock)
                {
                    if (_tree || _folders.Count > 0) continue;
                    _waiting = false;
                    return;
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Flush tells the rest.
        }
    }

    private void Tell()
    {
        lock (_telling)
        {
            bool tree;
            long[] folders;
            lock (_lock)
            {
                if (!_tree && _folders.Count == 0) return;
                (tree, folders) = (_tree, [.. _folders]);
                _tree = false;
                _folders.Clear();
            }

            try
            {
                tell!(tree, folders);
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                Trace.TraceWarning($"Import: the folder changes could not be told: {e.Message}");
            }
        }
    }
}
