using System.Security.Cryptography;
using Curio.Data.Library;
using Curio.Data.Maintenance;
using Curio.Data.Repositories;
using Curio.Data.Sql;

namespace Curio.Data.Tests;

public class RelocateFilesRootTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Records every report synchronously.</summary>
    private sealed class Recorder : IProgress<double>
    {
        public List<double> Values { get; } = [];
        public Action<double>? Then { get; init; }
        public void Report(double value)
        {
            Values.Add(value);
            Then?.Invoke(value);
        }
    }

    /// <summary>
    /// <paramref name="count"/> stored files (the last one trashed), the files folder then moved away by hand and the
    /// library opened again, degraded. Returns the fixture, the old root and the new one.
    /// </summary>
    private static async Task<(PipelineFixture F, string Old, string New)> MovedByHandAsync(int count = 4)
    {
        var f = await PipelineFixture.CreateAsync();
        long last = 0;
        for (var i = 0; i < count; i++)
        {
            await File.WriteAllTextAsync(f.Src($"{i}.txt"), "file number " + i, Ct);
            last = (await f.Import(f.Src($"{i}.txt"))).FileId!.Value;
        }

        await new TrashService(f.Session, f.NearMatch).TrashAsync(last);
        var old = f.Session.Layout.FilesRoot;
        var moved = Path.Combine(Path.GetDirectoryName(f.Session.Layout.LibraryRoot)!, "elsewhere");
        Directory.Move(old, moved);
        await f.PointFilesRootAsync(old);
        Assert.False(f.Session.FilesRootAvailable);
        return (f, old, moved);
    }

    private static Task<RelocateReport> RunAsync(PipelineFixture f, string root, bool verifyAll = false, IProgress<double>? progress = null) =>
        new RelocateFilesRoot(f.Session).RunAsync(root, verifyAll, progress ?? new Recorder(), Ct);

    private static string[] Stored(string root) =>
        [.. Directory.GetFiles(root, "*.txt", SearchOption.AllDirectories).Where(p => !p.Contains(".trash")).Order(StringComparer.Ordinal)];

    private static SortedDictionary<string, string> Snapshot(string root)
    {
        var map = new SortedDictionary<string, string>(StringComparer.Ordinal);
        if (!Directory.Exists(root)) return map;
        foreach (var path in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
        {
            if (Path.GetFileName(path) != ".curio-library")   // the folder's mark, not a file of the library
                map[Path.GetRelativePath(root, path)] = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path)));
        }

        return map;
    }

    private static string FilesRootRow(PipelineFixture f)
    {
        using var c = f.Session.Db.OpenReader();
        return SettingsRepository.CommittedFilesRoot(c, null, f.Session.Layout.LibraryRoot);
    }

    [Fact]
    public async Task Switches_when_files_match()
    {
        var (f, _, moved) = await MovedByHandAsync();
        await using var _f = f;
        var progress = new Recorder();

        var report = await RunAsync(f, moved + Path.DirectorySeparatorChar, progress: progress);

        Assert.Equal(new RelocateReport(RelocateResult.Switched, 4, 0, 0), report);
        Assert.Equal(moved, f.Session.Layout.FilesRoot);
        Assert.Equal(moved, f.Session.Settings.FilesRoot);
        Assert.Equal(moved, FilesRootRow(f));
        Assert.Equal(1, progress.Values[^1]);
        Assert.True(await f.Session.AttachFilesRootAsync(() => Task.CompletedTask));
        f.AssertConsistent();
    }

    [Fact]
    public async Task A_set_aside_file_stays_readable_where_its_finding_says()
    {
        var (f, old, moved) = await MovedByHandAsync();
        await using var _f = f;
        var aside = Path.Combine(moved, ".restored", "1-aside.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(aside)!);
        await File.WriteAllTextAsync(aside, "set aside", Ct);
        await f.Session.Db.Writer.RunAsync((c, tx) =>
        {
            FindingsRepository.SetPath(c, tx, LibraryCheck.CheckFailed, Path.Combine(old, ".restored", "1-aside.txt"),
                LibraryCheck.SetAsideAfterRestore, 1);
            return 0;
        }, Ct);

        Assert.Equal(RelocateResult.Switched, (await RunAsync(f, moved)).Result);

        using var c = f.Session.Db.OpenReader();
        var finding = Assert.Single(FindingsRepository.List(c), x => x.Detail == LibraryCheck.SetAsideAfterRestore);
        Assert.Equal(aside, finding.Path);
        Assert.Equal("set aside", await File.ReadAllTextAsync(finding.Path!, Ct));
    }

    [Fact]
    public async Task Refuses_missing_files()
    {
        var (f, old, moved) = await MovedByHandAsync();
        await using var _f = f;
        var files = Stored(moved);
        File.Delete(files[0]);
        await File.AppendAllTextAsync(files[1], "longer", Ct);

        var report = await RunAsync(f, moved);

        Assert.Equal(new RelocateReport(RelocateResult.MissingFiles, 4, 1, 1), report);
        Assert.Equal(old, f.Session.Layout.FilesRoot);
        Assert.Equal(old, FilesRootRow(f));
    }

    [Fact]
    public async Task Refuses_other_library()
    {
        var (f, old, moved) = await MovedByHandAsync();
        await using var _f = f;
        foreach (var path in Stored(moved))
        {
            var bytes = await File.ReadAllBytesAsync(path, Ct);
            bytes[0] ^= 1;
            await File.WriteAllBytesAsync(path, bytes, Ct);
        }

        var report = await RunAsync(f, moved);

        Assert.Equal(RelocateResult.NotThisLibrary, report.Result);
        Assert.Equal(3, report.Mismatched);
        Assert.Equal(old, FilesRootRow(f));
    }

    [Theory]
    [InlineData(false, RelocateResult.Switched)]
    [InlineData(true, RelocateResult.NotThisLibrary)]
    public async Task Verify_all_hashes_every_file(bool verifyAll, RelocateResult expected)
    {
        var (f, _, moved) = await MovedByHandAsync(count: 70);
        await using var _f = f;
        // With 70 files the sample is every row but six (64 spread by id); the second row by id is one of those left out.
        string second;
        using (var c = f.Session.Db.OpenReader())
        using (var cmd = c.Cmd("SELECT sha256 FROM files ORDER BY id LIMIT 1 OFFSET " + RelocateFilesRoot.FirstUnsampled(70)))
        {
            second = Convert.ToHexStringLower((byte[])cmd.ExecuteScalar()!);
        }

        var path = Directory.GetFiles(moved, second + ".txt", SearchOption.AllDirectories).Single();
        var bytes = await File.ReadAllBytesAsync(path, Ct);
        bytes[0] ^= 1;
        await File.WriteAllBytesAsync(path, bytes, Ct);

        var report = await RunAsync(f, moved, verifyAll);

        Assert.Equal(expected, report.Result);
        Assert.Equal(verifyAll ? 1 : 0, report.Mismatched);
    }

    [Fact]
    public async Task Refuses_while_move_pending()
    {
        var (f, old, moved) = await MovedByHandAsync();
        await using var _f = f;
        await f.Session.Db.Writer.RunAsync((c, tx) => { SettingsRepository.Put(c, tx, SettingsRepository.MovePendingKey, moved); return 0; }, Ct);

        Assert.Equal(RelocateResult.MovePending, (await RunAsync(f, moved)).Result);
        Assert.Equal(old, FilesRootRow(f));
    }

    [Fact]
    public async Task Refuses_an_unreachable_or_reserved_folder()
    {
        var (f, old, moved) = await MovedByHandAsync();
        await using var _f = f;
        var library = f.Session.Layout.LibraryRoot;
        Directory.CreateDirectory(Path.Combine(library, ".trash"));   // passes for reachable, but is the library folder

        Assert.Equal(RelocateResult.Unreachable, (await RunAsync(f, moved + "-nowhere")).Result);
        Assert.Equal(RelocateResult.Unreachable, (await RunAsync(f, "relative")).Result);
        Assert.Equal(RelocateResult.NotThisLibrary, (await RunAsync(f, library)).Result);
        Assert.Equal(old, FilesRootRow(f));
    }

    [Fact]
    public async Task Never_deletes_anything()
    {
        var (f, old, moved) = await MovedByHandAsync();
        await using var _f = f;
        // A copy, not a rename: both folders hold files.
        foreach (var (name, _) in Snapshot(moved))
        {
            var copy = Path.Combine(old, name);
            Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
            File.Copy(Path.Combine(moved, name), copy);
        }

        await File.WriteAllTextAsync(Path.Combine(moved, "notes.txt"), "the user's own", Ct);
        var before = (Snapshot(old), Snapshot(moved));

        Assert.Equal(RelocateResult.Switched, (await RunAsync(f, moved, verifyAll: true)).Result);

        Assert.Equal(before.Item1, Snapshot(old));
        Assert.Equal(before.Item2, Snapshot(moved));
    }

    [Fact]
    public async Task Cancelled_check_changes_nothing()
    {
        var (f, old, moved) = await MovedByHandAsync();
        await using var _f = f;
        using var cancel = new CancellationTokenSource();
        var progress = new Recorder { Then = _ => cancel.Cancel() };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new RelocateFilesRoot(f.Session).RunAsync(moved, false, progress, cancel.Token));

        Assert.Equal(old, FilesRootRow(f));
        Assert.Equal(old, f.Session.Layout.FilesRoot);
    }

    [Fact]
    public async Task Files_already_recorded_missing_do_not_block()
    {
        var (f, _, moved) = await MovedByHandAsync();
        await using var _f = f;
        var path = Stored(moved)[0];
        var sha = Convert.FromHexString(Path.GetFileNameWithoutExtension(path));
        File.Delete(path);
        await f.Session.Db.Writer.RunAsync((c, tx) =>
        {
            using var cmd = c.Cmd("SELECT id FROM files WHERE sha256=$s", tx).P("$s", sha);
            FindingsRepository.Add(c, tx, LibraryCheck.Missing, (long)cmd.ExecuteScalar()!, "x", null, 1);
            return 0;
        }, Ct);

        Assert.Equal(new RelocateReport(RelocateResult.Switched, 3, 0, 0), await RunAsync(f, moved));
    }

    // With every file recorded missing nothing is left to compare: a folder of strangers must still be refused.
    [Fact]
    public async Task A_stranger_is_refused_even_when_every_file_is_recorded_missing()
    {
        var (f, old, moved) = await MovedByHandAsync();
        await using var _f = f;
        await f.Session.Db.Writer.RunAsync((c, tx) =>
        {
            using var cmd = c.Cmd("SELECT id FROM files", tx);
            var ids = new List<long>();
            using (var r = cmd.ExecuteReader())
            {
                while (r.Read()) ids.Add(r.GetInt64(0));
            }

            foreach (var id in ids) FindingsRepository.Add(c, tx, LibraryCheck.Missing, id, "x", null, 1);
            return 0;
        }, Ct);
        var stranger = moved + "-stranger";
        Directory.CreateDirectory(Path.Combine(stranger, ".trash"));

        Assert.Equal(RelocateResult.NotThisLibrary, (await RunAsync(f, stranger)).Result);
        Assert.Equal(old, FilesRootRow(f));
    }

    // The default backup folder is Curio's own, also while a custom one is set.
    [Fact]
    public async Task Refuses_the_default_backup_folder()
    {
        var (f, old, _) = await MovedByHandAsync();
        await using var _f = f;
        var library = f.Session.Layout.LibraryRoot;
        await f.Session.SaveSettingsAsync(f.Session.Settings with { BackupFolder = Path.Combine(library, "..", "my-backups") });
        var backups = Path.Combine(library, "backups");
        Directory.CreateDirectory(Path.Combine(backups, ".trash"));

        var report = await RunAsync(f, backups);

        Assert.Equal(new RelocateReport(RelocateResult.NotThisLibrary, 0, 0, 0), report);
        Assert.Equal(old, FilesRootRow(f));
    }

    [Fact]
    public async Task Rewrites_findings_paths()
    {
        var (f, old, moved) = await MovedByHandAsync();
        await using var _f = f;
        await f.Session.Db.Writer.RunAsync((c, tx) =>
        {
            FindingsRepository.Add(c, tx, LibraryCheck.UnknownInTrash, null, Path.Combine(old, ".trash", "x"), null, 1);
            FindingsRepository.Add(c, tx, LibraryCheck.CheckFailed, null, old + Path.DirectorySeparatorChar, LibraryCheck.FilesRootUnreachable, 1);
            return 0;
        }, Ct);

        Assert.Equal(RelocateResult.Switched, (await RunAsync(f, moved)).Result);

        using var reader = f.Session.Db.OpenReader();
        var finding = Assert.Single(FindingsRepository.List(reader));
        Assert.Equal(Path.Combine(moved, ".trash", "x"), finding.Path);
    }

    /// <summary>A library with one held item whose files folder was moved by hand; returns the held copy in the new folder.</summary>
    private static async Task<(PipelineFixture F, string New, string Held)> HeldAndMovedAsync()
    {
        var (f, _, moved) = await MovedByHandAsync();
        Directory.Move(moved, f.Session.Layout.FilesRoot);
        Assert.True(await f.Session.AttachFilesRootAsync(() => Task.CompletedTask));
        await File.WriteAllTextAsync(f.Src("again.txt"), "file number 3", Ct);   // the trashed file's bytes: held
        await f.Import(f.Src("again.txt"));
        var old = f.Session.Layout.FilesRoot;
        Directory.Move(old, moved);
        await f.PointFilesRootAsync(old);
        return (f, moved, Assert.Single(Directory.GetFiles(Path.Combine(moved, ".staging"))));
    }

    [Fact]
    public async Task A_missing_held_copy_refuses_the_folder_until_it_is_reported()
    {
        var (f, moved, held) = await HeldAndMovedAsync();
        await using var _f = f;
        File.Delete(held);

        Assert.Equal(new RelocateReport(RelocateResult.MissingFiles, 5, 1, 0), await RunAsync(f, moved));

        await f.Session.Db.Writer.RunAsync((c, tx) =>
        {
            using var cmd = c.Cmd("INSERT INTO findings(kind, path, detail, found_at) SELECT $k, 'x', $d || id, 0 FROM import_review", tx)
                .P("$k", LibraryCheck.Missing).P("$d", LibraryCheck.HeldCopyOf);
            return cmd.ExecuteNonQuery();
        }, Ct);

        Assert.Equal(new RelocateReport(RelocateResult.Switched, 4, 0, 0), await RunAsync(f, moved));
    }

    [Fact]
    public async Task A_relocation_forgets_a_pending_cleanup()
    {
        var (f, old, moved) = await MovedByHandAsync();
        await using var _f = f;
        await f.Session.Db.Writer.RunAsync((c, tx) =>
        {
            SettingsRepository.Put(c, tx, SettingsRepository.MoveCleanupKey, old + "-older");
            FindingsRepository.SetLibrary(c, tx, MoveFilesRoot.LeftoversFinding, old + "-older", 1);
            return 0;
        }, Ct);

        Assert.Equal(RelocateResult.Switched, (await RunAsync(f, moved)).Result);

        Assert.Equal(0, f.Count($"SELECT count(*) FROM settings WHERE key='{SettingsRepository.MoveCleanupKey}'"));
        Assert.Equal(0, f.Count("SELECT count(*) FROM findings"));
    }
}
