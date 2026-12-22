using System.Diagnostics;
using Curio.Core.Files;
using Curio.Core.Hashing;
using Curio.Core.Library;
using Curio.Data.Library;
using Curio.Data.Repositories;
using Curio.Data.Sql;

namespace Curio.Data.Maintenance;

public enum RelocateResult
{
    /// <summary>The library's files folder is now the new one.</summary>
    Switched,

    /// <summary>A file holds other bytes than the library's, the folder shows none of the library's files, or it is one the library itself uses.</summary>
    NotThisLibrary,

    /// <summary>Files are not there, or have another size.</summary>
    MissingFiles,

    /// <summary>A files-root move is unfinished; it must be finished or abandoned first.</summary>
    MovePending,

    /// <summary>The folder cannot be reached or read: it lists neither <c>.staging</c> nor <c>.trash</c>.</summary>
    Unreachable,
}

/// <param name="Checked">Files looked for.</param>
/// <param name="Missing">Not found (or not readable).</param>
/// <param name="Mismatched">Another size, or other bytes.</param>
public sealed record RelocateReport(RelocateResult Result, int Checked, int Missing, int Mismatched)
{
    /// <summary>With <see cref="RelocateResult.NotThisLibrary"/>: the folder carries another library's mark.</summary>
    public bool OtherLibrary { get; init; }
}

/// <summary>
/// Points the library at a files folder the user moved by hand (spec §3, ts-ahp.15). Every file the library has (stored,
/// trashed, or held in Import review) must be there with its size, and a sample (or all) must hold its bytes; only then
/// does <c>files_root</c> change, in one transaction that also moves the findings' paths. It reads the user's files and
/// never deletes, moves or writes one (it only makes sure <c>.staging</c> and <c>.trash</c> exist). Files the library
/// check already reported missing or changed are not required: they would make a relocation impossible for ever, and the
/// check goes on reporting them at the new place. Runs under the <see cref="MaintenanceGate"/> exclusively; the caller
/// keeps imports from running meanwhile.
/// <para>
/// A move whose abandon was asked for is dropped by the switch; its copies stay where they are.
/// An earlier move's pending cleanup is forgotten by the switch (its key and finding go, its old copies stay): a
/// relocation can name a folder that is the old root by another path, and a later cleanup would then delete the library's
/// only copies.
/// </para>
/// </summary>
public sealed class RelocateFilesRoot(LibrarySession session)
{
    private const int SampleSize = 64;
    private const double LookShare = 0.2;   // of the progress; hashing takes the rest

    private readonly LibrarySession _s = session ?? throw new ArgumentNullException(nameof(session));

    /// <summary>The first row (by position) a sample of <paramref name="count"/> rows leaves out; for tests.</summary>
    internal static int FirstUnsampled(int count)
    {
        var sampled = Sample(count).ToHashSet();
        return Enumerable.Range(0, count).First(i => !sampled.Contains(i));
    }

    private static IEnumerable<int> Sample(int count) =>
        count <= SampleSize ? Enumerable.Range(0, count) : Enumerable.Range(0, SampleSize).Select(i => (int)((long)i * count / SampleSize));

    /// <param name="verifyAll">Hash every file instead of a sample of 64 spread by id.</param>
    /// <exception cref="OperationCanceledException">Nothing changed.</exception>
    public async Task<RelocateReport> RunAsync(string newRoot, bool verifyAll, IProgress<double> progress, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(newRoot);
        ArgumentNullException.ThrowIfNull(progress);
        using var gate = await _s.Maintenance.EnterExclusiveAsync(ct).ConfigureAwait(false);
        return await Task.Run(() => CheckAndSwitchAsync(newRoot, verifyAll, progress, ct), ct).ConfigureAwait(false);
    }

