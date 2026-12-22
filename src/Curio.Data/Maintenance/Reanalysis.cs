using System.Diagnostics;
using Microsoft.Data.Sqlite;
using Curio.Core.Hashing;
using Curio.Core.Import;
using Curio.Core.Thumbs;
using Curio.Data.Import;
using Curio.Data.Library;
using Curio.Data.Repositories;
using Curio.Data.Sql;

namespace Curio.Data.Maintenance;

/// <summary>
/// Re-analyses the files stored <c>unsupported</c> once the analyzer can read more (plan Task 6b): M1a's BMP, JPEG XL, HEIC
/// and SVG, videos imported while the bundled ffmpeg was missing or changed, SVGs the pre-scan refused under older rules,
/// and files whose analysis found no render capacity free (<see cref="ImageAnalysis.Busy"/>). M1b's maintenance runner runs
/// it after the pixel-hash recompute.
/// <para>
/// A pass runs when <see cref="IMediaAnalyzer.Capability"/> differs from the one stored after the last full pass
/// (<see cref="CapabilityKey"/>; none is stored in a new library) or when <see cref="SettingsRepository.ReanalysisDueKey"/>
/// is set. It looks at every stored <c>unsupported</c> image, video and SVG in id order (never a <c>quarantined</c> one, nor
/// a file without a media kind, which no analyzer reads), from its stored or <c>.trash</c> path, through the analyzer call the
/// import uses with the library's limits, so the decode memory gate, the quarantine marker (a crash quarantines the file at
/// the next start, and the pass skips it from then on) and the pixel limit apply. <c>betweenFiles</c> is awaited before each
/// file, holding nothing of the library. Only a full pass stores the capability and clears the due flag: a cancelled one is
/// done again.
/// </para>
/// <para>
/// A file that now reads gets, in one transaction, its analysis columns and <c>decode_state = 'ok'</c>
/// (<see cref="FilesRepository.SetAnalysis"/>), its pHash on its SHA-256 row and its pixel-hash row
/// (<see cref="KnownHashesRepository.UpsertUnlessHeld"/>: a file that holds those pixels keeps the row, and identical pixels
/// are not merged after the fact); then its pHash joins the near-match index and its <c>t256</c> goes to <c>thumbs.db</c>.
/// It is never held in Import review. A file that still does not read, whose copy is missing (the library check reports
/// it), or whose analysis fails stays as it is. A file is analysed again by the next pass, whatever the capability, when
/// its analysis was <see cref="ImageAnalysis.Busy"/> again, when it was trashed or restored while being analysed (the
/// trash wins; the result is dropped), or when its copy is not where its row says yet (a trash or restore commits before
/// it moves the file, a new file's row is committed before its move out of staging): the pass leaves the due flag set for
/// it. A purge meanwhile wins.
/// </para>
/// <para>
/// One file at a time under the <see cref="MaintenanceGate"/> held shared (as the pixel-hash recompute), released between
/// files, so a files-root move gets in.
/// </para>
/// </summary>
public sealed class Reanalysis
{
    /// <summary>Settings row: <see cref="IMediaAnalyzer.Capability"/> as of the last full pass.</summary>
    public const string CapabilityKey = "analysis_capability";

    /// <summary>
    /// The value a pass gives <see cref="SettingsRepository.ReanalysisDueKey"/> when it starts: an import that finds no render
    /// slot during the pass writes <c>1</c> over it, and the end of the pass removes the row only while it still holds this.
    /// A pass that does not finish leaves it, which still counts as due.
    /// </summary>
    internal const string DueInPass = "pass";

    private const int PageSize = 100;

    private readonly LibrarySession _s;
    private readonly IMediaAnalyzer _analyzer;
    private readonly NearMatchIndex _near;

