using System.Buffers;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Curio.Core.Files;
using Curio.Core.Folders;
using Curio.Core.Hashing;
using Curio.Core.Import;
using Curio.Core.Jobs;
using Curio.Core.Library;
using Curio.Core.Thumbs;
using Curio.Data.Library;
using Curio.Data.Maintenance;
using Curio.Data.Repositories;

namespace Curio.Data.Import;

/// <summary>
/// Spec §5: free space → copy+hash → sniff → known SHA-256? → analyze → same pixels? → near match? → commit → rename →
/// recycle the original. One import per SHA-256 and per pixel hash runs at a time (ST-M1-2); a duplicate waits for the
/// first and then resolves against its result. The staged copy survives only when something needs it: a stored row (until
/// the rename, or as the file of a stored row with these bytes whose file is missing), an Import review row, a disk-full
/// pause (the resumed job finds it), or a failure of an import that found it already staged. A staged file that a row
/// references is never deleted here. The original is recycled only while the library file it resolved against has a good
/// copy (spec §5 step 8). Decoding runs on the calling
/// thread's continuations, so call <see cref="ImportAsync"/> from a job or worker thread, never the UI thread.
/// The pipeline owns its <see cref="ResourceGates"/> (two copy slots, one decode slot per core) and its commit batcher.
/// </summary>
public sealed class ImportPipeline : IAsyncDisposable
{
    private const int SqliteConstraint = 19;   // SQLITE_CONSTRAINT: a unique index says these bytes were stored meanwhile

    /// <summary>
    /// Import review kind, and the reason of its HeldForReview outcome, of a newcomer whose bytes (step 5) or pixels (step 7)
    /// match a library file in the Trash and no live file (<see cref="TrashedMatchAsync"/>): it is not resolved
    /// automatically, the user restores that file or discards the newcomer (<see cref="ImportReviewActions"/>). The original
    /// is kept (<see cref="OriginalAction.KeptLibraryCopyInTrash"/>), also for a repeat that the hold catches
    /// (<see cref="AlreadyHeld"/>), since the trashed copy is purged after the trash period (spec §8) and Discard drops the
    /// held one.
    /// </summary>
    internal const string InTrash = ImportReasons.InTrash;

    /// <summary>The job type <see cref="AsJobHandler"/> is registered under. Start-up repair keeps staged copies while such jobs wait (spec §8).</summary>
    public const string JobType = "import";

    /// <summary>Reason of a Failed adoption: the stored file's SHA-256 is not the one its name says.</summary>
    internal const string ContentMismatch = "content_mismatch";

    /// <summary>Reason of a Failed adoption: an executable or script extension, which the library never stores (ST-M1-10).</summary>
    internal const string DangerousExtension = "dangerous_extension";

    /// <summary>Reason of a Skipped adoption: the file was gone (a purge removed it) when its row was to be committed.</summary>
    internal const string FileGone = "file_gone";

    /// <summary>Reason of a Skipped adoption: the file's size or last-write time changed while it was read; the next check looks again.</summary>
    internal const string FileChanged = "file_changed";

    /// <summary>Reason of a Skipped adoption that would hold the bytes: <c>.staging</c> already has a file of that name, which start-up repair removes first.</summary>
    internal const string StagedCopyExists = "staged_copy_exists";

    /// <summary>Reason of an adoption whose bytes are held in Import review: their held copy is there (Skipped), or was restored from the stored file (HeldForReview).</summary>
    internal const string AlreadyHeld = ImportReasons.AlreadyHeld;

    /// <summary>
    /// Reason of a Skipped outcome whose hold ended meanwhile: an adoption that would restore its missing copy (Skip or Import
    /// anyway; the next check looks again), or an import of held bytes that the library has no live file for (Skip or Discard).
    /// </summary>
    internal const string HoldGone = ImportReasons.HoldGone;

    private const string PreviouslyDeleted = ImportReasons.PreviouslyDeleted;

    private readonly LibrarySession _s;
    private readonly ImportServices _svc;
    private readonly NearMatchIndex _near;
    private readonly IReadOnlySet<string> _quarantined;
    private readonly InFlightSet<Hash256> _shaFlight = new();
    private readonly InFlightSet<Hash256> _pixelFlight = new();
    // "Find the nearest, then add mine" is one step across imports (JoinNearIndexAsync). No test fails without it: the race
    // window is a few microseconds between two calls on HammingIndex, a sealed Core class the pipeline gets from
    // NearMatchIndex, so pausing inside it would need a production-only hook.
    private readonly object _nearLock = new();
    private readonly ResourceGates _gates = new();
    private readonly CommitBatcher _batcher;
    private readonly FolderNews _folderNews;

    /// <summary>Commits the pipeline asked for that are not finished yet (waiting for or inside their batch transaction).</summary>
    public int PendingCommits => _batcher.Pending;

    /// <summary>
    /// Told the id and type of every animation and video the pipeline stored, after the commit and the rename, outside its
    /// claims and locks (the host queues the preview loop). It must not block; its failure never changes an outcome.
    /// </summary>
    public Action<long, FileType>? OnImported { get; set; }

    /// <summary>Tests only: the wait between two tellings of <see cref="ImportServices.FoldersCommitted"/>.</summary>
    internal Func<TimeSpan, CancellationToken, Task> FolderNewsDelay { get; set; } = Task.Delay;

