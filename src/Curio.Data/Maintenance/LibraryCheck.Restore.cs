using System.Diagnostics;
using Microsoft.Data.Sqlite;
using Curio.Core.Files;
using Curio.Core.Hashing;
using Curio.Core.Library;
using Curio.Data.Library;
using Curio.Data.Repositories;
using Curio.Data.Sql;

namespace Curio.Data.Maintenance;

/// <summary>What bringing a restored database and the files together did.</summary>
/// <param name="Complete">False when something could not be looked at or settled: it is tried again at the next open, and
/// nothing is deleted or purged until it has all worked.</param>
/// <param name="Held">Files the database did not know that now wait in Import review.</param>
/// <param name="LiveAgain">Files the database called trashed that were not in the Trash: back in the library.</param>
/// <param name="SetAside">Files that could not be read back as what their name says, moved to <c>.restored</c>.</param>
/// <param name="MoveTarget">The target of a files-root move the backup had unfinished, which is not continued; else null.</param>
public sealed record RestoreReconcileResult(bool Complete, int Held, int LiveAgain, int SetAside, string? MoveTarget);

public sealed partial class LibraryCheck
{
    /// <summary>The folder under the files root for what a restore could not account for. Nothing in it is ever deleted.</summary>
    internal const string SetAsideFolder = ".restored";

    /// <summary>Detail of the <c>check_failed</c> on a file in <see cref="SetAsideFolder"/>.</summary>
    public const string SetAsideAfterRestore = "set_aside_after_restore";

