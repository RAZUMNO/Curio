namespace TagSystem.Core.Jobs;

public enum JobState { Queued, Running, Done, Failed, Cancelled }

public sealed record JobRecord(long Id, string Type, string Payload, JobState State, string? Outcome,
    int Priority, int Attempts, string? LastError, long? BatchId);

public delegate Task<string?> JobHandler(JobRecord job, IProgress<double> progress, CancellationToken ct);