    /// <param name="quarantinedPaths">Staged paths whose decode crashed the app before (spec §9.3); stored without decoding.</param>
    public ImportPipeline(LibrarySession session, ImportServices services, NearMatchIndex nearMatch, IReadOnlySet<string> quarantinedPaths)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(nearMatch);
        ArgumentNullException.ThrowIfNull(quarantinedPaths);
        _s = session;
        _svc = services;
        _near = nearMatch;
        _quarantined = quarantinedPaths;
        _batcher = new CommitBatcher(session.Db.Writer);
        _folderNews = new FolderNews(services.FoldersCommitted, () => FolderNewsDelay);
    }

    /// <summary>The <c>import</c> job handler: the job's outcome is the <see cref="ImportJobResult"/> JSON of the import's outcome.</summary>
    public JobHandler AsJobHandler() => async (job, _, ct) =>
    {
        var p = JsonSerializer.Deserialize(job.Payload, JobJson.Default.ImportJobPayload)
                ?? throw new InvalidDataException($"Import job {job.Id} has no payload.");
        if (!_s.FilesRootAvailable) throw new PauseQueueException(LibrarySession.FilesRootUnavailableReason);   // waits, stays queued
        // Attempts counts this run, so more than one means the job ran before. original_removed: a job that ran before and
        // whose original is gone most likely finished before the app stopped (recycling the original is its last step).
        // Accepted: a job that was paused (disk full) or cancelled at shutdown also counts as "ran before", so if the user
        // removed its source meanwhile it ends Skipped rather than Failed. Nothing can be imported without the source either
        // way; any staged copy it kept is removed by the library check (spec §8).
        if (job.Attempts > 1 && !_s.Files.Exists(p.SourcePath))
        {
            return new ImportJobResult(nameof(ImportOutcomeKind.Skipped), ImportReasons.OriginalRemoved, null, nameof(OriginalAction.None)).ToJson();
        }

        var o = await ImportAsync(new ImportRequest(p.SourcePath, p.ArrivalName, p.DeleteOriginal, p.Folder), ct).ConfigureAwait(false);
        return ImportJobResult.From(o).ToJson();
    };

    // By name (the bytes and extension): the set's paths are under the files root of the open, which a relocation or a move
    // changes while the library is open. It holds a few names at most.
    private bool IsQuarantined(string path)
    {
        var name = Path.GetFileName(path);
        return _quarantined.Any(q => Path.GetFileName(q.AsSpan()).Equals(name, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Imports one file. Cancellation and <see cref="PauseQueueException"/> propagate; a full disk anywhere becomes
    /// <see cref="PauseQueueException"/> with reason <c>disk_full</c>; any other failure is a <see cref="ImportOutcomeKind.Failed"/> outcome.
    /// </summary>
    public async Task<ImportOutcome> ImportAsync(ImportRequest req, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(req);
        if (!_s.FilesRootAvailable) throw new PauseQueueException(LibrarySession.FilesRootUnavailableReason);
        var layout = _s.Layout;      // one snapshot per import: settings may change between imports
        var settings = _s.Settings;
        var inFlight = new ImportState(layout.StagingTempPath(Guid.NewGuid()));
        var crashed = false;
        ImportOutcome outcome;
        using (_near.Lease())
        {
            try
            {
                outcome = await RunAsync(req, layout, settings, inFlight, ct).ConfigureAwait(false);
                if (inFlight.AdoptedStaged && outcome.Kind != ImportOutcomeKind.Failed) inFlight.OwnsStaged = true;   // not needed after all
            }
            catch (SimulatedCrashException)
            {
                crashed = true;   // stopped dead: no cleanup, as after a real crash
                throw;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (PauseQueueException)
            {
                inFlight.KeepStaged();   // the resumed job finds the staged bytes
                throw;
            }
            catch (Exception e) when (DiskFull.Is(e))
            {
                inFlight.KeepStaged();
                Trace.TraceWarning($"Import of '{req.SourcePath}': the disk is full, the import queue pauses: {e.Message}");
                throw new PauseQueueException("disk_full", e);
            }
            catch (Exception e)
            {
                // A missing folder is the source's only when the source really is gone now (step 0 found it there).
                var reason = ImportReasons.ForFailure(e, req.SourcePath, sourceGone: () => !_s.Files.Exists(req.SourcePath));
                Trace.TraceWarning($"Import of '{req.SourcePath}' failed ({reason}): {e}");
                outcome = new ImportOutcome(ImportOutcomeKind.Failed, Reason: reason);
            }
            finally
            {
                if (!crashed) CleanUp(inFlight);
            }
        }

        outcome = RecycleOriginal(outcome, req, layout, inFlight);
        // Last: the claims are released and the original is handled, so nothing waits for a thumbs.db writer turn.
        if (outcome.Kind == ImportOutcomeKind.Imported && inFlight.SmallThumb is { } small)
            await StoreSmallThumbAsync(small.FileId, small.Sha256, small.Thumb).ConfigureAwait(false);
        if (outcome is { Kind: ImportOutcomeKind.Imported, FileId: { } stored } && inFlight.Moving is { } moving)
            Announce(stored, moving);
        return outcome;
    }

    private async Task<ImportOutcome> RunAsync(ImportRequest req, LibraryLayout layout, LibrarySettings settings, ImportState a, CancellationToken ct)
    {
        // 0. Free space (spec §9.1): pause before copying when the copy would eat into the reserve.
        var size = (_s.Files.Stat(req.SourcePath) ?? throw new FileNotFoundException("The file to import was not found.", req.SourcePath)).Size;
        if (_svc.FreeSpace.AvailableBytes(layout.FilesRoot) < size + DiskFull.ReserveBytes
            || _svc.FreeSpace.AvailableBytes(layout.LibraryRoot) < DiskFull.ReserveBytes)
        {
            throw new PauseQueueException("disk_full");
        }

        // 1. Copy and hash. The copier has closed the temp file when it returns, so moving it works on Windows too.
        StagedCopy copy;
        await _gates.Io.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            copy = await _svc.Copier.CopyAndHashAsync(req.SourcePath, a.Temp, ct).ConfigureAwait(false);
        }
        finally
        {
            _gates.Io.Release();
        }

        a.SourceAsCopied = new FileStat(req.SourcePath, copy.Size, copy.SourceLastWriteMs);

        // 2. Sniff (spec §5 step 3); the zone is read now, while the source is surely still there.
        var type = _svc.Sniffer.Sniff(copy.Head);
        var ext = ExtensionPolicy.ForStorage(type?.Ext, req.ArrivalName);
        var mime = type?.Mime ?? "application/octet-stream";
        var zone = _svc.Motw.ReadZone(req.SourcePath);

        // 3. One import per SHA-256 (ST-M1-2): a waiter claims after the first is done and sees its result in step 5.
        while (!_shaFlight.TryClaim(copy.Sha256, out var wait)) await wait.WaitAsync(ct).ConfigureAwait(false);
        a.Sha = copy.Sha256;

        // 4. Name the staged bytes by their hash (ST-M1-1). A staged file already there is used when it holds those bytes
        //    (size, then SHA-256): a name is no proof, and this import's copy is the last one once the original is recycled.
        //    A file that does not is replaced. When a row references it (a held item, a commit whose move into the store
        //    failed) it is used but never deleted here; otherwise it is a leftover of an earlier import of these bytes
        //    (paused or interrupted), adopted by this one.
        var staged = layout.StagedPath(copy.Sha256, ext);
        a.Staged = staged;
        if (_s.Files.Stat(staged) is { } there)
        {
            var referenced = IsStagedFileReferenced(copy.Sha256, ext, Path.GetFileName(staged));
            if (there.Size == copy.Size && await LibraryCheck.Sha256Async(_s.Files, staged, ct).ConfigureAwait(false) == copy.Sha256)
            {
                _s.Files.Delete(a.Temp);
                a.AdoptedStaged = !referenced;
            }
            else
            {
                Trace.TraceWarning($"Import: '{staged}' does not hold the bytes its name says; this import's copy replaces it.");
                _s.Files.Delete(staged);
                _s.Files.MoveAtomic(a.Temp, staged);
                a.OwnsStaged = !referenced;
            }
        }
        else
        {
            _s.Files.MoveAtomic(a.Temp, staged);
            a.OwnsStaged = true;
        }

        _s.Crash.Hit(CrashPoint.ImportAfterStage);

        var state = IsQuarantined(staged) ? DecodeState.Quarantined
            : type is null ? DecodeState.Unsupported
            : DecodeState.Ok;

        // 5. A SHA-256 the library knows. A previously deleted file, or a copy of a trashed one, is analysed (step 6) before it is held.
        Task<ImageAnalysis> Analyse() => AnalyseAsync(type, staged, state, settings, ct);
        if (await ResolveKnownAsync(req, copy, staged, ext, mime, zone, a, Analyse, ct).ConfigureAwait(false) is { } known) return known;

        // 6. Analyse images and videos.
        var analysis = await Analyse().ConfigureAwait(false);
        var file = NewFileFrom(copy, ext, mime, analysis, zone);

        // 7. Same pixels as a stored file: one import per pixel hash, like step 3.
        if (analysis.PixelHash is { } px)
        {
            while (!_pixelFlight.TryClaim(px, out var wait)) await wait.WaitAsync(ct).ConfigureAwait(false);
            a.Pixel = px;
            if (await SamePixelsAsync(req, file, staged, a, ct).ConfigureAwait(false) is { } same) return same;
        }

        // 8. Near match. Every analysed pHash joins the index at once, so a near-twin later in the batch is held too
        //    (ST-M1-2); low-detail images only skip the lookup (ST-M1-6). The hash-only entry is promoted on commit,
        //    kept when held, and removed again on any other end.
        if (analysis.PHash is { } ph)
        {
            var hit = await JoinNearIndexAsync(copy.Sha256, ph, analysis.LowDetail ? null : settings.NearMatchDistance, a, ct).ConfigureAwait(false);
            if (hit is { } h)
            {
                await _batcher.CommitAsync((c, tx) => ImportReviewRepository.Add(c, tx,
                    new ReviewItem(0, ImportReasons.NearMatch, Path.GetFileName(staged), file, req.ArrivalName, req.SourcePath,
                        h.Ref.FileId, h.Ref.Sha256?.ToArray(), h.Distance) { FolderTargets = Targets(req) }, _s.Clock.NowMs)).ConfigureAwait(false);
                a.Held();
                return new ImportOutcome(ImportOutcomeKind.HeldForReview, h.Ref.FileId, ImportReasons.NearMatch);
            }
        }

        // 9. Commit, then rename (spec §9.2 write order).
        file = file with { DiskMtime = _s.Files.Stat(staged)?.LastWriteMs ?? _s.Clock.NowMs };   // a rename keeps the mtime
        long id;
        Placed placed;
        try
        {
            (id, placed) = await _batcher.CommitAsync((c, tx) =>
            {
                var now = _s.Clock.NowMs;
                var added = CommitNew(c, tx, file, req.ArrivalName, now);
                return (added, FolderPlacement.PlaceIn(c, tx, Targets(req), added, now));
            }).ConfigureAwait(false);
        }
        catch (SqliteException e) when (e.SqliteErrorCode == SqliteConstraint)
        {
            // Stored meanwhile by another writer: a duplicate after all, never a failed batch (spec §5 step 1).
            if (await ResolveKnownAsync(req, copy, staged, ext, mime, zone, a, () => Task.FromResult(analysis), ct).ConfigureAwait(false) is { } resolved)
            {
                return resolved;
            }

            var conflict = ImportReasons.WithDetail(ImportReasons.CommitConflict, e.Message);
            Trace.TraceWarning($"Import of '{req.SourcePath}' failed ({conflict}): no stored row explains the conflict.");
            return new ImportOutcome(ImportOutcomeKind.Failed, Reason: conflict);
        }

        a.KeepStaged();                    // the row needs these bytes until the rename (start-up repair finishes it)
        a.NearIndex?.Promote(copy.Sha256, id);
        a.NearIndex = null;
        _folderNews.Add(placed);
        _s.Crash.Hit(CrashPoint.ImportAfterCommit);
        try
        {
            _s.Files.MoveAtomic(staged, layout.StoredPath(copy.Sha256, ext));
        }
        catch (Exception e) when ((e is IOException or UnauthorizedAccessException) && !DiskFull.Is(e))
        {
            Trace.TraceWarning($"Import of '{req.SourcePath}': file {id} is committed but its move into the store failed; start-up repair finishes it: {e.Message}");
            return new ImportOutcome(ImportOutcomeKind.Failed, id, ImportOutcome.StoredMovePendingPrefix + e.Message);
        }

        _s.Crash.Hit(CrashPoint.ImportAfterRename);
        if (analysis.Thumb is { } thumb) a.SmallThumb = (id, copy.Sha256, thumb);   // stored by ImportAsync, last
        a.Moving = MovingType(file);
        return new ImportOutcome(ImportOutcomeKind.Imported, id);
    }

    /// <summary>The type of a new file that moves (a video, or an image of several frames); null for a still.</summary>
    internal static FileType? MovingType(NewFile file)
    {
        var type = FileType.FromStored(file.Mime, file.Ext);
        return type.Kind == MediaKind.Video || (type.Kind == MediaKind.Image && file.FrameCount > 1) ? type : null;
    }

    private void Announce(long fileId, FileType type)
    {
        try
        {
            OnImported?.Invoke(fileId, type);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Trace.TraceWarning($"Import: the follow-up of file {fileId} could not be queued: {e.Message}");
        }
    }

    /// <summary>
    /// Writes the <c>t256</c> the analysis made to <c>thumbs.db</c> after the commit and rename (spec §5 step 7), once the
    /// import holds no claim (thumbs.db's writer may be busy with a large clear or eviction). Best effort: it never changes
    /// the outcome, and a missing thumbnail is made again when it is first shown.
    /// </summary>
    private async Task StoreSmallThumbAsync(long fileId, Hash256 sha, EncodedThumb thumb)
    {
        try
        {
            await _s.Thumbs.PutAsync(fileId, ThumbKind.T256, thumb, ThumbSpec.SourceKey(sha, null)).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Trace.TraceWarning($"Import: could not store the t256 of file {fileId}; it is made again when shown: {e.Message}");
        }
    }

    /// <summary>
    /// Library check (spec §8): takes in a stored file that no row names, e.g. after an older backup was restored, or a
    /// purge whose file step never ran. Its name is its hash, so the bytes are hashed first (streamed through
    /// <see cref="IFileStore"/>) and must match it (else Failed, <see cref="ContentMismatch"/>). Then, under the SHA-256 claim
    /// as for an import:
    /// <list type="bullet">
    /// <item>bytes that have a row (under any extension): AlreadyInLibrary, nothing changes;</item>
    /// <item>bytes waiting in Import review: the hold keeps them. A held copy that is missing is restored from this file
    /// (HeldForReview) if the hold is still there; otherwise both copies stay (Skipped, <see cref="AlreadyHeld"/>, which the
    /// check reports). Never a second row, as for an import (spec §4 notes);</item>
    /// <item>bytes the library let go (SHA-256 <c>deleted</c>, with or without do-not-reimport, <c>ignored</c> or
    /// <c>replaced</c>): held in Import review as <c>previously_deleted</c>, the file moving to <c>.staging</c>; never stored
    /// as a live file again without the user. The SHA-256 row is not changed: <c>replaced</c> bytes keep their
    /// <c>replaced_by_file_id</c> link there, but the review item does not carry it (it matches the bytes' own hash), so
    /// Import anyway stores them as a new file whose SHA-256 becomes <c>in_library</c> and the link goes;</item>
    /// <item>otherwise: stored in place under its current name, with no copy and no rename. The row's extension is the
    /// name's even when the sniffed type would get another (an older version may have named it), the image is analysed as
    /// in an import, and the Mark of the Web zone is unknown (null). This includes a SHA-256 known as <c>same_pixels</c>
    /// (other bytes of a stored image): unlike an import, which only adds its name to that image, it becomes a file of its
    /// own, its SHA-256 and MD5 turn <c>in_library</c> for it, and the pixel-hash row stays with the file that holds it, as
    /// for Import anyway. Its bytes are in the store already, and dropping them is not the check's to decide.</item>
    /// </list>
    /// A dangerous extension (which the library never writes, ST-M1-10) is not taken in (Failed, <see cref="DangerousExtension"/>).
    /// The file is looked at again and its row or hold committed under <see cref="LibrarySession.TrashMoves"/>, where the
    /// purge removes leftover store copies, so no row names a file the purge has just removed. The caller holds the
    /// maintenance gate shared and must not hold <c>TrashMoves</c> or be inside a writer turn.
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="storedPath"/> is not a store path named <c>&lt;sha256&gt;.&lt;ext&gt;</c>.</exception>
    /// <exception cref="IOException">Reading or moving the file failed.</exception>
    public async Task<ImportOutcome> AdoptStoredAsync(string storedPath, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(storedPath);
        var layout = _s.Layout;
        var settings = _s.Settings;
        var name = Path.GetFileName(storedPath);
        if (!LibraryLayout.TryParseStoreName(name, out var named, out var ext)
            || !string.Equals(Path.GetFullPath(storedPath), Path.GetFullPath(layout.StoredPath(named, ext)), StringComparison.Ordinal))
        {
            throw new ArgumentException($"'{storedPath}' is not a stored file of this library.", nameof(storedPath));
        }

        if (ExtensionPolicy.IsDangerous(ext)) return new ImportOutcome(ImportOutcomeKind.Failed, Reason: DangerousExtension);
        if (_s.Files.Stat(storedPath) is not { } before) return new ImportOutcome(ImportOutcomeKind.Skipped, Reason: FileGone);
        var (sha, md5, size, head) = await HashStoredAsync(storedPath, ct).ConfigureAwait(false);
        if (sha != named) return new ImportOutcome(ImportOutcomeKind.Failed, Reason: ContentMismatch);
        if (size != before.Size) return new ImportOutcome(ImportOutcomeKind.Skipped, Reason: FileChanged);

        while (!_shaFlight.TryClaim(sha, out var wait)) await wait.WaitAsync(ct).ConfigureAwait(false);
        ImportOutcome outcome;
        EncodedThumb? thumb;
        FileType? moving;
        try
        {
            FileRow? row;
            string? heldName;
            KnownHash? k;
            using (var c = _s.Db.OpenReader())
            using (var tx = c.BeginTransaction(deferred: true))
            {
                row = FilesRepository.GetBySha(c, tx, sha);
                heldName = ImportReviewRepository.HeldStagedName(c, tx, sha.ToArray());
                k = KnownHashesRepository.Get(c, tx, HashAlgo.Sha256, sha.ToArray());
            }

            if (row is not null) return new ImportOutcome(ImportOutcomeKind.AlreadyInLibrary, row.Id);
            if (heldName is not null) return RestoreHeldCopy(storedPath, sha, layout.StagingDir);

            var hold = k is { Status: KnownHashStatus.Deleted or KnownHashStatus.Ignored or KnownHashStatus.Replaced };
            var type = _svc.Sniffer.Sniff(head);
            var state = IsQuarantined(storedPath) ? DecodeState.Quarantined
                : type is null ? DecodeState.Unsupported
                : DecodeState.Ok;
            var analysis = await AnalyseAsync(type, storedPath, state, settings, ct).ConfigureAwait(false);
            var file = NewFile.FromAnalysis(sha, md5, ext, size, type?.Mime ?? "application/octet-stream", analysis, before.LastWriteMs, null)
                with { PHash = hold ? analysis.PHash ?? k!.PHash : analysis.PHash };
            outcome = CommitAdoption(storedPath, before, file, name, hold);
            thumb = analysis.Thumb;
            moving = MovingType(file);
        }
        finally
        {
            _shaFlight.Release(sha);
        }

        // After the claim is released, as for an import.
        if (outcome is { Kind: ImportOutcomeKind.Imported, FileId: { } id } && thumb is not null)
            await StoreSmallThumbAsync(id, sha, thumb).ConfigureAwait(false);
        if (outcome is { Kind: ImportOutcomeKind.Imported, FileId: { } stored } && moving is not null)
            Announce(stored, moving);
        return outcome;
    }

    /// <summary>
    /// After a backup was restored: a file in <c>.staging</c> or <c>.trash</c> that no row and no held item accounts for,
    /// already confirmed to hold the bytes <paramref name="sha"/>, becomes an Import review item (<c>near_match</c> with no
    /// match and no distance), its bytes in <c>.staging</c> under their hash. The user decides; nothing is stored or deleted.
    /// </summary>
    internal async Task HoldRestoredAsync(string path, Hash256 sha, string ext, CancellationToken ct)
    {
        var (_, md5, size, head) = await HashStoredAsync(path, ct).ConfigureAwait(false);
        var type = _svc.Sniffer.Sniff(head);
        var staged = _s.Layout.StagedPath(sha, ext);
        var state = IsQuarantined(staged) ? DecodeState.Quarantined
            : type is null ? DecodeState.Unsupported
            : DecodeState.Ok;
        var analysis = await AnalyseAsync(type, path, state, _s.Settings, ct).ConfigureAwait(false);
        var file = NewFile.FromAnalysis(sha, md5, ext, size, type?.Mime ?? "application/octet-stream", analysis, 0, null);
        lock (_s.TrashMoves)
        {
            // Another file of that name there is left to the caller's next pass: never overwritten.
            if (!string.Equals(path, staged, StringComparison.Ordinal) && _s.Files.Exists(staged))
                throw new IOException($"'{staged}' is in the way of '{path}'.");
            var now = _s.Clock.NowMs;
            _s.Db.Writer.RunAsync((c, tx) =>
            {
                ImportReviewRepository.Add(c, tx,
                    new ReviewItem(0, ImportReasons.NearMatch, Path.GetFileName(staged), file, Path.GetFileName(staged), null, null, null, null), now);
                return 0;
            }, ct).GetAwaiter().GetResult();
            // DB first (spec §9.2): after a crash here the next pass finds the hold and moves the file then.
            if (!string.Equals(path, staged, StringComparison.Ordinal)) _s.Files.MoveAtomic(path, staged);
        }

        if (file.PHash is { } ph) _near.IfLoaded(i => i.Add(ph, new PHashRef(null, sha)));
    }

    /// <summary>
    /// The held copy of these bytes is restored from the stored file when it is missing; otherwise both stay. The hold is read
    /// again, and the file moved, in a writer turn: Skip and Import anyway end a hold in a writer turn, so the copy is never
    /// restored for a hold that has just ended (it would sit unreferenced in <c>.staging</c>). Under
    /// <see cref="LibrarySession.TrashMoves"/>, as <see cref="CommitAdoption"/> (no writer turn takes it).
    /// </summary>
    private ImportOutcome RestoreHeldCopy(string storedPath, Hash256 sha, string stagingDir)
    {
        lock (_s.TrashMoves)
        {
            if (_s.Files.Stat(storedPath) is null) return new ImportOutcome(ImportOutcomeKind.Skipped, Reason: FileGone);
            return _s.Db.Writer.RunAsync((c, tx) =>
            {
                if (ImportReviewRepository.HeldStagedName(c, tx, sha.ToArray()) is not { } name) return new ImportOutcome(ImportOutcomeKind.Skipped, Reason: HoldGone);
                var held = Path.Combine(stagingDir, name);
                if (_s.Files.Exists(held)) return new ImportOutcome(ImportOutcomeKind.Skipped, Reason: AlreadyHeld);
                _s.Files.MoveAtomic(storedPath, held);
                return new ImportOutcome(ImportOutcomeKind.HeldForReview, Reason: AlreadyHeld);
            }).GetAwaiter().GetResult();
        }
    }

    /// <summary>
    /// The adoption's commit, under <see cref="LibrarySession.TrashMoves"/>: the file must still be there unchanged, and the
    /// row (or the hold) is committed while no purge step can remove it. Waiting for the writer under the lock cannot
    /// deadlock: no writer turn takes <c>TrashMoves</c>.
    /// </summary>
    private ImportOutcome CommitAdoption(string storedPath, FileStat before, NewFile file, string name, bool hold)
    {
        var staged = _s.Layout.StagedPath(file.Sha256, file.Ext);
        var sha = file.Sha256.ToArray();
        lock (_s.TrashMoves)
        {
            if (_s.Files.Stat(storedPath) is not { } now) return new ImportOutcome(ImportOutcomeKind.Skipped, Reason: FileGone);
            if (now.Size != before.Size || now.LastWriteMs != before.LastWriteMs) return new ImportOutcome(ImportOutcomeKind.Skipped, Reason: FileChanged);
            if (hold && _s.Files.Exists(staged)) return new ImportOutcome(ImportOutcomeKind.Skipped, Reason: StagedCopyExists);
            var time = _s.Clock.NowMs;
            var (step, id, phash) = _s.Db.Writer.RunAsync((c, tx) =>
            {
                // Read again in the writer: Import anyway takes no SHA-256 claim.
                if (FilesRepository.GetBySha(c, tx, file.Sha256) is { } row) return (AdoptStep.HasRow, row.Id, (ulong?)null);
                if (ImportReviewRepository.HeldStagedName(c, tx, sha) is not null) return (AdoptStep.Held, 0L, null);
                if (hold)
                {
                    ImportReviewRepository.Add(c, tx, new ReviewItem(0, PreviouslyDeleted, Path.GetFileName(staged), file, name, storedPath, null, sha, 0), time);
                    return (AdoptStep.HeldNow, 0L, file.PHash);
                }

                var newId = CommitNew(c, tx, file, name, time);
                return (AdoptStep.Stored, newId, KnownHashesRepository.Get(c, tx, HashAlgo.Sha256, sha)?.PHash);
            }).GetAwaiter().GetResult();

            switch (step)
            {
                case AdoptStep.HasRow:
                    return new ImportOutcome(ImportOutcomeKind.AlreadyInLibrary, id);
                case AdoptStep.Held:
                    return new ImportOutcome(ImportOutcomeKind.Skipped, Reason: AlreadyHeld);
                case AdoptStep.HeldNow:
                    // DB first (spec §9.2): after a crash here the next check finds the hold and moves the file then.
                    _s.Files.MoveAtomic(storedPath, staged);
                    if (phash is { } held) _near.IfLoaded(i => i.Add(held, new PHashRef(null, file.Sha256)));
                    return new ImportOutcome(ImportOutcomeKind.HeldForReview, Reason: PreviouslyDeleted);
                default:
                    if (phash is { } ph) _near.IfLoaded(i => i.Add(ph, new PHashRef(id, null)));
                    return new ImportOutcome(ImportOutcomeKind.Imported, id);
            }
        }
    }

    /// <summary>SHA-256 and MD5 of a stored file in one streamed read, with its size and first 4,096 bytes (for the sniffer).</summary>
    private async Task<(Hash256 Sha256, Md5Hash Md5, long Size, byte[] Head)> HashStoredAsync(string path, CancellationToken ct)
    {
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var md5 = IncrementalHash.CreateHash(HashAlgorithmName.MD5);
        var buffer = ArrayPool<byte>.Shared.Rent(1 << 20);
        var head = new byte[4096];
        var headLen = 0;
        long size = 0;
        try
        {
            var stream = _s.Files.OpenRead(path);
            await using (stream.ConfigureAwait(false))
            {
                int n;
                while ((n = await stream.ReadAsync(buffer.AsMemory(0, 1 << 20), ct).ConfigureAwait(false)) > 0)
                {
                    if (headLen < head.Length)
                    {
                        var take = Math.Min(head.Length - headLen, n);
                        buffer.AsSpan(0, take).CopyTo(head.AsSpan(headLen));
                        headLen += take;
                    }

                    sha.AppendData(buffer, 0, n);
                    md5.AppendData(buffer, 0, n);
                    size += n;
                }
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }

        return (Hash256.FromBytes(sha.GetHashAndReset()), Md5Hash.FromBytes(md5.GetHashAndReset()), size, head[..headLen]);
    }

    private enum AdoptStep { HasRow, Held, HeldNow, Stored }

    /// <summary>
    /// Step 6: images go to the image analyzer, videos to the video analyzer (ffprobe, then the pHash of the automatic
    /// frame), SVGs to the vector analyzer (rendered from memory, spec §7.6), all under the CPU gate.
    /// A quarantined or unknown file keeps its decode state and has no dimensions or hashes. An analysis that found no
    /// capacity free (<see cref="ImageAnalysis.Busy"/>) is stored <c>unsupported</c> like any other, with
    /// <see cref="NewFile.ReanalysisDue"/> set: every caller (the import and the adoption of a stored file) builds its
    /// <see cref="NewFile"/> with <see cref="NewFile.FromAnalysis"/>, and <see cref="CommitNew"/> then sets the library's
    /// <see cref="SettingsRepository.ReanalysisDueKey"/> in the transaction that stores the row, so the background re-analysis
    /// (plan Task 6b) looks at it again. Set any earlier, a pass could clear the flag before the row exists and never see the
    /// file. An analysis held in Import review keeps no Busy bit: Import anyway sets the flag for every held SVG it stores
    /// <c>unsupported</c>.
    /// </summary>
    private async Task<ImageAnalysis> AnalyseAsync(FileType? type, string staged, DecodeState state, LibrarySettings settings, CancellationToken ct)
    {
        if (type is not { Kind: MediaKind.Image or MediaKind.Video or MediaKind.Vector } || state != DecodeState.Ok)
            return new ImageAnalysis(null, null, null, null, null, null, false, state);
        ImageAnalysis analysis;
        await _gates.Cpu.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var limits = new AnalysisLimits(settings.PixelLimit, settings.AnimationWorkCap, settings.LowDetailFloor);
            analysis = type.Kind switch
            {
                MediaKind.Video => await _svc.Analyzer.AnalyzeVideoAsync(staged, limits, ct).ConfigureAwait(false),
                MediaKind.Vector => await _svc.Analyzer.AnalyzeVectorAsync(staged, limits, ct).ConfigureAwait(false),
                _ => await _svc.Analyzer.AnalyzeImageAsync(staged, type.Ext, limits, ct).ConfigureAwait(false),
            };
        }
        finally
        {
            _gates.Cpu.Release();
        }

        return analysis;
    }

    private static NewFile NewFileFrom(StagedCopy copy, string ext, string mime, ImageAnalysis a, int? zone) =>
        NewFile.FromAnalysis(copy.Sha256, copy.Md5, ext, copy.Size, mime, a, 0, zone);

    /// <summary>
    /// Adds this import's hash-only entry to the near-match index, first looking for the nearest entry within
    /// <paramref name="lookUpWithin"/> unless it is null. Find-then-add is one step across imports, so of two near-twins
    /// exactly one sees the other. The entry is promoted on commit, kept when held, and removed again on any other end
    /// (<see cref="CleanUp"/>). Joins once per import: a second call (a duplicate found at commit) changes nothing.
    /// </summary>
    private async Task<(PHashRef Ref, int Distance)?> JoinNearIndexAsync(Hash256 sha, ulong phash, int? lookUpWithin, ImportState a, CancellationToken ct)
    {
        if (a.NearIndex is not null) return null;
        var index = await _near.GetAsync().WaitAsync(ct).ConfigureAwait(false);
        lock (_nearLock)
        {
            // A deleted copy of these very bytes is in the index as a hash-only entry, and is no near match of itself:
            // it is replaced by this import's entry, which stays if the import fails, since the DB still has it.
            var remembered = index.Remove(sha);
            var hit = lookUpWithin is { } d ? index.FindNearest(phash, d) : null;
            index.Add(phash, new PHashRef(null, sha));
            a.NearIndex = index;
            a.DropNearEntry = !remembered;
            return hit;
        }
    }

    /// <summary>
    /// Whether a staged file that was already there is needed by a row: the Import review row of these bytes holds it
    /// under this name, or a <c>files</c> row with these bytes and this extension may still be waiting for its move into
    /// the store (spec §8 repair finishes it). Read under the SHA-256 claim, so no other import changes the answer.
    /// </summary>
    private bool IsStagedFileReferenced(Hash256 sha, string ext, string stagedName)
    {
        using var c = _s.Db.OpenReader();
        using var tx = c.BeginTransaction(deferred: true);
        return string.Equals(ImportReviewRepository.HeldStagedName(c, tx, sha.ToArray()), stagedName, StringComparison.OrdinalIgnoreCase)
               || (FilesRepository.GetBySha(c, tx, sha) is { } row && string.Equals(row.Ext, ext, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Step 5: the outcome when a known SHA-256 ends the import here, else null.</summary>
    /// <param name="analyse">Gives the step-6 analysis, which a previously deleted file needs before it is held.</param>
    private async Task<ImportOutcome?> ResolveKnownAsync(ImportRequest req, StagedCopy copy, string staged, string ext, string mime,
        int? zone, ImportState a, Func<Task<ImageAnalysis>> analyse, CancellationToken ct)
    {
        var sha = copy.Sha256.ToArray();
        (string StagedName, string Kind)? held;
        KnownHash? k;
        FileRow? target;
        using (var c = _s.Db.OpenReader())
        using (var tx = c.BeginTransaction(deferred: true))   // one snapshot for all lookups
        {
            held = ImportReviewRepository.Held(c, tx, sha);
            k = KnownHashesRepository.Get(c, tx, HashAlgo.Sha256, sha);
            target = k?.FileId is long id ? FilesRepository.GetById(c, tx, id) : null;
        }

        if (held is var (heldName, heldKind))
        {
            // Already waiting in Import review: that row and its staged bytes stay as they are, under its first arrival
            // name. A copy under the held name is the held file itself (or restores it). A copy staged under another
            // extension is not needed while the held bytes are there; when they are gone, it takes their place, so the
            // row points at real bytes again.
            if (heldKind == InTrash) a.LibraryCopyInTrash = true;
            var heldPath = Path.Combine(Path.GetDirectoryName(staged)!, heldName);
            if (string.Equals(heldName, Path.GetFileName(staged), StringComparison.OrdinalIgnoreCase))
            {
                a.KeepStaged();
            }
            else if ((a.OwnsStaged || a.AdoptedStaged) && !_s.Files.Exists(heldPath))
            {
                _s.Files.MoveAtomic(staged, heldPath);
                a.KeepStaged();
            }

            if (req.Folder is { } place)
            {
                var (waiting, live) = await PlaceHeldAsync(sha, place).ConfigureAwait(false);
                if (live is not null)
                {
                    a.LibraryCopyInTrash = false;
                    return new ImportOutcome(live.Sha256 == copy.Sha256 ? ImportOutcomeKind.AlreadyInLibrary : ImportOutcomeKind.SamePixels, live.Id);
                }

                if (!waiting) return new ImportOutcome(ImportOutcomeKind.Skipped, Reason: HoldGone);
            }

            return new ImportOutcome(ImportOutcomeKind.HeldForReview, Reason: AlreadyHeld);
        }

        if (k is null) return null;
        var now = _s.Clock.NowMs;
        switch (k.Status)
        {
            case KnownHashStatus.InLibrary or KnownHashStatus.SamePixels when target is not null:
                if (target.Status != "trashed"
                    && await CommitLiveMatchAsync(target.Id, (c, tx, _) =>
                        {
                            FileNamesRepository.Add(c, tx, target.Id, req.ArrivalName, "import", now);
                            return FolderPlacement.PlaceIn(c, tx, Targets(req), target.Id, now);
                        })
                        .ConfigureAwait(false) is { } live)
                {
                    return Resolved(live, copy.Sha256, staged, a);
                }

                // In the Trash when read, or trashed (or purged) before the commit. Analysed first, as a previously deleted
                // file: the row must be complete, since the user may import it as it is once the trashed file is purged.
                var analysed = await analyse().ConfigureAwait(false);
                return await TrashedMatchAsync(req, NewFileFrom(copy, ext, mime, analysed, zone), staged, target, a, ct).ConfigureAwait(false);
            case KnownHashStatus.Replaced:
                // Nothing is recorded; only a folder asked for takes the replacement, unless that is in the Trash.
                if (req.Folder is not null && k.ReplacedByFileId is long replacement)
                {
                    _folderNews.Add(await _batcher.CommitAsync((c, tx) =>
                        FilesRepository.GetById(c, tx, replacement) is { Status: not "trashed" }
                            ? FolderPlacement.PlaceIn(c, tx, Targets(req), replacement, now)
                            : Placed.Nowhere).ConfigureAwait(false));
                }

                return new ImportOutcome(ImportOutcomeKind.OriginalExists, k.ReplacedByFileId);
            case KnownHashStatus.Deleted when k.DoNotReimport:
                // Analysed first, so the review row is complete and Import anyway can commit it as it is. The remembered
                // deletion decides the outcome: no same-pixels or near-match step. The pHash joins the index as a hash-only
                // entry, as a reload from the DB would load it; the remembered pHash stands in when the analysis has none.
                var analysis = await analyse().ConfigureAwait(false);
                var file = NewFileFrom(copy, ext, mime, analysis, zone) with { PHash = analysis.PHash ?? k.PHash };
                if (file.PHash is { } ph) await JoinNearIndexAsync(copy.Sha256, ph, null, a, ct).ConfigureAwait(false);
                await _batcher.CommitAsync((c, tx) => ImportReviewRepository.Add(c, tx,
                    new ReviewItem(0, PreviouslyDeleted, Path.GetFileName(staged), file, req.ArrivalName, req.SourcePath, null, sha, 0)
                        { FolderTargets = Targets(req) }, now))
                    .ConfigureAwait(false);
                a.Held();
                return new ImportOutcome(ImportOutcomeKind.HeldForReview, Reason: PreviouslyDeleted);
            case KnownHashStatus.Ignored:
                return new ImportOutcome(ImportOutcomeKind.Skipped, Reason: ImportReasons.Ignored);
            default:
                return null;   // deleted without do-not-reimport, or its file is gone: import it again
        }
    }

    /// <summary>
    /// The outcome of a newcomer resolved against the live file <paramref name="target"/> (step 5 or 7, or a match in the
    /// Trash restored meanwhile): AlreadyInLibrary for its very bytes, else SamePixels. Its very bytes are never dropped while
    /// the target's file is missing where its status says: this import's staged copy becomes that file, under the row's
    /// extension (<see cref="TrashPlacement.PlaceCopyIfMissing"/>, as Import review's actions do), and stays owned (deleted on
    /// exit) unless it is placed. A staged copy that a row references (a commit whose move is pending) is left to start-up
    /// repair. No maintenance gate is taken: a files-root move holds import jobs before it starts. Whether the original may
    /// go is decided on the file as it is then (<see cref="LibraryCopyProblem"/>).
    /// </summary>
    private ImportOutcome Resolved(FileRow target, Hash256 sha, string staged, ImportState a)
    {
        if (target.Sha256 != sha) return new ImportOutcome(ImportOutcomeKind.SamePixels, target.Id);
        if (a.OwnsStaged || a.AdoptedStaged)
        {
            try
            {
                if (TrashPlacement.PlaceCopyIfMissing(_s, staged, sha)) a.KeepStaged();   // moved: it is the row's file now
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // As Import review keeps a held copy whose move failed: start-up repair or the library check deals with it.
                a.KeepStaged();
                Trace.TraceWarning($"Import: file {target.Id} has no copy and '{staged}' could not be put in its place; it stays for start-up repair: {e.Message}");
            }
        }

        return new ImportOutcome(ImportOutcomeKind.AlreadyInLibrary, target.Id);
    }

    /// <summary>
    /// Step 7: a stored file with the same pixels takes the newcomer's hashes and name (<see cref="RecordMatch"/>); one in the
    /// Trash, when read or by the commit (<see cref="CommitLiveMatchAsync"/>), holds the newcomer, unless a live file has
    /// those pixels by the time the hold commits (<see cref="TrashedMatchAsync"/>).
    /// </summary>
    private async Task<ImportOutcome?> SamePixelsAsync(ImportRequest req, NewFile f, string staged, ImportState a, CancellationToken ct)
    {
        KnownHash? k;
        FileRow? target;
        using (var c = _s.Db.OpenReader())
        using (var tx = c.BeginTransaction(deferred: true))
        {
            k = KnownHashesRepository.Get(c, tx, HashAlgo.Pixel, f.PixelHash!.Value.ToArray());
            target = k is { Status: KnownHashStatus.InLibrary, FileId: long id } ? FilesRepository.GetById(c, tx, id) : null;
        }

        if (target is null) return null;
        var now = _s.Clock.NowMs;
        if (target.Status != "trashed"
            && await CommitLiveMatchAsync(target.Id, (c, tx, row) =>
                {
                    RecordMatch(c, tx, row, f, req.ArrivalName, now);
                    return FolderPlacement.PlaceIn(c, tx, Targets(req), row.Id, now);
                }).ConfigureAwait(false) is { } live)
        {
            return Resolved(live, f.Sha256, staged, a);
        }

        return await TrashedMatchAsync(req, f, staged, target, a, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Step 5 or 7's commit against <paramref name="targetId"/>, a live file when a reader snapshot read it. The commit reads
    /// it again: <c>TrashService.TrashAsync</c> takes no SHA-256 or pixel claim, so its writer turn may land in between.
    /// Still live: <paramref name="record"/> runs and the row (as read now) is returned. Trashed or purged meanwhile: nothing is
    /// recorded and null is returned; the caller then resolves the newcomer as against a match found in the Trash
    /// (<see cref="TrashedMatchAsync"/>, which reads it again and applies <see cref="LiveMatch"/>), so the original is never
    /// recycled against a trashed copy.
    /// </summary>
    private async Task<FileRow?> CommitLiveMatchAsync(long targetId, Func<SqliteConnection, SqliteTransaction, FileRow, Placed> record)
    {
        _s.Crash.Hit(CrashPoint.ImportBeforeMatchCommit);
        var (live, placed) = await _batcher.CommitAsync<(FileRow?, Placed)>((c, tx) =>
        {
            if (FilesRepository.GetById(c, tx, targetId) is not { Status: not "trashed" } row) return (null, Placed.Nowhere);
            return (row, record(c, tx, row));
        }).ConfigureAwait(false);
        _folderNews.Add(placed);
        return live;
    }

    private static IReadOnlyList<FolderTarget> Targets(ImportRequest req) => req.Folder is { } folder ? [folder] : [];

    /// <summary>
    /// Another place for bytes that wait in Import review. The hold was seen on a reader and its actions take no claim: when
    /// it has ended by now with the bytes in the library, that file is put there instead. Says whether the hold still waits,
    /// and if not, which live file the library has for these bytes (null when it has none).
    /// </summary>
    private async Task<(bool Waiting, FileRow? Live)> PlaceHeldAsync(byte[] sha, FolderTarget target)
    {
        var now = _s.Clock.NowMs;
        var (waiting, live, placed) = await _batcher.CommitAsync<(bool, FileRow?, Placed)>((c, tx) =>
        {
            if (ImportReviewRepository.AddFolderTarget(c, tx, sha, target)) return (true, null, Placed.Nowhere);
            return KnownHashesRepository.Get(c, tx, HashAlgo.Sha256, sha) is { FileId: long id }
                   && FilesRepository.GetById(c, tx, id) is { Status: not "trashed" } row
                ? (false, row, FolderPlacement.PlaceIn(c, tx, [target], id, now))
                : (false, null, Placed.Nowhere);
        }).ConfigureAwait(false);
        _folderNews.Add(placed);
        return (waiting, live);
    }

    /// <summary>
    /// Ends an import whose bytes (step 5) or pixels (step 7) matched <paramref name="match"/>, a file in the Trash when it was
    /// read or by the commit of a live match (<see cref="CommitLiveMatchAsync"/>). The commit reads the match again and
    /// decides on the DB as it is then (<see cref="LiveMatch"/>): when a live file has these bytes or pixels after all, the
    /// newcomer resolves against it as step 5 or 7 does (<see cref="RecordMatch"/>, <see cref="Resolved"/>), its staged copy
    /// goes (or becomes that file's missing copy), and the original follows the usual rules. Otherwise the newcomer is held
    /// in Import review as <see cref="InTrash"/>, matched to the trashed file, and nothing else is recorded: no arrival name,
    /// no hash rows; the user decides. A match purged meanwhile gets the hold a purge leaves: no file, its SHA-256 as the
    /// match. The pHash joins the index as a hash-only entry first, as a reload loads a held row (and leaves again when
    /// nothing is held); there is no near-match lookup.
    /// </summary>
    private async Task<ImportOutcome> TrashedMatchAsync(ImportRequest req, NewFile f, string staged, FileRow match, ImportState a, CancellationToken ct)
    {
        if (f.PHash is { } ph) await JoinNearIndexAsync(f.Sha256, ph, null, a, ct).ConfigureAwait(false);
        var now = _s.Clock.NowMs;
        var (live, matchId, placed) = await _batcher.CommitAsync((c, tx) =>
        {
            var row = FilesRepository.GetById(c, tx, match.Id);
            if (LiveMatch(c, tx, row, f) is { } target)
            {
                RecordMatch(c, tx, target, f, req.ArrivalName, now);
                return (target, (long?)target.Id, FolderPlacement.PlaceIn(c, tx, Targets(req), target.Id, now));
            }

            long? id = row?.Id;
            ImportReviewRepository.Add(c, tx, new ReviewItem(0, InTrash, Path.GetFileName(staged), f, req.ArrivalName, req.SourcePath,
                id, id is null ? match.Sha256.ToArray() : null, null) { FolderTargets = Targets(req) }, now);
            return ((FileRow?)null, id, Placed.Nowhere);
        }).ConfigureAwait(false);
        _folderNews.Add(placed);

        if (live is not null) return Resolved(live, f.Sha256, staged, a);
        a.Held();
        a.LibraryCopyInTrash = true;
        return new ImportOutcome(ImportOutcomeKind.HeldForReview, matchId, InTrash);
    }

    /// <summary>
    /// The live file a newcomer resolves against although its match <paramref name="row"/> (read in this writer turn, null
    /// once purged) was in the Trash when step 5 or 7 read it, or null to hold the newcomer: the match itself when it was
    /// restored meanwhile; for a match by pixels (other bytes), the oldest live file with those pixels. Such a twin exists
    /// when a file with the pixels was stored after the holder was trashed (Import anyway skips step 7): it takes the
    /// pixel-hash row and the <c>same_pixels</c> rows from the trashed holder here, as a trash with a live twin hands them
    /// over (<see cref="TrashPlacement.HandOver"/>). A copy of a trashed file's own bytes is held even when a live file has
    /// its pixels.
    /// </summary>
    private static FileRow? LiveMatch(SqliteConnection c, SqliteTransaction tx, FileRow? row, NewFile f)
    {
        if (row is null) return null;
        if (row.Status != "trashed") return row;
        if (row.Sha256 == f.Sha256 || row.PixelHash is not { } px || TrashPlacement.LiveTwin(c, tx, px, row.Id) is not long twin) return null;
        if (TrashPlacement.PixelHolder(c, tx, px) == row.Id) TrashPlacement.HandOver(c, tx, row.Id, twin, px);
        return FilesRepository.GetById(c, tx, twin);
    }

    /// <summary>
    /// What step 5 or 7 records for a newcomer whose bytes or pixels the live file <paramref name="target"/> has: its arrival
    /// name and, for other bytes (same pixels), its SHA-256 (with the pHash) and MD5 as <c>same_pixels</c> of that file; an
    /// MD5 recorded for other bytes keeps its row (<see cref="KnownHashesRepository.UpsertMd5"/>). Shared with Restore now.
    /// </summary>
    internal static void RecordMatch(SqliteConnection c, SqliteTransaction tx, FileRow target, NewFile f, string arrivalName, long now)
    {
        if (target.Sha256 != f.Sha256)
        {
            // MD5 first: UpsertMd5 tells these bytes' own row from a collision by the SHA-256 row as it was.
            KnownHashesRepository.UpsertMd5(c, tx, new KnownHash(HashAlgo.Md5, f.Md5.ToArray(), KnownHashStatus.SamePixels, target.Id, null, null, false), f.Sha256, now);
            KnownHashesRepository.Upsert(c, tx, new KnownHash(HashAlgo.Sha256, f.Sha256.ToArray(), KnownHashStatus.SamePixels, target.Id, null, f.PHash, false), now);
        }

        FileNamesRepository.Add(c, tx, target.Id, arrivalName, "import", now);
    }

    /// <summary>
    /// Step 9's rows for a new stored file: <c>files</c>, its arrival name, and its SHA-256 (with the pHash), MD5 and pixel
    /// hash as <c>in_library</c>; an MD5 recorded for other bytes keeps its row (<see cref="KnownHashesRepository.UpsertMd5"/>).
    /// Shared with Import anyway (Task 14), so both store a file the same way. The pixel hash row stays with a live file that
    /// already holds it: the pipeline never gets here then (step 7), but Import anyway skips the same-pixels step, and the
    /// new file still records its pixel hash in <c>files</c>. A file whose analysis is due again
    /// (<see cref="NewFile.ReanalysisDue"/>) sets <see cref="SettingsRepository.ReanalysisDueKey"/> in the same transaction,
    /// so a re-analysis pass that clears the flag has seen the row.
    /// </summary>
    internal static long CommitNew(SqliteConnection c, SqliteTransaction tx, NewFile f, string arrivalName, long now)
    {
        var id = FilesRepository.Insert(c, tx, f, now);
        if (f.ReanalysisDue) SettingsRepository.Put(c, tx, SettingsRepository.ReanalysisDueKey, "1");
        FileNamesRepository.Add(c, tx, id, arrivalName, "import", now);
        // MD5 first: UpsertMd5 tells these bytes' own row (a same_pixels SHA-256 taken over) from a collision by the SHA-256 row as it was.
        KnownHashesRepository.UpsertMd5(c, tx, new KnownHash(HashAlgo.Md5, f.Md5.ToArray(), KnownHashStatus.InLibrary, id, null, null, false), f.Sha256, now);
        KnownHashesRepository.Upsert(c, tx, new KnownHash(HashAlgo.Sha256, f.Sha256.ToArray(), KnownHashStatus.InLibrary, id, null, f.PHash, false), now);
        if (f.PixelHash is { } px)
            KnownHashesRepository.UpsertUnlessHeld(c, tx, new KnownHash(HashAlgo.Pixel, px.ToArray(), KnownHashStatus.InLibrary, id, null, null, false), now);
        return id;
    }

    /// <summary>
    /// Step 10: only when the library keeps the exact bytes or identical pixels, and only through the Recycle Bin
    /// (ST-M1-3). A bin that cannot take the file (or throws) leaves the original where it is, and the outcome says why
    /// (<see cref="OriginalFor"/>). A source inside the
    /// library folder or the files root is never recycled, whatever the job asked: it may be the library's own copy
    /// (a stored, staged or trashed file), and this is the last guard before the Recycle Bin. Nor is an original whose
    /// import an <see cref="InTrash"/> hold keeps waiting (<see cref="ImportState.LibraryCopyInTrash"/>), or whose library
    /// file has no good copy in the store when the original would go (<see cref="LibraryCopyProblem"/>), or whose size or
    /// last-write time is no longer the one it was copied with (an edit saved since: the library holds the earlier bytes).
    /// A held file's original goes only while the hold, or a live file, still has its bytes (<see cref="HeldCopyProblem"/>);
    /// when the hold ended while the import ran (<see cref="ImportReasons.HoldGone"/>), the outcome also says why it stayed.
    /// </summary>
    private ImportOutcome RecycleOriginal(ImportOutcome o, ImportRequest req, LibraryLayout layout, ImportState a)
    {
        var holdGone = o is { Kind: ImportOutcomeKind.Skipped, Reason: HoldGone };
        if (!req.DeleteOriginal || (!holdGone && o.Kind is not (ImportOutcomeKind.Imported or ImportOutcomeKind.AlreadyInLibrary
                or ImportOutcomeKind.SamePixels or ImportOutcomeKind.HeldForReview)))
        {
            return o;
        }

        if (IsInside(req.SourcePath, layout.FilesRoot) || IsInside(req.SourcePath, layout.LibraryRoot))
        {
            return o with { Original = OriginalAction.KeptInsideLibrary };
        }

        if (a.LibraryCopyInTrash) return o with { Original = OriginalAction.KeptLibraryCopyInTrash };
        if (o.Kind != ImportOutcomeKind.HeldForReview && o.FileId is long id && LibraryCopyProblem(id, layout) is { } kept)
        {
            return o with { Original = kept };
        }

        // The copier saw the source unchanged only while it copied; an edit saved since is not what the library holds.
        if (a.SourceAsCopied is { } copied && _s.Files.Stat(req.SourcePath) is { } now
            && (now.Size != copied.Size || now.LastWriteMs != copied.LastWriteMs))
        {
            Trace.TraceWarning($"Import: '{req.SourcePath}' changed after it was copied (size {copied.Size}, last write {copied.LastWriteMs}; now {now.Size}, {now.LastWriteMs}); the original is kept.");
            return o with { Original = OriginalAction.KeptSourceChanged };
        }

        if (holdGone) return o with { Original = HeldCopyProblem(a, layout) ?? OriginalAction.KeptLibraryCopyMissing };
        // Read last: Skip and Discard drop the held copy, and they may have done so since this import saw or made the hold.
        if (o.Kind == ImportOutcomeKind.HeldForReview && HeldCopyProblem(a, layout) is { } gone) return o with { Original = gone };

        RecycleResult r;
        try
        {
            r = _svc.RecycleBin.TryRecycle(req.SourcePath);
        }
        catch (Exception e)
        {
            Trace.TraceWarning($"Import: recycling '{req.SourcePath}' failed, the original is kept: {e.Message}");
            r = RecycleResult.Failed;
        }

        if (r == RecycleResult.DeletedPermanently)
        {
            Trace.TraceError($"Import: '{req.SourcePath}' was deleted permanently instead of going to the Recycle Bin (ST-M1-3).");
        }

        return o with { Original = OriginalFor(r) };
    }

    /// <summary>
    /// What the Recycle Bin's answer means for the original, each cause its own action. <see cref="RecycleResult.DeletedPermanently"/>
    /// stays <see cref="OriginalAction.DeletedPermanently"/>: never reported as kept.
    /// </summary>
    internal static OriginalAction OriginalFor(RecycleResult result) => result switch
    {
        RecycleResult.Recycled => OriginalAction.Recycled,
        RecycleResult.DeletedPermanently => OriginalAction.DeletedPermanently,
        RecycleResult.NoRecycleBin => OriginalAction.KeptNoRecycleBin,
        RecycleResult.RecycleBinOff => OriginalAction.KeptRecycleBinOff,
        RecycleResult.TooBigForRecycleBin => OriginalAction.KeptTooBigForRecycleBin,
        RecycleResult.SizeUnknown => OriginalAction.KeptRecycleSizeUnknown,
        _ => OriginalAction.KeptRecycleFailed,
    };

    /// <summary>
    /// Why the original must stay although the outcome names a library file whose bytes or pixels it has (spec §5 step 8:
    /// the library keeps them only while that file has a good copy): the file is in the Trash now (trashed after the import
    /// resolved against it), its row is gone, its file is not in the store or has another size, or the library check found other bytes there
    /// (an open <c>hash_mismatch</c>). Null when its copy is there. Read just before the original would go.
    /// </summary>
    private OriginalAction? LibraryCopyProblem(long fileId, LibraryLayout layout)
    {
        FileRow? row;
        bool damaged;
        using (var c = _s.Db.OpenReader())
        using (var tx = c.BeginTransaction(deferred: true))
        {
            row = FilesRepository.GetById(c, tx, fileId);
            damaged = FindingsRepository.HasHashMismatch(c, tx, fileId);
        }

        if (row is { Status: "trashed" }) return OriginalAction.KeptLibraryCopyInTrash;
        return row is null || damaged || _s.Files.Stat(layout.StoredPath(row.Sha256, row.Ext))?.Size != row.Size
            ? OriginalAction.KeptLibraryCopyMissing : null;
    }

    /// <summary>
    /// Why a held file's original must stay: neither an Import review row with its staged copy there nor a live file with a
    /// good copy (<see cref="LibraryCopyProblem"/>) has these bytes. Null when one of them does.
    /// </summary>
    private OriginalAction? HeldCopyProblem(ImportState a, LibraryLayout layout)
    {
        var sha = a.Sha!.Value;
        string? held;
        FileRow? row;
        using (var c = _s.Db.OpenReader())
        using (var tx = c.BeginTransaction(deferred: true))
        {
            held = ImportReviewRepository.HeldStagedName(c, tx, sha.ToArray());
            row = FilesRepository.GetBySha(c, tx, sha);
        }

        if (held is not null && _s.Files.Stat(Path.Combine(layout.StagingDir, held))?.Size == a.SourceAsCopied!.Value.Size) return null;
        return row is null ? OriginalAction.KeptLibraryCopyMissing : LibraryCopyProblem(row.Id, layout);
    }

    /// <summary>
    /// True when <paramref name="path"/> lies below <paramref name="root"/>. Case-insensitive on every OS (Windows rules,
    /// frame ST-2), and the root ends with a separator, so a sibling such as <c>files2</c> is not inside <c>files</c>.
    /// </summary>
    private static bool IsInside(string path, string root)
    {
        var dir = Path.GetFullPath(root);
        if (!Path.EndsInDirectorySeparator(dir)) dir += Path.DirectorySeparatorChar;
        return Path.GetFullPath(path).StartsWith(dir, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Every exit but a simulated crash. Files go before the claims: a waiting duplicate must never find (and start
    /// using) a staged file that is about to be deleted. The claims are released even if a delete fails.
    /// </summary>
    private void CleanUp(ImportState a)
    {
        try
        {
            if (a.NearIndex is { } index && a.DropNearEntry) index.Remove(a.Sha!.Value);
            TryDelete(a.Temp);
            if (a.OwnsStaged) TryDelete(a.Staged!);
        }
        finally
        {
            if (a.Pixel is { } px) _pixelFlight.Release(px);
            if (a.Sha is { } sha) _shaFlight.Release(sha);
        }
    }

    // Best effort: a leftover in .staging is removed by the library check (spec §8).
    private void TryDelete(string path)
    {
        try
        {
            if (_s.Files.Exists(path)) _s.Files.Delete(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning($"Import: could not delete '{path}', the library check removes it later: {e.Message}");
        }
    }

    /// <summary>Commits what is queued and releases the gates; call after the imports have finished.</summary>
    public async ValueTask DisposeAsync()
    {
        await _batcher.DisposeAsync().ConfigureAwait(false);
        _folderNews.Flush();
        _gates.Dispose();
    }

    /// <summary>What one import holds, for <see cref="CleanUp"/>.</summary>
    private sealed class ImportState(string temp)
    {
        public string Temp { get; } = temp;

        /// <summary>The staged path of these bytes, once named.</summary>
        public string? Staged { get; set; }

        /// <summary>This import created <see cref="Staged"/> and nothing references it yet: deleted on exit.</summary>
        public bool OwnsStaged { get; set; }

        /// <summary>
        /// <see cref="Staged"/> was a leftover that no row referenced: deleted when the import ends without needing it, kept
        /// when it fails or stops (a retry uses it; otherwise the library check removes it).
        /// </summary>
        public bool AdoptedStaged { get; set; }

        public Hash256? Sha { get; set; }

        public Hash256? Pixel { get; set; }

        /// <summary>The analysis' <c>t256</c> of the file this import stored, written to <c>thumbs.db</c> once the import is over.</summary>
        public (long FileId, Hash256 Sha256, EncodedThumb Thumb)? SmallThumb { get; set; }

        /// <summary>Set once a video or animation is stored (<see cref="OnImported"/>).</summary>
        public FileType? Moving { get; set; }

        /// <summary>The index holding this import's hash-only entry while the outcome is open.</summary>
        public HammingIndex? NearIndex { get; set; }

        /// <summary>False when the entry replaced a remembered deleted hash, which stays on failure.</summary>
        public bool DropNearEntry { get; set; }

        /// <summary>An <see cref="InTrash"/> hold took these bytes (now or before): the original is kept.</summary>
        public bool LibraryCopyInTrash { get; set; }

        /// <summary>The source's size and last-write time as the copier read it, unchanged throughout the copy; null until copied.</summary>
        public FileStat? SourceAsCopied { get; set; }

        /// <summary>A row needs the staged bytes now (or they were moved away): never deleted by this import.</summary>
        public void KeepStaged()
        {
            OwnsStaged = false;
            AdoptedStaged = false;
        }

        /// <summary>An Import review row now holds the staged bytes and the near-match entry.</summary>
        public void Held()
        {
            KeepStaged();
            NearIndex = null;
        }
    }
}
