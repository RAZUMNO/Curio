using System.Globalization;
using System.Text.RegularExpressions;
using TagSystem.Core.Files;
using TagSystem.Core.Library;
using TagSystem.Core.Time;
using TagSystem.Data.Sql;

namespace TagSystem.Data.Library;

/// <summary>Rolling VACUUM INTO backups, written to a temp file first, then moved into place (spec §3, ST-M1-8).</summary>
public sealed partial class BackupService(LibraryLayout layout, SqliteDatabase db, IClock clock, IFileStore files)
{
    private const int NotSameDevice = unchecked((int)0x80070011);

    [GeneratedRegex(@"^library-\d{8}-\d{6}\.db$", RegexOptions.CultureInvariant)]
    private static partial Regex BackupName();

    public Task<string> CreateAsync(string reason) => Task.Run(() => Create(reason));

    /// <summary>Synchronous form, for the migrator's before-first-migration hook at start-up.</summary>
    public string Create(string reason)
    {
        files.EnsureDirectory(layout.BackupTempDir);
        files.EnsureDirectory(layout.BackupFolder);
        var stamp = DateTimeOffset.FromUnixTimeMilliseconds(clock.NowMs).UtcDateTime.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        var temp = Path.Combine(layout.BackupTempDir, $"library-{stamp}.db.tmp");
        var final = Path.Combine(layout.BackupFolder, $"library-{stamp}.db");
        string? partial = null;
        try
        {
            if (files.Exists(temp)) files.Delete(temp);
            using (var c = db.OpenReader())
            {
                c.Cmd("VACUUM INTO $p").P("$p", temp).ExecuteNonQuery();
            }

            if (files.Exists(final)) files.Delete(final);
            try
            {
                files.MoveAtomic(temp, final);
            }
            catch (IOException e) when (e.HResult == NotSameDevice)
            {
                // Backup folder on another volume: copy to a partial file beside the target, then rename.
                partial = final + ".partial";
                if (files.Exists(partial)) files.Delete(partial);
                using (var src = files.OpenRead(temp))
                using (var dst = files.CreateNew(partial))
                {
                    src.CopyTo(dst);
                    files.Flush(dst);
                }

                files.MoveAtomic(partial, final);
                partial = null;
            }
        }
        finally
        {
            if (partial is not null && files.Exists(partial)) files.Delete(partial);
            if (files.Exists(temp)) files.Delete(temp);
        }

        return final;
    }

    /// <summary>True when no backup is newer than 24 hours.</summary>
    public bool IsDailyDue()
    {
        var newest = Backups().Select(f => ParseStamp(Path.GetFileName(f))).DefaultIfEmpty(long.MinValue).Max();
        return newest == long.MinValue || clock.NowMs - newest > 24L * 3600 * 1000;
    }

    /// <summary>Deletes all but the newest <paramref name="keep"/> backups; other files in the folder are left alone.</summary>
    public void Rotate(int keep = 7)
    {
        foreach (var old in Backups().OrderByDescending(p => Path.GetFileName(p), StringComparer.Ordinal).Skip(Math.Max(0, keep)))
            files.Delete(old);
    }

    private IEnumerable<string> Backups() =>
        files.Enumerate(layout.BackupFolder).Select(f => f.Path).Where(p => BackupName().IsMatch(Path.GetFileName(p))).ToList();

    private static long ParseStamp(string name) =>
        DateTime.TryParseExact(name.AsSpan(8, 15), "yyyyMMdd-HHmmss", CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var dt)
            ? new DateTimeOffset(dt).ToUnixTimeMilliseconds() : long.MinValue;
}