    private async Task<RelocateReport> CheckAndSwitchAsync(string newRoot, bool verifyAll, IProgress<double> progress, CancellationToken ct)
    {
        using (var c = _s.Db.OpenReader())
        {
            // A move the user gave up does not stand in the way (its target may be gone for good): the switch drops it.
            if (SettingsRepository.Read(c, null, SettingsRepository.MovePendingKey) is not null
                && SettingsRepository.Read(c, null, SettingsRepository.MoveAbandonKey) is null)
            {
                return Refused(RelocateResult.MovePending);
            }
        }

        var files = _s.Files;
        if (LibraryPaths.Normalize(newRoot) is not { } target) return Refused(RelocateResult.Unreachable);
        var current = _s.Layout;
        // The library folder (or one holding it) and the backup folders are the library's for other things.
        if (LibraryPaths.IsSameOrInside(current.LibraryRoot, target)
            || LibraryPaths.IsSameOrInside(target, current.BackupTempDir)
            || LibraryPaths.IsSameOrInside(current.BackupFolder, target)
            || LibraryPaths.IsSameOrInside(LibraryPaths.DefaultLayout(current.LibraryRoot).BackupFolder, target))
        {
            return Refused(RelocateResult.NotThisLibrary);
        }

        try
        {
            if (!LibraryPaths.CanReachFilesRoot(files, target)) return Refused(RelocateResult.Unreachable);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning($"Relocate: '{target}' cannot be read: {e.Message}");
            return Refused(RelocateResult.Unreachable);
        }

        // A database without an id cannot tell whose a mark is yet: that waits until its files are found there.
        bool hasId;
        using (var c = _s.Db.OpenReader()) hasId = LibraryMarker.ReadId(c) is not null;
        if (hasId && _s.Marker(target).Verdict == MarkerVerdict.Foreign)
            return Refused(RelocateResult.NotThisLibrary) with { OtherLibrary = true };

        var layout = current.WithFilesRoot(target);
        var expected = Expected(layout);
        var found = new List<(string Path, Expectation File)>(expected.Count);
        int missing = 0, sizes = 0;
        for (var i = 0; i < expected.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var e = expected[i];
            List<FileStat> stats;
            try
            {
                stats = e.Places.Select(files.Stat).OfType<FileStat>().ToList();
            }
            catch (Exception x) when (x is IOException or UnauthorizedAccessException)
            {
                Trace.TraceWarning($"Relocate: '{e.Places[0]}' cannot be looked at: {x.Message}");
                stats = [];
            }

            if (stats.Count == 0) missing++;
            else if (stats.FindIndex(st => st.Size == e.Size) is var at && at < 0) sizes++;
            else found.Add((stats[at].Path, e));
            progress.Report(LookShare * (i + 1) / expected.Count);
        }

        if (missing + sizes > 0) return new RelocateReport(RelocateResult.MissingFiles, expected.Count, missing, sizes);

        var sample = verifyAll ? [.. Enumerable.Range(0, found.Count)] : Sample(found.Count).ToList();
        int unread = 0, other = 0;
        for (var i = 0; i < sample.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var (path, e) = found[sample[i]];
            try
            {
                if (await LibraryCheck.Sha256Async(files, path, ct).ConfigureAwait(false) != e.Sha) other++;
            }
            catch (Exception x) when (x is IOException or UnauthorizedAccessException)
            {
                Trace.TraceWarning($"Relocate: '{path}' cannot be read: {x.Message}");
                unread++;
            }

            progress.Report(LookShare + (1 - LookShare) * (i + 1) / sample.Count);
        }

        if (other > 0) return new RelocateReport(RelocateResult.NotThisLibrary, expected.Count, unread, other);
        if (unread > 0) return new RelocateReport(RelocateResult.MissingFiles, expected.Count, unread, 0);

        // The rule the next open uses: never switch to a folder it would refuse. With files reported missing left out,
        // this is also what refuses a folder of strangers when nothing was left to compare.
        await _s.TakeOverIdAsync(layout).ConfigureAwait(false);
        if (!FilesRootProbe.IsUsable(files, _s.Db, layout, recorded: false))
        {
            return new RelocateReport(RelocateResult.NotThisLibrary, expected.Count, 0, 0)
                { OtherLibrary = _s.Marker(target).Verdict == MarkerVerdict.Foreign };
        }

        ct.ThrowIfCancellationRequested();
        files.EnsureDirectory(layout.StagingDir);
        files.EnsureDirectory(layout.TrashDir);
        await SwitchAsync(current.FilesRoot, target, ct).ConfigureAwait(false);
        _s.SwitchFilesRoot(target);
        await _s.ClaimFilesRootAsync(_s.Layout).ConfigureAwait(false);
        progress.Report(1);
        return new RelocateReport(RelocateResult.Switched, expected.Count, 0, 0);
    }

