using System.Diagnostics;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using TagSystem.Core.Files;
using TagSystem.Core.Hashing;
using TagSystem.Core.Import;
using TagSystem.Core.Jobs;
using TagSystem.Core.Library;
using TagSystem.Data.Library;
using TagSystem.Data.Repositories;

namespace TagSystem.Data.Import;

/// <summary>
/// Spec §5: free space → copy+hash → sniff → known SHA-256? → analyze → same pixels? → near match? → commit → rename →
/// recycle the original. One import per SHA-256 and per pixel hash runs at a time (ST-M1-2); a duplicate waits for the
/// first and then resolves against its result. The staged copy survives only when something needs it: a stored row (until
/// the rename), an Import review row, a disk-full pause (the resumed job finds it), or a failure of an import that found
/// it already staged. A staged file that a row references is never deleted here. Decoding runs on the calling
/// thread's continuations, so call <see cref="ImportAsync"/> from a job or worker thread, never the UI thread.
/// The pipeline owns its <see cref="ResourceGates"/> (two copy slots, one decode slot per core) and its commit batcher.
/// </summary>
public sealed class ImportPipeline : IAsyncDisposable
{
    private const int SqliteConstraint = 19;   // SQLITE_CONSTRAINT: a unique index says these bytes were stored meanwhile

