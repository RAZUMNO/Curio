using Curio.Core.Undo;

namespace Curio.Data.Folders;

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

    public List<MembershipRow> Added { get; } = [];
    public List<MembershipRow> Removed { get; } = [];

    public string Kind => kind;
    public int Files { get; private set; }

    public long Bytes =>
        40L * (Added.Count + Removed.Count)
        + 200L * (Created.Count + Deleted.Count + (Changed is null ? 0 : 2));

    public bool IsEmpty => Bytes == 0;

    /// <summary>The step is of the folders themselves.</summary>
    public bool Structure => Created.Count + Deleted.Count > 0 || Changed is not null;

    public Task<UndoResult> UndoAsync(IProgress<int>? progress, CancellationToken ct) => service.UndoAsync(this, progress, ct);

    /// <summary>Counts <see cref="Files"/>, off the UI thread, once the lists are full.</summary>
    public void Seal() => Files = Added.Concat(Removed).Select(r => r.File).Distinct().Count();
}