    private static RelocateReport Refused(RelocateResult why) => new(why, 0, 0, 0);

    /// <summary>Stored and trashed files in id order, then the held copies: where each may be, its size and hash.</summary>
    private List<Expectation> Expected(LibraryLayout layout)
    {
        var list = new List<Expectation>();
        using var c = _s.Db.OpenReader();
        using (var cmd = c.Cmd("""
                   SELECT sha256, ext, size, status FROM files
                    WHERE storage='store'
                      AND id NOT IN (SELECT file_id FROM findings WHERE file_id IS NOT NULL AND kind IN ($missing, $mismatch))
                    ORDER BY id
                   """).P("$missing", LibraryCheck.Missing).P("$mismatch", LibraryCheck.HashMismatch))
        using (var r = cmd.ExecuteReader())
        {
            while (r.Read())
            {
                var sha = Hash256.FromBytes((byte[])r.GetValue(0));
                var ext = r.GetString(1);
                var stored = layout.StoredPath(sha, ext);
                var trashed = layout.TrashPath(sha, ext);
                // Where its status says first; a move to or from the Trash that never ran leaves it at the other place.
                string[] places = r.GetString(3) == LibraryCheck.Trashed
                    ? [trashed, stored, layout.StagedPath(sha, ext)]
                    : [stored, trashed, layout.StagedPath(sha, ext)];
                list.Add(new Expectation(places, r.GetInt64(2), sha));
            }
        }

        using (var cmd = c.Cmd("SELECT staged_name, size, sha256, id FROM import_review ORDER BY id"))
        using (var r = cmd.ExecuteReader())
        {
            var reported = ReportedHeld(c);
            while (r.Read())
            {
                if (reported.Contains($"{LibraryCheck.HeldCopyOf}{r.GetInt64(3)}")) continue;
                list.Add(new Expectation([Path.Combine(layout.StagingDir, r.GetString(0))], r.GetInt64(1),
                    Hash256.FromBytes((byte[])r.GetValue(2))));
            }
        }

        return list;
    }

    private static HashSet<string> ReportedHeld(Microsoft.Data.Sqlite.SqliteConnection c) =>
        [.. FindingsRepository.List(c).Where(f => f.Kind == LibraryCheck.Missing && f.FileId is null && f.Detail is not null).Select(f => f.Detail!)];

    private Task SwitchAsync(string oldRoot, string target, CancellationToken ct) => _s.Db.Writer.RunAsync((c, tx) =>
    {
        SettingsRepository.Put(c, tx, SettingsRepository.FilesRootKey, target);
        // A restored library may be pointed at a folder that holds what its database does not know: looked at again before
        // anything there is deleted (the next open, or at once when the library was without its files).
        if (SettingsRepository.Read(c, tx, SettingsRepository.RestoredEverKey) is not null)
            SettingsRepository.Put(c, tx, SettingsRepository.RestoredAtKey, _s.Clock.NowMs.ToString(System.Globalization.CultureInfo.InvariantCulture));
        SettingsRepository.Remove(c, tx, SettingsRepository.MoveCleanupKey);
        SettingsRepository.Remove(c, tx, SettingsRepository.MovePendingKey);
        SettingsRepository.Remove(c, tx, SettingsRepository.MoveAbandonKey);
        SettingsRepository.Remove(c, tx, SettingsRepository.MoveIdKey);
        SettingsRepository.Remove(c, tx, SettingsRepository.MoveCleanupIdKey);
        FindingsRepository.SetLibrary(c, tx, MoveFilesRoot.LeftoversFinding, null, 0);
        // "The files folder cannot be reached" is over, and would otherwise move to the new folder with the rest.
        FindingsRepository.SetPath(c, tx, LibraryCheck.CheckFailed, LibraryPaths.WithSeparator(oldRoot), null, 0);
        FindingsRepository.MovePathsUnder(c, tx, LibraryPaths.WithSeparator(oldRoot), LibraryPaths.WithSeparator(target));
        FindingsRepository.ForgetPathsOutside(c, tx, LibraryPaths.WithSeparator(target));
        return 0;
    }, ct);

    private sealed record Expectation(string[] Places, long Size, Hash256 Sha);
}
