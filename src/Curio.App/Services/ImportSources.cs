using System.Diagnostics;
using System.Text.Json;
using Curio.Core.Files;
using Curio.Core.Folders;
using Curio.Core.Jobs;
using Curio.Data.Import;
using Curio.Data.Library;

namespace Curio.App.Services;

/// <summary>What a scan found: the files to import (full paths), and what the options dialog tells about the rest.</summary>
public sealed record ImportScan(IReadOnlyList<string> Files, int InsideLibrary, int UnreadableFolders,
    IReadOnlyDictionary<RecycleVolumeState, int> VolumeStates, int SkippedLinks = 0)
{
    /// <summary>At least one folder was chosen or dropped.</summary>
    public bool HasFolders { get; init; }

    /// <summary>
    /// For each file, in the order of <see cref="Files"/>, the names from the chosen folder down to the file's own; null for a
    /// file that was chosen itself. Files of one folder share one list.
    /// </summary>
    public IReadOnlyList<IReadOnlyList<string>?> Places { get; init; } = [];
}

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
    public async Task<long> EnqueueAsync(ImportScan scan, bool deleteOriginals, Func<long, int, IDisposable>? enqueuing = null,
        bool recreateFolders = false, long? into = null)
    {
        ArgumentNullException.ThrowIfNull(scan);
        var since = host.Folders.Tree.Moves;   // of the folders as the user sees them: later renames and moves are followed
        var payloads = await Task.Run(() => scan.Files
            .Select((f, i) =>
            {
                var payload = new ImportJobPayload(f, Path.GetFileName(f), deleteOriginals,
                    Target(recreateFolders && i < scan.Places.Count ? scan.Places[i] : null, into, since));
                return JsonSerializer.Serialize(payload, JobJson.Default.ImportJobPayload);
            })
            .ToArray()).ConfigureAwait(false);
        var batch = await host.Jobs.NextBatchIdAsync().ConfigureAwait(false);
        using var tracked = enqueuing?.Invoke(batch, payloads.Length);
        await host.Scheduler.EnqueueManyAsync(ImportPipeline.JobType, payloads, batchId: batch).ConfigureAwait(false);
        return batch;
    }

    // Below the folder the user picked, or from the top; a file with no place of its own goes into that folder itself.
    private static FolderTarget? Target(IReadOnlyList<string>? place, long? into, long since) =>
        place is not null ? new FolderTarget(into, place, since) : into is not null ? new FolderTarget(into, [], since) : null;

    /// <summary>What the tree made for a chosen folder is called: its own name, for a drive its letter.</summary>
    internal static string TopName(string chosen)
    {
        ArgumentNullException.ThrowIfNull(chosen);
        // "D:\" has no file name, and only Windows knows its "\" as a separator.
        var bare = chosen.TrimEnd('\\', '/');
        var name = bare is [_, ':'] && char.IsAsciiLetter(bare[0]) ? bare[..1] : Path.GetFileName(Path.TrimEndingDirectorySeparator(chosen));
        return FolderName.FromDisk(name);
    }

    private ImportScan Scan(IReadOnlyList<string> paths, IProgress<int> found, CancellationToken ct)
    {
        var excluded = LibraryFolders();
        var walls = excluded.SelectMany(e => new[] { e, RealPaths.Real(e) }).ToArray();
        var realFolders = new Dictionary<string, string>(StringComparer.Ordinal);
        var files = new List<string>();
        var places = new List<IReadOnlyList<string>?>();
        var folderPlaces = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);   // by the joined names
        var hasFolders = false;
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
            if (!realFolders.TryGetValue(folder, out var real)) realFolders[folder] = real = RealPaths.Real(folder);
            return Within(Path.Combine(real, Path.GetFileName(file)));
        }

        // The chosen folder's name and those of the folders below it, as Curio keeps them.
        IReadOnlyList<string> PlaceOf(string top, string below)
        {
            List<string> names = [TopName(top)];
            var relative = Path.GetRelativePath(top, below);
            if (relative != ".")
            {
                names.AddRange(relative.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries)
                    .Select(FolderName.FromDisk));
            }

            var key = string.Join('/', names);   // no name holds a "/"
            if (!folderPlaces.TryGetValue(key, out var shared)) folderPlaces[key] = shared = names;
            return shared;
        }

        void Add(string file, IReadOnlyList<string>? place = null)
        {
            if (InLibrary(file))
            {
                inside.Add(file);
                return;
            }

            if (!seen.Add(file)) return;
            files.Add(file);
            places.Add(place);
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
            var isLibrary = Within(path) || Within(RealPaths.Real(path));
            hasFolders = true;
            string? folder = null;   // the walk gives a folder's files together
            IReadOnlyList<string>? place = null;
            foreach (var file in FolderWalker.Enumerate(path, isLibrary ? [] : excluded, f => unreadable.Add(f), ct, l => links.Add(l)))
            {
                var parent = Path.GetDirectoryName(file) ?? path;
                if (parent != folder) (folder, place) = (parent, PlaceOf(path, parent));
                Add(file, place);
            }
        }

        var states = new Dictionary<RecycleVolumeState, int>();
        foreach (var root in files.Select(Path.GetPathRoot).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase))
        {
            ct.ThrowIfCancellationRequested();
            var state = host.RecycleBin.ProbeVolume(root);
            states[state] = states.GetValueOrDefault(state) + 1;
        }

        found.Report(files.Count);
        return new ImportScan(files, inside.Count, unreadable.Count, states, links.Count) { HasFolders = hasFolders, Places = places };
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
