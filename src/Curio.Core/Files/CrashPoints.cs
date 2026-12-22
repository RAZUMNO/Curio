namespace Curio.Core.Files;

/// <summary>
/// Named points between write steps where tests simulate a crash (spec §9.2). Write paths call <see cref="Hit"/> between
/// their steps; when it throws, the code skips its cleanup, as a real crash would. The app uses <see cref="NoCrashPoints"/>.
/// </summary>
public interface ICrashPoints
{
    void Hit(string point);
}

public sealed class NoCrashPoints : ICrashPoints
{
    public static readonly NoCrashPoints Instance = new();

    private NoCrashPoints()
    {
    }

    public void Hit(string point)
    {
    }
}

/// <summary>Thrown by a test's <see cref="ICrashPoints"/> to stop the real code dead at <see cref="Point"/>.</summary>
public sealed class SimulatedCrashException(string point) : Exception(point)
{
    public string Point { get; } = point;
}

public static class CrashPoint
{
    public const string ImportAfterStage = "import.after-stage";
    public const string ImportAfterCommit = "import.after-commit";
    public const string ImportAfterRename = "import.after-rename";

    /// <summary>Import step 5 or 7: a live match was read on a reader snapshot; the commit that re-reads it is not queued yet.</summary>
    public const string ImportBeforeMatchCommit = "import.before-match-commit";
    public const string ReviewImportAfterCommit = "review.import-after-commit";
    public const string TrashAfterDb = "trash.after-db";
    public const string RestoreAfterDb = "restore.after-db";

    /// <summary>Export: the names are planned (hit at every start of the job); nothing is written.</summary>
    public const string ExportAfterPlan = "export.after-plan";

    /// <summary>Export: a copy is written and verified under its temporary name, not yet renamed.</summary>
    public const string ExportAfterCopy = "export.after-copy";

    /// <summary>Export: a file has its final name; its text file and its outcome are not written.</summary>
    public const string ExportAfterRename = "export.after-rename";

    /// <summary>Export: the text file is dealt with; the outcome is not recorded.</summary>
    public const string ExportAfterText = "export.after-text";
    public const string PurgeAfterCommit = "purge.after-commit";

    /// <summary>Files-root move: the target is recorded as pending; nothing is copied yet.</summary>
    public const string MoveAfterPending = "move.after-pending";

    /// <summary>Files-root move: a copy is written and verified under its temporary name, not yet renamed to its final one.</summary>
    public const string MoveAfterTemp = "move.after-temp";

    /// <summary>A files-root move marked its target.</summary>
    public const string MoveAfterTargetMarker = "move.after-target-marker";

    /// <summary>A files-root move wrote its id into the old root's mark; it has not switched.</summary>
    public const string MoveAfterOldMarker = "move.after-old-marker";

    /// <summary>After the switch, the new root's mark no longer names the move.</summary>
    public const string MoveAfterTargetUnmarked = "move.after-target-unmarked";

    /// <summary>The cleanup forgot the old root; its mark is still there.</summary>
    public const string MoveAfterCleanupKey = "move.after-cleanup-key";

    /// <summary>Files-root move: one more file is in place under the new root (hit once per file).</summary>
    public const string MoveAfterFile = "move.after-file";

    /// <summary>Files-root move: the switch to the new root is committed; the old copies are not deleted yet.</summary>
    public const string MoveAfterSwitch = "move.after-switch";

    /// <summary>After a restore: rows that were not really trashed are live again; nothing else is done.</summary>
    public const string RestoreReconcileAfterRevive = "restore-reconcile.after-revive";

    /// <summary>After a restore: one more file of <c>.staging</c> or <c>.trash</c> is settled (hit once per file).</summary>
    public const string RestoreReconcileAfterStray = "restore-reconcile.after-stray";

    /// <summary>After a restore: everything is settled; the mark is still there.</summary>
    public const string RestoreReconcileBeforeDone = "restore-reconcile.before-done";

    /// <summary>Files-root move: one more old copy is deleted (hit once per file).</summary>
    public const string MoveAfterDelete = "move.after-delete";
}
