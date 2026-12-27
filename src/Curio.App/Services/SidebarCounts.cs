using System.Diagnostics;
using Curio.Core.Search;
using Curio.Data.Folders;
using Curio.Data.Import;
using Curio.Data.Queries;
using Curio.Data.Search;
using Curio.Data.Tags;

namespace Curio.App.Services;

/// <summary>What the sidebar and the header show. Complete each time: a listener never has to merge.</summary>
/// <param name="Places">Null until they were read once.</param>
/// <param name="Folders">The number at each folder; empty until read once.</param>
/// <param name="Smart">The number at each smart folder that was counted.</param>
/// <param name="Covers">The newest file of a folder or the first of a smart folder, by its id; absent: none, or not read.</param>
public sealed record SidebarNumbers(
    PlaceCounts? Places, IReadOnlyDictionary<long, int> Folders, IReadOnlyDictionary<long, int> Smart,
    IReadOnlyDictionary<long, long> Covers);

/// <summary>
/// Reads the sidebar's numbers and covers off the UI thread, and again after every change: at once after a quiet time, then
/// at most once per <see cref="Gap"/>, and never losing the last change. Places, folders and covers are read first; the
/// smart folders follow one at a time, while no search, edit or import runs. A count gives way when such work starts or
/// anything is due, and is done later. One runner; <see cref="DisposeAsync"/> stops it and waits.
/// <para>
/// It hears of changes from three places: <see cref="Curio.Data.Sql.WriteQueue.CountedRowsWritten"/> (every writer of files
/// and tags), <see cref="Curio.Data.Tags.TagService.Changed"/> (rules and names, told after the search's index) and
/// <see cref="FolderService.Changed"/> (folders, their files and smart folders, an import's included).
/// </para>
/// </summary>
/// <param name="delay">Waits (<see cref="Task.Delay(TimeSpan, CancellationToken)"/> in the app; tests control time).</param>
public sealed class SidebarCounts(LibraryHost host, Func<TimeSpan, CancellationToken, Task> delay) : IAsyncDisposable
{
    public static readonly TimeSpan Gap = TimeSpan.FromMilliseconds(250);

    /// <summary>How often a running count looks whether it must give way.</summary>
    private static readonly TimeSpan Look = TimeSpan.FromMilliseconds(20);

    [Flags]
    private enum Due
    {
        None = 0,
        Places = 1,
        Folders = 2,
        Covers = 4,       // all covers on screen: what they show may have changed
        NewCovers = 8,    // only those not read yet
    }

    private readonly Lock _lock = new();
    private readonly CancellationTokenSource _closing = new();   // never disposed: a late event still looks at it

    // All under the lock.
    private Due _due;
    private Due _failed;                                  // read again with the next change
    private readonly HashSet<long> _smartDue = [];
    private readonly HashSet<long> _smartFailed = [];
    private bool _allSmartDue;
    private long _noted;                                  // changes so far
    private bool _started;
    private bool _running;
    private Task _work = Task.CompletedTask;
    private bool _withSubfolders = true;
    private long[] _wanted = [];
    private long[] _wantedSmart = [];
    private readonly HashSet<long> _known = [];           // the folders whose cover was read and still holds
    private readonly Dictionary<long, SmartSearch> _searches = [];   // the smart folders as last heard of

    // The runner's own.
    private SidebarNumbers? _current;                     // read by anyone
    private PlaceCounts? _places;
    private IReadOnlyDictionary<long, int> _folders = new Dictionary<long, int>();
    private readonly Dictionary<long, long> _covers = [];
    private readonly Dictionary<long, int> _smart = [];
    private readonly Dictionary<long, long> _smartCovers = [];

    /// <summary>Test seam: runs in the count of a smart folder, with the token the count stops on.</summary>
    internal Func<CancellationToken, Task>? CountingForTests { get; set; }

    /// <summary>The numbers raised last, also when nothing listened. Subscribe, then read it; null before the first.</summary>
    public SidebarNumbers? Current => Volatile.Read(ref _current);

