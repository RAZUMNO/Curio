using System.Diagnostics;
using Microsoft.Data.Sqlite;
using Curio.Core.Files;
using Curio.Core.Import;
using Curio.Core.Jobs;
using Curio.Core.Search;
using Curio.App.Resources;
using Curio.Data.Export;
using Curio.Data.Folders;
using Curio.Data.Import;
using Curio.Data.Library;
using Curio.Data.Maintenance;
using Curio.Data.Migrations;
using Curio.Data.Repositories;
using Curio.Data.Search;
using Curio.Data.Sql;
using Curio.Data.Tags;
using Curio.Data.Thumbs;
using Curio.Media.Files;
using Curio.Media.Imaging;
using Curio.Media.Video;

namespace Curio.App.Services;

/// <summary>
/// The composition root of one open library: it builds the library session, the job scheduler, the import pipeline and the
/// services around them in the order the library's safety needs, and takes them down in the opposite one. The UI holds one
/// host at a time and never touches a library part before <see cref="OpenAsync(HostOpenRequest, PlatformServices, IProgress{OpenStage}, CancellationToken)"/>
/// returned.
/// <para>
/// Start-up (each step before the next; no decode starts before the quarantine markers are saved and cleared): open (lock,
/// migrations, with the pre-migration backup) → read the decode markers a crash left → save them in the database and commit →
/// delete them → resume an unfinished files-root move (a failure becomes a <see cref="MovePendingNotice"/>) → build the media
/// services and the import pipeline, whose quarantine set is built from the database after the move resumed → repair
/// <c>.staging</c> → register the job handlers → resume the saved jobs → check the two library folders for sync clients. A
/// failure at any step closes whatever was opened and lets go of the library lock.
/// </para>
/// <para>
/// A library whose files folder is not there opens degraded (<see cref="LibrarySession.FilesRootAvailable"/>): a
/// <see cref="FilesRootUnavailableNotice"/>, imports and rebuilds paused, and nothing that needs the files acts until
/// <see cref="RecheckFilesRootAsync"/> or <see cref="RelocateFilesRootAsync"/> finds it.
/// </para>
/// <para>
/// Shutdown (<see cref="DisposeAsync"/>): maintenance → match counts (a recount stops) → job scheduler (drains: running jobs stop) → export clean-ups → loop queue (preview
/// loop jobs still being written) → import pipeline (its
/// commit batcher commits what is pending, so that import's job resumes at the next open instead of failing) → near-match
/// index → thumbnail service (its renders stop) → tag service (its running edits are cancelled, a running undo is finished) →
/// library session (<c>thumbs.db</c>, then <c>library.db</c>). A step that
/// fails does not skip the next; the exceptions are thrown together at the end.
/// </para>
/// <para>Threads: nothing here may be called on the UI thread with a wait. <see cref="Notice"/> is raised on whatever worker
/// thread found the cause; post to the UI from the handler.</para>
/// </summary>
public sealed class LibraryHost : IAsyncDisposable
{
    /// <summary>
    /// Jobs that run at once. The M1a import benchmark (<c>ImportThroughputTests</c>) starts every import at once and lets the
    /// pipeline's own gates decide (two disk slots, one decode slot per core), so the scheduler must never be what holds
    /// imports back: one slot per core (at least two) matches the widest of those gates.
    /// </summary>
    private static readonly int SchedulerConcurrency = Math.Max(2, Environment.ProcessorCount);

    private static readonly string[] FileJobTypes = [ImportPipeline.JobType, ThumbnailService.RebuildJobType, PreviewLoopJob.JobType, ExportJob.JobType];

    /// <summary>The maintenance steps that skip their work while the files folder is not there.</summary>
    private static readonly string[] FileSteps =
        [MaintenanceRunner.CheckStepName, "trash_purge", "pixel_hash_recompute", "reanalysis", "thumbnail_eviction"];

    private readonly Parts _parts;
    private readonly NoticeHub _notices;
    private readonly HostOptions _options;
    private readonly PlatformServices _platform;
    private volatile bool _heldForFiles;   // the job types were paused because the library opened without its files
    private readonly object _disposeLock = new();
    private Task? _disposing;

    private LibraryHost(Parts parts, NoticeHub notices, HostOptions options, MaintenanceRunner maintenance, MediaServices media, PlatformServices platform,
        JobStore jobs, ImportReviewActions review, TrashService trash, LibraryCheck check, MoveFilesRoot move, ISearchEngine search,
        TagIndex tagIndex, IReadOnlyList<HostNotice> startupNotices)
    {
        _parts = parts;
        _notices = notices;
        _options = options;
        _platform = platform;
        _heldForFiles = !parts.Session!.FilesRootAvailable;
        Session = parts.Session!;
        Scheduler = parts.Scheduler!;
        Pipeline = parts.Pipeline!;
        Thumbs = parts.Thumbs!;
        Maintenance = maintenance;
        Media = media;
        RecycleBin = platform.RecycleBin;
        SyncDetector = platform.SyncDetector;
        Jobs = jobs;
        Review = review;
        Trash = trash;
        Check = check;
        Move = move;
        Search = search;
        Tags = parts.Tags!;
        Folders = parts.Folders!;
        Exports = parts.Exports!;
        TagIndex = tagIndex;
        Matches = parts.Matches!;
        StartupNotices = startupNotices;
        Session.FilesRootLost += OnFilesRootLost;
        // Lost during the open, after it was looked at and before anyone listened.
        if (!Session.FilesRootAvailable && !startupNotices.OfType<FilesRootUnavailableNotice>().Any()) OnFilesRootLost();
    }

    // The files folder went away while the library was open: from now on it is the degraded library it would open as.
    private void OnFilesRootLost()
    {
        _heldForFiles = true;
        HoldForFiles(Scheduler);
        _notices.Add(new FilesRootUnavailableNotice(Session.Layout.FilesRoot, Session.FilesRootIsForeign));
    }