    public Reanalysis(LibrarySession session, IMediaAnalyzer analyzer, NearMatchIndex nearMatch)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(analyzer);
        ArgumentNullException.ThrowIfNull(nearMatch);
        _s = session;
        _analyzer = analyzer;
        _near = nearMatch;
    }

    private enum Step { Unchanged, Readable, Retry }

    private enum WriteResult { Written, Gone, Changed }

    private sealed record Candidate(Hash256 Sha256, string Ext, string Mime, string Status, string DecodeState);

    /// <summary>One pass when one is due (see the summary); nothing otherwise.</summary>
    /// <param name="betweenFiles">Awaited before each file (the maintenance runner yields to imports and searches there).</param>
    /// <returns>The number of files that became readable.</returns>
    public async Task<int> RunAsync(Func<CancellationToken, Task> betweenFiles, CancellationToken ct)
    {
        if (!_s.FilesRootAvailable) return 0;   // and the pass stays due

        ArgumentNullException.ThrowIfNull(betweenFiles);
        var capability = _analyzer.Capability;
        string? stored, due;
        using (var c = _s.Db.OpenReader())
        {
            stored = SettingsRepository.Read(c, null, CapabilityKey);
            due = SettingsRepository.Read(c, null, SettingsRepository.ReanalysisDueKey);
        }

        if (stored == capability && due is null) return 0;
        if (due is not null)
        {
            await _s.Db.Writer.RunAsync((c, tx) =>
            {
                SettingsRepository.Put(c, tx, SettingsRepository.ReanalysisDueKey, DueInPass);
                return 0;
            }, ct).ConfigureAwait(false);
        }

        var readable = 0;
        var retry = false;
        long last = 0;
        while (Page(last) is { Count: > 0 } page)
        {
            foreach (var id in page)
            {
                last = id;
                ct.ThrowIfCancellationRequested();
                await betweenFiles(ct).ConfigureAwait(false);
                switch (await OneAsync(id, ct).ConfigureAwait(false))
                {
                    case Step.Readable: readable++; break;
                    case Step.Retry: retry = true; break;
                }
            }
        }

        await _s.Db.Writer.RunAsync((c, tx) =>
        {
            SettingsRepository.Put(c, tx, CapabilityKey, capability);
            if (retry) SettingsRepository.Put(c, tx, SettingsRepository.ReanalysisDueKey, "1");
            else
            {
                using var cmd = c.Cmd("DELETE FROM settings WHERE key=$k AND value=$v", tx)
                    .P("$k", SettingsRepository.ReanalysisDueKey).P("$v", DueInPass);
                cmd.ExecuteNonQuery();
            }

            return 0;
        }, ct).ConfigureAwait(false);
        return readable;
    }

    /// <summary>The next ids after <paramref name="last"/> of stored <c>unsupported</c> images, videos and SVGs.</summary>
    private List<long> Page(long last)
    {
        var ids = new List<long>(PageSize);
        using var c = _s.Db.OpenReader();
        using var cmd = c.Cmd("""
            SELECT id FROM files
             WHERE decode_state='unsupported' AND storage='store' AND (mime LIKE 'image/%' OR mime LIKE 'video/%') AND id > $last
             ORDER BY id LIMIT $n
            """).P("$last", last).P("$n", PageSize);
        using var r = cmd.ExecuteReader();
        while (r.Read()) ids.Add(r.GetInt64(0));
        return ids;
    }

    private Candidate? Read(long id)
    {
        using var c = _s.Db.OpenReader();
        using var cmd = c.Cmd("SELECT sha256, ext, mime, status, decode_state FROM files WHERE id=$id AND storage='store'").P("$id", id);
        using var r = cmd.ExecuteReader();
        return r.Read()
            ? new Candidate(Hash256.FromBytes(r.GetBlobOrNull(0)!), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4))
            : null;
    }

    /// <summary>One file, under the shared gate.</summary>
    private async Task<Step> OneAsync(long id, CancellationToken ct)
    {
        using var gate = await _s.Maintenance.EnterSharedAsync(ct).ConfigureAwait(false);
        var layout = _s.Layout;   // fixed while the gate is held: a files-root move needs it exclusively
        var settings = _s.Settings;
        // Read again under the gate: purged, quarantined or already analysed since the page was read.
        if (Read(id) is not { DecodeState: "unsupported" } f) return Step.Unchanged;
        var type = FileType.FromStored(f.Mime, f.Ext);
        if (type.Kind == MediaKind.Other) return Step.Unchanged;
        var stored = layout.StoredPath(f.Sha256, f.Ext);
        var trashed = layout.TrashPath(f.Sha256, f.Ext);
        var (path, other) = f.Status == "trashed" ? (trashed, stored) : (stored, trashed);
        if (!_s.Files.Exists(path))
        {
            // A trash or restore commits before it moves the file, and a new file's row before its move into the store:
            // caught in between, the file is looked at again next pass. Anywhere else, the library check reports it.
            // Order matters. Each of those moves is one same-volume rename (IFileStore.MoveAtomic) from a source (the other
            // place, the staged copy) to `path`. The look above missed `path`, so no such move had finished then; the
            // sources are looked at after it, and `path` once more after them. A file found in no source has left it, so its
            // rename had happened by then and the last look sees it: a file mid-move is never taken for missing.
            // (Not sources first for every file: a stray copy left at a source, such as a staged leftover of a crash, would
            // then hold back a file that is in its place.)
            return _s.Files.Exists(other) || _s.Files.Exists(layout.StagedPath(f.Sha256, f.Ext)) || _s.Files.Exists(path)
                ? Step.Retry
                : Step.Unchanged;
        }

        ImageAnalysis a;
        try
        {
            var limits = new AnalysisLimits(settings.PixelLimit, settings.AnimationWorkCap, settings.LowDetailFloor);
            a = type.Kind switch
            {
                MediaKind.Video => await _analyzer.AnalyzeVideoAsync(path, limits, ct).ConfigureAwait(false),
                MediaKind.Vector => await _analyzer.AnalyzeVectorAsync(path, limits, ct).ConfigureAwait(false),
                _ => await _analyzer.AnalyzeImageAsync(path, type.Ext, limits, ct).ConfigureAwait(false),
            };
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // Moved by a trash or restore while it was read: looked at again next pass, from its new place.
            if (StatusChanged(id, f.Status)) return Step.Retry;
            Trace.TraceWarning($"Re-analysis: file {id} stays unsupported, its analysis failed: {e.Message}");
            return Step.Unchanged;
        }

        if (a.State != DecodeState.Ok)
        {
            return a.Busy || StatusChanged(id, f.Status) ? Step.Retry : Step.Unchanged;
        }

        var now = _s.Clock.NowMs;
        var written = await _s.Db.Writer.RunAsync((c, tx) => Write(c, tx, id, f, a, now), ct).ConfigureAwait(false);
        if (written != WriteResult.Written) return written == WriteResult.Changed ? Step.Retry : Step.Unchanged;

        if (a.PHash is { } ph) _near.IfLoaded(i => i.Add(ph, new PHashRef(id, null)));
        if (a.Thumb is { } thumb) await StoreSmallThumbAsync(id, f.Sha256, thumb).ConfigureAwait(false);
        return Step.Readable;
    }

    /// <summary>True when the row is still <c>unsupported</c> but no longer has the status the analysis read it under.</summary>
    private bool StatusChanged(long id, string status) => Read(id) is { DecodeState: "unsupported" } now && now.Status != status;

    // Writer thread.
    private static WriteResult Write(SqliteConnection c, SqliteTransaction tx, long id, Candidate f, ImageAnalysis a, long now)
    {
        if (!FilesRepository.SetAnalysis(c, tx, id, f.Status, a))
        {
            using var cmd = c.Cmd("SELECT decode_state FROM files WHERE id=$id", tx).P("$id", id);
            // Trashed or restored meanwhile: analysed again next pass. Purged or quarantined: nothing to do.
            return cmd.ExecuteScalar() as string == "unsupported" ? WriteResult.Changed : WriteResult.Gone;
        }

        if (a.PHash is { } ph)
        {
            using var cmd = c.Cmd("UPDATE known_hashes SET phash=$ph WHERE algo='sha256' AND hash=$sha AND status='in_library' AND file_id=$id", tx)
                .P("$ph", unchecked((long)ph)).P("$sha", f.Sha256.ToArray()).P("$id", id);
            cmd.ExecuteNonQuery();
        }

        if (a.PixelHash is { } px)
        {
            KnownHashesRepository.UpsertUnlessHeld(c, tx,
                new KnownHash(HashAlgo.Pixel, px.ToArray(), KnownHashStatus.InLibrary, id, null, null, false), now);
        }

        return WriteResult.Written;
    }

    /// <summary>
    /// The <c>t256</c> the analysis made, as an import stores it. Best effort: a missing thumbnail is made again when shown.
    /// </summary>
    private async Task StoreSmallThumbAsync(long fileId, Hash256 sha, EncodedThumb thumb)
    {
        try
        {
            await _s.Thumbs.PutAsync(fileId, ThumbKind.T256, thumb, ThumbSpec.SourceKey(sha, null)).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Trace.TraceWarning($"Re-analysis: could not store the t256 of file {fileId}; it is made again when shown: {e.Message}");
        }
    }
}
