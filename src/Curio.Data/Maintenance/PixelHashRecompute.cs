using System.Diagnostics;
using Microsoft.Data.Sqlite;
using Curio.Core.Hashing;
using Curio.Core.Import;
using Curio.Data.Library;
using Curio.Data.Repositories;
using Curio.Data.Sql;

namespace Curio.Data.Maintenance;

/// <summary>
/// Recomputes pixel hashes made by an older lossy decoder (spec §6.1). Candidates are stored or trashed files
/// (<c>storage='store'</c>) whose <c>pixel_hash_decoder</c> is <c>libvips/&lt;other version&gt;/&lt;lossy loader&gt;</c> or
/// <c>ffmpeg/&lt;other version&gt;/&lt;lossy codec&gt;</c> (the image decode fallback; skipped while no ffmpeg version is
/// known), compared with <see cref="DecoderVersions"/> (<see cref="DecoderIds"/>); each is analysed again and takes whatever
/// hash and decoder id the analysis returns. M1b schedules it as a low-priority job after start-up.
/// <para>
/// One file at a time under the <see cref="MaintenanceGate"/> held shared, released between files so a files-root move
/// gets in (it swaps <see cref="LibrarySession.Layout"/>, which is read under the lease). The row is read again under the
/// lease, and the write commits only while the row still holds the hash and decoder the analysis replaces: a row changed
/// meanwhile is skipped, and the next run looks at it again.
/// </para>
/// <para>
/// Pixel-hash rows: one row names a holder (<see cref="KnownHashesRepository.UpsertUnlessHeld"/>). The old hash's row, when
/// this file holds it, goes to the oldest live file still carrying the old hash, with the <c>same_pixels</c> rows, as a trash
/// hands them over (<see cref="TrashPlacement.HandOver"/>); without such a twin it is deleted. A row naming another file, or
/// with another status, is left alone. The new hash's row names this file as <c>in_library</c> (a trashed file too: a trash
/// leaves its holder's row <c>in_library</c>), keeps the old row's <c>first_seen</c>, and never takes the row from a file that
/// holds it, except from a trashed holder when this file is live (restore's rule). Rows with <c>decode_state</c> other than <c>ok</c> are not candidates. A recompute that finds the same hash only updates the decoder id.
/// </para>
/// <para>
/// A failed analysis (anything but cancellation), one without a pixel hash, and a missing file (the library check reports
/// it) leave the row as it is; the run goes on with the next file. Cancellation is checked between files.
/// </para>
/// </summary>
public sealed class PixelHashRecompute
{
    private readonly LibrarySession _s;
    private readonly IMediaAnalyzer _analyzer;