    private static void HoldForFiles(JobScheduler scheduler)
    {
        foreach (var type in FileJobTypes) scheduler.Pause(type, LibrarySession.FilesRootUnavailableReason);
    }

    public LibrarySession Session { get; }

    public JobScheduler Scheduler { get; }

    public JobStore Jobs { get; }

    public ImportPipeline Pipeline { get; }

    public ImportReviewActions Review { get; }

    public TrashService Trash { get; }

    public LibraryCheck Check { get; }

    public MoveFilesRoot Move { get; }

    /// <summary>Its <see cref="ThumbnailService.GetAsync"/> reads <c>thumbs.db</c> before it renders: call it off the UI thread.</summary>
    public ThumbnailService Thumbs { get; }

    public ISearchEngine Search { get; }

    /// <summary>
    /// The only writer of tags, ratings and archiving. Closing the library cancels its running edits and finishes a running
    /// undo before the database closes.
    /// </summary>
    public TagService Tags { get; }

    /// <summary>The folder tree and what is in it.</summary>
    public FolderService Folders { get; }

    /// <summary>Plans exports and previews their names.</summary>
    public ExportPlanner Exports { get; }

    /// <summary>Whether an export may write into <paramref name="target"/>. Looks at the disk.</summary>
    public ExportTargetProblem? CheckExportTarget(string target) => ExportTarget.Check(target, Session.Layout, new FinalPaths());

    /// <summary>
    /// Starts an export as one job in a batch of its own (spec §8). A target that cannot be written into is refused, and
    /// nothing is enqueued.
    /// </summary>
    public Task<ExportStart> ExportAsync(ExportRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return Task.Run(async () =>
        {
            if (CheckExportTarget(request.Target) is { } problem) return new ExportStart(problem, null);
            var full = request with { Target = LibraryPaths.Normalize(request.Target)! };
            var batch = await Jobs.NextBatchIdAsync().ConfigureAwait(false);
            var wait = WhatExportsWaitFor();   // before this one is among them
            await Scheduler.EnqueueAsync(ExportJob.JobType, ExportJob.Payload(full), ExportJob.Priority, batch).ConfigureAwait(false);
            return new ExportStart(null, batch, wait);
        });
    }

    private ExportWait WhatExportsWaitFor() =>
        IsMovingFiles ? ExportWait.Move
        : Scheduler.PauseReason(ExportJob.JobType) switch
        {
            LibrarySession.FilesRootUnavailableReason => ExportWait.FilesFolder,
            not null => ExportWait.Database,
            null => Scheduler.IsActive(ExportJob.JobType) ? ExportWait.Running : ExportWait.None,
        };

    // One at a time, so that a cancel never falls between a job's row being queued again and the scheduler having it.
    private readonly SemaphoreSlim _exportGate = new(1, 1);

    /// <summary>Queues an export that is set aside again: the same job, with its rows. Nothing for any other job.</summary>
    public Task ContinueExportAsync(long jobId) => Task.Run(async () =>
    {
        await _exportGate.WaitAsync().ConfigureAwait(false);
        try
        {
            await Scheduler.RequeueAsync(() => Jobs.RequeueAsync(jobId, ExportJob.SetAsideReasons)).ConfigureAwait(false);
        }
        finally
        {
            _exportGate.Release();
        }
    });

    /// <summary>Cancels an export that is queued, running or set aside, and removes its temporary file.</summary>
    public Task CancelExportAsync(long jobId) => Task.Run(async () =>
    {
        await _exportGate.WaitAsync().ConfigureAwait(false);
        try
        {
            // The scheduler no longer has a job that is set aside: it says nothing of its end, so its file is swept here.
            if (await Jobs.CancelFailedAsync(jobId, ExportJob.SetAsideReasons).ConfigureAwait(false)) _parts.Sweeps!.Add(jobId);
            else Scheduler.Cancel(jobId);
        }
        finally
        {
            _exportGate.Release();
        }
    });

    /// <summary>The bytes free where <paramref name="folder"/> is, or null when that cannot be told. Looks at the disk.</summary>
    public long? FreeSpaceAt(string folder)
    {
        try
        {
            return _platform.FreeSpace.AvailableBytes(folder);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            Trace.TraceWarning($"The free space of '{folder}' is not known: {e.Message}");
            return null;
        }
    }

    /// <summary>A files-folder move or relocation holds the library's files, or waits for them.</summary>
    public bool IsMovingFiles
    {
        get
        {
            using var gate = Session.Maintenance.TryEnterShared();
            return gate is null;
        }
    }

    /// <summary>The file sets the search reads; <see cref="Tags"/> keeps it current.</summary>
    public TagIndex TagIndex { get; }

    /// <summary>Writes the match counts, and says when it did.</summary>
    internal MatchCounter Matches { get; }

    /// <summary>Suggestions for the tag box and the search box.</summary>
    public TagSuggest Suggest => field ??= new TagSuggest(Session.Db, Tags);

    public MediaServices Media { get; }

    /// <summary>Where Curio is installed; null for a copy that was not.</summary>
    public string? ProgramFolder => _platform.ProgramFolder;

    /// <inheritdoc cref="PlatformServices.InProgramFolder"/>
    public bool InProgramFolder(string path) => _platform.InProgramFolder(path);

    public IRecycleBin RecycleBin { get; }

    public ISyncFolderDetector SyncDetector { get; }

    public MaintenanceRunner Maintenance { get; }

    /// <summary>What was found while opening, before anyone could subscribe to <see cref="Notice"/>.</summary>
    public IReadOnlyList<HostNotice> StartupNotices { get; }

    /// <summary>
    /// A notice found after opening (a pause, a failed backup, a failed integrity check). Raised on a worker thread. What was
    /// raised after the open and before the first subscriber (the shell subscribes after a thread hop, while resumed imports
    /// already run) is handed to that first subscriber, in order, as it subscribes (on its thread), before anything newer.
    /// </summary>
    public event Action<HostNotice>? Notice
    {
        add => _notices.Subscribe(value ?? throw new ArgumentNullException(nameof(value)));
        remove => _notices.Raised -= value;
    }

