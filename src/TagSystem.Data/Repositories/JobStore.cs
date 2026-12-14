using TagSystem.Core.Jobs;
using TagSystem.Core.Time;
using TagSystem.Data.Sql;

namespace TagSystem.Data.Repositories;

public sealed class JobStore(SqliteDatabase db, IClock clock) : IJobStore
{
    private static string S(JobState s) => s.ToString().ToLowerInvariant();

    public Task<long> AddAsync(string type, string payload, int priority, long? batchId) => db.Writer.RunAsync((c, tx) =>
    {
        using var cmd = c.Cmd("""
            INSERT INTO jobs(type,payload,state,priority,batch_id,created_at,updated_at)
            VALUES($t,$p,'queued',$pr,$b,$now,$now) RETURNING id
            """, tx).P("$t", type).P("$p", payload).P("$pr", priority).P("$b", batchId).P("$now", clock.NowMs);
        return (long)cmd.ExecuteScalar()!;
    });

    private const int AddManyChunk = 1000;
    private int _transactions;

    internal int TransactionsForTests => _transactions;

    public async Task<IReadOnlyList<long>> AddManyAsync(string type, IReadOnlyList<string> payloads, int priority, long? batchId)
    {
        var ids = new List<long>(payloads.Count);
        for (var start = 0; start < payloads.Count; start += AddManyChunk)
        {
            var first = start;
            var end = Math.Min(start + AddManyChunk, payloads.Count);
            var part = await db.Writer.RunAsync((c, tx) =>
            {
                Interlocked.Increment(ref _transactions);
                var chunk = new List<long>(end - first);
                using var cmd = c.Cmd("""
                    INSERT INTO jobs(type,payload,state,priority,batch_id,created_at,updated_at)
                    VALUES($t,$p,'queued',$pr,$b,$now,$now) RETURNING id
                    """, tx).P("$t", type).P("$p", "").P("$pr", priority).P("$b", batchId).P("$now", clock.NowMs);
                for (var i = first; i < end; i++)
                {
                    cmd.Parameters["$p"].Value = payloads[i];
                    chunk.Add((long)cmd.ExecuteScalar()!);
                }

                return chunk;
            });
            ids.AddRange(part);
        }

        return ids;
    }

    public Task SetStateAsync(long id, JobState state, string? outcome = null, string? error = null) => db.Writer.RunAsync((c, tx) =>
    {
        using var cmd = c.Cmd("""
            UPDATE jobs SET state=$s, outcome=coalesce($o,outcome), last_error=$e, updated_at=$now,
                   attempts = attempts + CASE WHEN $s='running' THEN 1 ELSE 0 END
            WHERE id=$id
            """, tx).P("$s", S(state)).P("$o", outcome).P("$e", error).P("$now", clock.NowMs).P("$id", id);
        return cmd.ExecuteNonQuery();
    });

    /// <summary>
    /// Replaces a job's payload: a long job saves where it got to, so after a restart <see cref="LoadUnfinishedAsync"/> hands
    /// it back with the point to resume from. Not part of <see cref="IJobStore"/>; the scheduler never changes a payload.
    /// </summary>
    public Task SetPayloadAsync(long id, string payload) => db.Writer.RunAsync((c, tx) =>
    {
        using var cmd = c.Cmd("UPDATE jobs SET payload=$p, updated_at=$now WHERE id=$id", tx)
            .P("$p", payload).P("$now", clock.NowMs).P("$id", id);
        return cmd.ExecuteNonQuery();
    });

    public Task<IReadOnlyList<JobRecord>> LoadUnfinishedAsync()
    {
        var list = new List<JobRecord>();
        using var c = db.OpenReader();
        using var cmd = c.Cmd("SELECT id,type,payload,state,outcome,priority,attempts,last_error,batch_id FROM jobs WHERE state IN ('queued','running') ORDER BY id");
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            list.Add(new JobRecord(r.GetInt64(0), r.GetString(1), r.GetString(2), Enum.Parse<JobState>(r.GetString(3), ignoreCase: true),
                r.GetStringOrNull(4), r.GetInt32(5), r.GetInt32(6), r.GetStringOrNull(7), r.GetInt64OrNull(8)));
        }

        return Task.FromResult<IReadOnlyList<JobRecord>>(list);
    }

    public Task DeleteBatchAsync(long batchId) => db.Writer.RunAsync((c, tx) =>
    {
        using var cmd = c.Cmd("DELETE FROM jobs WHERE batch_id=$b AND state='done'", tx).P("$b", batchId);
        return cmd.ExecuteNonQuery();
    });
}