    /// <summary>
    /// Reason of an AlreadyInLibrary or SamePixels outcome whose library file is in the Trash: the original is kept, since
    /// the trashed copy is purged after the trash period (spec §8). Whether such an import restores the file is decided with Task 15.
    /// Import anyway (<see cref="ImportReviewActions"/>) reports it the same way.
    /// </summary>
    internal const string InTrash = "in_trash";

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
    }

    /// <summary>The <c>import</c> job handler: the job's outcome is the <see cref="ImportOutcomeKind"/> name.</summary>
    public JobHandler AsJobHandler() => async (job, _, ct) =>
    {
        var p = JsonSerializer.Deserialize(job.Payload, JobJson.Default.ImportJobPayload)
                ?? throw new InvalidDataException($"Import job {job.Id} has no payload.");
        // Attempts counts this run, so more than one means the job ran before. original_removed: a job that ran before and
        // whose original is gone most likely finished before the app stopped (recycling the original is its last step).
        // Accepted: a job that was paused (disk full) or cancelled at shutdown also counts as "ran before", so if the user
        // removed its source meanwhile it ends Skipped rather than Failed. Nothing can be imported without the source either
        // way; any staged copy it kept is removed by the library check (spec §8).
        if (job.Attempts > 1 && !_s.Files.Exists(p.SourcePath)) return ImportOutcomeKind.Skipped.ToString();
        var o = await ImportAsync(new ImportRequest(p.SourcePath, p.ArrivalName, p.DeleteOriginal), ct).ConfigureAwait(false);
        return o.Kind.ToString();
    };

    /// <summary>
    /// Imports one file. Cancellation and <see cref="PauseQueueException"/> propagate; a full disk anywhere becomes
    /// <see cref="PauseQueueException"/> with reason <c>disk_full</c>; any other failure is a <see cref="ImportOutcomeKind.Failed"/> outcome.
    /// </summary>
    public async Task<ImportOutcome> ImportAsync(ImportRequest req, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(req);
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
                // The job keeps only the outcome kind; the reason goes to the trace until outcomes are structured (M1b).
                Trace.TraceWarning($"Import of '{req.SourcePath}' failed: {e}");
                outcome = new ImportOutcome(ImportOutcomeKind.Failed, Reason: e.Message);
            }
            finally
            {
                if (!crashed) CleanUp(inFlight);
            }
        }

        return RecycleOriginal(outcome, req, layout);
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

        // 2. Sniff (spec §5 step 3); the zone is read now, while the source is surely still there.
        var type = _svc.Sniffer.Sniff(copy.Head);
        var ext = ExtensionPolicy.ForStorage(type?.Ext, req.ArrivalName);
        var mime = type?.Mime ?? "application/octet-stream";
        var zone = _svc.Motw.ReadZone(req.SourcePath);

        // 3. One import per SHA-256 (ST-M1-2): a waiter claims after the first is done and sees its result in step 5.
        while (!_shaFlight.TryClaim(copy.Sha256, out var wait)) await wait.WaitAsync(ct).ConfigureAwait(false);
        a.Sha = copy.Sha256;

        // 4. Name the staged bytes by their hash (ST-M1-1). A staged file already there holds the same bytes. When a row
        //    references it (a held item, a commit whose move into the store failed) it is used but never deleted here;
        //    otherwise it is a leftover of an earlier import of these bytes (paused or interrupted), adopted by this one.
        var staged = layout.StagedPath(copy.Sha256, ext);
        a.Staged = staged;
        if (_s.Files.Exists(staged))
        {
            _s.Files.Delete(a.Temp);
            a.AdoptedStaged = !IsStagedFileReferenced(copy.Sha256, ext, Path.GetFileName(staged));
        }
        else
        {
            _s.Files.MoveAtomic(a.Temp, staged);
            a.OwnsStaged = true;
        }

        _s.Crash.Hit(CrashPoint.ImportAfterStage);

        var state = _quarantined.Contains(staged) ? DecodeState.Quarantined
            : type is null ? DecodeState.Unsupported
            : DecodeState.Ok;

        // 5. A SHA-256 the library knows. A previously deleted file is analysed (step 6) before it is held.
        Task<ImageAnalysis> Analyse() => AnalyseAsync(type, staged, state, settings, ct);
        if (await ResolveKnownAsync(req, copy, staged, ext, mime, zone, a, Analyse, ct).ConfigureAwait(false) is { } known) return known;

        // 6. Analyse images.
        var analysis = await Analyse().ConfigureAwait(false);
        var file = NewFileFrom(copy, ext, mime, analysis, zone);

        // 7. Same pixels as a stored file: one import per pixel hash, like step 3.
        if (analysis.PixelHash is { } px)
        {
            while (!_pixelFlight.TryClaim(px, out var wait)) await wait.WaitAsync(ct).ConfigureAwait(false);
            a.Pixel = px;
            if (await SamePixelsAsync(file, req.ArrivalName).ConfigureAwait(false) is { } same) return same;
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
                    new ReviewItem(0, "near_match", Path.GetFileName(staged), file, req.ArrivalName, req.SourcePath,
                        h.Ref.FileId, h.Ref.Sha256?.ToArray(), h.Distance), _s.Clock.NowMs)).ConfigureAwait(false);
                a.Held();
                return new ImportOutcome(ImportOutcomeKind.HeldForReview, h.Ref.FileId, "near_match");
            }
        }

        // 9. Commit, then rename (spec §9.2 write order).
        file = file with { DiskMtime = _s.Files.Stat(staged)?.LastWriteMs ?? _s.Clock.NowMs };   // a rename keeps the mtime
        long id;
        try
        {
            id = await _batcher.CommitAsync((c, tx) => CommitNew(c, tx, file, req.ArrivalName, _s.Clock.NowMs)).ConfigureAwait(false);
        }
        catch (SqliteException e) when (e.SqliteErrorCode == SqliteConstraint)
        {
            // Stored meanwhile by another writer: a duplicate after all, never a failed batch (spec §5 step 1).
            return await ResolveKnownAsync(req, copy, staged, ext, mime, zone, a, () => Task.FromResult(analysis), ct).ConfigureAwait(false)
                   ?? new ImportOutcome(ImportOutcomeKind.Failed, Reason: e.Message);
        }

        a.KeepStaged();                    // the row needs these bytes until the rename (start-up repair finishes it)
        a.NearIndex?.Promote(copy.Sha256, id);
        a.NearIndex = null;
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
        return new ImportOutcome(ImportOutcomeKind.Imported, id);
    }

    /// <summary>
    /// Step 6: images only. Videos are probed and SVG is rendered (from memory) in M1b; neither reaches the image analyzer.
    /// A quarantined or unknown file keeps its decode state and has no dimensions or hashes.
    /// </summary>
    private async Task<ImageAnalysis> AnalyseAsync(FileType? type, string staged, DecodeState state, LibrarySettings settings, CancellationToken ct)
    {
        if (type is not { Kind: MediaKind.Image } || state != DecodeState.Ok) return new ImageAnalysis(null, null, null, null, null, null, false, state);
        await _gates.Cpu.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var limits = new AnalysisLimits(settings.PixelLimit, settings.AnimationWorkCap, settings.LowDetailFloor);
            return await _svc.Analyzer.AnalyzeImageAsync(staged, type.Ext, limits, ct).ConfigureAwait(false);
        }
        finally
        {
            _gates.Cpu.Release();
        }
    }

    private static NewFile NewFileFrom(StagedCopy copy, string ext, string mime, ImageAnalysis a, int? zone) =>
        new(copy.Sha256, copy.Md5, ext, copy.Size, mime, a.Width, a.Height, null, a.FrameCount, null, a.PHash, a.PixelHash, a.PixelHashDecoder,
            a.State, 0, zone);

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
        string? heldName;
        KnownHash? k;
        bool trashed;
        using (var c = _s.Db.OpenReader())
        using (var tx = c.BeginTransaction(deferred: true))   // one snapshot for all lookups
        {
            heldName = ImportReviewRepository.HeldStagedName(c, tx, sha);
            k = KnownHashesRepository.Get(c, tx, HashAlgo.Sha256, sha);
            trashed = IsTrashed(c, tx, k?.FileId);
        }

        if (heldName is not null)
        {
            // Already waiting in Import review: that row and its staged bytes stay as they are, under its first arrival
            // name. A copy under the held name is the held file itself (or restores it). A copy staged under another
            // extension is not needed while the held bytes are there; when they are gone, it takes their place, so the
            // row points at real bytes again.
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

            return new ImportOutcome(ImportOutcomeKind.HeldForReview, Reason: "already_held");
        }

        if (k is null) return null;
        var now = _s.Clock.NowMs;
        switch (k.Status)
        {
            case KnownHashStatus.InLibrary or KnownHashStatus.SamePixels when k.FileId is long fid:
                await _batcher.CommitAsync((c, tx) =>
                {
                    FileNamesRepository.Add(c, tx, fid, req.ArrivalName, "import", now);
                    return 0;
                }).ConfigureAwait(false);
                return new ImportOutcome(k.Status == KnownHashStatus.InLibrary ? ImportOutcomeKind.AlreadyInLibrary : ImportOutcomeKind.SamePixels, fid,
                    trashed ? InTrash : null);
            case KnownHashStatus.Replaced:
                return new ImportOutcome(ImportOutcomeKind.OriginalExists, k.ReplacedByFileId);
            case KnownHashStatus.Deleted when k.DoNotReimport:
                // Analysed first, so the review row is complete and Import anyway can commit it as it is. The remembered
                // deletion decides the outcome: no same-pixels or near-match step. The pHash joins the index as a hash-only
                // entry, as a reload from the DB would load it; the remembered pHash stands in when the analysis has none.
                var analysis = await analyse().ConfigureAwait(false);
                var file = NewFileFrom(copy, ext, mime, analysis, zone) with { PHash = analysis.PHash ?? k.PHash };
                if (file.PHash is { } ph) await JoinNearIndexAsync(copy.Sha256, ph, null, a, ct).ConfigureAwait(false);
                await _batcher.CommitAsync((c, tx) => ImportReviewRepository.Add(c, tx,
                    new ReviewItem(0, "previously_deleted", Path.GetFileName(staged), file, req.ArrivalName, req.SourcePath, null, sha, 0), now))
                    .ConfigureAwait(false);
                a.Held();
                return new ImportOutcome(ImportOutcomeKind.HeldForReview, Reason: "previously_deleted");
            case KnownHashStatus.Ignored:
                return new ImportOutcome(ImportOutcomeKind.Skipped, Reason: "ignored");
            default:
                return null;   // deleted without do-not-reimport, or its file is gone: import it again
        }
    }

    /// <summary>Step 7: a stored file with the same pixels takes the newcomer's hashes and name.</summary>
    private async Task<ImportOutcome?> SamePixelsAsync(NewFile f, string arrivalName)
    {
        KnownHash? k;
        bool trashed;
        using (var c = _s.Db.OpenReader())
        using (var tx = c.BeginTransaction(deferred: true))
        {
            k = KnownHashesRepository.Get(c, tx, HashAlgo.Pixel, f.PixelHash!.Value.ToArray());
            trashed = IsTrashed(c, tx, k?.FileId);
        }

        if (k is not { Status: KnownHashStatus.InLibrary, FileId: long target }) return null;
        var now = _s.Clock.NowMs;
        await _batcher.CommitAsync((c, tx) =>
        {
            KnownHashesRepository.Upsert(c, tx, new KnownHash(HashAlgo.Sha256, f.Sha256.ToArray(), KnownHashStatus.SamePixels, target, null, f.PHash, false), now);
            KnownHashesRepository.Upsert(c, tx, new KnownHash(HashAlgo.Md5, f.Md5.ToArray(), KnownHashStatus.SamePixels, target, null, null, false), now);
            FileNamesRepository.Add(c, tx, target, arrivalName, "import", now);
            return 0;
        }).ConfigureAwait(false);
        return new ImportOutcome(ImportOutcomeKind.SamePixels, target, trashed ? InTrash : null);
    }

    private static bool IsTrashed(SqliteConnection c, SqliteTransaction tx, long? fileId) =>
        fileId is long id && FilesRepository.GetById(c, tx, id)?.Status == "trashed";

    /// <summary>
    /// Step 9's rows for a new stored file: <c>files</c>, its arrival name, and its SHA-256 (with the pHash), MD5 and pixel
    /// hash as <c>in_library</c>. Shared with Import anyway (Task 14), so both store a file the same way. The pixel hash row
    /// stays with a live file that already holds it: the pipeline never gets here then (step 7), but Import anyway skips
    /// the same-pixels step, and the new file still records its pixel hash in <c>files</c>.
    /// </summary>
    internal static long CommitNew(SqliteConnection c, SqliteTransaction tx, NewFile f, string arrivalName, long now)
    {
        var id = FilesRepository.Insert(c, tx, f, now);
        FileNamesRepository.Add(c, tx, id, arrivalName, "import", now);
        KnownHashesRepository.Upsert(c, tx, new KnownHash(HashAlgo.Sha256, f.Sha256.ToArray(), KnownHashStatus.InLibrary, id, null, f.PHash, false), now);
        KnownHashesRepository.Upsert(c, tx, new KnownHash(HashAlgo.Md5, f.Md5.ToArray(), KnownHashStatus.InLibrary, id, null, null, false), now);
        if (f.PixelHash is { } px)
            KnownHashesRepository.UpsertUnlessHeld(c, tx, new KnownHash(HashAlgo.Pixel, px.ToArray(), KnownHashStatus.InLibrary, id, null, null, false), now);
        return id;
    }

    /// <summary>
    /// Step 10: only when the library keeps the exact bytes or identical pixels, and only through the Recycle Bin
    /// (ST-M1-3). A bin that cannot take the file (or throws) leaves the original where it is. A source inside the
    /// library folder or the files root is never recycled, whatever the job asked: it may be the library's own copy
    /// (a stored, staged or trashed file), and this is the last guard before the Recycle Bin.
    /// </summary>
    private ImportOutcome RecycleOriginal(ImportOutcome o, ImportRequest req, LibraryLayout layout)
    {
        if (!req.DeleteOriginal || o.Kind is not (ImportOutcomeKind.Imported or ImportOutcomeKind.AlreadyInLibrary
                or ImportOutcomeKind.SamePixels or ImportOutcomeKind.HeldForReview))
        {
            return o;
        }

        if (IsInside(req.SourcePath, layout.FilesRoot) || IsInside(req.SourcePath, layout.LibraryRoot))
        {
            return o with { Original = OriginalAction.KeptInsideLibrary };
        }

        if (o.Reason == InTrash) return o with { Original = OriginalAction.KeptLibraryCopyInTrash };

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

        switch (r)
        {
            case RecycleResult.Recycled:
                return o with { Original = OriginalAction.Recycled };
            case RecycleResult.DeletedPermanently:
                Trace.TraceError($"Import: '{req.SourcePath}' was deleted permanently instead of going to the Recycle Bin (ST-M1-3).");
                return o with { Original = OriginalAction.DeletedPermanently };
            default:
                return o with { Original = OriginalAction.KeptNoRecycleBin };
        }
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

        /// <summary>The index holding this import's hash-only entry while the outcome is open.</summary>
        public HammingIndex? NearIndex { get; set; }

        /// <summary>False when the entry replaced a remembered deleted hash, which stays on failure.</summary>
        public bool DropNearEntry { get; set; }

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
