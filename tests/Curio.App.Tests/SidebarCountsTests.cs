using System.Collections.Concurrent;
using System.Text.Json;
using Avalonia.Headless.XUnit;
using Curio.App.Services;
using Curio.App.ViewModels;
using Curio.App.Views;
using Curio.Core.Folders;
using Curio.Core.Import;
using Curio.Core.Jobs;
using Curio.Core.Search;
using Curio.Data.Folders;
using Curio.Data.Import;
using Curio.Data.Queries;
using Curio.Data.Sql;

namespace Curio.App.Tests;

public sealed class SidebarCountsTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly SmartSearch Everything = new("", LibraryView.All, SortOrder.Default);

    // An open library and the counts over it, with a delay the test lets go of by hand.
    private sealed class Rig : IAsyncDisposable
    {
        private readonly HostFixture _f = new();
        private readonly ConcurrentQueue<SidebarNumbers> _seen = new();
        private readonly ConcurrentQueue<TaskCompletionSource> _waiting = new();
        private int _delays;
        private int _files;

        public LibraryHost Host { get; private set; } = null!;
        public SidebarCounts Counts { get; private set; } = null!;

        /// <summary>Every delay ends at once, without a test's help.</summary>
        public bool Freely { get; set; }

        public ConcurrentQueue<TimeSpan> Spans { get; } = new();
        public int Delays => Volatile.Read(ref _delays);
        public int Raised => _seen.Count;
        public SidebarNumbers Last => _seen.Last();

        public HostFixture Fixture => _f;

        public static async Task<Rig> NewAsync()
        {
            var rig = new Rig();
            rig.Host = await rig._f.OpenAsync(create: true);
            rig.Counts = new SidebarCounts(rig.Host, rig.DelayAsync);
            rig.Counts.Changed += rig._seen.Enqueue;
            return rig;
        }

        private async Task DelayAsync(TimeSpan span, CancellationToken ct)
        {
            Spans.Enqueue(span);
            if (Freely)
            {
                Interlocked.Increment(ref _delays);
                await Task.Delay(1, ct);
                return;
            }

            var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _waiting.Enqueue(done);
            Interlocked.Increment(ref _delays);
            await done.Task.WaitAsync(ct);
        }

        /// <summary>Ends the gap that runs; there must be one.</summary>
        public async Task ElapseAsync()
        {
            await UntilAsync(() => !_waiting.IsEmpty, "a delay");
            Assert.True(_waiting.TryDequeue(out var done));
            done.SetResult();
        }

        /// <summary>The <paramref name="n"/>th delay was asked for: what came before it is read.</summary>
        public Task DelaysAsync(int n) => UntilAsync(() => Delays >= n, $"delay {n}");

        /// <summary>Lets every gap end until nothing is left to do.</summary>
        public async Task SettleAsync()
        {
            Freely = true;
            while (_waiting.TryDequeue(out var done)) done.TrySetResult();
            await UntilAsync(() =>
            {
                while (_waiting.TryDequeue(out var done)) done.TrySetResult();
                return Counts.WhenIdle.IsCompleted;
            }, "the counts to rest");
        }

        public static Task UntilAsync(Func<bool> condition, string what) => SearchTestSupport.UntilAsync(condition, what);

        public async Task<long[]> AddFilesAsync(int count, string status = "inbox")
        {
            var first = Interlocked.Add(ref _files, count) - count;
            return await Host.Session.Db.Writer.RunAsync((c, tx) =>
            {
                var ids = new long[count];
                for (var i = 0; i < count; i++)
                {
                    var n = first + i;
                    using var cmd = c.Cmd("""
                        INSERT INTO files(sha256, ext, md5, size, mime, status, imported_at, modified_at, disk_mtime)
                        VALUES ($sha, 'png', $md5, 1, 'image/png', $status, $at, $at, $at) RETURNING id
                        """, tx).P("$sha", Hash(n, 32)).P("$md5", Hash(n, 16)).P("$status", status).P("$at", 1_000 + n);
                    ids[i] = (long)cmd.ExecuteScalar()!;
                }

                return ids;
            }, Ct);

            static byte[] Hash(int n, int length)
            {
                var bytes = new byte[length];
                BitConverter.TryWriteBytes(bytes, n + 1);
                return bytes;
            }
        }

        public async Task<long> FolderAsync(string name, long? parent = null) =>
            (await Host.Folders.CreateAsync(parent, name, Ct)).Folder!.Value;

        public async Task<long> SmartAsync(string name, SmartSearch search) =>
            (await Host.Folders.SaveSmartAsync(name, search, Ct)).Folder!.Value;

        public async ValueTask DisposeAsync()
        {
            await Counts.DisposeAsync();
            await Host.DisposeAsync();
            _f.Dispose();
        }
    }

    [Fact]
    public async Task The_first_news_is_read_at_once()
    {
        await using var rig = await Rig.NewAsync();
        await rig.AddFilesAsync(2);
        await rig.AddFilesAsync(1, "trashed");

        rig.Counts.Start();
        await rig.DelaysAsync(1);

        Assert.Equal(new PlaceCounts(2, 2, 0, 1), rig.Last.Places);
        Assert.Equal(SidebarCounts.Gap, TimeSpan.FromMilliseconds(250));
        Assert.Equal([SidebarCounts.Gap], rig.Spans);
    }

    [Fact]
    public async Task A_storm_of_changes_reads_at_most_every_250_ms()
    {
        await using var rig = await Rig.NewAsync();
        rig.Counts.Start();
        await rig.DelaysAsync(1);
        Assert.Equal(1, rig.Raised);

        for (var i = 0; i < 100; i++) rig.Counts.FilesChanged();
        await rig.AddFilesAsync(1);
        await Task.Delay(100, Ct);   // nothing may be read while the gap runs
        Assert.Equal(1, rig.Raised);

        await rig.ElapseAsync();
        await rig.DelaysAsync(2);
        Assert.Equal(2, rig.Raised);
        Assert.Equal(1, rig.Last.Places!.All);

        await rig.ElapseAsync();   // no news in this gap
        await rig.Counts.WhenIdle.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        Assert.Equal(2, rig.Raised);
    }

    [Fact]
    public async Task Counts_after_a_storm_equal_the_library()
    {
        await using var rig = await Rig.NewAsync();
        rig.Freely = true;
        rig.Counts.Start();
        var top = await rig.FolderAsync("top");
        var sub = await rig.FolderAsync("sub", top);
        var doomed = await rig.FolderAsync("doomed");
        var smart = await rig.SmartAsync("all", Everything);
        rig.Counts.Want([top, sub, doomed], [smart]);
        var random = new Random(4);
        var files = new List<long>();
        for (var round = 0; round < 30; round++)
        {
            var added = await rig.AddFilesAsync(random.Next(1, 20), random.Next(3) == 0 ? "archived" : "inbox");
            files.AddRange(added);
            await rig.Host.Folders.AddFilesAsync(random.Next(2) == 0 ? top : sub, added, null, Ct);
            if (round < 15) await rig.Host.Folders.AddFilesAsync(doomed, added, null, Ct);
            if (round % 3 == 0)
                await rig.Host.Tags.SetArchivedAsync([files[random.Next(files.Count)]], true, null, Ct);
            if (round % 4 == 0) await rig.Host.Trash.TrashAsync(files[random.Next(files.Count)]);
            if (round % 5 == 0) await rig.Host.Tags.EnsureTagAsync(new(new("", $"tag{round}"), $"tag{round}"), Ct);
            if (round == 15) await rig.Host.Folders.DeleteAsync(doomed, Ct);
        }

        await rig.SettleAsync();

        var db = rig.Host.Session.Db;
        var tree = rig.Host.Folders.Tree;
        var numbers = rig.Last;
        Assert.Equal(await LibraryCounts.PlacesAsync(db, Ct), numbers.Places);
        Assert.Equal((await LibraryCounts.FoldersAsync(db, tree, true, Ct)).OrderBy(f => f.Key), numbers.Folders.OrderBy(f => f.Key));
        var covers = await LibraryCounts.CoversAsync(db, tree, [top, sub], true, Ct);
        Assert.Equal(covers[top], numbers.Covers[top]);
        Assert.Equal(covers[sub], numbers.Covers[sub]);
        Assert.False(numbers.Covers.ContainsKey(doomed));
        Assert.Equal(numbers.Places!.All, numbers.Smart[smart]);
        Assert.True(numbers.Folders[top] > numbers.Folders[sub]);
    }

    [Fact]
    public async Task Tag_folder_and_smart_folder_changes_are_heard()
    {
        await using var rig = await Rig.NewAsync();
        rig.Freely = true;
        rig.Counts.Start();
        var files = await rig.AddFilesAsync(3);
        var folder = await rig.FolderAsync("f");
        var rated = await rig.SmartAsync("tagged", new SmartSearch("kit", LibraryView.All, SortOrder.Default));

        await rig.Host.Tags.AddAsync([files[0], files[1]], [new(new("", "kitten"), "kitten")], null, Ct);
        await rig.SettleAsync();
        Assert.Equal(1, rig.Last.Places!.Tags);
        Assert.Equal(0, rig.Last.Smart[rated]);

        var kitten = (await rig.Host.Tags.EnsureTagAsync(new(new("", "kitten"), "kitten"), Ct));
        var kit = await rig.Host.Tags.EnsureTagAsync(new(new("", "kit"), "kit"), Ct);
        await rig.Host.Tags.AddParentAsync(kitten, kit, Ct);   // a rule alone: no file row changes
        await rig.SettleAsync();
        Assert.Equal(2, rig.Last.Smart[rated]);

        await rig.Host.Folders.AddFilesAsync(folder, [files[0]], null, Ct);
        await rig.SettleAsync();
        Assert.Equal(1, rig.Last.Folders[folder]);

        await rig.Host.Folders.UpdateSmartAsync(rated, new SmartSearch("", LibraryView.Inbox, SortOrder.Default), Ct);
        await rig.SettleAsync();
        Assert.Equal(3, rig.Last.Smart[rated]);

        await rig.Host.Folders.DeleteSmartAsync(rated, Ct);
        await rig.SettleAsync();
        Assert.False(rig.Last.Smart.ContainsKey(rated));
        Assert.False(rig.Last.Covers.ContainsKey(rated));
    }

    [Fact]
    public async Task A_smart_folder_counts_and_covers_what_opening_it_shows()
    {
        await using var rig = await Rig.NewAsync();
        rig.Freely = true;
        var files = await rig.AddFilesAsync(5);
        await rig.AddFilesAsync(1, "trashed");
        var oldestFirst = await rig.SmartAsync("oldest", new SmartSearch("", LibraryView.All, new SortOrder(SortKey.Imported, false)));
        var bin = await rig.SmartAsync("bin", new SmartSearch("", LibraryView.Trash, SortOrder.Default));
        var none = await rig.SmartAsync("none", new SmartSearch("tags:>0", LibraryView.All, SortOrder.Default));
        var broken = await rig.SmartAsync("broken", new SmartSearch("width:>>", LibraryView.All, SortOrder.Default));

        rig.Counts.Start();
        await rig.SettleAsync();

        Assert.Equal(5, rig.Last.Smart[oldestFirst]);
        Assert.Equal(files[0], rig.Last.Covers[oldestFirst]);
        Assert.Equal(1, rig.Last.Smart[bin]);
        Assert.Equal(0, rig.Last.Smart[none]);
        Assert.False(rig.Last.Covers.ContainsKey(none));
        Assert.False(rig.Last.Smart.ContainsKey(broken));
    }

    [Fact]
    public async Task Smart_folders_wait_for_the_users_work()
    {
        await using var rig = await Rig.NewAsync();
        await rig.AddFilesAsync(2);
        var smart = await rig.SmartAsync("all", Everything);
        rig.Host.Maintenance.SearchStarted();

        rig.Counts.Start();
        await rig.DelaysAsync(1);
        Assert.Equal(2, rig.Last.Places!.All);   // the places do not wait
        for (var n = 2; n <= 4; n++)
        {
            await rig.ElapseAsync();
            await rig.DelaysAsync(n);
        }

        Assert.Empty(rig.Last.Smart);

        rig.Host.Maintenance.SearchEnded();
        await rig.ElapseAsync();
        await rig.DelaysAsync(5);
        Assert.Equal(2, rig.Last.Smart[smart]);
    }

    [Fact]
    public async Task Want_reads_covers_not_read_yet_and_no_others()
    {
        await using var rig = await Rig.NewAsync();
        var files = await rig.AddFilesAsync(2);
        var one = await rig.FolderAsync("one");
        var two = await rig.FolderAsync("two");
        var empty = await rig.FolderAsync("empty");
        await rig.Host.Folders.AddFilesAsync(one, [files[0]], null, Ct);
        await rig.Host.Folders.AddFilesAsync(two, [files[1]], null, Ct);
        rig.Counts.Want([one, empty], []);
        rig.Freely = true;
        rig.Counts.Start();
        await rig.SettleAsync();
        Assert.Equal(files[0], rig.Last.Covers[one]);
        Assert.False(rig.Last.Covers.ContainsKey(two));

        var raised = rig.Raised;
        rig.Counts.Want([one, empty], []);   // a scroll back and forth: nothing is new
        Assert.True(rig.Counts.WhenIdle.IsCompleted);
        Assert.Equal(raised, rig.Raised);

        rig.Counts.Want([one, two], []);
        await rig.SettleAsync();
        Assert.Equal(files[1], rig.Last.Covers[two]);
        Assert.Equal(raised + 1, rig.Raised);

        await rig.Host.Folders.RemoveFilesAsync(one, [files[0]], null, Ct);
        await rig.SettleAsync();
        Assert.False(rig.Last.Covers.ContainsKey(one));
    }

    [Fact]
    public async Task With_subfolders_is_followed()
    {
        await using var rig = await Rig.NewAsync();
        var files = await rig.AddFilesAsync(1);
        var top = await rig.FolderAsync("top");
        var sub = await rig.FolderAsync("sub", top);
        await rig.Host.Folders.AddFilesAsync(sub, files, null, Ct);
        rig.Counts.Want([top], []);
        rig.Freely = true;
        rig.Counts.Start();
        await rig.SettleAsync();
        Assert.Equal(1, rig.Last.Folders[top]);
        Assert.Equal(files[0], rig.Last.Covers[top]);

        rig.Counts.WithSubfolders = false;
        await rig.SettleAsync();

        Assert.Equal(0, rig.Last.Folders[top]);
        Assert.False(rig.Last.Covers.ContainsKey(top));
    }

    [Fact]
    public async Task A_failed_reading_keeps_the_old_numbers()
    {
        await using var rig = await Rig.NewAsync();
        await rig.AddFilesAsync(1);
        rig.Freely = true;
        rig.Counts.Start();
        await rig.SettleAsync();
        var (before, raised) = (rig.Last, rig.Raised);
        var writer = rig.Host.Session.Db.Writer;
        await writer.RunAsync((c, tx) => Run(c, tx, "ALTER TABLE tags RENAME TO tags_away"), Ct);

        await rig.AddFilesAsync(1);
        await rig.SettleAsync();   // it rests: a failure is not tried again by itself

        Assert.Equal(raised, rig.Raised);
        Assert.Same(before, rig.Last);

        await writer.RunAsync((c, tx) => Run(c, tx, "ALTER TABLE tags_away RENAME TO tags"), Ct);
        rig.Counts.SmartChanged(null);   // any later change
        await rig.SettleAsync();
        Assert.Equal(2, rig.Last.Places!.All);

        static int Run(Microsoft.Data.Sqlite.SqliteConnection c, Microsoft.Data.Sqlite.SqliteTransaction tx, string sql)
        {
            using var cmd = c.Cmd(sql, tx);
            return cmd.ExecuteNonQuery();
        }
    }

    [Fact]
    public async Task Nothing_is_raised_after_dispose()
    {
        await using var rig = await Rig.NewAsync();
        rig.Counts.Start();
        await rig.DelaysAsync(1);
        rig.Counts.FilesChanged();   // waiting for the gap's end

        await rig.Counts.DisposeAsync();

        Assert.True(rig.Counts.WhenIdle.IsCompleted);
        await rig.AddFilesAsync(1);
        await rig.FolderAsync("late");
        rig.Counts.FilesChanged();
        rig.Counts.Want([1], []);
        rig.Counts.Start();
        Assert.True(rig.Counts.WhenIdle.IsCompleted);
        Assert.Equal(1, rig.Raised);
    }

    [Theory]
    [InlineData("a search")]
    [InlineData("a change")]
    public async Task A_running_count_gives_way_and_is_done_later(string what)
    {
        await using var rig = await Rig.NewAsync();
        await rig.AddFilesAsync(2);
        var smart = await rig.SmartAsync("all", Everything);
        var counting = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        var once = 0;
        rig.Counts.CountingForTests = async token =>
        {
            if (Interlocked.Exchange(ref once, 1) != 0) return;
            counting.SetResult(token);
            await Task.Delay(Timeout.Infinite, token);   // a long count: only giving way ends it
        };
        var logged = new LogLines();
        System.Diagnostics.Trace.Listeners.Add(logged);
        try
        {
            rig.Freely = true;
            rig.Counts.Start();
            var token = await counting.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
            var raised = rig.Raised;
            Assert.False(token.IsCancellationRequested);

            if (what == "a search") rig.Host.Maintenance.SearchStarted();
            else rig.Counts.FilesChanged();
            await Rig.UntilAsync(() => token.IsCancellationRequested, "the count to give way");

            if (what == "a search")
            {
                var delays = rig.Delays;
                await rig.DelaysAsync(delays + 3);
                Assert.Equal(raised, rig.Raised);   // nothing is raised for the count that was stopped
                Assert.Empty(rig.Last.Smart);
                rig.Host.Maintenance.SearchEnded();
            }

            await rig.SettleAsync();
            Assert.Equal(2, rig.Last.Smart[smart]);
            Assert.DoesNotContain(logged.Lines, l => l.Contains("Smart folder", StringComparison.Ordinal));
        }
        finally
        {
            System.Diagnostics.Trace.Listeners.Remove(logged);
        }
    }

    private sealed class LogLines : System.Diagnostics.TraceListener
    {
        public ConcurrentQueue<string> Lines { get; } = new();
        public override void Write(string? message) => Lines.Enqueue(message ?? "");
        public override void WriteLine(string? message) => Lines.Enqueue(message ?? "");
    }

    [Fact]
    public async Task The_last_numbers_are_kept_also_without_a_listener()
    {
        await using var rig = await Rig.NewAsync();
        await rig.AddFilesAsync(2);
        await using var counts = new SidebarCounts(rig.Host, (span, ct) => Task.Delay(1, ct));
        Assert.Null(counts.Current);

        counts.Start();
        await counts.WhenIdle.WaitAsync(TimeSpan.FromSeconds(30), Ct);

        Assert.Equal(2, counts.Current!.Places!.All);
        var seen = new ConcurrentQueue<bool>();
        counts.Changed += numbers => seen.Enqueue(ReferenceEquals(numbers, counts.Current));
        counts.FilesChanged();
        await counts.WhenIdle.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        Assert.Equal([true], seen);
    }

    [Fact]
    public async Task Covers_that_are_not_wanted_are_dropped_when_covers_are_due()
    {
        await using var rig = await Rig.NewAsync();
        var files = await rig.AddFilesAsync(2);
        var one = await rig.FolderAsync("one");
        var two = await rig.FolderAsync("two");
        var smart = await rig.SmartAsync("all", Everything);
        await rig.Host.Folders.AddFilesAsync(one, [files[0]], null, Ct);
        await rig.Host.Folders.AddFilesAsync(two, [files[1]], null, Ct);
        rig.Counts.Want([one, two], [smart]);
        rig.Freely = true;
        rig.Counts.Start();
        await rig.SettleAsync();
        Assert.Equal(files[1], rig.Last.Covers[two]);
        Assert.Equal(files[1], rig.Last.Covers[smart]);

        rig.Counts.Want([one], []);
        rig.Host.Maintenance.SearchStarted();   // the smart folder is not counted again yet
        var raised = rig.Raised;
        rig.Counts.FilesChanged();
        await Rig.UntilAsync(() => rig.Raised > raised, "the next reading");

        Assert.Equal(files[0], rig.Last.Covers[one]);
        Assert.False(rig.Last.Covers.ContainsKey(two));
        Assert.False(rig.Last.Covers.ContainsKey(smart));
        rig.Host.Maintenance.SearchEnded();
        await rig.SettleAsync();
        Assert.Equal(files[1], rig.Last.Covers[smart]);
    }

    [Theory]
    [InlineData("an import")]
    [InlineData("a tag edit")]
    [InlineData("a folder edit")]
    public async Task Smart_folders_wait_for_every_kind_of_work(string work)
    {
        await using var rig = await Rig.NewAsync();
        var files = await rig.AddFilesAsync(2);
        var smart = await rig.SmartAsync("all", Everything);
        using var release = new ManualResetEventSlim();
        // An import is queued while held, and let go only when it cannot finish: it needs the writer, which is held here.
        IAsyncDisposable? hold = null;
        if (work == "an import")
        {
            var source = Path.Combine(rig.Fixture.Tmp.Path, "slow.txt");
            await File.WriteAllTextAsync(source, "slow", Ct);
            hold = await rig.Host.Scheduler.HoldAsync(ImportPipeline.JobType, Ct);
            await rig.Host.Scheduler.EnqueueManyAsync(ImportPipeline.JobType, [JsonSerializer.Serialize(
                new ImportJobPayload(source, "slow.txt", false), JobJson.Default.ImportJobPayload)]);
        }

        var held = rig.Host.Session.Db.Writer.RunAsync((c, tx) => release.Wait(TimeSpan.FromSeconds(30)), Ct);
        var edit = Task.CompletedTask;
        if (hold is not null) await hold.DisposeAsync();
        else if (work == "a tag edit") edit = rig.Host.Tags.AddAsync([files[0]], [new(new("", "kitten"), "kitten")], null, Ct);
        else edit = rig.Host.Folders.CreateAsync(null, "new", Ct);
        await Rig.UntilAsync(() => rig.Host.Scheduler.IsActive(ImportPipeline.JobType) || rig.Host.Tags.IsBusy || rig.Host.Folders.IsBusy,
            "the work to start");
        // Each case has its own reason to wait and no other.
        Assert.Equal(work == "an import", rig.Host.Scheduler.IsActive(ImportPipeline.JobType));
        Assert.Equal(work == "a tag edit", rig.Host.Tags.IsBusy);
        Assert.Equal(work == "a folder edit", rig.Host.Folders.IsBusy);

        rig.Counts.Start();
        await rig.DelaysAsync(1);
        for (var n = 2; n <= 4; n++)
        {
            await rig.ElapseAsync();
            await rig.DelaysAsync(n);
        }

        Assert.Empty(rig.Last.Smart);

        release.Set();
        await Task.WhenAll(held, edit);
        await rig.Host.Scheduler.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(30), Ct);
        await rig.SettleAsync();
        Assert.True(rig.Last.Smart.ContainsKey(smart));
    }

    [Fact]
    public async Task A_real_import_the_Trash_a_restore_and_a_purge_are_counted()
    {
        await using var rig = await Rig.NewAsync();
        rig.Freely = true;
        rig.Counts.Start();
        var smart = await rig.SmartAsync("all", Everything);
        foreach (var name in new[] { "a.txt", "b.txt" })
        {
            var source = Path.Combine(rig.Fixture.Tmp.Path, name);
            await File.WriteAllTextAsync(source, name, Ct);
            await rig.Host.Pipeline.ImportAsync(new ImportRequest(source, name, false, new FolderTarget(null, ["In"])), Ct);
            rig.Fixture.Clock.Advance(TimeSpan.FromSeconds(1));
        }

        var folder = rig.Host.Folders.Tree.Find(["In"])!.Id;
        rig.Counts.Want([folder], [smart]);
        await rig.SettleAsync();
        long older, newer;
        using (var c = rig.Host.Session.Db.OpenReader())
        using (var cmd = c.Cmd("SELECT min(id), max(id) FROM files"))
        using (var r = cmd.ExecuteReader())
        {
            Assert.True(r.Read());
            (older, newer) = (r.GetInt64(0), r.GetInt64(1));
        }

        void Shows(PlaceCounts places, int inFolder, long cover)
        {
            Assert.Equal(places, rig.Last.Places);
            Assert.Equal(inFolder, rig.Last.Folders[folder]);
            Assert.Equal(inFolder, rig.Last.Smart[smart]);
            Assert.Equal(cover, rig.Last.Covers[folder]);
            Assert.Equal(cover, rig.Last.Covers[smart]);
        }

        Shows(new PlaceCounts(2, 2, 0, 0), 2, newer);

        await rig.Host.Trash.TrashAsync(newer);
        await rig.SettleAsync();
        Shows(new PlaceCounts(1, 1, 0, 1), 1, older);

        await rig.Host.Trash.RestoreAsync(newer);
        await rig.SettleAsync();
        Shows(new PlaceCounts(2, 2, 0, 0), 2, newer);

        await rig.Host.Trash.TrashAsync(newer);
        rig.Fixture.Clock.Advance(TimeSpan.FromDays(rig.Host.Session.Settings.TrashDays + 1));
        Assert.Equal(1, await rig.Host.Trash.PurgeAsync(Ct));
        await rig.SettleAsync();
        Shows(new PlaceCounts(1, 1, 0, 0), 1, older);
    }

    [Fact]
    public async Task Dispose_stops_a_reading_that_is_in_the_database()
    {
        await using var rig = await Rig.NewAsync();
        var writer = rig.Host.Session.Db.Writer;
        // A count over this takes far longer than the test waits, and finds nothing.
        await writer.RunAsync((c, tx) =>
        {
            using var cmd = c.Cmd("""
                ALTER TABLE files RENAME TO files_away;
                CREATE VIEW files AS WITH RECURSIVE r(n) AS (SELECT 1 UNION ALL SELECT n + 1 FROM r WHERE n < 300000000)
                    SELECT n AS id, 'inbox' AS status FROM r WHERE n < 0
                """, tx);
            return cmd.ExecuteNonQuery();
        }, Ct);
        rig.Counts.Start();
        await Task.Delay(300, Ct);   // into the statement
        Assert.False(rig.Counts.WhenIdle.IsCompleted);

        await rig.Counts.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5), Ct);

        Assert.Equal(0, rig.Raised);
        await writer.RunAsync((c, tx) =>
        {
            using var cmd = c.Cmd("DROP VIEW files; ALTER TABLE files_away RENAME TO files", tx);
            return cmd.ExecuteNonQuery();
        }, Ct);
    }

    [AvaloniaFact]
    public async Task Closing_the_library_waits_for_the_reader()
    {
        using var f = new HostFixture();
        var shell = new ShellViewModel(AvaloniaUiDispatcher.Instance, new FakeDialogService(),
            new AppSettingsStore(Path.Combine(f.Tmp.Path, "settings.json")), f.Platform(), new FakeToastService())
        {
            OpenForTests = (r, p, ct) => LibraryHost.OpenAsync(r, f.Platform(), p, ct, f.Options()),
        };
        await shell.OpenLibraryAsync(new HostOpenRequest(f.Root, true));
        var page = Assert.IsType<LibraryPageViewModel>(shell.CurrentPage);
        var counts = page.Counts!;
        await SearchTestSupport.UntilAsync(() => counts.WhenIdle.IsCompleted, "the first reading");
        using var release = new ManualResetEventSlim();
        var inside = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        counts.Changed += _ =>
        {
            inside.TrySetResult();
            release.Wait(TimeSpan.FromSeconds(30));
        };
        counts.FilesChanged();
        await inside.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);

        var close = shell.CloseLibraryAsync();
        for (var i = 0; i < 20; i++)
        {
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            await Task.Delay(10, Ct);
        }

        Assert.False(close.IsCompleted);
        release.Set();
        await SearchTestSupport.UntilAsync(() =>
        {
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            return close.IsCompleted;
        }, "the library to close");
        await close;
        Assert.True(counts.WhenIdle.IsCompleted);
        shell.Dispose();
    }
}
