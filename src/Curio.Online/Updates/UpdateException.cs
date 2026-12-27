namespace Curio.Online.Updates;

/// <summary>Why looking for, getting or installing a new version did not work.</summary>
public enum UpdateProblem
{
    Offline,
    Limit,
    Server,
    Unreadable,
    NotSigned,
    Damaged,
    DiskFull,
    Disk,
    NotInstalled,

    /// <summary>Another Curio of this program folder runs or works on the download, or the update program already runs.</summary>
    InUse,
}

public sealed class UpdateException(UpdateProblem problem, Exception? inner = null) : Exception(problem.ToString(), inner)
{
    public UpdateProblem Problem { get; } = problem;

    /// <summary>What a file could not be read or written for.</summary>
    // ERROR_DISK_FULL, ERROR_HANDLE_DISK_FULL, and ENOSPC, which .NET on Unix puts in HResult as it is.
    public static UpdateException OfFile(Exception e) => new(
        e is IOException && e.HResult is unchecked((int)0x80070070) or unchecked((int)0x80070027) or 28
            ? UpdateProblem.DiskFull
            : UpdateProblem.Disk,
        e);
}