    /// <summary>
    /// The database was restored from a backup (<see cref="SettingsRepository.RestoredAtKey"/>), so it is older than the
    /// files: what it does not know, or believes wrongly, must not be acted on. Before anything else:
    /// <list type="bullet">
    /// <item>a row it calls trashed whose file is in the store and not in <c>.trash</c> was brought back since the backup:
    /// it goes back to the library;</item>
    /// <item>a file in <c>.staging</c> or <c>.trash</c> that no row or held item accounts for becomes an Import review item,
    /// for the user to decide (a purge the database remembers does not make it deletable: the bytes may have come back);
    /// one that cannot be is set aside (<see cref="SetAsideFolder"/>).</item>
    /// </list>
    /// Stored files without a row are taken in by the check, as ever. The mark goes only when all of it worked, so a crash
    /// or a failure repeats it; every step is safe to repeat. The caller holds the maintenance gate shared, and no import
    /// runs (start-up repair).
    /// </summary>
    private async Task<RestoreReconcileResult> ReconcileRestoreAsync()
    {
        var live = 0;
        var aside = 0;
        var complete = false;
        string? moveTarget;
        using (var c = _s.Db.OpenReader()) moveTarget = SettingsRepository.Read(c, null, SettingsRepository.RestoredMoveKey);
        try
        {
            if (_s.ProveFilesRoot())
            {
                var layout = _s.Layout;
                live = await ReviveAsync(layout).ConfigureAwait(false);
                _s.Crash.Hit(CrashPoint.RestoreReconcileAfterRevive);
                complete = true;
                // .staging first: a held copy that is missing is looked for there before .trash.
                foreach (var folder in new[] { layout.StagingDir, layout.TrashDir })
                {
                    var listing = List(layout, folder);
                    if (listing.Files is not { } listed)
                    {
                        await RecordAsync(listing, CancellationToken.None).ConfigureAwait(false);
                        complete = false;
                        continue;
                    }

                    foreach (var st in listed.OrderBy(s => s.Path, StringComparer.Ordinal))
                    {
                        if (!LibraryLayout.TryParseStoreName(Path.GetFileName(st.Path), out var sha, out var ext)) continue;
                        try
                        {
                            if (await SettleStrayAsync(layout, st.Path, sha, ext).ConfigureAwait(false)) aside++;
                        }
                        catch (Exception e) when (e is not (OutOfMemoryException or SimulatedCrashException))
                        {
                            Trace.TraceWarning($"After the restore, '{st.Path}' stays as it is for now: {e.Message}");
                            complete = false;
                            var now = _s.Clock.NowMs;
                            await _s.Db.Writer.RunAsync((c, tx) =>
                            {
                                FindingsRepository.SetPath(c, tx, CheckFailed, st.Path, e.Message, now);
                                return 0;
                            }).ConfigureAwait(false);
                        }

                        _s.Crash.Hit(CrashPoint.RestoreReconcileAfterStray);
                    }
                }

                complete = complete && _s.ProveFilesRoot();
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning($"The restored database and the files could not be brought together yet: {e.Message}");
            complete = false;
        }

        int held;
        using (var c = _s.Db.OpenReader())
        using (var cmd = c.Cmd("SELECT count(*) FROM import_review WHERE kind = 'near_match' AND distance IS NULL"))
            held = (int)(long)cmd.ExecuteScalar()!;
        if (complete)
        {
            _s.Crash.Hit(CrashPoint.RestoreReconcileBeforeDone);
            await _s.Db.Writer.RunAsync((c, tx) =>
            {
                SettingsRepository.Remove(c, tx, SettingsRepository.RestoredAtKey);
                SettingsRepository.Remove(c, tx, SettingsRepository.RestoredMoveKey);
                ForgetWhatStoppedTheLook(c, tx);
                return 0;
            }).ConfigureAwait(false);
        }

        return new RestoreReconcileResult(complete, held, live, aside, moveTarget);
    }

    // The look is complete: what could not be read or listed in .staging or .trash before is no longer in its way.
    private void ForgetWhatStoppedTheLook(SqliteConnection c, SqliteTransaction tx)
    {
        string[] folders = [_s.Layout.StagingDir, _s.Layout.TrashDir];
        foreach (var folder in folders)
        {
            FindingsRepository.SetPath(c, tx, CheckFailed, folder, null, 0);
            FindingsRepository.ReplaceUnder(c, tx, LibraryPaths.WithSeparator(folder), [], 0);
        }
    }

    // Trashed rows whose file is in the store only: brought back since the backup (or a trash whose move never ran).
    private async Task<int> ReviveAsync(LibraryLayout layout)
    {
        var trashed = new List<(long Id, Hash256 Sha, string Ext)>();
        using (var c = _s.Db.OpenReader())
        using (var cmd = c.Cmd("SELECT id, sha256, ext FROM files WHERE status='trashed'"))
        using (var r = cmd.ExecuteReader())
        {
            while (r.Read()) trashed.Add((r.GetInt64(0), Hash256.FromBytes((byte[])r.GetValue(1)), r.GetString(2)));
        }

        var live = trashed.Where(f => _s.Files.Exists(layout.StoredPath(f.Sha, f.Ext)) && !_s.Files.Exists(layout.TrashPath(f.Sha, f.Ext)))
            .Select(f => f.Id).ToList();
        if (live.Count == 0) return 0;
        var now = _s.Clock.NowMs;
        await _s.Db.Writer.RunAsync((c, tx) =>
        {
            foreach (var id in live)
            {
                if (FilesRepository.GetById(c, tx, id) is { } row) TrashPlacement.RestoreRow(c, tx, row, now);
            }

            return 0;
        }).ConfigureAwait(false);
        _s.RaiseFileStatesChangedOf(live);
        return live.Count;
    }

    /// <summary>
    /// One <c>&lt;sha256&gt;.&lt;ext&gt;</c> file of <c>.staging</c> or <c>.trash</c>. Left where it is when a row or a held
    /// item accounts for it in a way that start-up repair and the sweep handle without losing anything; else it becomes a
    /// held item's copy. True when it (or a bad copy it replaces) was set aside.
    /// </summary>
    private async Task<bool> SettleStrayAsync(LibraryLayout layout, string path, Hash256 sha, string ext)
    {
        var files = _s.Files;
        FileRow? row;
        string? heldName;
        using (var c = _s.Db.OpenReader())
        {
            row = FilesRepository.GetBySha(c, null, sha);
            heldName = ImportReviewRepository.HeldStagedName(c, null, sha.ToArray());
        }

        var held = heldName is null ? null : Path.Combine(layout.StagingDir, heldName);
        if (held == path) return false;
        if (row is not null)
        {
            // Its own name: moved or removed only against the row's verified file. Another extension in .staging: repair
            // drops it once the row has a file, so that file must be good.
            if (string.Equals(row.Ext, ext, StringComparison.OrdinalIgnoreCase) || Path.GetDirectoryName(path) != layout.StagingDir) return false;
            var target = Expected(layout, row);
            if (!files.Exists(target) || await Sha256Async(files, target, CancellationToken.None).ConfigureAwait(false) == sha) return false;
            await SetAsideAsync(layout, path).ConfigureAwait(false);
            return true;
        }

        var good = await Sha256Async(files, path, CancellationToken.None).ConfigureAwait(false) == sha;
        if (held is not null)
        {
            if (files.Exists(held) && await Sha256Async(files, held, CancellationToken.None).ConfigureAwait(false) == sha) return false;
            if (!good)
            {
                await SetAsideAsync(layout, path).ConfigureAwait(false);
                return true;
            }

            var damaged = files.Exists(held);
            if (damaged) await SetAsideAsync(layout, held).ConfigureAwait(false);
            files.MoveAtomic(path, held);
            return damaged;
        }

        if (!good || ExtensionPolicy.IsDangerous(ext))
        {
            await SetAsideAsync(layout, path).ConfigureAwait(false);
            return true;
        }

        await _pipeline.HoldRestoredAsync(path, sha, ext, CancellationToken.None).ConfigureAwait(false);
        return false;
    }

    private Task SetAsideAsync(LibraryLayout layout, string path)
    {
        var folder = Path.Combine(layout.FilesRoot, SetAsideFolder);
        var name = Path.GetFileName(path);
        var target = Path.Combine(folder, name);
        for (var n = 1; _s.Files.Exists(target); n++) target = Path.Combine(folder, $"{n}-{name}");
        var now = _s.Clock.NowMs;
        _s.Files.MoveAtomic(path, target);
        return _s.Db.Writer.RunAsync((c, tx) =>
        {
            FindingsRepository.SetPath(c, tx, CheckFailed, target, SetAsideAfterRestore, now);
            return 0;
        });
    }
}
