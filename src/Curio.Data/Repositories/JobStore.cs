using System.Globalization;
using Microsoft.Data.Sqlite;
using Curio.Core.Jobs;
using Curio.Core.Time;
using Curio.Data.Library;
using Curio.Data.Sql;

namespace Curio.Data.Repositories;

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

    private const string Columns = "id,type,payload,state,outcome,priority,attempts,last_error,batch_id";

    /// <summary>The <c>settings</c> row that holds the last batch id handed out, so an id is never reused.</summary>
    internal const string LastBatchIdKey = "jobs_last_batch_id";

    /// <summary>True while a job of <paramref name="type"/> is queued or running (a paused one too).</summary>
    public Task<bool> HasUnfinishedAsync(string type)
    {
        using var c = db.OpenReader();
        using var cmd = c.Cmd("SELECT EXISTS(SELECT 1 FROM jobs WHERE type=$t AND state IN ('queued','running'))").P("$t", type);
        return Task.FromResult((long)cmd.ExecuteScalar()! != 0);
    }

    /// <summary>
    /// Makes a failed job Queued again when its <c>last_error</c> is one of <paramref name="errors"/>, and returns it; null
    /// otherwise. Call it through <see cref="JobScheduler.RequeueAsync"/>, which then runs it.
    /// </summary>
    public Task<JobRecord?> RequeueAsync(long id, IReadOnlyList<string> errors) => db.Writer.RunAsync((c, tx) =>
    {
        using var cmd = WhereFailedWith(c, tx, "state='queued', last_error=NULL", id, errors, $" RETURNING {Columns}");
        using var r = cmd.ExecuteReader();
        return r.Read() ? Record(r) : null;
    });

    /// <summary>Cancels such a job; false when it is not failed with one of <paramref name="errors"/>.</summary>
    public Task<bool> CancelFailedAsync(long id, IReadOnlyList<string> errors) => db.Writer.RunAsync((c, tx) =>
    {
        using var cmd = WhereFailedWith(c, tx, "state='cancelled', last_error=NULL", id, errors, "");
        return cmd.ExecuteNonQuery() > 0;
    });

    private SqliteCommand WhereFailedWith(
        SqliteConnection c, SqliteTransaction tx, string set, long id, IReadOnlyList<string> errors, string tail)
    {
        var names = string.Join(',', Enumerable.Range(0, errors.Count).Select(i => "$e" + i.ToString(CultureInfo.InvariantCulture)));
        var cmd = c.Cmd($"UPDATE jobs SET {set}, updated_at=$now WHERE id=$id AND state='failed' AND last_error IN ({names}){tail}", tx)
            .P("$now", clock.NowMs).P("$id", id);
        for (var i = 0; i < errors.Count; i++) cmd.P("$e" + i.ToString(CultureInfo.InvariantCulture), errors[i]);
        return cmd;
    }

    public Task<IReadOnlyList<JobRecord>> LoadUnfinishedAsync() =>
        Task.FromResult(Read($"SELECT {Columns} FROM jobs WHERE state IN ('queued','running') ORDER BY id"));

    /// <summary>
    /// A new batch id (one per import the user starts): above every id handed out before, also after its jobs were deleted
    /// or the library reopened, and above any <c>batch_id</c> in <c>jobs</c>. The writer serializes concurrent calls.
    /// </summary>
    public Task<long> NextBatchIdAsync() => db.Writer.RunAsync((c, tx) =>
    {
        // One writer turn: the read, the max and the write cannot interleave with another call.
        var stored = long.TryParse(SettingsRepository.Read(c, tx, LastBatchIdKey), NumberStyles.Integer, CultureInfo.InvariantCulture, out var last)
            ? last
            : 0;
        using var maxInJobs = c.Cmd("SELECT coalesce(max(batch_id), 0) FROM jobs", tx);
        var id = Math.Max(stored, (long)maxInJobs.ExecuteScalar()!) + 1;
        SettingsRepository.Put(c, tx, LastBatchIdKey, id.ToString(CultureInfo.InvariantCulture));
        return id;
    });

    /// <summary>The batch's jobs in any state, by id. Reads synchronously: call it off the UI thread.</summary>
    public Task<IReadOnlyList<JobRecord>> ListBatchAsync(long batchId) =>
        Task.FromResult(Read($"SELECT {Columns} FROM jobs WHERE batch_id=$b ORDER BY id", cmd => cmd.P("$b", batchId)));

    /// <summary>
    /// The ids of the batches that still have jobs (their report is not dismissed, or jobs still wait), ascending. Reads
    /// synchronously: call it off the UI thread.
    /// </summary>
    public Task<IReadOnlyList<long>> ListOpenBatchIdsAsync()
    {
        var ids = new List<long>();
        using var c = db.OpenReader();
        using var cmd = c.Cmd("SELECT DISTINCT batch_id FROM jobs WHERE batch_id IS NOT NULL ORDER BY batch_id");
        using var r = cmd.ExecuteReader();
        while (r.Read()) ids.Add(r.GetInt64(0));
        return Task.FromResult<IReadOnlyList<long>>(ids);
    }

    /// <summary>The batch's first job (an export is a batch of one), or null. Reads synchronously: call it off the UI thread.</summary>
    public Task<JobRecord?> FirstOfBatchAsync(long batchId) =>
        Task.FromResult(Read($"SELECT {Columns} FROM jobs WHERE batch_id=$b ORDER BY id LIMIT 1", cmd => cmd.P("$b", batchId)).FirstOrDefault());

    /// <summary>
    /// <see cref="FirstOfBatchAsync"/> without the payload (it comes back empty), which holds every file of a large export:
    /// for who looks often. Reads synchronously: call it off the UI thread.
    /// </summary>
    public Task<JobRecord?> FirstStatusOfBatchAsync(long batchId) => Task.FromResult(Read(
        "SELECT id,type,'',state,outcome,priority,attempts,last_error,batch_id FROM jobs WHERE batch_id=$b ORDER BY id LIMIT 1",
        cmd => cmd.P("$b", batchId)).FirstOrDefault());

    /// <summary>
    /// How many jobs the batch has and how many of them are finished (Done, Failed or Cancelled): the Jobs panel's progress,
    /// without reading the jobs themselves. Reads synchronously: call it off the UI thread.
    /// </summary>
    public Task<(int Total, int Finished)> CountBatchAsync(long batchId)
    {
        using var c = db.OpenReader();
        using var cmd = c.Cmd("SELECT count(*), count(*) FILTER (WHERE state IN ('done','failed','cancelled')) FROM jobs WHERE batch_id=$b")
            .P("$b", batchId);
        using var r = cmd.ExecuteReader();
        r.Read();
        return Task.FromResult((r.GetInt32(0), r.GetInt32(1)));
    }

    /// <summary>Removes the finished (done, failed or cancelled) jobs of <paramref name="type"/> that belong to no batch: rows nobody reads.</summary>
    public Task DeleteFinishedAsync(string type) => db.Writer.RunAsync((c, tx) =>
    {
        using var cmd = c.Cmd("DELETE FROM jobs WHERE type=$t AND batch_id IS NULL AND state IN ('done','failed','cancelled')", tx).P("$t", type);
        return cmd.ExecuteNonQuery();
    });

    public Task DeleteBatchAsync(long batchId) => db.Writer.RunAsync((c, tx) =>
    {
        using var cmd = c.Cmd("DELETE FROM jobs WHERE batch_id=$b AND state IN ('done','failed','cancelled')", tx).P("$b", batchId);
        return cmd.ExecuteNonQuery();
    });

    // bind: binds the parameters the query names.
    private IReadOnlyList<JobRecord> Read(string sql, Action<SqliteCommand>? bind = null)
    {
        var list = new List<JobRecord>();
        using var c = db.OpenReader();
        using var cmd = c.Cmd(sql);
        bind?.Invoke(cmd);
        using var r = cmd.ExecuteReader();
        while (r.Read()) list.Add(Record(r));
        return list;
    }

    private static JobRecord Record(SqliteDataReader r) =>
        new(r.GetInt64(0), r.GetString(1), r.GetString(2), Enum.Parse<JobState>(r.GetString(3), ignoreCase: true),
            r.GetStringOrNull(4), r.GetInt32(5), r.GetInt32(6), r.GetStringOrNull(7), r.GetInt64OrNull(8));
}