    /// <summary>Raised on a worker thread.</summary>
    public event Action<SidebarNumbers>? Changed;

    /// <summary>A folder's number and cover count its subfolders' files too.</summary>
    public bool WithSubfolders
    {
        get
        {
            lock (_lock) return _withSubfolders;
        }
        set
        {
            lock (_lock)
            {
                if (_withSubfolders == value) return;
                _withSubfolders = value;
                Note(Due.Folders | Due.Covers);
            }
        }
    }

    /// <summary>Test seam: how many listen for the numbers.</summary>
    internal int Listeners => Changed?.GetInvocationList().Length ?? 0;

    /// <summary>Completes when nothing is being read or waiting to be.</summary>
    internal Task WhenIdle
    {
        get
        {
            lock (_lock) return _work;
        }
    }

    /// <summary>Subscribes and reads everything. The first call only.</summary>
    public void Start()
    {
        lock (_lock)
        {
            if (_started || _closing.IsCancellationRequested) return;
            _started = true;
            host.Session.Db.Writer.CountedRowsWritten += FilesChanged;
            host.Tags.Changed += OnTagsChanged;
            host.Folders.Changed += OnFoldersChanged;
            foreach (var smart in host.Folders.Smart) _searches[smart.Id] = smart.Search;
        }

        FilesChanged();
    }

    /// <summary>Files or tags changed: everything is read again.</summary>
    public void FilesChanged()
    {
        lock (_lock)
        {
            _allSmartDue = true;
            Note(Due.Places | Due.Folders | Due.Covers);
        }
    }

    /// <summary>Folders or the files in them changed.</summary>
    public void FoldersChanged()
    {
        lock (_lock)
        {
            _allSmartDue = true;   // any of them may ask for a folder
            Note(Due.Folders | Due.Covers);
        }
    }

    /// <summary>These smart folders are new, saved anew or gone; null: any may be.</summary>
    public void SmartChanged(IReadOnlyCollection<long>? ids)
    {
        if (ids is { Count: 0 }) return;
        lock (_lock)
        {
            if (ids is null) _allSmartDue = true;
            else _smartDue.UnionWith(ids);
            Note(Due.None);
        }
    }

    /// <summary>
    /// The rows on screen: the covers of <paramref name="folders"/> are read, and <paramref name="smart"/> are counted
    /// before the other smart folders (their covers come with the count). Cheap when nothing is new.
    /// </summary>
    public void Want(IReadOnlyCollection<long> folders, IReadOnlyCollection<long> smart)
    {
        ArgumentNullException.ThrowIfNull(folders);
        ArgumentNullException.ThrowIfNull(smart);
        lock (_lock)
        {
            _wanted = [.. folders];
            _wantedSmart = [.. smart];
            if (_wanted.All(_known.Contains)) return;
            _due |= Due.NewCovers;
            Run();
        }
    }

    public async ValueTask DisposeAsync()
    {
        Task work;
        lock (_lock)
        {
            _closing.Cancel();
            work = _work;
            if (_started)
            {
                host.Session.Db.Writer.CountedRowsWritten -= FilesChanged;
                host.Tags.Changed -= OnTagsChanged;
                host.Folders.Changed -= OnFoldersChanged;
            }
        }

        await work.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
    }

    private void OnTagsChanged(TagsChanged change) => FilesChanged();

    private void OnFoldersChanged(FoldersChanged change)
    {
        if (change.Tree || change.Files.Count > 0) FoldersChanged();
        if (!change.Smart) return;
        var changed = new List<long>();
        lock (_lock)
        {
            var now = host.Folders.Smart;
            foreach (var smart in now)
            {
                if (!_searches.TryGetValue(smart.Id, out var search) || search != smart.Search) changed.Add(smart.Id);
                _searches[smart.Id] = smart.Search;
            }

            foreach (var gone in _searches.Keys.Except(now.Select(s => s.Id)).ToList())
            {
                _searches.Remove(gone);
                changed.Add(gone);
            }
        }

        SmartChanged(changed);
    }