    /// <summary>
    /// Opens or creates the library, entirely off the calling thread (migrations and repairs block), reporting the stage
    /// as it goes: <see cref="OpenStage.Locking"/>, <see cref="OpenStage.Migrating"/> (only when a migration runs, or another
    /// version of the program had the library last and it is backed up),
    /// <see cref="OpenStage.Repairing"/>, <see cref="OpenStage.Ready"/>. <paramref name="progress"/> is called on the
    /// worker thread. Cancelling stops between steps, never inside a migration, and closes what was opened.
    /// </summary>
    /// <exception cref="LibraryOpenException">The library did not open (see <see cref="OpenFailure"/>); nothing stays open.</exception>
    public static Task<LibraryHost> OpenAsync(HostOpenRequest request, PlatformServices platform, IProgress<OpenStage> progress, CancellationToken ct) =>
        OpenAsync(request, platform, progress, ct, new HostOptions());

    internal static Task<LibraryHost> OpenAsync(HostOpenRequest request, PlatformServices platform, IProgress<OpenStage> progress, CancellationToken ct,
        HostOptions options)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(platform);
        ArgumentNullException.ThrowIfNull(progress);
        ArgumentNullException.ThrowIfNull(options);
        return Task.Run(() => OpenCoreAsync(request, platform, progress, ct, options), CancellationToken.None);
    }

    /// <summary>
    /// Restores the newest backup over a library that is not open (<see cref="LibraryRestore"/>: the damaged database stays
    /// beside it as <c>library-damaged-…</c>) and returns the backup's file name.
    /// </summary>
    /// <exception cref="FileNotFoundException">There is no backup (<see cref="LibraryRestore.NoBackup"/>).</exception>
    /// <exception cref="LibraryInUseException">The library is open.</exception>
    public static async Task<string> RestoreNewestBackupAsync(string root, PlatformServices platform, string? olderThan = null)
    {
        ArgumentNullException.ThrowIfNull(platform);
        var normalized = LibraryPaths.Normalize(root) ?? throw new ArgumentException("The library folder is not a full path.", nameof(root));
        return await Task.Run(() => LibraryRestore.RestoreNewestAsync(normalized, platform.Files, platform.Clock, olderThan)).ConfigureAwait(false);
    }

    /// <summary>
    /// Restores one of the files of <see cref="BackupService.List"/> over a library that is not open (<see cref="LibraryRestore"/>:
    /// the database stays beside it as <c>library-replaced-…</c>) and returns the file's name.
    /// </summary>
    /// <exception cref="FileNotFoundException">The file is not there any more (<see cref="LibraryRestore.NoBackup"/>).</exception>
    /// <exception cref="InvalidDataException">The file is damaged, not ours, or of a newer Curio or an early test version.</exception>
    /// <exception cref="LibraryInUseException">The library is open.</exception>
    public static async Task<string> RestoreBackupAsync(string root, string backupPath, PlatformServices platform)
    {
        ArgumentNullException.ThrowIfNull(platform);
        var normalized = LibraryPaths.Normalize(root) ?? throw new ArgumentException("The library folder is not a full path.", nameof(root));
        return await Task.Run(() => LibraryRestore.RestoreAsync(normalized, backupPath, platform.Files, platform.Clock)).ConfigureAwait(false);
    }

    /// <summary>Closes the library in the order described on the class; throws what failed, after every step ran.</summary>
    public ValueTask DisposeAsync()
    {
        lock (_disposeLock)
        {
            if (_disposing is not null) return new ValueTask(WaitForCloseAsync(_disposing));   // later calls wait, but the failure is told once
            _disposing = _parts.DisposeAsync(_options.Step, rethrow: true);
            return new ValueTask(_disposing);
        }
    }

    private static async Task WaitForCloseAsync(Task closing)
    {
        try
        {
            await closing.ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Thrown to the call that closed the host.
        }
    }

    /// <summary>
    /// Looks for the files folder again (<see cref="LibrarySession.FilesRootAvailable"/>). When it is this library's:
    /// repairs <c>.staging</c>, resumes an unfinished files-root move (a failure becomes a <see cref="MovePendingNotice"/>),
    /// lets imports and rebuilds run again, runs the start-up maintenance that was skipped, and returns true. Else nothing
    /// changes and it returns false. One call at a time (the shell tracks it, and cancels and awaits it before the host is
    /// disposed). Once the folder is taken up the library always comes back, also when <paramref name="ct"/> stops the move.
    /// </summary>
    public Task<bool> RecheckFilesRootAsync(CancellationToken ct = default) => ComeBackAsync(useAnyway: false, ct);

    /// <summary>
    /// "Use this folder anyway": like <see cref="RecheckFilesRootAsync"/>, taking the recorded folder on the user's word
    /// although files are missing from it (<see cref="LibrarySession.FilesRootVouched"/>). False when it cannot be reached.
    /// </summary>
    public Task<bool> UseFilesRootAnywayAsync(CancellationToken ct = default) => ComeBackAsync(useAnyway: true, ct);

    /// <summary>What <see cref="LibrarySession.CountMissingFiles"/> finds, on a worker.</summary>
    public Task<(int Missing, int Total)?> CountMissingFilesAsync(CancellationToken ct = default) =>
        Task.Run(() => Session.CountMissingFiles(ct), ct);

    private Task<bool> ComeBackAsync(bool useAnyway, CancellationToken ct) =>
        Task.Run(async () =>
        {
            if (!Session.FilesRootAvailable
                && !await Session.AttachFilesRootAsync(async () => TellRestore(_notices, await Check.RepairStagingAsync().ConfigureAwait(false)), useAnyway)
                    .ConfigureAwait(false))
            {
                return false;
            }

            if (!_heldForFiles) return true;
            try
            {
                await ResumeMoveAsync(Move, _notices, _options, ct).ConfigureAwait(false);
            }
            finally
            {
                // Lost again on the way (the move found another folder there): everything stays held.
                if (Session.FilesRootAvailable)
                {
                    _heldForFiles = false;
                    foreach (var type in FileJobTypes) Scheduler.Resume(type);
                    Maintenance.RunAgain(FileSteps);
                }
            }

            if (!Session.FilesRootAvailable) return false;
            CheckSyncFolder(_platform, _notices, Session.Layout.FilesRoot, SyncTarget.FilesRoot);
            return true;
        }, ct);

    /// <summary>
    /// "Locate folder": <see cref="RelocateFilesRoot"/> with imports held, then, after a switch, what
    /// <see cref="RecheckFilesRootAsync"/> does. A cancellation or a failure before the switch changes nothing and throws;
    /// after it, the report says <see cref="RelocateResult.Switched"/> whatever happens.
    /// </summary>
    public Task<RelocateReport> RelocateFilesRootAsync(string newRoot, bool verifyAll, IProgress<double> progress, CancellationToken ct) =>
        Task.Run(async () =>
        {
            RelocateReport report;
            var hold = await Scheduler.HoldAsync(ImportPipeline.JobType, ct).ConfigureAwait(false);
            await using (hold.ConfigureAwait(false))
            {
                report = await new RelocateFilesRoot(Session).RunAsync(newRoot, verifyAll, progress, ct).ConfigureAwait(false);
                // A restored library is marked again by the switch: looked at now, while imports are still held.
                if (report.Result == RelocateResult.Switched && Session.FilesRootAvailable)
                    await LookAtRelocatedAsync().ConfigureAwait(false);
            }

            if (report.Result != RelocateResult.Switched) return report;
            try
            {
                // Not ct: the switch is made, so the library comes back whatever was cancelled meanwhile.
                await RecheckFilesRootAsync(CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                Trace.TraceWarning($"The files folder was changed, but the library did not come back yet: {e.Message}");
            }

            return report;
        }, ct);

    // The switch is made: a failure here is tried again at the next open, and the report stays "switched".
    private async Task LookAtRelocatedAsync()
    {
        try
        {
            TellRestore(_notices, await Check.RepairStagingAsync().ConfigureAwait(false));
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Trace.TraceWarning($"The new files folder could not be looked at yet: {e.Message}");
        }
    }

    /// <summary>Raised, on a worker thread, when "Rebuild thumbnails" failed.</summary>
    public event Action? RebuildFailed;

    // A rebuild that ends in an error is told; one that pauses or is cancelled is not an error.
    private sealed class RebuildFailures
    {
        public Action? Raise { get; set; }

        public JobHandler Watch(JobHandler handler) => async (job, progress, ct) =>
        {
            try
            {
                return await handler(job, progress, ct).ConfigureAwait(false);
            }
            catch (Exception e) when (e is not (OperationCanceledException or PauseQueueException or OutOfMemoryException))
            {
                Raise?.Invoke();
                throw;
            }
        };
    }

    /// <summary>Raised on the UI thread after the settings window saved (grid playback reads the app settings again).</summary>
    public event Action? SettingsChanged;

    internal void RaiseSettingsChanged() => SettingsChanged?.Invoke();

    // ---- opening

    private static async Task<LibraryHost> OpenCoreAsync(HostOpenRequest request, PlatformServices platform, IProgress<OpenStage> progress,
        CancellationToken ct, HostOptions options)
    {
        var root = LibraryPaths.Normalize(request.Root)
                   ?? throw new LibraryOpenException(request.Create ? OpenFailure.Unreadable : OpenFailure.NotALibrary, "The library folder is not a full path.");
        // Before the lock or a folder is made.
        if (platform.InProgramFolder(root)) throw new LibraryOpenException(OpenFailure.InProgramFolder, null);
        var parts = new Parts();
        var notices = new NoticeHub();
        var inSessionOpen = true;
        try
        {
            void Done(string step)
            {
                options.Step?.Invoke(step);
                ct.ThrowIfCancellationRequested();
            }

            progress.Report(OpenStage.Locking);
            ct.ThrowIfCancellationRequested();
            var files = platform.Files;
            var session = request.Create
                ? await CreateSessionAsync(root, platform).ConfigureAwait(false)
                : await LibrarySession.OpenAsync(root, platform.Clock, files, () => progress.Report(OpenStage.Migrating), platform.AppVersion)
                    .ConfigureAwait(false);
            parts.Session = session;
            inSessionOpen = false;
            ct.ThrowIfCancellationRequested();
            progress.Report(OpenStage.Repairing);
            if (session.VersionBackupError is { } noBackup) notices.Add(new VersionBackupFailedNotice(noBackup));

            // 1. Decode markers a crash left: read, save in the database and commit, only then delete. All before anything decodes.
            var markers = new QuarantineMarkers(session.Layout, files);
            var quarantine = new QuarantineStore(session);
            IReadOnlyList<string>? leftovers = null;
            try
            {
                leftovers = markers.ReadLeftovers();
                Done("quarantine.read");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // The markers stay where they are and are read at the next start; the library opens without them.
                Trace.TraceWarning($"Quarantine: the decode markers in '{session.Layout.DecodingDir}' cannot be read, they are left in place: {e.Message}");
                Done("quarantine.unreadable");
            }

            if (leftovers is not null)
            {
                await quarantine.PersistAsync(leftovers).ConfigureAwait(false);
                Done("quarantine.persisted");
                try
                {
                    markers.ClearLeftovers();
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    // Saved already: the next start reads them again and saving a name twice changes nothing.
                    Trace.TraceWarning($"Quarantine: the decode markers in '{session.Layout.DecodingDir}' could not all be deleted: {e.Message}");
                }

                Done("quarantine.cleared");
            }

            // 2. An unfinished files-root move resumes before anything looks at the files (repair, check, jobs).
            var jobs = new JobStore(session.Db, session.Clock);
            var scheduler = new JobScheduler(jobs, SchedulerConcurrency);
            parts.Scheduler = scheduler;
            scheduler.PauseChanged += (type, reason) => notices.Add(new PauseNotice(type, reason));   // the reason as the scheduler gives it
            var near = new NearMatchIndex(session.Db, session.Clock);
            parts.Near = near;
            var move = new MoveFilesRoot(session, scheduler, platform.SyncDetector, platform.FreeSpace);
            await ResumeMoveAsync(move, notices, options, ct).ConfigureAwait(false);

            Done("move.resumed");

            // 3. Media services and the pipeline. Its quarantine set holds absolute paths, so it is built after the move resumed.
            FfmpegStatus ffmpeg;
            var media = options.Ffmpeg is { } tools
                ? PlatformFactory.CreateMedia(session, platform, tools, out ffmpeg)
                : PlatformFactory.CreateMedia(session, platform, out ffmpeg);
            if (ffmpeg != FfmpegStatus.Ready) notices.Add(new FfmpegNotice(ffmpeg));
            var quarantined = new HashSet<string>(quarantine.QuarantinedPaths(), StringComparer.OrdinalIgnoreCase);
            var analyzer = options.WrapAnalyzer?.Invoke(session, media.Analyzer) ?? media.Analyzer;
            var services = new ImportServices(new StagingCopier(files), new FileTypeSniffer(), analyzer, new MarkOfTheWeb(), platform.RecycleBin,
                platform.FreeSpace)
            {
                // Jobs resume before the folders are opened; what they commit until then is in what the open reads.
                FoldersCommitted = (tree, folders) => parts.Folders?.Committed(tree, false, folders),
            };
            var pipeline = new ImportPipeline(session, services, near, quarantined);
            parts.Pipeline = pipeline;
            parts.Thumbs = new ThumbnailService(session, media.Thumbnails, media.Loops);
            var loopQueue = new LoopQueue(scheduler);
            parts.Loops = loopQueue;
            pipeline.OnImported = loopQueue.Add;
            parts.Closing = new CancellationTokenSource();
            _ = WarmUpAsync(media.Analyzer, parts.Closing.Token);   // the first SVG import should not wait for the font cache
            Done("pipeline.built");

            // 4. Staging repair before any job resumes: a resumed import's temp copy would be deleted by it.
            var check = new LibraryCheck(session, pipeline)
            {
                HoldImports = async ct => await scheduler.HoldAsync(ImportPipeline.JobType, ct).ConfigureAwait(false),
            };
            TellRestore(notices, await check.RepairStagingAsync().ConfigureAwait(false));
            Done("staging.repaired");

            scheduler.Register(ImportPipeline.JobType, pipeline.AsJobHandler());
            var rebuild = parts.Thumbs.AsRebuildHandler();
            var failed = new RebuildFailures();
            scheduler.Register(ThumbnailService.RebuildJobType, failed.Watch(rebuild));
            // One loop at a time (the maker's own rule), so the other job slots stay free; never ahead of imports or rebuilds.
            scheduler.Register(PreviewLoopJob.JobType, PreviewLoopJob.Handler(parts.Thumbs), maxRunning: 1,
                yieldsTo: [ImportPipeline.JobType, ThumbnailService.RebuildJobType]);
            // Finished loop jobs belong to no batch and are read by nobody: they are not kept from one open to the next.
            await jobs.DeleteFinishedAsync(PreviewLoopJob.JobType).ConfigureAwait(false);
            Done("handlers.registered");

            // Without its files folder the library opens degraded: what needs the files waits, and its jobs stay queued.
            if (!session.FilesRootAvailable)
            {
                notices.Add(new FilesRootUnavailableNotice(session.Layout.FilesRoot, session.FilesRootIsForeign));
                HoldForFiles(scheduler);
            }

            // An export needs the tags and folders, which are opened below: its jobs are queued now and held until then.
            var exportsWait = await scheduler.HoldAsync(ExportJob.JobType, ct).ConfigureAwait(false);
            await scheduler.ResumeAsync().ConfigureAwait(false);
            Done("jobs.resumed");

            CheckSyncFolder(platform, notices, session.Layout.LibraryRoot, SyncTarget.Database);
            CheckSyncFolder(platform, notices, session.Layout.FilesRoot, SyncTarget.FilesRoot);
            Done("sync.checked");

            // Before the first search. Looping rules (a damaged table) leave the tags usable, without rules.
            var tagIndex = new TagIndex(session.Db);
            parts.Tags = await TagService.OpenAsync(session.Db, tagIndex, session.Clock).ConfigureAwait(false);
            parts.Folders = await FolderService.OpenAsync(session.Db, tagIndex, session.Clock).ConfigureAwait(false);
            var folders = parts.Folders;
            parts.Tags.SmartFoldersRewritten = smart => folders.Committed(tree: false, smart, []);
            parts.Folders.Committed(tree: true, smart: false, []);   // an import may have committed while it was read
            if (parts.Tags.RulesBroken) notices.Add(new TagRulesNotice());
            Done("tags.opened");

            var exports = new ExportPlanner(session.Db, parts.Tags, folders, TimeZoneInfo.Local);
            parts.Exports = exports;
            var export = new ExportJob(session, exports, parts.Tags, new MarkOfTheWeb(), platform.FreeSpace, new FinalPaths());
            var sweeps = new ExportSweeps(export);
            parts.Sweeps = sweeps;
            scheduler.Register(ExportJob.JobType, export.AsJobHandler(), maxRunning: 1);
            // A cancelled export that was not running has no one else to remove its temporary file.
            scheduler.StateChanged += (id, state, _) =>
            {
                if (state == JobState.Cancelled) sweeps.Add(id);
            };
            sweeps.Add(null);
            await exportsWait.DisposeAsync().ConfigureAwait(false);

            var trash = new TrashService(session, near);
            var counter = new MatchCounter(
                (tags, between, token) => TagCounts.RecomputeMatchesAsync(session.Db, tagIndex, tags, between, token),
                options.MaintenanceDelay ?? ((span, token) => Task.Delay(span, token)));
            parts.Matches = counter;
            FollowTagChanges(parts.Tags, session, tagIndex, counter);
            var maintenance = BuildMaintenance(session, scheduler, near, media, check, trash, tagIndex, counter, notices, options);
            parts.Maintenance = maintenance;
            // "Check library" recounts too. The user waits for it, so only searches go first: an import may take hours.
            check.BetweenSlices = maintenance.WaitWhileSearchingAsync;
            check.CountsRepaired = () => tagIndex.Changed([], SetSource.Counts);
            progress.Report(OpenStage.Ready);
            var review = new ImportReviewActions(session, near)
            {
                OnImported = loopQueue.Add,
                FoldersCommitted = (tree, folders) => parts.Folders.Committed(tree, false, folders),
            };
            var opened = new LibraryHost(parts, notices, options, maintenance, media, platform, jobs, review, trash,
                check, move, new SearchEngine(session.Db, tagIndex), tagIndex,
                notices.Complete());
            failed.Raise = () => opened.RebuildFailed?.Invoke();
            return opened;
        }
        catch (Exception e)
        {
            await parts.DisposeAsync(options.Step, rethrow: false).ConfigureAwait(false);   // the open's own failure wins
            if (e is OperationCanceledException or LibraryOpenException) throw;
            if (MapFailure(e, request.Create, inSessionOpen) is { } mapped) throw mapped;
            throw;
        }
    }

    // The match counts follow tag and rule changes, and files that entered or left the Trash.
    private static void FollowTagChanges(TagService tags, LibrarySession session, TagIndex index, MatchCounter counter)
    {
        var rulesWereOff = tags.RulesBroken;
        tags.Changed += change =>
        {
            // Rules that come on, or go off, reach tags the change does not name.
            var off = tags.RulesBroken;
            if (change.Rules && (off || rulesWereOff)) counter.NoteAll();
            else counter.Note(change.Tags);
            if (change.Rules) rulesWereOff = off;
        };
        session.FileStatesChanged += given =>
        {
            index.Changed(given, SetSource.Status);   // also after a purge, whose files are still in the cached sets
            counter.Note(given);
        };
    }

    private static void TellRestore(NoticeHub notices, StagingRepairResult repair)
    {
        if (repair.Restored is { } r) notices.Add(new RestoredNotice(r.Held, r.LiveAgain, r.SetAside, r.MoveTarget, r.Complete));
    }

    // Nothing a pending move refuses, for whatever reason, keeps the library closed: it becomes a notice and the move waits.
    private static async Task ResumeMoveAsync(MoveFilesRoot move, NoticeHub notices, HostOptions options, CancellationToken ct)
    {
        try
        {
            if (options.ResumeMoveHook is { } hook && move.PendingTarget is not null) await hook().ConfigureAwait(false);
            // A move the user gave up is never run: its abandon, cut short, is finished instead.
            if (move.AbandonRequested)
            {
                var abandoned = await move.AbandonPendingAsync(ct).ConfigureAwait(false);
                if (abandoned.TargetNotOurs) notices.Add(new MovePendingNotice(abandoned.Target ?? "", MoveFilesRoot.TargetNotOurs));
                else if (abandoned.Target is { } target) notices.Add(new MoveAbandonedNotice(target, abandoned.TargetUnreachable, abandoned.KeptCount));
            }
            else await move.ResumePendingAsync(NoProgress.Instance, ct).ConfigureAwait(false);
        }
        catch (Exception e) when (e is MoveRefusedException or ArgumentException or IOException or UnauthorizedAccessException
                                      or FilesRootUnavailableException)
        {
            // The move stays pending (the old root is still the library's): an unplugged drive, a folder that cannot be
            // listed or a link must not make the library impossible to open, or Abandon (which needs it open) could never run.
            notices.Add(new MovePendingNotice(move.PendingTarget ?? move.PendingCleanupRoot ?? "", e.Message));
        }
    }

    private static async Task<LibrarySession> CreateSessionAsync(string root, PlatformServices platform)
    {
        if (platform.Files.Exists(LibraryPaths.DefaultLayout(root).LibraryDb)) throw new LibraryOpenException(OpenFailure.AlreadyExists, null);
        try
        {
            return await LibrarySession.CreateAsync(root, platform.Clock, platform.Files, platform.AppVersion).ConfigureAwait(false);
        }
        catch (InvalidOperationException e)
        {
            throw new LibraryOpenException(OpenFailure.AlreadyExists, e.Message, e);   // made by someone else since the check above
        }
    }

    private static LibraryOpenException? MapFailure(Exception e, bool create, bool inSessionOpen) => e switch
    {
        LibraryInUseException => new LibraryOpenException(OpenFailure.Locked, null, e),
        DatabaseTooNewException => new LibraryOpenException(OpenFailure.TooNew, e.Message, e),
        DatabaseTooOldException => new LibraryOpenException(OpenFailure.TooOld, e.Message, e),
        FileNotFoundException when inSessionOpen && !create => new LibraryOpenException(OpenFailure.NotALibrary, e.Message, e),
        SqliteException or IOException or UnauthorizedAccessException => new LibraryOpenException(OpenFailure.Unreadable, e.Message, e),
        _ => null,
    };

    private static void CheckSyncFolder(PlatformServices platform, NoticeHub notices, string folder, SyncTarget target)
    {
        if (LibraryPaths.Normalize(folder) is not { } normalized) return;
        try
        {
            if (platform.SyncDetector.Detect(normalized) is { } hit) notices.Add(new SyncFolderNotice(hit, target));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Trace.TraceWarning($"Sync folder check of '{normalized}' failed, no notice: {e.Message}");   // advisory only
        }
    }

    private static async Task WarmUpAsync(MediaAnalyzer analyzer, CancellationToken ct)
    {
        try
        {
            await analyzer.WarmUpSvgFontsAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // The library closed first.
        }
        catch (Exception e)
        {
            Trace.TraceWarning($"The SVG font warm-up failed, the first SVG renders without it: {e.Message}");
        }
    }

    // ---- maintenance

    /// <summary>
    /// <c>PRAGMA quick_check</c> on <paramref name="c"/>: null when the database says <c>ok</c>, else what it said (at most ten
    /// problems; the message of the error when it cannot even read its pages).
    /// </summary>
    internal static string? QuickCheck(SqliteConnection c)
    {
        try
        {
            using var cmd = c.Cmd("PRAGMA quick_check(10)");
            using var r = cmd.ExecuteReader();
            var problems = new List<string>();
            while (r.Read()) problems.Add(r.GetString(0));
            return problems is ["ok"] ? null : string.Join("; ", problems);
        }
        catch (SqliteException e)
        {
            return e.Message;
        }
    }

    /// <summary>
    /// <see cref="QuickCheck(SqliteConnection)"/> on the reader <paramref name="openReader"/> opens. A reader that cannot be
    /// opened (the header is damaged) is a failed check too, not a step that merely failed: the writing steps must not run on it.
    /// </summary>
    internal static string? QuickCheck(Func<SqliteConnection> openReader)
    {
        try
        {
            using var c = openReader();
            return QuickCheck(c);
        }
        catch (Exception e) when (e is SqliteException or IOException or UnauthorizedAccessException)
        {
            return e.Message;
        }
    }

    private const long WarmUpBytes = 8L << 20;

    private static MaintenanceRunner BuildMaintenance(LibrarySession session, JobScheduler scheduler, NearMatchIndex near, MediaServices media,
        LibraryCheck check, TrashService trash, TagIndex tagIndex, MatchCounter counter, NoticeHub notices, HostOptions options)
    {
        // quick_check runs first and a failed one skips every step that Writes: the backup (a copy of the damage, then Rotate
        // could remove the good ones) as well as the repairs. Only the thumbnail eviction, which touches thumbs.db alone, goes on.
        async Task RequireIntactAsync(CancellationToken ct)
        {
            var problem = await Task.Run(() =>
            {
                var found = QuickCheck(session.Db.OpenReader);
                options.QuickChecked?.Invoke();
                return found;
            }, ct).ConfigureAwait(false);
            if (problem is null) return;
            notices.Add(new IntegrityNotice(problem));
            throw new MaintenanceWritesBlockedException();
        }

        // The daily backup, at start-up and again while the library stays open. A failed one is tried again a day later, not
        // at every interval. beforehand runs only when a backup is due.
        long? backupFailedAt = null;
        async Task BackUpIfDueAsync(Func<Task> beforehand, CancellationToken ct)
        {
            try
            {
                if (backupFailedAt is { } at && Math.Abs(session.Clock.NowMs - at) < TimeSpan.FromDays(1).TotalMilliseconds) return;
                if (!session.Backups.IsDailyDue()) return;
                await beforehand().ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();   // closing: a backup, once begun, runs to its end
                var backups = session.Backups;   // replaced when the backup folder setting changes: read it fresh
                var made = await backups.CreateAsync("daily").ConfigureAwait(false);
                backups.Rotate(made: made);
            }
            catch (Exception e) when (e is not (OperationCanceledException or MaintenanceWritesBlockedException))
            {
                backupFailedAt = session.Clock.NowMs;
                Trace.TraceWarning($"The daily backup failed: {e.Message}");
                notices.Add(new BackupFailedNotice(e.Message));
            }
        }

        MaintenanceStep[] steps =
        [
            new("quick_check", (_, ct) => RequireIntactAsync(ct), Writes: false),
            new("backup", (_, ct) => BackUpIfDueAsync(() => Task.CompletedTask, ct), Writes: true),
            // The sets the first searches are likely to read; reads only, so a damaged library gets it too.
            new("tag_warmup", (between, ct) => tagIndex.WarmUpAsync(WarmUpBytes, between, ct), Writes: false),
            new("match_counts", counter.StartAsync, Writes: true),
            new(MaintenanceRunner.CheckStepName, (between, ct) => check.RunStartupSlicesAsync(between, ct), Writes: true),
            new("trash_purge", async (_, ct) => await trash.PurgeAsync(ct).ConfigureAwait(false), Writes: true),
            new("pixel_hash_recompute", async (_, ct) =>
            {
                // media.Ffmpeg is null unless the tools are Ready; DecoderVersion (not Version) is what the stored ids carry.
                var current = new DecoderVersions(VipsSetup.LibvipsVersion, media.Ffmpeg?.DecoderVersion);
                await new PixelHashRecompute(session, media.Analyzer).RunAsync(current, ct).ConfigureAwait(false);
            }, Writes: true),
            new("reanalysis", async (between, ct) =>
                await new Reanalysis(session, media.Analyzer, near).RunAsync(between, ct).ConfigureAwait(false), Writes: true),
            new("thumbnail_eviction", async (_, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                if (!session.FilesRootAvailable) return;   // what is evicted could not be made again
                await session.Thumbs.EvictToCapAsync(session.Settings.ThumbCacheCapBytes).ConfigureAwait(false);
            }, Writes: false),
        ];
        // A library left open for days gets its backups too. It may have been damaged since it opened: checked again first.
        MaintenanceStep daily = new("backup", (between, ct) => BackUpIfDueAsync(async () =>
        {
            await RequireIntactAsync(ct).ConfigureAwait(false);
            await between(ct).ConfigureAwait(false);
        }, ct), Writes: true);
        return new MaintenanceRunner(steps, () => scheduler.IsActive(ImportPipeline.JobType),
            options.MaintenanceDelay ?? ((span, ct) => Task.Delay(span, ct)), periodic: () => near.DropIfIdle(), settled: ReturnMemory,
            repeated: daily);
    }

    // The start-up check reads every file's row: on 500,000 files the heap keeps some 250 MB committed afterwards while about
    // 25 MB of it are in use, well over the idle budget (M1b benchmark). One compacting collection gives it back; the live
    // heap is small, so the pause is short.
    private static void ReturnMemory() => GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);

    // ---- parts and notices

    /// <summary>What is open so far, and the one place that closes it (also after a failed open).</summary>
    private sealed class Parts
    {
        public LibrarySession? Session { get; set; }

        public JobScheduler? Scheduler { get; set; }

        public NearMatchIndex? Near { get; set; }

        public ImportPipeline? Pipeline { get; set; }

        public ThumbnailService? Thumbs { get; set; }

        public LoopQueue? Loops { get; set; }

        public MaintenanceRunner? Maintenance { get; set; }

        public CancellationTokenSource? Closing { get; set; }

        public MatchCounter? Matches { get; set; }

        public TagService? Tags { get; set; }
        public FolderService? Folders { get; set; }

        public ExportPlanner? Exports { get; set; }

        public ExportSweeps? Sweeps { get; set; }

        public Task DisposeAsync(Action<string>? step, bool rethrow) => CloseAsync(step, rethrow);

        private async Task CloseAsync(Action<string>? step, bool rethrow)
        {
            var errors = new List<Exception>();
            Closing?.Cancel();   // the SVG font warm-up's wait; it holds nothing of the library
            await Close("dispose.maintenance", Maintenance is null ? null : Maintenance.DisposeAsync).ConfigureAwait(false);
            await Close("dispose.match_counts", Matches is null ? null : Matches.DisposeAsync).ConfigureAwait(false);
            await Close("dispose.scheduler", Scheduler is null ? null : Scheduler.DisposeAsync).ConfigureAwait(false);
            await Close("dispose.export_sweeps", Sweeps is null ? null : Sweeps.DisposeAsync).ConfigureAwait(false);
            await Close("dispose.loop_queue", Loops is null ? null : Loops.DisposeAsync).ConfigureAwait(false);
            await Close("dispose.pipeline", Pipeline is null ? null : Pipeline.DisposeAsync).ConfigureAwait(false);
            await Close("dispose.near_match", Near is null ? null : Near.DisposeAsync).ConfigureAwait(false);
            await Close("dispose.thumbnails", Thumbs is null ? null : Thumbs.DisposeAsync).ConfigureAwait(false);
            await Close("dispose.tags", Tags is null ? null : Tags.DisposeAsync).ConfigureAwait(false);
            await Close("dispose.folders", Folders is null ? null : Folders.DisposeAsync).ConfigureAwait(false);
            await Close("dispose.library", Session is null ? null : Session.DisposeAsync).ConfigureAwait(false);
            Closing?.Dispose();
            if (errors.Count == 0) return;
            if (!rethrow)
            {
                foreach (var e in errors) Trace.TraceWarning($"Closing after a failed open: {e.Message}");
                return;
            }

            if (errors.Count == 1) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(errors[0]).Throw();
            throw new AggregateException("Closing the library failed.", errors);

            async Task Close(string name, Func<ValueTask>? dispose)
            {
                if (dispose is null) return;
                try
                {
                    await dispose().ConfigureAwait(false);
                    step?.Invoke(name);
                }
                catch (Exception e)
                {
                    errors.Add(e);
                }
            }
        }
    }

    /// <summary>The clean-ups of cancelled exports, one after another; closing waits for them.</summary>
    private sealed class ExportSweeps(ExportJob export) : IAsyncDisposable
    {
        private readonly object _lock = new();
        private Task _last = Task.CompletedTask;

        /// <summary>Sweeps the job, or with null every cancelled export.</summary>
        public void Add(long? job)
        {
            lock (_lock) _last = Then(_last, job);
        }

        private async Task Then(Task before, long? job)
        {
            await before.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
            try
            {
                if (job is { } id) await export.SweepAsync(id).ConfigureAwait(false);
                else await export.SweepCancelledAsync().ConfigureAwait(false);
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                Trace.TraceWarning($"A cancelled export was not cleaned up: {e.Message}");   // tried again at the next open
            }
        }

        public async ValueTask DisposeAsync()
        {
            Task last;
            lock (_lock) last = _last;
            await last.ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Collects notices until the open is complete (they are the host's startup notices), then keeps collecting until the first
    /// subscriber arrives, hands it the collected ones in order, and from then on raises each notice as it comes. The
    /// collection after the open holds the last <see cref="LateLimit"/> notices.
    /// </summary>
    private sealed class NoticeHub
    {
        private const int LateLimit = 256;
        private readonly object _lock = new();
        private List<HostNotice>? _startup = [];
        private readonly List<HostNotice> _late = [];
        private bool _handingOver;
        private bool _live;

        public event Action<HostNotice>? Raised;

        public void Add(HostNotice notice)
        {
            lock (_lock)
            {
                if (_startup is not null)
                {
                    _startup.Add(notice);
                    return;
                }

                if (!_live)
                {
                    if (_late.Count == LateLimit) _late.RemoveAt(0);
                    _late.Add(notice);
                    return;
                }
            }

            Deliver(Raised, notice);
        }

        /// <summary>Adds <paramref name="handler"/>; the first one also gets the notices that came while nobody listened.</summary>
        public void Subscribe(Action<HostNotice> handler)
        {
            lock (_lock)
            {
                Raised += handler;
                if (_live || _handingOver) return;
                _handingOver = true;
            }

            while (true)
            {
                HostNotice[] batch;
                lock (_lock)
                {
                    if (_late.Count == 0)
                    {
                        _live = true;   // nothing newer waits: from here on Add raises
                        _handingOver = false;
                        return;
                    }

                    batch = [.. _late];
                    _late.Clear();
                }

                foreach (var notice in batch) Deliver(handler, notice);   // outside the lock: a handler may do anything
            }
        }

        private static void Deliver(Action<HostNotice>? handler, HostNotice notice)
        {
            try
            {
                handler?.Invoke(notice);
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                Trace.TraceWarning($"A handler of the notice {notice} failed: {e.Message}");   // never into the scheduler or the maintenance
            }
        }

        public IReadOnlyList<HostNotice> Complete()
        {
            lock (_lock)
            {
                var startup = _startup ?? [];
                _startup = null;
                return startup;
            }
        }
    }

}
