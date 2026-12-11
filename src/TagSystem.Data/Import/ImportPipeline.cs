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
/// the rename), an Import review row, or a disk-full pause (the resumed job finds it). Decoding runs on the calling
/// thread's continuations, so call <see cref="ImportAsync"/> from a job or worker thread, never the UI thread.
/// The pipeline owns its <see cref="ResourceGates"/> (two copy slots, one decode slot per core) and its commit batcher.
/// </summary>
public sealed class ImportPipeline : IAsyncDisposable
{
    private const int SqliteConstraint = 19;   // SQLITE_CONSTRAINT: a unique index says these bytes were stored meanwhile

    private readonly LibrarySession _s;
    private readonly ImportServices _svc;
    private readonly NearMatchIndex _near;
    private readonly IReadOnlySet<string> _quarantined;
    private readonly InFlightSet<Hash256> _shaFlight = new();
    private readonly InFlightSet<Hash256> _pixelFlight = new();
    private readonly object _nearLock = new();   // "find the nearest, then add mine" is one step across imports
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
                inFlight.OwnsStaged = false;   // the resumed job finds the staged bytes
                throw;
            }
            catch (Exception e) when (DiskFull.Is(e))
            {
                inFlight.OwnsStaged = false;
                throw new PauseQueueException("disk_full");
            }
            catch (Exception e)
            {
                outcome = new ImportOutcome(ImportOutcomeKind.Failed, Reason: e.Message);
            }
            finally
            {
                if (!crashed) CleanUp(inFlight);
            }
        }

        return RecycleOriginal(outcome, req);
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

        // 4. Name the staged bytes by their hash (ST-M1-1). A staged file already there holds the same bytes and belongs
        //    to someone else (a held item, a commit whose rename failed, an interrupted import): used, never deleted, here.
        var staged = layout.StagedPath(copy.Sha256, ext);
        a.Staged = staged;
        if (_s.Files.Exists(staged))
        {
            _s.Files.Delete(a.Temp);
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

        // 5. A SHA-256 the library knows.
        if (await ResolveKnownAsync(req, copy, staged, ext, mime, state, zone, a).ConfigureAwait(false) is { } known) return known;

        // 6. Analyse images. Videos are probed and SVG is rendered (from memory) in M1b; neither reaches the image analyzer.
        var analysis = new ImageAnalysis(null, null, null, null, null, null, false, state);
        if (type is { Kind: MediaKind.Image } && state == DecodeState.Ok)
        {
            await _gates.Cpu.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                var limits = new AnalysisLimits(settings.PixelLimit, settings.AnimationWorkCap, settings.LowDetailFloor);
                analysis = await _svc.Analyzer.AnalyzeImageAsync(staged, type.Ext, limits, ct).ConfigureAwait(false);
            }
            finally
            {
                _gates.Cpu.Release();
            }
        }

        var file = new NewFile(copy.Sha256, copy.Md5, ext, copy.Size, mime, analysis.Width, analysis.Height, null, analysis.FrameCount,
            null, analysis.PHash, analysis.PixelHash, analysis.PixelHashDecoder, analysis.State, 0, zone);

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
            var index = await _near.GetAsync().ConfigureAwait(false);
            (PHashRef Ref, int Distance)? hit;
            lock (_nearLock)
            {
                // A deleted copy of these very bytes (remembered without do-not-reimport) is no near match of itself;
                // its entry is replaced by this import's and stays if the import fails, since the DB still has it.
                var remembered = index.Remove(copy.Sha256);
                hit = analysis.LowDetail ? null : index.FindNearest(ph, settings.NearMatchDistance);
                index.Add(ph, new PHashRef(null, copy.Sha256));
                a.NearIndex = index;
                a.DropNearEntry = !remembered;
            }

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
            id = await _batcher.CommitAsync((c, tx) => CommitNew(c, tx, file, req.ArrivalName)).ConfigureAwait(false);
        }
        catch (SqliteException e) when (e.SqliteErrorCode == SqliteConstraint)
        {
            // Stored meanwhile by another writer: a duplicate after all, never a failed batch (spec §5 step 1).
            return await ResolveKnownAsync(req, copy, staged, ext, mime, state, zone, a).ConfigureAwait(false)
                   ?? new ImportOutcome(ImportOutcomeKind.Failed, Reason: e.Message);
        }

        a.OwnsStaged = false;              // the row needs these bytes until the rename (start-up repair finishes it)
        a.NearIndex?.Promote(copy.Sha256, id);
        a.NearIndex = null;
        _s.Crash.Hit(CrashPoint.ImportAfterCommit);
        _s.Files.MoveAtomic(staged, layout.StoredPath(copy.Sha256, ext));
        _s.Crash.Hit(CrashPoint.ImportAfterRename);
        return new ImportOutcome(ImportOutcomeKind.Imported, id);
    }

    /// <summary>Step 5: the outcome when a known SHA-256 ends the import here, else null.</summary>
    private async Task<ImportOutcome?> ResolveKnownAsync(ImportRequest req, StagedCopy copy, string staged, string ext, string mime,
        DecodeState state, int? zone, ImportState a)
    {
        var sha = copy.Sha256.ToArray();
        string? heldName;
        KnownHash? k;
        using (var c = _s.Db.OpenReader())
        using (var tx = c.BeginTransaction(deferred: true))   // one snapshot for both lookups
        {
            heldName = ImportReviewRepository.HeldStagedName(c, tx, sha);
            k = KnownHashesRepository.Get(c, tx, HashAlgo.Sha256, sha);
        }

        if (heldName is not null)
        {
            // Already waiting in Import review: that row and its staged bytes stay as they are, under its first arrival
            // name. A copy staged under another extension is not needed; one under the held name is the held file itself.
            if (string.Equals(heldName, Path.GetFileName(staged), StringComparison.OrdinalIgnoreCase)) a.OwnsStaged = false;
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
                return new ImportOutcome(k.Status == KnownHashStatus.InLibrary ? ImportOutcomeKind.AlreadyInLibrary : ImportOutcomeKind.SamePixels, fid);
            case KnownHashStatus.Replaced:
                return new ImportOutcome(ImportOutcomeKind.OriginalExists, k.ReplacedByFileId);
            case KnownHashStatus.Deleted when k.DoNotReimport:
                // Not decoded (spec step 2 comes before analysis): no dimensions or pixel hash; the remembered pHash is kept.
                var file = new NewFile(copy.Sha256, copy.Md5, ext, copy.Size, mime, null, null, null, null, null, k.PHash, null, null, state, 0, zone);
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
        using (var c = _s.Db.OpenReader()) k = KnownHashesRepository.Get(c, null, HashAlgo.Pixel, f.PixelHash!.Value.ToArray());
        if (k is not { Status: KnownHashStatus.InLibrary, FileId: long target }) return null;
        var now = _s.Clock.NowMs;
        await _batcher.CommitAsync((c, tx) =>
        {
            KnownHashesRepository.Upsert(c, tx, new KnownHash(HashAlgo.Sha256, f.Sha256.ToArray(), KnownHashStatus.SamePixels, target, null, f.PHash, false), now);
            KnownHashesRepository.Upsert(c, tx, new KnownHash(HashAlgo.Md5, f.Md5.ToArray(), KnownHashStatus.SamePixels, target, null, null, false), now);
            FileNamesRepository.Add(c, tx, target, arrivalName, "import", now);
            return 0;
        }).ConfigureAwait(false);
        return new ImportOutcome(ImportOutcomeKind.SamePixels, target);
    }

    private long CommitNew(SqliteConnection c, SqliteTransaction tx, NewFile f, string arrivalName)
    {
        var now = _s.Clock.NowMs;
        var id = FilesRepository.Insert(c, tx, f, now);
        FileNamesRepository.Add(c, tx, id, arrivalName, "import", now);
        KnownHashesRepository.Upsert(c, tx, new KnownHash(HashAlgo.Sha256, f.Sha256.ToArray(), KnownHashStatus.InLibrary, id, null, f.PHash, false), now);
        KnownHashesRepository.Upsert(c, tx, new KnownHash(HashAlgo.Md5, f.Md5.ToArray(), KnownHashStatus.InLibrary, id, null, null, false), now);
        if (f.PixelHash is { } px)
            KnownHashesRepository.Upsert(c, tx, new KnownHash(HashAlgo.Pixel, px.ToArray(), KnownHashStatus.InLibrary, id, null, null, false), now);
        return id;
    }

    /// <summary>
    /// Step 10: only when the library keeps the exact bytes or identical pixels, and only through the Recycle Bin
    /// (ST-M1-3). A bin that cannot take the file (or throws) leaves the original where it is.
    /// </summary>
    private ImportOutcome RecycleOriginal(ImportOutcome o, ImportRequest req)
    {
        if (!req.DeleteOriginal || o.Kind is not (ImportOutcomeKind.Imported or ImportOutcomeKind.AlreadyInLibrary
                or ImportOutcomeKind.SamePixels or ImportOutcomeKind.HeldForReview))
        {
            return o;
        }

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

        return o with { Original = r == RecycleResult.Recycled ? OriginalAction.Recycled : OriginalAction.KeptNoRecycleBin };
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

        public Hash256? Sha { get; set; }

        public Hash256? Pixel { get; set; }

        /// <summary>The index holding this import's hash-only entry while the outcome is open.</summary>
        public HammingIndex? NearIndex { get; set; }

        /// <summary>False when the entry replaced a remembered deleted hash, which stays on failure.</summary>
        public bool DropNearEntry { get; set; }

        /// <summary>An Import review row now holds the staged bytes and the near-match entry.</summary>
        public void Held()
        {
            OwnsStaged = false;
            NearIndex = null;
        }
    }
}
