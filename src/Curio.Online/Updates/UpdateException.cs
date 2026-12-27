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
}

public sealed class UpdateException(UpdateProblem problem, Exception? inner = null) : Exception(problem.ToString(), inner)
{
    public UpdateProblem Problem { get; } = problem;
}
