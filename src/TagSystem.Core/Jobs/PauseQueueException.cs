namespace TagSystem.Core.Jobs;

/// <summary>Thrown by a job handler to requeue its job and pause its job type (spec §9.1: disk full).</summary>
public sealed class PauseQueueException(string reason) : Exception(reason)
{
    public string Reason { get; } = reason;
}
