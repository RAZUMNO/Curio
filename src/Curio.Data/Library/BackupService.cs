using System.Diagnostics;
using System.Globalization;
using System.Runtime.ExceptionServices;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using Curio.Core.Files;
using Curio.Core.Library;
using Curio.Core.Time;
using Curio.Core.Updates;
using Curio.Data.Sql;

namespace Curio.Data.Library;

/// <summary>
/// What a listed file is: a backup, a database an earlier restore replaced, or the backup made before another version of
/// Curio first had the library.
/// </summary>
public enum BackupKind
{
    Backup,
    Replaced,
    BeforeUpdate,
}

/// <summary>
/// A database that can be restored: its full path, the UTC time in its name, its size, and for
/// <see cref="BackupKind.BeforeUpdate"/> the version it was made before.
/// </summary>
public sealed record BackupFile(string Path, long TimeMs, long Bytes, BackupKind Kind, string? Version = null);

/// <summary>Rolling VACUUM INTO backups, written to a temp file first, then moved into place (spec §3, ST-M1-8).</summary>
public sealed partial class BackupService(LibraryLayout layout, SqliteDatabase db, IClock clock, IFileStore files)
{
    private const int NotSameDevice = unchecked((int)0x80070011);
    private const int FileExists = unchecked((int)0x80070050);
    private const string PartialSuffix = ".partial";

    // Static so the gate survives LibrarySession.SaveSettingsAsync replacing the service; backups are rare, so one gate
    // for every library in the process is fine.
    private static readonly Lock Gate = new();

    // library-yyyyMMdd-HHmmss.db, or library-yyyyMMdd-HHmmss-N.db when that second already has a backup.
    // ASCII digits only, a suffix that fits an int, and \z because $ also matches before a final newline. The stamp must
    // also be a date (IsBackupName): whatever fails either is not ours and is never deleted.
    [GeneratedRegex(@"^library-(?<stamp>[0-9]{8}-[0-9]{6})(?:-(?<suffix>[0-9]{1,9}))?\.db\z", RegexOptions.CultureInvariant)]
    private static partial Regex BackupName();

    // library-before-X.Y.Z-yyyyMMdd-HHmmss[-N].db. Its own pattern: the daily rotation must never see these. The version
    // must also be one (ReleaseVersion.Parse).
    [GeneratedRegex(@"^library-before-(?<version>[0-9]{1,5}\.[0-9]{1,5}\.[0-9]{1,5})-(?<stamp>[0-9]{8}-[0-9]{6})(?:-(?<suffix>[0-9]{1,9}))?\.db\z",
        RegexOptions.CultureInvariant)]
    private static partial Regex BeforeUpdateName();

    // What LibraryRestore names the database it puts aside: the same stamp and suffix.
    [GeneratedRegex(@"^library-(?:replaced|damaged)-(?<stamp>[0-9]{8}-[0-9]{6})(?:-(?<suffix>[0-9]{1,9}))?\.db\z", RegexOptions.CultureInvariant)]
    internal static partial Regex ReplacedName();

    /// <param name="reason">
    /// Why the backup is taken ("before migration", "daily", ...). It is deliberately not part of the file name (rotation
    /// matches the strict name pattern); it is kept in the signature for the M1b job report.
    /// </param>
    public Task<string> CreateAsync(string reason) => Task.Run(() => Create(reason));

    /// <summary>
    /// Synchronous form, for the migrator's before-first-migration hook at start-up. Calls are serialised. Each first removes
    /// what crashed backups left (<see cref="SweepLeftovers"/>).
    /// </summary>
    /// <param name="beforeVersion">
    /// The version that is about to have the library for the first time: the backup is named
    /// <c>library-before-…</c> and kept by <see cref="RotateBefore"/> instead of <see cref="Rotate"/>.
    /// </param>
    public string Create(string reason, string? beforeVersion = null)
    {
        if (beforeVersion is not null && ReleaseVersion.Parse(beforeVersion) is null)
        {
            throw new ArgumentException("Not a version.", nameof(beforeVersion));
        }

        lock (Gate)
        {
            SweepLeftovers();
            return CreateCore(beforeVersion is null ? "library" : $"library-before-{beforeVersion}");
        }
    }