    public PixelHashRecompute(LibrarySession session, IMediaAnalyzer analyzer)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(analyzer);
        _s = session;
        _analyzer = analyzer;
    }

    /// <summary>Recomputes every candidate (see the summary) once.</summary>
    /// <param name="current">The running decoders: <c>VipsSetup.LibvipsVersion</c> and the bundled ffmpeg's version (null
    /// while it is missing or changed).</param>
    /// <returns>The number of files whose row took the new hash and decoder id.</returns>
    public async Task<int> RunAsync(DecoderVersions current, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentException.ThrowIfNullOrEmpty(current.Libvips);
        if (!_s.FilesRootAvailable) return 0;
        var done = 0;
        foreach (var id in Candidates(current))
        {
            ct.ThrowIfCancellationRequested();
            if (await RecomputeAsync(id, current, ct).ConfigureAwait(false)) done++;
        }

        return done;
    }

    private static bool IsCandidate(string? decoder, DecoderVersions current)
    {
        if (decoder is null || !DecoderIds.TryParse(decoder, out var engine, out var version, out var loader) || !DecoderIds.IsLossyLoader(loader))
        {
            return false;
        }

        var running = engine switch
        {
            DecoderIds.Libvips => current.Libvips,
            DecoderIds.Ffmpeg => current.Ffmpeg,
            _ => null,
        };
        return running is not null && version != running;
    }

    private List<long> Candidates(DecoderVersions current)
    {
        var ids = new List<long>();
        using var c = _s.Db.OpenReader();
        using var cmd = c.Cmd("""
            SELECT id, pixel_hash_decoder FROM files
             WHERE storage='store' AND decode_state='ok' AND pixel_hash IS NOT NULL
               AND (pixel_hash_decoder LIKE 'libvips/%' OR pixel_hash_decoder LIKE 'ffmpeg/%')
             ORDER BY id
            """);
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            if (IsCandidate(r.GetString(1), current)) ids.Add(r.GetInt64(0));
        }

        return ids;
    }

    /// <summary>One file, under the shared gate: true when its row took the new hash.</summary>
    private async Task<bool> RecomputeAsync(long id, DecoderVersions current, CancellationToken ct)
    {
        using var gate = await _s.Maintenance.EnterSharedAsync(ct).ConfigureAwait(false);
        var layout = _s.Layout;   // fixed while the gate is held: a files-root move needs it exclusively
        var settings = _s.Settings;
        FileRow? row;
        using (var c = _s.Db.OpenReader()) row = FilesRepository.GetById(c, null, id);
        // Purged, or no longer a candidate, since the scan.
        if (row is not { PixelHash: { } oldHash, PixelHashDecoder: { } oldDecoder } || !IsCandidate(oldDecoder, current)) return false;

        var path = row.Status == "trashed" ? layout.TrashPath(row.Sha256, row.Ext) : layout.StoredPath(row.Sha256, row.Ext);
        if (!_s.Files.Exists(path)) return false;   // the library check reports it
        ImageAnalysis a;
        try
        {
            var limits = new AnalysisLimits(settings.PixelLimit, settings.AnimationWorkCap, settings.LowDetailFloor);
            a = await _analyzer.AnalyzeImageAsync(path, row.Ext, limits, ct).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            Trace.TraceWarning($"Pixel-hash recompute: file {id} keeps its old pixel hash, its analysis failed: {e.Message}");
            return false;
        }

        if (a.PixelHash is not { } newHash || a.PixelHashDecoder is not { } newDecoder) return false;
        var now = _s.Clock.NowMs;
        return await _s.Db.Writer.RunAsync((c, tx) => Write(c, tx, id, oldHash, oldDecoder, newHash, newDecoder, now), ct).ConfigureAwait(false);
    }

    // Writer thread.
    private static bool Write(SqliteConnection c, SqliteTransaction tx, long id, Hash256 oldHash, string oldDecoder, Hash256 newHash,
        string newDecoder, long now)
    {
        using (var cmd = c.Cmd("""
                   UPDATE files SET pixel_hash=$px, pixel_hash_decoder=$d
                    WHERE id=$id AND decode_state='ok' AND pixel_hash=$oldPx AND pixel_hash_decoder=$oldD
                   """, tx)
                   .P("$px", newHash.ToArray()).P("$d", newDecoder).P("$id", id).P("$oldPx", oldHash.ToArray()).P("$oldD", oldDecoder))
        {
            if (cmd.ExecuteNonQuery() == 0) return false;   // changed since it was read
        }

        if (newHash == oldHash) return true;   // the decoder gives the same pixels: the rows stay as they are

        long? firstSeen = null;
        var holdsOld = false;
        using (var cmd = c.Cmd("SELECT status, file_id, first_seen FROM known_hashes WHERE algo='pixel' AND hash=$h", tx).P("$h", oldHash.ToArray()))
        using (var r = cmd.ExecuteReader())
        {
            if (r.Read())
            {
                holdsOld = r.GetString(0) == "in_library" && r.GetInt64OrNull(1) == id;
                firstSeen = r.GetInt64(2);
            }
        }

        if (holdsOld)
        {
            if (TrashPlacement.LiveTwin(c, tx, oldHash, id) is long twin) TrashPlacement.HandOver(c, tx, id, twin, oldHash);
            else
            {
                using var cmd = c.Cmd("DELETE FROM known_hashes WHERE algo='pixel' AND hash=$h", tx).P("$h", oldHash.ToArray());
                cmd.ExecuteNonQuery();
            }
        }

        // A trashed holder of the new hash gives the row to this file when it is live (restore's rule, TrashPlacement).
        if (TrashPlacement.IsLive(c, tx, id) && TrashPlacement.PixelHolder(c, tx, newHash) is long holder && holder != id
            && !TrashPlacement.IsLive(c, tx, holder))
        {
            TrashPlacement.HandOver(c, tx, holder, id, newHash);
            return true;
        }

        KnownHashesRepository.UpsertUnlessHeld(c, tx,
            new KnownHash(HashAlgo.Pixel, newHash.ToArray(), KnownHashStatus.InLibrary, id, null, null, false), now, firstSeen);
        return true;
    }
}
