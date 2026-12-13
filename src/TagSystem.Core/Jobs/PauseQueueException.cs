namespace TagSystem.Core.Jobs;

/// <summary>Thrown by a job handler to requeue its job and pause its job type (spec §9.1: disk full).</summary>
public sealed class PauseQueueException : Exception
{
    public PauseQueueException(string reason)
        : this(reason, null)
    {
    }

    /// <param name="reason">Why the queue pauses, such as <c>disk_full</c>.</param>
    /// <param name="innerException">The failure that made the handler pause, kept for diagnostics.</param>
    public PauseQueueException(string reason, Exception? innerException)
        : base(reason, innerException)
    {
        Reason = reason;
    }

    public string Reason { get; }
}
