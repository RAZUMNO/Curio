namespace TagSystem.Core.Files;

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
    public const string ReviewImportAfterCommit = "review.import-after-commit";
    public const string TrashAfterDb = "trash.after-db";
    public const string RestoreAfterDb = "restore.after-db";
    public const string PurgeAfterCommit = "purge.after-commit";
}
