namespace TagSystem.Core.Jobs;

public interface IJobStore
{
    Task<long> AddAsync(string type, string payload, int priority, long? batchId);
    Task<IReadOnlyList<long>> AddManyAsync(string type, IReadOnlyList<string> payloads, int priority, long? batchId);
    Task SetStateAsync(long id, JobState state, string? outcome = null, string? error = null);
    Task<IReadOnlyList<JobRecord>> LoadUnfinishedAsync();
    Task DeleteBatchAsync(long batchId);
}
