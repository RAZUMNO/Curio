namespace Curio.Core.Undo;

/// <summary>One edit of this session that can be undone.</summary>
public interface IUndoStep
{
    /// <summary>One of <see cref="UndoKinds"/>.</summary>
    string Kind { get; }

    int Files { get; }

    /// <summary>Roughly the memory the step holds, for the history's limit.</summary>
    long Bytes { get; }

    /// <summary>
    /// Puts back what the step changed, as far as it still exists. Progress counts files. When it throws, also because it
    /// was cancelled, a part may be undone already; running it again finishes the rest.
    /// </summary>
    Task<UndoResult> UndoAsync(IProgress<int>? progress, CancellationToken ct);
}

/// <param name="Restored">Files put back.</param>
/// <param name="Gone">Files or tags that no longer exist, and rules that can no longer be put back.</param>
/// <param name="NameTaken">A tag's old name is used by another tag by now, so nothing was changed.</param>
public sealed record UndoResult(int Restored, int Gone, bool NameTaken = false, bool Blocked = false);

public static class UndoKinds
{
    public const string TagsAdded = "tags_added";
    public const string TagsRemoved = "tags_removed";
    public const string Rating = "rating";
    public const string Archived = "archived";
    public const string Unarchived = "unarchived";
    public const string Trash = "trash";
    public const string TagRenamed = "tag_renamed";
    public const string TagMerged = "tag_merged";
    public const string TagDeleted = "tag_deleted";
    public const string RuleAdded = "rule_added";
    public const string RuleRemoved = "rule_removed";
    public const string GroupChanged = "group_changed";
    public const string TagsCleared = "tags_cleared";
}