    // Under the lock: something changed, so what could not be read before is tried again too.
    private void Note(Due due)
    {
        _noted++;
        _due |= due | _failed;
        _failed = Due.None;
        _smartDue.UnionWith(_smartFailed);
        _smartFailed.Clear();
        Run();
    }

    // Under the lock.
    private void Run()
    {
        if (!_started || _running || _closing.IsCancellationRequested) return;
        _running = true;
        _work = Task.Run(RunAsync);
    }

    private async Task RunAsync()
    {
        var ct = _closing.Token;
        try
        {
            while (true)
            {
                Due due;
                long noted;
                lock (_lock)
                {
                    due = _due;
                    noted = _noted;
                    _due = Due.None;
                    if (due.HasFlag(Due.Covers)) _known.Clear();
                    ExpandSmart();   // without a smart folder there is nothing to stay for
                    if (due == Due.None && _smartDue.Count == 0)
                    {
                        _running = false;
                        return;
                    }
                }

                if (due != Due.None) await ReadAsync(due, noted, ct).ConfigureAwait(false);
                else await CountSmartAsync(ct).ConfigureAwait(false);   // only after a gap without a change
                await delay(Gap, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // closing
        }
    }

    private async Task ReadAsync(Due due, long noted, CancellationToken ct)
    {
        try
        {
            var db = host.Session.Db;
            var tree = host.Folders.Tree;
            bool withSubfolders;
            long[] covers;
            lock (_lock)
            {
                if (due.HasFlag(Due.Covers)) DropUnwanted();
                withSubfolders = _withSubfolders;
                covers = (due & (Due.Covers | Due.NewCovers)) != 0 ? [.. _wanted.Where(f => !_known.Contains(f))] : [];
            }

            if (due.HasFlag(Due.Places)) _places = await LibraryCounts.PlacesAsync(db, ct).ConfigureAwait(false);
            if (due.HasFlag(Due.Folders))
                _folders = await LibraryCounts.FoldersAsync(db, tree, withSubfolders, ct).ConfigureAwait(false);
            if (covers.Length > 0)
            {
                var found = await LibraryCounts.CoversAsync(db, tree, covers, withSubfolders, ct).ConfigureAwait(false);
                lock (_lock)
                {
                    foreach (var folder in covers)
                    {
                        if (found.TryGetValue(folder, out var file)) _covers[folder] = file;
                        else _covers.Remove(folder);
                        _known.Add(folder);
                    }
                }
            }

            foreach (var gone in _covers.Keys.Where(f => tree.Get(f) is null).ToList()) _covers.Remove(gone);
            Raise(ct);
        }
        catch (Exception e) when (e is not (OperationCanceledException or OutOfMemoryException))
        {
            Trace.TraceWarning($"The sidebar's numbers could not be read: {e}");
            lock (_lock)
            {
                if (_noted == noted) _failed |= due;
                else _due |= due;
            }
        }
    }

    private async Task CountSmartAsync(CancellationToken ct)
    {
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            long id;
            long noted;
            lock (_lock)
            {
                // A change is read first: what is counted now would be counted again.
                if (_due != Due.None || _allSmartDue || _smartDue.Count == 0 || UsersWorkRuns()) return;
                id = _wantedSmart.Where(_smartDue.Contains).Append(_smartDue.First()).First();
                _smartDue.Remove(id);
                noted = _noted;
            }

            using var givesWay = CancellationTokenSource.CreateLinkedTokenSource(ct);
            try
            {
                var smart = host.Folders.Smart.FirstOrDefault(s => s.Id == id);
                int? count = null;
                long? cover = null;
                if (smart is not null)
                {
                    // The work may start while the statements run, so someone has to look meanwhile.
                    await using var watch = new Timer(_ =>
                    {
                        if (MustGiveWay(noted)) givesWay.Cancel();
                    }, null, Look, Look);
                    (count, cover) = await CountAsync(smart.Search, () => MustGiveWay(noted), givesWay).ConfigureAwait(false);
                }

                if (count is { } n) _smart[id] = n;
                else _smart.Remove(id);
                if (cover is { } file) _smartCovers[id] = file;
                else _smartCovers.Remove(id);
                Raise(ct);
            }
            catch (Exception e) when (e is not OutOfMemoryException && givesWay.IsCancellationRequested && !ct.IsCancellationRequested)
            {
                lock (_lock) _smartDue.Add(id);
                return;
            }
            catch (Exception e) when (e is not (OperationCanceledException or OutOfMemoryException))
            {
                Trace.TraceWarning($"Smart folder {id} could not be counted: {e}");
                lock (_lock)
                {
                    if (_noted == noted) _smartFailed.Add(id);
                    else _smartDue.Add(id);
                }
            }
        }
    }

    private bool MustGiveWay(long noted)
    {
        lock (_lock) return _noted != noted || _due != Due.None || UsersWorkRuns();
    }

    // Under the lock: covers are due, so one that is not asked for now may be of a file that is no longer shown.
    private void DropUnwanted()
    {
        foreach (var folder in _covers.Keys.Except(_wanted).ToList()) _covers.Remove(folder);
        // Only those that will be counted again: the others still hold.
        foreach (var smart in _smartCovers.Keys.Where(_smartDue.Contains).Except(_wantedSmart).ToList()) _smartCovers.Remove(smart);
    }

    // Under the lock.
    private void ExpandSmart()
    {
        if (!_allSmartDue) return;
        _allSmartDue = false;
        _smartDue.UnionWith(host.Folders.Smart.Select(s => s.Id));
        _smartDue.UnionWith(_smart.Keys);   // those that are gone
    }

    private bool UsersWorkRuns() =>
        host.Maintenance.ActiveSearches > 0 || host.Scheduler.IsActive(ImportPipeline.JobType)
        || host.Tags.IsBusy || host.Folders.IsBusy;

    // What opening it would show: its text, view and sort. Nulls when its text has an error: then it shows nothing of its own.
    private async Task<(int? Count, long? First)> CountAsync(SmartSearch search, Func<bool> mustGiveWay, CancellationTokenSource givesWay)
    {
        var ct = givesWay.Token;
        var groups = host.Tags.Groups.Where(g => g.Name.Length > 0).Select(g => g.Name).ToHashSet(StringComparer.Ordinal);
        var parsed = SearchParser.Parse(search.Text, DateTimeOffset.Now, TimeZoneInfo.Local, new SearchVocabulary(groups));
        if (parsed.Chips.Any(c => c.ErrorCode is not null)) return (null, null);
        // A folder's own order is of no saved search: without a folder there is none.
        var sort = search.Sort.Key == SortKey.FolderOrder ? SortOrder.Default : search.Sort;
        // An index of its own that keeps nothing: the counts must not push the sets of the user's searches out of the cache.
        var index = new TagIndex(host.Session.Db, capBytes: 0) { Graph = host.TagIndex.Graph, Folders = host.TagIndex.Folders };
        var engine = new SearchEngine(host.Session.Db, index);
        if (CountingForTests is { } hook) await hook(ct).ConfigureAwait(false);
        var count = 0;
        long? first = null;
        var request = new SearchRequest(parsed.Query, search.View, sort);
        await foreach (var chunk in engine.StreamIdsAsync(request, ct).ConfigureAwait(false))
        {
            if (count == 0 && chunk.Length > 0) first = chunk[0];
            count += chunk.Length;
            if (mustGiveWay()) await givesWay.CancelAsync().ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
        }

        return (count, first);
    }

    private void Raise(CancellationToken ct)
    {
        if (ct.IsCancellationRequested) return;
        var covers = new Dictionary<long, long>(_covers);
        foreach (var (id, file) in _smartCovers) covers[id] = file;
        var numbers = new SidebarNumbers(_places, _folders, new Dictionary<long, int>(_smart), covers);
        Volatile.Write(ref _current, numbers);
        if (Changed is not { } changed) return;
        foreach (var listener in changed.GetInvocationList())
        {
            try
            {
                ((Action<SidebarNumbers>)listener)(numbers);
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                Trace.TraceWarning($"A listener of the sidebar's numbers failed: {e}");
            }
        }
    }
}
