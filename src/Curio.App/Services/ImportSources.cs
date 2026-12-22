using System.Diagnostics;
using System.Text.Json;
using Curio.Core.Files;
using Curio.Core.Jobs;
using Curio.Data.Import;
using Curio.Data.Library;

namespace Curio.App.Services;

/// <summary>What a scan found: the files to import (full paths), and what the options dialog tells about the rest.</summary>
public sealed record ImportScan(IReadOnlyList<string> Files, int InsideLibrary, int UnreadableFolders,
    IReadOnlyDictionary<RecycleVolumeState, int> VolumeStates, int SkippedLinks = 0);

/// <summary>Turns the paths the user chose (files and folders) into one batch of import jobs.</summary>
public sealed class ImportSources(LibraryHost host)
{
    private static readonly TimeSpan ReportEvery = TimeSpan.FromMilliseconds(100);

    /// <summary>
    /// Expands folders (<see cref="FolderWalker"/>) off the calling thread, keeps files as given (but refuses a link),
    /// drops duplicates and everything inside the library folder or the files root, and asks once per drive what its
    /// Recycle Bin can do. <paramref name="found"/> gets the running count, and the final one.
    /// </summary>
    public Task<ImportScan> ScanAsync(IReadOnlyList<string> paths, IProgress<int> found, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(found);
        return Task.Run(() => Scan(paths, found, ct), ct);
    }

    /// <summary>
    /// One batch of import jobs for <paramref name="scan"/>'s files; returns the batch id. <paramref name="enqueuing"/> is told
    /// the batch and its size before the first job is added and disposed when the last one is in (or adding failed): jobs
    /// go in slices, so until then the batch is not complete.
    /// </summary>
    public async Task<long> EnqueueAsync(ImportScan scan, bool deleteOriginals, Func<long, int, IDisposable>? enqueuing = null)
    {
        ArgumentNullException.ThrowIfNull(scan);
        var payloads = await Task.Run(() => scan.Files
            .Select(f => JsonSerializer.Serialize(new ImportJobPayload(f, Path.GetFileName(f), deleteOriginals), JobJson.Default.ImportJobPayload))
            .ToArray()).ConfigureAwait(false);
        var batch = await host.Jobs.NextBatchIdAsync().ConfigureAwait(false);
        using var tracked = enqueuing?.Invoke(batch, payloads.Length);
        await host.Scheduler.EnqueueManyAsync(ImportPipeline.JobType, payloads, batchId: batch).ConfigureAwait(false);
        return batch;
    }

    private ImportScan Scan(IReadOnlyList<string> paths, IProgress<int> found, CancellationToken ct)
    {
        var excluded = LibraryFolders();
        var walls = excluded.SelectMany(e => new[] { e, FolderWalker.Real(e) }).ToArray();
        var realFolders = new Dictionary<string, string>(StringComparer.Ordinal);
        var files = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var inside = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var unreadable = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var links = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var sinceReport = Stopwatch.StartNew();

        bool Within(string path) => walls.Any(w => LibraryPaths.IsSameOrInside(path, w));

        // Where the file really is: its folder may be reached through a link that leads into the library.
        bool InLibrary(string file)
        {
            if (Within(file)) return true;
            if (Path.GetDirectoryName(file) is not { } folder) return false;
            if (!realFolders.TryGetValue(folder, out var real)) realFolders[folder] = real = FolderWalker.Real(folder);
            return Within(Path.Combine(real, Path.GetFileName(file)));
        }

        void Add(string file)
        {
            if (InLibrary(file))
            {
                inside.Add(file);
                return;
            }

            if (!seen.Add(file)) return;
            files.Add(file);
            if (files.Count == 1 || sinceReport.Elapsed >= ReportEvery)
            {
                found.Report(files.Count);
                sinceReport.Restart();
            }
        }

        foreach (var given in paths)
        {
            ct.ThrowIfCancellationRequested();
            if (LibraryPaths.Normalize(given) is not { } path) continue;
            var info = new FileInfo(path);
            FileAttributes attributes;
            try
            {
                attributes = File.GetAttributes(path);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Gone or closed to us: kept, so that its import job says what is wrong with it.
                Trace.TraceWarning($"Import: '{path}' cannot be looked at: {e.Message}");
                Add(path);
                continue;
            }

            if (FolderWalker.IsLink(info, attributes))
            {
                links.Add(path);
                continue;
            }

            if (!attributes.HasFlag(FileAttributes.Directory))
            {
                Add(path);
                continue;
            }

            // A folder of the library itself: nothing is taken from it, its files are only counted for the dialog.
            var isLibrary = Within(path) || Within(FolderWalker.Real(path));
            foreach (var file in FolderWalker.Enumerate(path, isLibrary ? [] : excluded, f => unreadable.Add(f), ct, l => links.Add(l))) Add(file);
        }

        var states = new Dictionary<RecycleVolumeState, int>();
        foreach (var root in files.Select(Path.GetPathRoot).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase))
        {
            ct.ThrowIfCancellationRequested();
            var state = host.RecycleBin.ProbeVolume(root);
            states[state] = states.GetValueOrDefault(state) + 1;
        }

        found.Report(files.Count);
        return new ImportScan(files, inside.Count, unreadable.Count, states, links.Count);
    }

    // The library folder and the files root; while a files-root move is unfinished, its other folder holds library files too.
    private List<string> LibraryFolders()
    {
        var layout = host.Session.Layout;
        return
        [
            .. new[] { layout.LibraryRoot, layout.FilesRoot, host.Move.PendingTarget, host.Move.PendingCleanupRoot }
                .Select(LibraryPaths.Normalize).OfType<string>(),
        ];
    }
}
