using Curio.Core.Undo;

namespace Curio.Data.Folders;

/// <summary>
/// A file that a reorder moved or a removal took: its old position, and up to <see cref="Neighbours"/> of the files it
/// came after that stayed, nearest first (none: it was at the start). Files of one run share the array.
/// </summary>
internal readonly record struct OrderRow(long File, long[] After, long Position)
{
    public const int Neighbours = 8;
}

/// <summary>
/// The exact rows one folder step made, deleted and changed. A step of the folders themselves is undone in one
/// transaction; one of files in folders in chunks, and running it again finishes it.
/// </summary>
internal sealed class FolderDelta(FolderService service, string kind) : IUndoStep
{
    public List<FolderRow> Created { get; } = [];

    /// <summary>A deleted tree, every folder after its parent.</summary>
    public List<FolderRow> Deleted { get; } = [];

    /// <summary>A renamed or moved folder as it was and as the step left it.</summary>
    public (FolderRow Old, FolderRow New)? Changed { get; set; }

    /// <summary>The path of a renamed or moved folder before the step, where the step rewrote the saved texts.</summary>
    public IReadOnlyList<string>? PathBefore { get; set; }

    public SmartRow? SmartCreated { get; set; }
    public SmartRow? SmartDeleted { get; set; }

    /// <summary>A renamed, moved or updated smart folder as it was and as the step left it.</summary>
    public (SmartRow Old, SmartRow New)? SmartChanged { get; set; }

    /// <summary>The saved texts that a rename or a move of a folder wrote anew.</summary>
    public List<QueryChange> Queries { get; } = [];

    public List<MembershipRow> Added { get; } = [];
    public List<MembershipRow> Removed { get; } = [];

    /// <summary>The folder whose own order was changed, or out of which files were removed.</summary>
    public long Folder { get; set; }

    /// <summary>The moved files in the order they had.</summary>
    public List<OrderRow> Moved { get; } = [];

    /// <summary>The old places of the files that stayed, where the move numbered the whole folder again.</summary>
    public List<(long File, long Position)> Renumbered { get; } = [];

    /// <summary>The folder's files and places as the move left them (<see cref="FolderRows.Fingerprint"/>).</summary>
    public byte[] Left { get; set; } = [];

    /// <summary>
    /// The folder's order stamp (see <see cref="FolderService"/>) before the step and after it; a removal has only the
    /// one it was made under.
    /// </summary>
    public long StampBefore { get; set; }
    public long StampAfter { get; set; }

    public string Kind => kind;
    public int Files { get; private set; }

    public long Bytes =>
        40L * (Added.Count + Removed.Count)
        + 40L * Moved.Count + 16L * Renumbered.Count + Left.Length
        + _neighbours
        + 200L * (Created.Count + Deleted.Count + (Changed is null ? 0 : 2))
        + Queries.Sum(q => 100L + 2L * (q.Old.Length + q.New.Length))
        + (SmartCreated is { } created ? Size(created) : 0)
        + (SmartDeleted is { } deleted ? Size(deleted) : 0)
        + (SmartChanged is var (old, set) ? Size(old) + Size(set) : 0);

    private static long Size(SmartRow row) => 200L + 2L * row.Query.Length;

    public bool IsEmpty => Bytes == 0;

    /// <summary>The step is of the folders themselves.</summary>
    public bool Structure => Created.Count + Deleted.Count > 0 || Changed is not null;

    /// <summary>The step is of a smart folder itself.</summary>
    public bool OfSmart => SmartCreated is not null || SmartDeleted is not null || SmartChanged is not null;

    public Task<UndoResult> UndoAsync(IProgress<int>? progress, CancellationToken ct) => service.UndoAsync(this, progress, ct);

    /// <summary>Counts <see cref="Files"/>, off the UI thread, once the lists are full.</summary>
    public void Seal()
    {
        Files = Added.Concat(Removed).Select(r => r.File).Concat(Moved.Select(m => m.File)).Distinct().Count();
        var runs = Moved.Select(m => m.After).Concat(Removed.Select(r => r.After).OfType<long[]>()).Distinct();   // by reference
        _neighbours = runs.Sum(run => 24L + 8L * run.Length);
    }

    private long _neighbours;
}
