using System.Diagnostics;
using Curio.Core.Import;
using Curio.Core.Jobs;
using Curio.Data.Thumbs;

namespace Curio.App.Services;

/// <summary>
/// Queues a <c>preview_loop</c> job for each stored animation and video without making its caller wait, and lets the
/// close wait for the jobs still being written. A job that cannot be queued (the library is closing) is only lost work:
/// a missing loop is made when it is asked for.
/// </summary>
internal sealed class LoopQueue(JobScheduler scheduler) : IAsyncDisposable
{
    private readonly object _lock = new();
    private readonly HashSet<Task> _pending = [];
    private bool _closed;

    public void Add(long fileId, FileType type)
    {
        lock (_lock)
        {
            if (_closed) return;
            var task = Task.Run(() => EnqueueAsync(fileId));
            _pending.Add(task);
            _ = task.ContinueWith(t =>
            {
                lock (_lock) _pending.Remove(t);
            }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }
    }

    public async ValueTask DisposeAsync()
    {
        Task[] pending;
        lock (_lock)
        {
            _closed = true;
            pending = [.. _pending];
        }

        await Task.WhenAll(pending).ConfigureAwait(false);
    }

    private async Task EnqueueAsync(long fileId)
    {
        try
        {
            await scheduler.EnqueueAsync(PreviewLoopJob.JobType, PreviewLoopJob.Payload(fileId), PreviewLoopJob.Priority).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Trace.TraceWarning($"The preview loop of file {fileId} was not queued: {e.Message}");
        }
    }
}
