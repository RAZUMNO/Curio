using System.Diagnostics;
using Microsoft.Data.Sqlite;
using Curio.Core.Hashing;
using Curio.Core.Library;
using Curio.Data.Library;
using Curio.Data.Repositories;
using Curio.Data.Sql;

namespace Curio.Data.Maintenance;

/// <summary>
/// Start-up quarantine collection (spec §9.3, M1a Task 19). The App reads the keys of the decode markers a crashed process
/// left (<see cref="QuarantineMarkers.ReadLeftovers"/>), records them here and commits, and only then clears the markers;
/// all of it before any decode worker starts. A key is the path a decode was given: a staged copy (<c>.staging</c>), a
/// stored file (a shard folder) or a trashed one (<c>.trash</c>), each named <c>&lt;sha256&gt;.&lt;ext&gt;</c> under the
/// files root of that time. It is recorded by that file name, so it outlives a files-root move.
/// <para>
/// The files row with those bytes, if any, becomes <c>decode_state='quarantined'</c> and loses what decoding gave it: its
/// pHash (also on its SHA-256 row, which is its near-match entry), its pixel hash and decoder id, its pixel-hash row (handed to
/// the oldest live file with those pixels, as a trash hands it over, else deleted) and its thumbnails. An Import review item
/// held under that name is quarantined the same way. Only rows carrying the named SHA-256 change: a library file that a held
/// copy merely matched (a different hash) is never touched. <see cref="QuarantinedPaths"/> gives the import pipeline the paths
/// under which those bytes are stored without decoding. A key not named like a library file is not the library's: it is
/// traced and skipped.
/// </para>
/// </summary>
public sealed class QuarantineStore(LibrarySession session)
{
    private readonly LibrarySession _s = session ?? throw new ArgumentNullException(nameof(session));

    /// <summary>Records <paramref name="keys"/> in one transaction (see the class remarks). Recording a name twice keeps the first.</summary>
    public async Task PersistAsync(IReadOnlyCollection<string> keys)
    {
        ArgumentNullException.ThrowIfNull(keys);
        var names = new Dictionary<string, Hash256>(StringComparer.Ordinal);   // the staged and the store key of one file name once
        foreach (var key in keys)
        {
            var name = Path.GetFileName(key ?? "");
            if (LibraryLayout.TryParseStoreName(name, out var sha, out _)) names[name] = sha;
            else Trace.TraceWarning($"Quarantine: the decode marker key '{key}' names no library file; skipped.");
        }

        if (names.Count == 0) return;
        var now = _s.Clock.NowMs;
        var quarantinedIds = await _s.Db.Writer.RunAsync((c, tx) =>
        {
            var ids = new List<long>();
            foreach (var (name, sha) in names)
            {
                using (var cmd = c.Cmd("INSERT INTO quarantined(name, found_at) VALUES($n, $t) ON CONFLICT(name) DO NOTHING", tx)
                           .P("$n", name).P("$t", now))
                {
                    cmd.ExecuteNonQuery();
                }

                if (FilesRepository.GetBySha(c, tx, sha) is { } row)
                {
                    QuarantineRow(c, tx, row);
                    ids.Add(row.Id);
                }

                using (var cmd = c.Cmd("""
                           UPDATE import_review SET decode_state='quarantined', phash=NULL, pixel_hash=NULL, pixel_hash_decoder=NULL
                            WHERE staged_name=$n COLLATE NOCASE
                           """, tx).P("$n", name))
                {
                    cmd.ExecuteNonQuery();
                }

                Trace.TraceWarning($"Quarantine: a decode of '{name}' stopped the app before; those bytes are not decoded again.");
            }

            return ids;
        }).ConfigureAwait(false);

        if (quarantinedIds.Count == 0) return;
        try
        {
            await _s.Thumbs.DeleteFilesAsync(quarantinedIds).ConfigureAwait(false);
        }
        catch (Exception e) when (e is SqliteException or IOException)
        {
            // thumbs.db is disposable: ThumbnailService serves no thumbnail for a quarantined file anyway.
            Trace.TraceWarning($"Quarantine: thumbnails of quarantined files stay in thumbs.db: {e.Message}");
        }
    }

    /// <summary>
    /// For every recorded name, its staged path and its store path under the current layout: the import pipeline's
    /// quarantine set (<c>ImportPipeline</c>'s <c>quarantinedPaths</c>). Build it after a pending files-root move resumed.
    /// </summary>
    public IReadOnlyList<string> QuarantinedPaths()
    {
        var layout = _s.Layout;
        var paths = new List<string>();
        using var c = _s.Db.OpenReader();
        using var cmd = c.Cmd("SELECT name FROM quarantined ORDER BY name");
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            if (!LibraryLayout.TryParseStoreName(r.GetString(0), out var sha, out var ext)) continue;
            paths.Add(layout.StagedPath(sha, ext));
            paths.Add(layout.StoredPath(sha, ext));
        }

        return paths;
    }

    // Writer thread. The pixel-hash row follows PixelHashRecompute's rule for an old hash: to the oldest live twin, else gone.
    private static void QuarantineRow(SqliteConnection c, SqliteTransaction tx, FileRow row)
    {
        using (var cmd = c.Cmd(
                   "UPDATE files SET decode_state='quarantined', phash=NULL, pixel_hash=NULL, pixel_hash_decoder=NULL WHERE id=$id", tx)
                   .P("$id", row.Id))
        {
            cmd.ExecuteNonQuery();
        }

        using (var cmd = c.Cmd("UPDATE known_hashes SET phash=NULL WHERE algo='sha256' AND hash=$h", tx).P("$h", row.Sha256.ToArray()))
        {
            cmd.ExecuteNonQuery();
        }

        if (row.PixelHash is not { } px || TrashPlacement.PixelHolder(c, tx, px) != row.Id) return;
        if (TrashPlacement.LiveTwin(c, tx, px, row.Id) is long twin)
        {
            TrashPlacement.HandOver(c, tx, row.Id, twin, px);
            return;
        }

        using var delete = c.Cmd("DELETE FROM known_hashes WHERE algo='pixel' AND hash=$h", tx).P("$h", px.ToArray());
        delete.ExecuteNonQuery();
    }
}
