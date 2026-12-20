namespace TagSystem.Core.Jobs;

public interface IJobStore
{
    Task<long> AddAsync(string type, string payload, int priority, long? batchId);

    /// <summary>Adds the jobs in one transaction per 1,000 and returns their ids in payload order.</summary>
    Task<IReadOnlyList<long>> AddManyAsync(string type, IReadOnlyList<string> payloads, int priority, long? batchId);

    /// <summary>Sets the state. A null outcome keeps the stored one; the error replaces the stored one; moving to Running counts an attempt.</summary>
    Task SetStateAsync(long id, JobState state, string? outcome = null, string? error = null);

    /// <summary>Jobs in state Queued or Running, by id.</summary>
    Task<IReadOnlyList<JobRecord>> LoadUnfinishedAsync();

    /// <summary>Deletes the batch's finished jobs (Done, Failed and Cancelled: its report was dismissed); Queued and Running jobs stay (spec §4).</summary>
    Task DeleteBatchAsync(long batchId);
}