    /// <summary>
    /// Removes what a backup that crashed (or whose cleanup failed) left, each a database-sized file: every file in
    /// <c>.backup-tmp</c>, which only backups write, and the cross-volume copies <c>library-…db.partial</c> in the backup
    /// folder. Finished backups and any other file there stay. Runs under <see cref="Gate"/>, so no backup of this process
    /// is writing them. Best effort: what cannot be removed now is tried again by the next backup.
    /// </summary>
    private void SweepLeftovers()
    {
        foreach (var file in ListOrEmpty(layout.BackupTempDir)) TryDelete(file.Path);
        foreach (var file in ListOrEmpty(layout.BackupFolder))
        {
            var path = file.Path;
            var name = Path.GetFileName(path);
            if (name.EndsWith(PartialSuffix, StringComparison.Ordinal) && Order(name[..^PartialSuffix.Length]) is not null) TryDelete(path);
        }
    }

    private List<FileStat> ListOrEmpty(string directory)
    {
        try
        {
            return [.. files.Enumerate(directory)];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private string CreateCore(string prefix)
    {
        files.EnsureDirectory(layout.BackupTempDir);
        files.EnsureDirectory(layout.BackupFolder);
        var stamp = DateTimeOffset.FromUnixTimeMilliseconds(clock.NowMs).UtcDateTime.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        var temp = Path.Combine(layout.BackupTempDir, $"{prefix}-{stamp}-{Guid.NewGuid():N}.db.tmp");
        try
        {
            using (var c = db.OpenReader())
            using (var cmd = c.Cmd("VACUUM INTO $p").P("$p", temp))
            {
                cmd.ExecuteNonQuery();
            }

            // On the disk before it takes a backup's name: a power cut must not leave a name with half a database behind it.
            using (var written = new FileStream(temp, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) files.Flush(written);

            // An existing backup is never deleted to make room: a same-second backup gets a "-N" suffix instead.
            for (var n = 0; ; n++)
            {
                var final = Path.Combine(layout.BackupFolder, n == 0 ? $"{prefix}-{stamp}.db" : $"{prefix}-{stamp}-{n}.db");
                if (files.Exists(final)) continue;
                try
                {
                    Place(temp, final);
                    return final;
                }
                catch (IOException e) when (e.HResult == FileExists)
                {
                    // Another process took the name between the check and the move; try the next one.
                }
            }
        }
        finally
        {
            TryDelete(temp);
        }
    }

    private void Place(string temp, string final)
    {
        try
        {
            files.MoveAtomic(temp, final);
            return;
        }
        catch (IOException e) when (e.HResult == NotSameDevice)
        {
            // Backup folder on another volume: copy to a partial file beside the target, then rename.
        }

        var partial = final + PartialSuffix;
        try
        {
            TryDelete(partial);
            using (var src = files.OpenRead(temp))
            using (var dst = files.CreateNew(partial))
            {
                src.CopyTo(dst);
                files.Flush(dst);
            }

            files.MoveAtomic(partial, final);
        }
        finally
        {
            TryDelete(partial);
        }
    }

    // Cleanup must never mask the error that is already propagating.
    private void TryDelete(string path)
    {
        try
        {
            if (files.Exists(path)) files.Delete(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Left behind; the next backup sweeps it (SweepLeftovers).
        }
    }

    /// <summary>
    /// True when no backup is stamped within 24 hours of now, before or after. One stamped further ahead was made while the
    /// clock was wrong and does not count; one a little ahead does, so that a clock that starts over at every boot does not
    /// make a backup at every start.
    /// </summary>
    public bool IsDailyDue()
    {
        var now = clock.NowMs;
        var recent = Backups().Where(f => Math.Abs(now - Stamp(f)) <= 24L * 3600 * 1000);
        // In a shared folder another library's backup is no backup of this one.
        if (IsShared(layout))
        {
            var id = ReadOwnId();
            recent = recent.Where(f => OwnerOf(f) == id);
        }

        return !recent.Any();
    }

    /// <summary>
    /// Keeps the newest <paramref name="keep"/> backups and, of the ISO weeks (UTC) whose newest backup is not among those,
    /// the newest backup of each of the <paramref name="weeks"/> latest; deletes the other backups. Other files in the folder
    /// are left alone. A backup that cannot be deleted now is left for the next rotation. In a folder that is not the library's
    /// own default one, which others may use too, only backups with this library's id count or go; without an id, none.
    /// <para>
    /// Backups stamped later than now (the clock was or is wrong) take none of those places: they are kept by the same rule
    /// among themselves. So all a rotation had kept stay, and the folder holds at most twice <paramref name="keep"/> plus
    /// <paramref name="weeks"/> backups, and <paramref name="made"/>, the one just made, which is never deleted.
    /// </para>
    /// </summary>
    public void Rotate(int keep = 7, int weeks = 4, string? made = null)
    {
        var mine = Backups();
        if (IsShared(layout))
        {
            if (ReadOwnId() is not { } id) return;
            mine = mine.Where(f => OwnerOf(f) == id);
        }

        var now = clock.NowMs;
        var later = mine.ToLookup(f => Stamp(f) > now);
        var madeName = made is null ? null : Path.GetFileName(made);
        foreach (var old in ToDelete(later[false], keep, weeks).Concat(ToDelete(later[true], keep, weeks)))
        {
            if (Path.GetFileName(old) == madeName) continue;
            Delete(old);
        }
    }

    /// <summary>
    /// Keeps the <paramref name="keep"/> newest of this library's backups made before another version, by the time in their
    /// names, over the backup folder and the default one, which the backup falls back to; deletes the other ones and nothing
    /// else. A backup folder may be shared: a file that does not say it is this library's (another id, none, unreadable)
    /// takes no part. Equal names of equal size in the two folders are one backup (one folder reached by two paths). Those
    /// stamped later than now are kept by the same rule among themselves (<see cref="Rotate"/>), and
    /// <paramref name="made"/>, the one just made, is never deleted. Never throws for a folder or file that cannot be used.
    /// </summary>
    public void RotateBefore(string? made, int keep = 2)
    {
        if (ReadOwnId() is not { } id) return;

        var now = clock.NowMs;
        var mine = BackupFolders(layout).SelectMany(ListOrEmpty)
            .Where(f => Order(Path.GetFileName(f.Path)) is { Daily: false } && OwnerOf(f.Path) == id)
            .GroupBy(f => (Name: Path.GetFileName(f.Path).ToUpperInvariant(), f.Size), f => f.Path)
            .ToDictionary(g => g.First(), g => g.ToList());
        var later = mine.Keys.ToLookup(p => Stamp(p) > now);
        foreach (var old in ToDelete(later[false], keep, weeks: 0).Concat(ToDelete(later[true], keep, weeks: 0)))
        {
            if (made is not null && mine[old].Any(p => LibraryPaths.SamePath(p, made))) continue;
            foreach (var path in mine[old]) Delete(path);
        }
    }

    private string? ReadOwnId()
    {
        using var c = db.OpenReader();
        return LibraryMarker.ReadId(c);
    }

    /// <summary>Whether the backup folder is not the library's own default one, so that others may put backups there.</summary>
    internal static bool IsShared(LibraryLayout layout) =>
        !LibraryPaths.SamePath(layout.BackupFolder, LibraryPaths.DefaultLayout(layout.LibraryRoot).BackupFolder);

    /// <summary>
    /// The id of a library's database that may not be open here, its <c>-wal</c> included; null when it has none or cannot
    /// be read.
    /// </summary>
    internal static string? IdOfLibrary(string libraryDb)
    {
        if (!File.Exists(libraryDb)) return null;
        try
        {
            using var c = new SqliteConnection(new SqliteConnectionStringBuilder
                { DataSource = libraryDb, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
            c.Open();
            return LibraryMarker.ReadId(c);
        }
        catch (SqliteException e)
        {
            Trace.TraceWarning($"The id of '{libraryDb}' cannot be read: {e.Message}");
            return null;
        }
    }

    // The library id a backup carries; null when it has none or cannot be read. Read as a file nobody writes
    // ("immutable"), so that no -wal or -shm appears beside it.
    internal static string? OwnerOf(string path)
    {
        // A URI in SQLite's form: a drive letter needs a slash before it, a share keeps both of its own.
        var escaped = path.Replace("%", "%25", StringComparison.Ordinal).Replace("?", "%3f", StringComparison.Ordinal)
            .Replace("#", "%23", StringComparison.Ordinal);
        if (OperatingSystem.IsWindows()) escaped = escaped.Replace('\\', '/');
        var prefix = escaped.StartsWith("//", StringComparison.Ordinal) ? "file://"
            : escaped.StartsWith('/') ? "file:" : "file:///";
        try
        {
            using var c = new SqliteConnection(new SqliteConnectionStringBuilder
                { DataSource = prefix + escaped + "?immutable=1", Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
            c.Open();
            return LibraryMarker.ReadId(c);
        }
        catch (SqliteException e)
        {
            Trace.TraceWarning($"'{path}' cannot be read, so whose backup it is cannot be told: {e.Message}");
            return null;
        }
    }

    private void Delete(string old)
    {
        try
        {
            files.Delete(old);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning($"The old backup '{old}' could not be deleted: {e.Message}");
        }
    }

    private static IEnumerable<string> BackupFolders(LibraryLayout layout)
    {
        var usual = LibraryPaths.DefaultLayout(layout.LibraryRoot).BackupFolder;
        return LibraryPaths.SamePath(layout.BackupFolder, usual) ? [layout.BackupFolder] : [layout.BackupFolder, usual];
    }

    /// <summary>What <see cref="Rotate"/> deletes of <paramref name="backups"/> (paths with backup names), newest first.</summary>
    internal static IReadOnlyList<string> ToDelete(IEnumerable<string> backups, int keep, int weeks)
    {
        var newestFirst = backups.OrderByDescending(SortKey).ToList();
        var kept = newestFirst.Take(Math.Max(0, keep)).ToHashSet(StringComparer.Ordinal);
        var weekly = newestFirst
            .GroupBy(Week)                       // newest first, so each group's first is that week's newest
            .Select(week => week.First())
            .Where(newest => !kept.Contains(newest))
            .Take(Math.Max(0, weeks))
            .ToList();
        kept.UnionWith(weekly);
        return [.. newestFirst.Where(path => !kept.Contains(path))];
    }

    /// <summary>
    /// The newest backup in <paramref name="folder"/>: the latest stamp in its name; of the same second a daily one before
    /// one made before another version, which was taken first; then the highest <c>-N</c> suffix. Null when the folder holds
    /// none or does not exist. Used to restore one (M1b).
    /// </summary>
    /// <exception cref="IOException">Or <see cref="UnauthorizedAccessException"/>: the folder exists but cannot be listed.</exception>
    public static string? NewestIn(IFileStore files, string folder)
    {
        return NewestFirst(files, folder).FirstOrDefault();
    }

    /// <summary>
    /// The backups in <paramref name="folder"/>, those made before another version included, newest first; with
    /// <paramref name="olderThan"/> (a backup's file name) only those older than that one.
    /// </summary>
    public static IEnumerable<string> NewestFirst(IFileStore files, string folder, string? olderThan = null)
    {
        ArgumentNullException.ThrowIfNull(folder);
        return NewestFirst(files, [folder], olderThan);
    }

    /// <summary>The same over several folders together.</summary>
    internal static IEnumerable<string> NewestFirst(IFileStore files, IReadOnlyList<string> folders, string? olderThan = null)
    {
        ArgumentNullException.ThrowIfNull(files);
        var all = folders.SelectMany(files.Enumerate)
            .Select(f => f.Path)
            .Where(p => Order(Path.GetFileName(p)) is not null)
            .OrderByDescending(SortKey);
        if (olderThan is null || Order(olderThan) is not { } limit) return all;
        return all.Where(p => Comparer<(string, bool, int)>.Default.Compare(SortKey(p), limit) < 0);
    }

    /// <summary>
    /// What can be restored: the backups in the backup folder, and in the default one when another is set, because a backup
    /// falls back to it; and the databases an earlier restore put aside in the library folder (<c>library-replaced-…</c>,
    /// <c>library-damaged-…</c>), newest first. From a backup folder that is not the default one, files that carry another
    /// library's id are left out; those without one or unreadable stay, for the user to judge. Equal names of equal size in the
    /// two backup folders are listed once. A folder that cannot be read is left out while another has something to show.
    /// </summary>
    /// <exception cref="IOException">Or <see cref="UnauthorizedAccessException"/>: a folder cannot be listed, and the others
    /// hold nothing.</exception>
    public static IReadOnlyList<BackupFile> List(IFileStore files, LibraryLayout layout)
    {
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(layout);
        var found = new List<(BackupFile File, int Suffix)>();
        Exception? failed = null;

        void Add(Func<IEnumerable<(BackupFile, int)>> read)
        {
            try
            {
                found.AddRange(read().ToList());
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Trace.TraceWarning($"A folder with backups cannot be listed: {e.Message}");
                failed = e;
            }
        }

        // The default folder first: of two equal ones, it is surely this library's.
        var id = IsShared(layout) ? IdOfLibrary(layout.LibraryDb) : null;
        bool Theirs(string path) => id is not null && OwnerOf(path) is { } owner && owner != id;
        foreach (var folder in BackupFolders(layout).Reverse())
        {
            var shared = IsShared(layout) && LibraryPaths.SamePath(folder, layout.BackupFolder);
            Add(() => Named(files, folder, BackupName(), BackupKind.Backup)
                .Concat(Named(files, folder, BeforeUpdateName(), BackupKind.BeforeUpdate))
                .Where(f => !shared || !Theirs(f.File.Path)));
        }

        Add(() => Named(files, layout.LibraryRoot, ReplacedName(), BackupKind.Replaced));
        if (found.Count == 0 && failed is not null) ExceptionDispatchInfo.Throw(failed);

        return
        [
            .. found
                .DistinctBy(f => (Path.GetFileName(f.File.Path).ToUpperInvariant(), f.File.Bytes))
                .OrderByDescending(f => f.File.TimeMs)
                .ThenByDescending(f => f.File.Kind != BackupKind.BeforeUpdate)
                .ThenByDescending(f => f.Suffix)
                .Select(f => f.File),
        ];
    }

    private static IEnumerable<(BackupFile File, int Suffix)> Named(IFileStore files, string folder, Regex pattern, BackupKind kind)
    {
        foreach (var file in files.Enumerate(folder))
        {
            var m = pattern.Match(Path.GetFileName(file.Path));
            if (!m.Success) continue;
            var time = ParseStamp(m.Groups["stamp"].ValueSpan);
            var version = m.Groups["version"] is { Success: true } named ? named.Value : null;
            if (time == long.MinValue || (version is not null && ReleaseVersion.Parse(version) is null)) continue;
            yield return (new BackupFile(file.Path, time, file.Size, kind, version), Suffix(m));
        }
    }

    private IEnumerable<string> Backups() =>
        files.Enumerate(layout.BackupFolder).Select(f => f.Path).Where(p => IsBackupName(Path.GetFileName(p))).ToList();

    // Where a backup's name, of either kind, stands in time; null for any other name, which is not ours to touch.
    private static (string Stamp, bool Daily, int Suffix)? Order(string name)
    {
        var daily = BackupName().Match(name);
        var m = daily.Success ? daily : BeforeUpdateName().Match(name);
        if (!m.Success || ParseStamp(m.Groups["stamp"].ValueSpan) == long.MinValue) return null;
        if (!daily.Success && ReleaseVersion.Parse(m.Groups["version"].Value) is null) return null;
        return (m.Groups["stamp"].Value, daily.Success, Suffix(m));
    }

    // Of a path with a backup's name.
    private static (string Stamp, bool Daily, int Suffix) SortKey(string path) => Order(Path.GetFileName(path))!.Value;

    private static int Suffix(Match m) =>
        m.Groups["suffix"] is { Success: true } suffix ? int.Parse(suffix.Value, CultureInfo.InvariantCulture) : 0;

    // A daily backup's name, the only kind that Rotate and IsDailyDue see.
    private static bool IsBackupName(string name) => Order(name) is { Daily: true };

    // Of a path with a backup's name.
    private static long Stamp(string path) => ParseStamp(SortKey(path).Stamp);

    private static (int Year, int Week) Week(string path)
    {
        var day = DateTimeOffset.FromUnixTimeMilliseconds(Stamp(path)).UtcDateTime;
        return (ISOWeek.GetYear(day), ISOWeek.GetWeekOfYear(day));
    }

    // The stamp of a name a pattern matched; MinValue when it is no date.
    private static long ParseStamp(ReadOnlySpan<char> stamp) =>
        DateTime.TryParseExact(stamp, "yyyyMMdd-HHmmss", CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var dt)
            ? new DateTimeOffset(dt).ToUnixTimeMilliseconds() : long.MinValue;
}
