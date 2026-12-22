using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Curio.Core.Files;
using Curio.Core.Hashing;
using Curio.Core.Import;
using Curio.Core.Jobs;
using Curio.Core.Library;
using Curio.Data.Export;
using Curio.Data.Folders;
using Curio.Data.Library;
using Curio.Data.Maintenance;
using Curio.Data.Repositories;
using Curio.Data.Sql;
using Curio.Data.Tags;
using Curio.Data.Thumbs;
using Curio.Media.Files;

namespace Curio.Data.Tests;

public class ExportJobTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class Motw : IMarkOfTheWeb
    {
        public List<(string Name, int Zone)> Written { get; } = [];
        public int? ReadZone(string path) => null;
        public void WriteZone(string path, int zone) => Written.Add((Path.GetFileName(path), zone));
    }

    private sealed class Act(string point, Action action) : ICrashPoints
    {
        private bool _done;

        public void Hit(string hit)
        {
            if (hit != point || _done) return;
            _done = true;
            action();
        }
    }

    private sealed class CrashOnce(string point) : ICrashPoints
    {
        private bool _done;

        public void Hit(string hit)
        {
            if (hit != point || _done) return;
            _done = true;
            throw new SimulatedCrashException(hit);
        }
    }

    // A file store with hooks before a rename, and on each read of a stored file.
    private sealed class Store : FileStore
    {
        public Action<string>? BeforeMove { get; set; }
        public Exception? MoveFails { get; set; }

        protected override void MoveCore(string from, string to)
        {
            BeforeMove?.Invoke(to);
            if (MoveFails is { } e) throw e;
            base.MoveCore(from, to);
        }
    }

    private sealed class Lib : IAsyncDisposable
    {
        private readonly TempDir _tmp = new();
        public FakeClock Clock { get; } = new(1_000);
        public FakeFreeSpace Space { get; } = new();
        public Motw Motw { get; } = new();
        public Store Files { get; } = new();
        public LibrarySession Session { get; private set; } = null!;
        public FolderService Folders { get; private set; } = null!;
        public TagService Tags { get; private set; } = null!;
        public ExportJob Job { get; private set; } = null!;
        public JobStore Jobs { get; private set; } = null!;
        public SqliteDatabase Db => Session.Db;
        public string Root => _tmp.Path;
        public string Target => Path.Combine(_tmp.Path, "out");
        public string LibraryRoot => Session.Layout.LibraryRoot;

        public static async Task<Lib> NewAsync(Action<SqliteDatabase>? seed = null)
        {
            var lib = new Lib();
            lib.Session = await LibrarySession.CreateAsync(Path.Combine(lib.Root, "lib"), lib.Clock, lib.Files);
            seed?.Invoke(lib.Db);
            var index = new TagIndex(lib.Db);
            lib.Folders = await FolderService.OpenAsync(lib.Db, index, lib.Clock);
            lib.Tags = await TagService.OpenAsync(lib.Db, index, lib.Clock);
            lib.Jobs = new JobStore(lib.Db, lib.Clock);
            var planner = new ExportPlanner(lib.Db, lib.Tags, lib.Folders, TimeZoneInfo.Utc);
            lib.Job = new ExportJob(lib.Session, planner, lib.Tags, lib.Motw, lib.Space);
            Directory.CreateDirectory(lib.Target);
            return lib;
        }

        public long Add(string name, string content, string ext = "png", int? motw = null, bool stored = true, int? size = null)
        {
            var bytes = Encoding.UTF8.GetBytes(content);
            var sha = SHA256.HashData(bytes);
            var id = SearchSeed.Insert(Db, f =>
            {
                f.Sha256 = sha;
                f.Ext = ext;
                f.Size = size ?? bytes.Length;
                f.Names.Add(name + "." + ext);
            });
            if (motw is { } zone) Execute($"UPDATE files SET motw_zone = {zone} WHERE id = {id}");
            if (stored)
            {
                var path = Stored(content, ext);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllBytes(path, bytes);
            }

            return id;
        }

        public string Stored(string content, string ext = "png") =>
            Session.Layout.StoredPath(Hash256.FromBytes(SHA256.HashData(Encoding.UTF8.GetBytes(content))), ext);

        public void Execute(string sql) => Db.Writer.RunAsync((c, tx) =>
        {
            using var cmd = c.Cmd(sql, tx);
            return cmd.ExecuteNonQuery();
        }).GetAwaiter().GetResult();

        public ExportRequest Request(IReadOnlyList<long> files, string pattern = "{name}", bool text = false, string? target = null) =>
            new(target ?? Target, files, null, false, pattern, text);

        public Task<long> EnqueueAsync(ExportRequest request) =>
            Jobs.AddAsync(ExportJob.JobType, ExportJob.Payload(request), 0, 1);

        public Task RunAsync(long job) => RunCancellableAsync(job, Ct);

        public async Task RunCancellableAsync(long job, CancellationToken ct)
        {
            var record = (await Jobs.ListBatchAsync(1)).Single(j => j.Id == job);
            await Job.AsJobHandler()(record, new Progress<double>(), ct);
        }

        public async Task<long> ExportAsync(IReadOnlyList<long> files, string pattern = "{name}", bool text = false, string? target = null)
        {
            var job = await EnqueueAsync(Request(files, pattern, text, target));
            await RunAsync(job);
            return job;
        }

        /// <summary>"rel_path done text_file detail" per row, "-" for none.</summary>
        public List<string> Rows(long job)
        {
            using var c = Db.OpenReader();
            using var cmd = c.Cmd($"SELECT rel_path, done, text_file, detail FROM export_items WHERE job_id = {job} ORDER BY seq");
            using var r = cmd.ExecuteReader();
            var rows = new List<string>();
            while (r.Read()) rows.Add(string.Join('|', Enumerable.Range(0, 4).Select(i => r.IsDBNull(i) ? "-" : r.GetString(i))));
            return rows;
        }

        /// <summary>Every file and folder below <paramref name="folder"/> (the target), with "/", sorted; links are not entered.</summary>
        public List<string> Tree(string? folder = null)
        {
            var root = folder ?? Target;
            var found = new List<string>();
            var open = new Stack<DirectoryInfo>([new DirectoryInfo(root)]);
            while (open.TryPop(out var dir))
            {
                foreach (var entry in dir.EnumerateFileSystemInfos("*", new EnumerationOptions { AttributesToSkip = 0 }))
                {
                    var rel = Path.GetRelativePath(root, entry.FullName).Replace('\\', '/');
                    if (entry is DirectoryInfo sub && entry.LinkTarget is null)
                    {
                        open.Push(sub);
                        found.Add(rel + "/");
                    }
                    else
                    {
                        found.Add(rel);
                    }
                }
            }

            found.Sort(StringComparer.Ordinal);
            return found;
        }

        public string Read(string rel) => File.ReadAllText(Path.Combine(Target, rel));

        public async ValueTask DisposeAsync()
        {
            await Tags.DisposeAsync();
            await Folders.DisposeAsync();
            await Session.DisposeAsync();
            _tmp.Dispose();
        }
    }

    [Theory]
    [InlineData("exported", "a.png|exported|-|-")]
    [InlineData("already_there", "a.png|already_there|-|-")]
    [InlineData("renamed", "a.png|renamed|-|a (2).png")]
    [InlineData("missing", "a.png|missing|-|-")]
    [InlineData("damaged", "a.png|damaged|-|-")]
    [InlineData("damaged_longer", "a.png|damaged|-|-")]
    [InlineData("in_trash", "a.png|in_trash|-|-")]
    [InlineData("gone", "a.png|gone|-|-")]
    [InlineData("folder_is_a_file", "a.png|failed|-|not_a_folder")]
    [InlineData("name_is_a_folder", "a.png|renamed|-|a (2).png")]
    public async Task Every_outcome(string outcome, string row)
    {
        await using var lib = await Lib.NewAsync();
        var a = lib.Add("a", "content a", stored: outcome != "missing");
        var b = lib.Add("b", "content b");
        var pattern = outcome == "folder_is_a_file" ? "[{rating}/]{name}" : "{name}";
        if (outcome == "folder_is_a_file")
        {
            lib.Execute($"UPDATE files SET rating = 0 WHERE id = {a}");
            pattern = "[{rating}/]{name}";
        }

        var job = await lib.EnqueueAsync(lib.Request([a, b], pattern));
        switch (outcome)
        {
            case "already_there": File.WriteAllText(Path.Combine(lib.Target, "a.png"), "content a"); break;
            case "renamed": File.WriteAllText(Path.Combine(lib.Target, "a.png"), "something else"); break;
            case "damaged": File.WriteAllText(lib.Stored("content a"), "content x"); break;
            case "damaged_longer": File.WriteAllText(lib.Stored("content a"), "content a and more"); break;
            case "folder_is_a_file": File.WriteAllText(Path.Combine(lib.Target, "general"), "a file of the user"); break;
            case "name_is_a_folder": Directory.CreateDirectory(Path.Combine(lib.Target, "a.png")); break;
        }

        var planner = new ExportPlanner(lib.Db, lib.Tags, lib.Folders, TimeZoneInfo.Utc);
        await planner.PlanAsync(job, lib.Request([a, b], pattern), Ct);
        if (outcome == "in_trash") lib.Execute($"UPDATE files SET status = 'trashed' WHERE id = {a}");
        if (outcome == "gone") lib.Execute($"DELETE FROM files WHERE id = {a}");

        await lib.RunAsync(job);

        var rows = lib.Rows(job);
        Assert.Equal(outcome == "folder_is_a_file" ? "general/a.png|failed|-|not_a_folder" : row, rows[0]);
        Assert.Equal("b.png|exported|-|-", rows[1]);
        Assert.Equal("content b", lib.Read("b.png"));
        Assert.DoesNotContain(lib.Tree(), n => n.Contains(".part", StringComparison.Ordinal));
        switch (outcome)
        {
            case "exported" or "already_there": Assert.Equal("content a", lib.Read("a.png")); break;
            case "renamed": Assert.Equal(["something else", "content a"], [lib.Read("a.png"), lib.Read("a (2).png")]); break;
            case "name_is_a_folder": Assert.Equal("content a", lib.Read("a (2).png")); break;
            case "folder_is_a_file":
                Assert.Equal("a file of the user", lib.Read("general"));
                Assert.Equal(["b.png", "general"], lib.Tree());
                break;
            default: Assert.Equal(["b.png"], lib.Tree()); break;
        }
    }

    [Fact]
    public async Task A_folder_with_the_name_of_an_earlier_exported_file_fails_that_file_only()
    {
        await using var lib = await Lib.NewAsync();
        var a = lib.Add("x", "one", ext: "png");
        var b = lib.Add("y", "two");
        var job = await lib.EnqueueAsync(lib.Request([a, b]));
        await new ExportPlanner(lib.Db, lib.Tags, lib.Folders, TimeZoneInfo.Utc).PlanAsync(job, lib.Request([a, b]), Ct);
        lib.Execute("UPDATE export_items SET rel_path = 'x.png/y.png' WHERE seq = 1");

        await lib.RunAsync(job);

        Assert.Equal(["x.png|exported|-|-", "x.png/y.png|failed|-|not_a_folder"], lib.Rows(job));
        Assert.Equal(["x.png"], lib.Tree());
    }

    [Theory]
    [InlineData("../a.png")]
    [InlineData("sub/../../a.png")]
    [InlineData("/etc/a.png")]
    [InlineData("sub//a.png")]
    [InlineData("./a.png")]
    public async Task A_tampered_name_is_not_followed(string rel)
    {
        await using var lib = await Lib.NewAsync();
        var a = lib.Add("a", "one");
        var job = await lib.EnqueueAsync(lib.Request([a]));
        await new ExportPlanner(lib.Db, lib.Tags, lib.Folders, TimeZoneInfo.Utc).PlanAsync(job, lib.Request([a]), Ct);
        lib.Execute($"UPDATE export_items SET rel_path = '{rel}'");

        await lib.RunAsync(job);

        Assert.Equal([$"{rel}|failed|-|bad_name"], lib.Rows(job));
        Assert.False(File.Exists(Path.Combine(lib.Root, "a.png")));
        Assert.DoesNotContain(lib.Tree(), n => !n.EndsWith('/'));
    }

    [Fact]
    public async Task Never_overwrites()
    {
        await using var lib = await Lib.NewAsync();
        var a = lib.Add("a", "ours");
        File.WriteAllText(Path.Combine(lib.Target, "a.png"), "theirs 1");
        var appeared = false;
        lib.Files.BeforeMove = to =>
        {
            if (appeared || Path.GetFileName(to) != "a (2).png") return;
            appeared = true;
            File.WriteAllText(to, "theirs 2");   // between the check and the rename
        };

        var job = await lib.ExportAsync([a]);

        Assert.True(appeared);
        Assert.Equal(["a.png|renamed|-|a (3).png"], lib.Rows(job));
        Assert.Equal(["theirs 1", "theirs 2", "ours"], [lib.Read("a.png"), lib.Read("a (2).png"), lib.Read("a (3).png")]);
        Assert.Equal(["a (2).png", "a (3).png", "a.png"], lib.Tree());
    }

    [Fact]
    public async Task A_name_that_is_always_taken_ends_after_1000_tries()
    {
        await using var lib = await Lib.NewAsync();
        var a = lib.Add("a", "ours");
        lib.Files.BeforeMove = to => File.WriteAllText(to, "theirs");

        var job = await lib.ExportAsync([a]);

        Assert.Equal(["a.png|failed|-|name_taken"], lib.Rows(job));
        Assert.Equal(1000, lib.Tree().Count);
        Assert.All(lib.Tree(), n => Assert.Equal("theirs", lib.Read(n)));
    }

    [Theory]
    [InlineData("one")]
    [InlineData("one/two")]
    public async Task Links_out_of_the_target_are_refused(string link)
    {
        await using var lib = await Lib.NewAsync();
        var a = lib.Add("a", "ours");
        var outside = Directory.CreateDirectory(Path.Combine(lib.Root, "outside")).FullName;
        Directory.CreateDirectory(Path.Combine(lib.Target, "one"));
        if (link == "one") Directory.Delete(Path.Combine(lib.Target, "one"));
        Directory.CreateSymbolicLink(Path.Combine(lib.Target, link), outside);
        var job = await lib.EnqueueAsync(lib.Request([a]));
        await new ExportPlanner(lib.Db, lib.Tags, lib.Folders, TimeZoneInfo.Utc).PlanAsync(job, lib.Request([a]), Ct);
        lib.Execute("UPDATE export_items SET rel_path = 'one/two/a.png'");

        await lib.RunAsync(job);

        Assert.Equal(["one/two/a.png|failed|-|outside_target"], lib.Rows(job));
        Assert.Empty(lib.Tree(outside));
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("loop")]
    public async Task A_link_that_leads_nowhere_is_refused(string kind)
    {
        await using var lib = await Lib.NewAsync();
        var a = lib.Add("a", "ours");
        var link = Path.Combine(lib.Target, "general");
        var to = kind == "loop" ? link : Path.Combine(lib.Root, "outside", "deep");
        Directory.CreateSymbolicLink(link, to);
        lib.Execute($"UPDATE files SET rating = 0 WHERE id = {a}");

        var job = await lib.ExportAsync([a], "{rating}/{name}");

        Assert.Equal(["general/a.png|failed|-|outside_target"], lib.Rows(job));
        Assert.False(Directory.Exists(Path.Combine(lib.Root, "outside")));
    }

    [Fact]
    public async Task A_link_that_stays_in_the_target_is_followed()
    {
        await using var lib = await Lib.NewAsync();
        var a = lib.Add("a", "ours");
        lib.Execute($"UPDATE files SET rating = 0 WHERE id = {a}");
        Directory.CreateDirectory(Path.Combine(lib.Target, "real"));
        Directory.CreateSymbolicLink(Path.Combine(lib.Target, "general"), Path.Combine(lib.Target, "real"));

        var job = await lib.ExportAsync([a], "{rating}/{name}");

        Assert.Equal(["general/a.png|exported|-|-"], lib.Rows(job));
        Assert.Equal("ours", lib.Read("real/a.png"));
    }

    [Fact]
    public async Task The_target_may_be_a_link()
    {
        await using var lib = await Lib.NewAsync();
        var a = lib.Add("a", "ours");
        var link = Path.Combine(lib.Root, "link");
        Directory.CreateSymbolicLink(link, lib.Target);

        var job = await lib.ExportAsync([a], target: link);

        Assert.Equal(["a.png|exported|-|-"], lib.Rows(job));
        Assert.Equal("ours", lib.Read("a.png"));
    }

    [Fact]
    public async Task A_link_that_appears_between_check_and_rename_is_refused()
    {
        await using var lib = await Lib.NewAsync();
        var a = lib.Add("a", "ours");
        lib.Execute($"UPDATE files SET rating = 0 WHERE id = {a}");
        var outside = Directory.CreateDirectory(Path.Combine(lib.Root, "outside")).FullName;
        var folder = Path.Combine(lib.Target, "general");
        lib.Session.Crash = new Act(CrashPoint.ExportAfterCopy, () =>
        {
            Directory.Move(folder, Path.Combine(lib.Root, "moved"));
            Directory.CreateSymbolicLink(folder, outside);
        });

        var job = await lib.ExportAsync([a], "{rating}/{name}");

        Assert.Equal(["general/a.png|failed|-|outside_target"], lib.Rows(job));
        Assert.Empty(lib.Tree(outside));
    }

    [Theory]
    [InlineData("lib")]
    [InlineData("lib/files")]
    [InlineData("lib/files/ab")]
    [InlineData("lib/backups")]
    public async Task Library_inside_the_target_is_never_written(string folder)
    {
        await using var lib = await Lib.NewAsync();
        var a = lib.Add("a", "ours");
        var before = lib.Tree(lib.LibraryRoot);
        var job = await lib.EnqueueAsync(lib.Request([a], target: lib.Root));
        await new ExportPlanner(lib.Db, lib.Tags, lib.Folders, TimeZoneInfo.Utc).PlanAsync(job, lib.Request([a], target: lib.Root), Ct);
        lib.Execute($"UPDATE export_items SET rel_path = '{folder}/a.png'");

        await lib.RunAsync(job);

        Assert.Equal([$"{folder}/a.png|failed|-|outside_target"], lib.Rows(job));
        Assert.Equal(before.Where(Stable), lib.Tree(lib.LibraryRoot).Where(Stable));

        static bool Stable(string name) => !name.StartsWith("library.db", StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("missing", ExportTargetProblem.Missing)]
    [InlineData("relative", ExportTargetProblem.Missing)]
    [InlineData("file", ExportTargetProblem.NotAFolder)]
    [InlineData("lib", ExportTargetProblem.InsideLibrary)]
    [InlineData("LIB_in_other_case", ExportTargetProblem.InsideLibrary)]
    [InlineData("files", ExportTargetProblem.InsideLibrary)]
    [InlineData("custom_files", ExportTargetProblem.InsideLibrary)]
    [InlineData("custom_backups", ExportTargetProblem.InsideLibrary)]
    [InlineData("link_into_lib", ExportTargetProblem.InsideLibrary)]
    [InlineData("long", ExportTargetProblem.TooLong)]
    [InlineData("parent_of_lib", null)]
    [InlineData("ordinary", null)]
    public async Task Target_checks(string kind, ExportTargetProblem? expected)
    {
        await using var lib = await Lib.NewAsync();
        var layout = lib.Session.Layout;
        var custom = Directory.CreateDirectory(Path.Combine(lib.Root, "custom", "inner")).FullName;
        var target = kind switch
        {
            "missing" => Path.Combine(lib.Root, "nowhere"),
            "relative" => "out",
            "file" => Path.Combine(lib.LibraryRoot, "library.db"),
            "lib" => lib.LibraryRoot,
            "LIB_in_other_case" => Directory.CreateDirectory(Path.Combine(lib.Root, "LIB", "x")).FullName,
            "files" => layout.FilesRoot,
            "custom_files" or "custom_backups" => custom,
            "link_into_lib" => Directory.CreateSymbolicLink(Path.Combine(lib.Root, "into"), layout.FilesRoot).FullName,
            "long" => Directory.CreateDirectory(Path.Combine(lib.Root, new string('a', 120), new string('b', 120))).FullName,
            "parent_of_lib" => lib.Root,
            _ => lib.Target,
        };
        if (kind == "custom_files") layout = new LibraryLayout(layout.LibraryRoot, Path.GetDirectoryName(custom)!, layout.BackupFolder);
        if (kind == "custom_backups") layout = new LibraryLayout(layout.LibraryRoot, layout.FilesRoot, Path.GetDirectoryName(custom)!);

        Assert.Equal(expected, ExportTarget.Check(target, layout));
    }

    [Theory]
    [InlineData(CrashPoint.ExportAfterPlan)]
    [InlineData(CrashPoint.ExportAfterCopy)]
    [InlineData(CrashPoint.ExportAfterRename)]
    [InlineData(CrashPoint.ExportAfterText)]
    public async Task Crash_at_every_point_then_restart(string point)
    {
        await using var lib = await Lib.NewAsync();
        var a = lib.Add("a", "one");
        var b = lib.Add("a", "two");
        lib.Execute($"UPDATE files SET rating = 0 WHERE id IN ({a}, {b})");
        var job = await lib.EnqueueAsync(lib.Request([a, b], text: true));
        lib.Session.Crash = new CrashOnce(point);
        await Assert.ThrowsAsync<SimulatedCrashException>(() => lib.RunAsync(job));

        await lib.RunAsync(job);

        Assert.Equal(["a (2).png", "a (2).txt", "a.png", "a.txt"], lib.Tree());
        Assert.Equal(["one", "two", "rating:general\n"], [lib.Read("a.png"), lib.Read("a (2).png"), lib.Read("a.txt")]);
        var rows = lib.Rows(job);
        Assert.Equal(
            [point is CrashPoint.ExportAfterRename or CrashPoint.ExportAfterText ? "a.png|already_there|written|-" : "a.png|exported|written|-",
                "a (2).png|exported|written|-"],
            rows);
    }

    private static async Task<(JobScheduler Jobs, Func<string?> Paused)> SchedulerAsync(Lib lib)
    {
        var jobs = new JobScheduler(lib.Jobs, 2);
        string? paused = null;
        jobs.PauseChanged += (type, reason) =>
        {
            Assert.Equal(ExportJob.JobType, type);
            paused = reason;
        };
        jobs.Register(ExportJob.JobType, lib.Job.AsJobHandler(), maxRunning: 1);
        jobs.Register("import", (_, _, _) => Task.FromResult<string?>("ran"));
        await Task.CompletedTask;
        return (jobs, () => paused);
    }

    [Theory]
    [InlineData("free_space", "disk_full")]
    [InlineData("write", "disk_full")]
    [InlineData("target", "export_target_missing")]
    [InlineData("files_root", LibrarySession.FilesRootUnavailableReason)]
    public async Task Disk_full_and_missing_target_pause_only_exports(string what, string reason)
    {
        await using var lib = await Lib.NewAsync();
        var a = lib.Add("a", "one");
        var (jobs, paused) = await SchedulerAsync(lib);
        await using var _ = jobs;
        var away = Path.Combine(lib.Root, "away");
        switch (what)
        {
            case "free_space": lib.Space.Bytes = 10; break;
            case "write": lib.Files.MoveFails = new IOException("full", unchecked((int)0x80070070)); break;
            case "target": Directory.Delete(lib.Target); break;
            case "files_root": Directory.Move(lib.Session.Layout.FilesRoot, away); break;
        }

        var id = await jobs.EnqueueAsync(ExportJob.JobType, ExportJob.Payload(lib.Request([a])), batchId: 1);
        var import = await jobs.EnqueueAsync("import", "", batchId: 2);
        await jobs.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(30), Ct);

        Assert.Equal(reason, paused());
        Assert.Equal(JobState.Queued, (await lib.Jobs.ListBatchAsync(1)).Single().State);
        Assert.Equal(JobState.Done, (await lib.Jobs.ListBatchAsync(2)).Single().State);
        Assert.Equal(["a.png|-|-|-"], lib.Rows(id));
        if (what != "target") Assert.Empty(lib.Tree());
        else Assert.False(Directory.Exists(lib.Target));

        lib.Space.Bytes = long.MaxValue;
        lib.Files.MoveFails = null;
        Directory.CreateDirectory(lib.Target);
        if (what == "files_root")
        {
            Directory.Move(away, lib.Session.Layout.FilesRoot);
            Assert.True(await lib.Session.AttachFilesRootAsync(() => Task.CompletedTask, useAnyway: false));
        }

        jobs.Resume(ExportJob.JobType);
        await jobs.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(30), Ct);

        Assert.Equal(["a.png|exported|-|-"], lib.Rows(id));
        Assert.Equal("one", lib.Read("a.png"));
    }

    [Fact]
    public async Task Cancel_of_a_running_export_keeps_finished_copies_and_leaves_no_temp()
    {
        await using var lib = await Lib.NewAsync();
        var a = lib.Add("a", "one");
        var b = lib.Add("b", new string('b', 3 << 20));
        using var cts = new CancellationTokenSource();
        var copied = 0;
        lib.Session.Crash = new Act(CrashPoint.ExportAfterRename, () => copied++);
        lib.Files.BeforeMove = _ => cts.Cancel();   // at the first rename
        var job = await lib.EnqueueAsync(lib.Request([a, b]));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => lib.RunCancellableAsync(job, cts.Token));

        Assert.Equal(["a.png"], lib.Tree());
        Assert.Equal(["a.png|exported|-|-", "b.png|-|-|-"], lib.Rows(job));
    }

    [Theory]
    [InlineData(CrashPoint.ExportAfterCopy)]
    [InlineData(CrashPoint.ExportAfterRename)]
    public async Task Cancel_between_the_steps_keeps_what_is_finished(string point)
    {
        await using var lib = await Lib.NewAsync();
        var a = lib.Add("a", "one");
        lib.Execute($"UPDATE files SET rating = 0 WHERE id = {a}");
        using var cts = new CancellationTokenSource();
        lib.Session.Crash = new Act(point, cts.Cancel);
        var job = await lib.EnqueueAsync(lib.Request([a], text: true));

        if (point == CrashPoint.ExportAfterCopy)
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => lib.RunCancellableAsync(job, cts.Token));
            Assert.Empty(lib.Tree());
            Assert.Equal(["a.png|-|-|-"], lib.Rows(job));
        }
        else
        {
            await lib.RunCancellableAsync(job, cts.Token);
            Assert.Equal(["a.png", "a.txt"], lib.Tree());
            Assert.Equal(["a.png|exported|written|-"], lib.Rows(job));
        }
    }

    [Theory]
    [InlineData("cancelled", true)]
    [InlineData("queued", false)]
    public async Task Cancel_waiting_or_paused_leaves_no_temp(string state, bool swept)
    {
        await using var lib = await Lib.NewAsync();
        var a = lib.Add("a", "one");
        var b = lib.Add("b", "two");
        lib.Execute($"UPDATE files SET rating = 0 WHERE id IN ({a}, {b})");
        var job = await lib.EnqueueAsync(lib.Request([a, b], "{rating}/{name}"));
        lib.Session.Crash = new CrashOnce(CrashPoint.ExportAfterCopy);
        await Assert.ThrowsAsync<SimulatedCrashException>(() => lib.RunAsync(job));
        var part = Assert.Single(lib.Tree(), n => n.EndsWith(".part", StringComparison.Ordinal));
        File.WriteAllText(Path.Combine(lib.Target, "general", "~curio-00000000-0.part"), "not ours");
        lib.Execute($"UPDATE jobs SET state = '{state}' WHERE id = {job}");

        await lib.Job.SweepAsync(job);

        Assert.Equal(!swept, lib.Tree().Contains(part));
        Assert.Contains("general/~curio-00000000-0.part", lib.Tree());

        if (!swept) return;
        lib.Execute($"UPDATE jobs SET state = 'queued' WHERE id = {job}");
        lib.Session.Crash = new CrashOnce(CrashPoint.ExportAfterCopy);
        await Assert.ThrowsAsync<SimulatedCrashException>(() => lib.RunAsync(job));
        lib.Execute($"UPDATE jobs SET state = 'cancelled' WHERE id = {job}");
        await lib.Job.SweepCancelledAsync();
        Assert.DoesNotContain(part, lib.Tree());
    }

    [Fact]
    public async Task Sweep_does_not_follow_a_link_out_of_the_target()
    {
        await using var lib = await Lib.NewAsync();
        var a = lib.Add("a", "one");
        lib.Execute($"UPDATE files SET rating = 0 WHERE id = {a}");
        var job = await lib.EnqueueAsync(lib.Request([a], "{rating}/{name}"));
        lib.Session.Crash = new CrashOnce(CrashPoint.ExportAfterCopy);
        await Assert.ThrowsAsync<SimulatedCrashException>(() => lib.RunAsync(job));
        var folder = Path.Combine(lib.Target, "general");
        var outside = Path.Combine(lib.Root, "outside");
        Directory.Move(folder, outside);
        Directory.CreateSymbolicLink(folder, outside);
        lib.Execute($"UPDATE jobs SET state = 'cancelled' WHERE id = {job}");

        await lib.Job.SweepAsync(job);

        Assert.Single(lib.Tree(outside));
    }

    [Fact]
    public async Task Foreign_part_files_are_left_alone()
    {
        await using var lib = await Lib.NewAsync();
        var a = lib.Add("a", "one");
        File.WriteAllText(Path.Combine(lib.Target, "~curio-00000000-0.part"), "not ours");
        File.WriteAllText(Path.Combine(lib.Target, "other.part"), "not ours either");

        var job = await lib.ExportAsync([a]);

        Assert.Equal(["a.png|exported|-|-"], lib.Rows(job));
        Assert.Equal(["a.png", "other.part", "~curio-00000000-0.part"], lib.Tree());
    }

    [Fact]
    public async Task Text_files()
    {
        await using var lib = await Lib.NewAsync(db =>
        {
            TagSeed.Tag(db, "blue_eyes");
        });
        var written = lib.Add("w", "1");
        var same = lib.Add("same", "2");
        var other = lib.Add("other", "3");
        var none = lib.Add("none", "4");
        var txt = lib.Add("notes", "a stored text", ext: "txt");
        foreach (var id in new[] { written, same, other, txt }) lib.Execute($"UPDATE files SET rating = 3 WHERE id = {id}");
        File.WriteAllText(Path.Combine(lib.Target, "same.txt"), "rating:explicit\n");
        File.WriteAllText(Path.Combine(lib.Target, "other.txt"), "mine");

        var job = await lib.ExportAsync([written, same, other, none, txt], text: true);

        Assert.Equal(
            ["w.png|exported|written|-", "same.png|exported|written|-", "other.png|exported|left_alone|-",
                "none.png|exported|-|-", "notes.txt|exported|left_alone|-"],
            lib.Rows(job));
        Assert.Equal("rating:explicit\n"u8.ToArray(), File.ReadAllBytes(Path.Combine(lib.Target, "w.txt")));
        Assert.Equal("mine", lib.Read("other.txt"));
        Assert.Equal("a stored text", lib.Read("notes.txt"));
        Assert.DoesNotContain("none.txt", lib.Tree());
        Assert.DoesNotContain(lib.Tree(), n => n.EndsWith(".part", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_text_file_follows_the_name_of_its_picture()
    {
        await using var lib = await Lib.NewAsync();
        var a = lib.Add("a", "ours");
        lib.Execute($"UPDATE files SET rating = 0 WHERE id = {a}");
        File.WriteAllText(Path.Combine(lib.Target, "a.png"), "theirs");

        var job = await lib.ExportAsync([a], text: true);

        Assert.Equal(["a.png|renamed|written|a (2).png"], lib.Rows(job));
        Assert.Equal(["a (2).png", "a (2).txt", "a.png"], lib.Tree());
    }

    [Fact]
    public async Task Zone_and_modified_time_are_written_back()
    {
        await using var lib = await Lib.NewAsync();
        var marked = lib.Add("marked", "1", motw: 3);
        var plain = lib.Add("plain", "2");
        var when = new DateTime(2020, 5, 4, 3, 2, 1, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(lib.Stored("1"), when);

        await lib.ExportAsync([marked, plain]);

        var written = Assert.Single(lib.Motw.Written);
        Assert.Equal(3, written.Zone);
        Assert.EndsWith(".part", written.Name, StringComparison.Ordinal);
        Assert.Equal(when, File.GetLastWriteTimeUtc(Path.Combine(lib.Target, "marked.png")));
    }

    [Fact]
    public async Task Report_counts()
    {
        await using var lib = await Lib.NewAsync();
        var files = Enumerable.Range(0, 9).Select(i => lib.Add($"f{i}", $"content {i}", stored: i != 3)).ToArray();
        lib.Execute($"UPDATE files SET rating = 0 WHERE id = {files[0]} OR id = {files[1]}");
        File.WriteAllText(Path.Combine(lib.Target, "f1.png"), "content 1");
        File.WriteAllText(Path.Combine(lib.Target, "f1.txt"), "mine");
        File.WriteAllText(Path.Combine(lib.Target, "f2.png"), "theirs");
        File.WriteAllText(lib.Stored("content 4"), "content X");
        var job = await lib.EnqueueAsync(lib.Request(files, text: true));
        await new ExportPlanner(lib.Db, lib.Tags, lib.Folders, TimeZoneInfo.Utc).PlanAsync(job, lib.Request(files, text: true), Ct);
        lib.Execute($"UPDATE files SET status = 'trashed' WHERE id = {files[5]}");
        lib.Execute($"DELETE FROM files WHERE id = {files[6]}");
        lib.Execute("UPDATE export_items SET rel_path = '../x.png' WHERE seq = 7");

        await lib.RunAsync(job);
        var report = await ExportReports.ReadAsync(lib.Db, job, Ct);

        Assert.Equal(
            (9, 2, 1, 1, 2, 1, 1, 1, 1, 1),
            (report.Files, report.Exported, report.AlreadyThere, report.Renamed, report.Missing, report.Damaged, report.InTrash,
                report.Failed, report.TextWritten, report.TextLeftAlone));
        Assert.Equal(
            [$"{files[3]} missing", $"{files[4]} damaged", $"{files[5]} in_trash", $"{files[6]} gone", $"{files[7]} failed bad_name"],
            report.Problems.Select(p => $"{p.FileId} {p.Outcome}{(p.Detail is null ? "" : " " + p.Detail)}"));
    }

    [Fact]
    public async Task Report_of_many_rows_holds_the_first_100_problems()
    {
        await using var lib = await Lib.NewAsync();
        var job = await lib.EnqueueAsync(lib.Request([1]));
        lib.Execute($"""
            WITH RECURSIVE n(i) AS (SELECT 0 UNION ALL SELECT i + 1 FROM n WHERE i < 99999)
            INSERT INTO export_items(job_id, seq, file_id, rel_path, done)
            SELECT {job}, i, i, 'x' || i, CASE WHEN i % 2 = 0 THEN 'exported' ELSE 'missing' END FROM n
            """);

        var report = await ExportReports.ReadAsync(lib.Db, job, Ct);

        Assert.Equal((100_000, 50_000, 50_000, 100), (report.Files, report.Exported, report.Missing, report.Problems.Count));
        Assert.Equal("x199", report.Problems[^1].Path);
    }

    [Fact]
    public async Task Move_holds_exports()
    {
        await using var lib = await Lib.NewAsync();
        var a = lib.Add("a", "one");
        await using var jobs = new JobScheduler(lib.Jobs, 2);
        jobs.Register(ExportJob.JobType, lib.Job.AsJobHandler(), maxRunning: 1);
        var newRoot = Path.Combine(lib.Root, "moved-files");
        var seen = JobState.Done;
        var move = new MoveFilesRoot(lib.Session, jobs, new NoSync(), new FakeFreeSpace())
        {
            WhileHeldForTests = async () =>
            {
                await jobs.EnqueueAsync(ExportJob.JobType, ExportJob.Payload(lib.Request([a])), batchId: 1);
                seen = (await lib.Jobs.ListBatchAsync(1)).Single().State;
                Assert.False(jobs.IsActive(ExportJob.JobType));
            },
        };

        await move.RunAsync(newRoot, new Progress<double>(), Ct);
        await jobs.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(30), Ct);

        Assert.Equal(JobState.Queued, seen);
        Assert.Equal(JobState.Done, (await lib.Jobs.ListBatchAsync(1)).Single().State);
        Assert.Equal("one", lib.Read("a.png"));
    }

    private sealed class NoSync : ISyncFolderDetector
    {
        public SyncFolderHit? Detect(string path) => null;
    }
}
