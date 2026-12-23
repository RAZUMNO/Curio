using System.Text.Json;
using Curio.App.Services;
using Curio.Core.Files;
using Curio.Core.Folders;
using Curio.Core.Jobs;
using Curio.Data.Import;
using Xunit;

namespace Curio.App.Tests;

/// <summary>A Recycle Bin that only answers about volumes, and records what it was asked.</summary>
internal sealed class FakeVolumeRecycleBin(RecycleVolumeState state) : IRecycleBin
{
    private readonly List<string> _probed = [];

    public IReadOnlyList<string> Probed
    {
        get
        {
            lock (_probed) return [.. _probed];
        }
    }

    public RecycleResult TryRecycle(string path) => RecycleResult.NoRecycleBin;

    public RecycleVolumeState ProbeVolume(string path)
    {
        lock (_probed) _probed.Add(path);
        return state;
    }
}

internal sealed class CountProgress : IProgress<int>
{
    private readonly List<int> _reports = [];

    public IReadOnlyList<int> Reports
    {
        get
        {
            lock (_reports) return [.. _reports];
        }
    }

    public void Report(int value)
    {
        lock (_reports) _reports.Add(value);
    }
}

public class ImportSourcesTests
{
    private static string Write(string root, string relative)
    {
        var path = Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, relative);
        return path;
    }

    private static Task<ImportScan> Scan(LibraryHost host, params string[] paths) =>
        new ImportSources(host).ScanAsync(paths, new CountProgress(), TestContext.Current.CancellationToken);

    private static string[] Placed(ImportScan scan) => [.. scan.Places.Select(p => p is null ? "-" : string.Join('/', p))];

    [Fact]
    public async Task A_chosen_folder_gives_each_file_its_place_below_it()
    {
        using var f = new HostFixture();
        await using var host = await f.OpenAsync(create: true);
        var art = Path.Combine(f.Tmp.Path, "one", "Art");
        Write(art, "top.png");
        Write(art, "Fate/a.png");
        Write(art, "Fate/b.png");
        var other = Path.Combine(f.Tmp.Path, "two", "Art");
        Write(other, "Fate/c.png");
        var loose = Write(f.Tmp.Path, "loose.png");

        var scan = await Scan(host, loose, art, other);

        Assert.True(scan.HasFolders);
        Assert.Equal(scan.Files.Count, scan.Places.Count);
        var places = scan.Files.Zip(Placed(scan)).ToDictionary(p => Path.GetFileName(p.First), p => p.Second);
        Assert.Equal(("-", "Art", "Art/Fate", "Art/Fate", "Art/Fate"),
            (places["loose.png"], places["top.png"], places["a.png"], places["b.png"], places["c.png"]));
        // One list per folder, not per file; two chosen folders of the same name share it.
        Assert.Single(scan.Places.Where(p => p is { Count: 2 }).Distinct(ReferenceEqualityComparer.Instance));
    }

    [Fact]
    public async Task Files_chosen_alone_give_no_folder()
    {
        using var f = new HostFixture();
        await using var host = await f.OpenAsync(create: true);
        var scan = await Scan(host, Write(f.Tmp.Path, "a.png"), Write(f.Tmp.Path, "b.png"));
        Assert.False(scan.HasFolders);
        Assert.Equal(["-", "-"], Placed(scan));
    }

    [Theory]
    [InlineData(@"D:\", "D")]
    [InlineData("D:", "D")]
    [InlineData("/home/me/Art/", "Art")]
    [InlineData("/", "Folder")]
    public void The_tree_starts_with_the_chosen_folders_own_name(string chosen, string name) =>
        Assert.Equal(name, ImportSources.TopName(chosen));

    [Fact]
    public async Task Mixed_files_and_folders_expand()
    {
        using var f = new HostFixture();
        await using var host = await f.OpenAsync(create: true);
        var src = Path.Combine(f.Tmp.Path, "src");
        var one = Write(f.Tmp.Path, "one.png");
        var hidden = Write(f.Tmp.Path, ".given.png");   // a file the user picked is kept as given
        var a = Write(src, "a.png");
        var b = Write(src, "sub/b.png");
        var progress = new CountProgress();

        var scan = await new ImportSources(host).ScanAsync([one, src, hidden], progress, TestContext.Current.CancellationToken);

        Assert.Equal([one, a, b, hidden], scan.Files);
        Assert.Equal(0, scan.InsideLibrary);
        Assert.Equal(0, scan.UnreadableFolders);
        Assert.Equal(4, progress.Reports[^1]);
    }

    [Fact]
    public async Task Duplicates_dropped()
    {
        using var f = new HostFixture();
        await using var host = await f.OpenAsync(create: true);
        var src = Path.Combine(f.Tmp.Path, "src");
        var a = Write(src, "a.png");

        var scan = await Scan(host, a, src, Path.Combine(src, ".", "a.png"), src + Path.DirectorySeparatorChar);

        Assert.Equal([a], scan.Files);
    }

    [Fact]
    public async Task Symbolic_link_given_as_a_file_is_refused()
    {
        using var f = new HostFixture();
        await using var host = await f.OpenAsync(create: true);
        var target = Write(f.Tmp.Path, "target.png");
        var link = Path.Combine(f.Tmp.Path, "link.png");
        try
        {
            File.CreateSymbolicLink(link, target);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Assert.Skip($"Links cannot be created here: {e.Message}");
        }

        var scan = await Scan(host, link);

        Assert.Empty(scan.Files);
        Assert.Equal(1, scan.SkippedLinks);
    }

    [Fact]
    public async Task Links_inside_a_dropped_folder_are_counted_and_not_followed()
    {
        using var f = new HostFixture();
        await using var host = await f.OpenAsync(create: true);
        var outside = Write(f.Tmp.Path, "elsewhere/secret.png");
        var picked = Path.Combine(f.Tmp.Path, "picked");
        var plain = Write(picked, "plain.png");
        try
        {
            File.CreateSymbolicLink(Path.Combine(picked, "file-link.png"), outside);
            Directory.CreateSymbolicLink(Path.Combine(picked, "folder-link"), Path.GetDirectoryName(outside)!);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Assert.Skip($"Links cannot be created here: {e.Message}");
        }

        var scan = await Scan(host, picked);

        Assert.Equal([plain], scan.Files);
        Assert.Equal(2, scan.SkippedLinks);
    }

    [Fact]
    public async Task Paths_inside_library_are_counted_and_dropped()
    {
        using var f = new HostFixture();
        await using var host = await f.OpenAsync(create: true);
        var stored = Write(f.FilesRoot, "ab/stored.png");
        var loose = Write(f.Root, "loose.png");
        var outside = Write(f.Tmp.Path, "outside.png");

        var direct = await Scan(host, stored, loose, outside);
        var folder = await Scan(host, Path.Combine(f.FilesRoot, "ab"));
        var parent = await Scan(host, f.Tmp.Path);

        Assert.Equal([outside], direct.Files);
        Assert.Equal(2, direct.InsideLibrary);
        Assert.Empty(folder.Files);
        Assert.Equal(1, folder.InsideLibrary);
        Assert.Equal([outside], parent.Files);   // the library inside a dropped folder is passed over
    }

    [Fact]
    public async Task Files_reached_through_a_link_into_the_library_are_dropped()
    {
        using var f = new HostFixture();
        await using var host = await f.OpenAsync(create: true);
        Write(f.FilesRoot, "ab/stored.png");
        var alias = Path.Combine(f.Tmp.Path, "alias");
        try
        {
            Directory.CreateSymbolicLink(alias, f.Root);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Assert.Skip($"Links cannot be created here: {e.Message}");
        }

        var scan = await Scan(host, Path.Combine(alias, "files", "ab", "stored.png"), Path.Combine(alias, "files"));

        Assert.Empty(scan.Files);
        Assert.True(scan.InsideLibrary > 0);
    }

    [Fact]
    public async Task Volume_states_counted_per_root()
    {
        using var f = new HostFixture();
        var bin = new FakeVolumeRecycleBin(RecycleVolumeState.TurnedOff);
        await using var host = await LibraryHost.OpenAsync(new HostOpenRequest(f.Root, true), f.Platform() with { RecycleBin = bin },
            new RecordingProgress(), TestContext.Current.CancellationToken, f.Options());
        var a = Write(f.Tmp.Path, "a.png");
        var b = Write(f.Tmp.Path, "sub/b.png");

        var scan = await Scan(host, a, b);

        Assert.Equal([Path.GetPathRoot(a)!], bin.Probed);
        Assert.Equal(1, Assert.Single(scan.VolumeStates).Value);
        Assert.Equal(RecycleVolumeState.TurnedOff, Assert.Single(scan.VolumeStates).Key);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Enqueue_makes_one_batch_with_payloads(bool deleteOriginals)
    {
        using var f = new HostFixture();
        await using var host = await f.OpenAsync(create: true);
        var a = Write(f.Tmp.Path, "a.png");
        var b = Write(f.Tmp.Path, "b.png");
        var sources = new ImportSources(host);

        var batch = await sources.EnqueueAsync(await Scan(host, a, b), deleteOriginals);

        var jobs = await host.Jobs.ListBatchAsync(batch);
        Assert.All(jobs, j => Assert.Equal(ImportPipeline.JobType, j.Type));
        Assert.Equal([new ImportJobPayload(a, "a.png", deleteOriginals), new ImportJobPayload(b, "b.png", deleteOriginals)],
            jobs.Select(j => JsonSerializer.Deserialize(j.Payload, JobJson.Default.ImportJobPayload)!));
        Assert.Equal([batch], await host.Jobs.ListOpenBatchIdsAsync());
    }

    [Fact]
    public async Task A_job_remembers_the_folder_moves_it_was_asked_under()
    {
        using var f = new HostFixture();
        await using var host = await f.OpenAsync(create: true);
        var ct = TestContext.Current.CancellationToken;
        var art = (await host.Folders.CreateAsync(null, "Art", ct)).Folder!.Value;
        Assert.Null((await host.Folders.RenameAsync(art, "Pictures", ct)).Refusal);

        var batch = await new ImportSources(host).EnqueueAsync(await Scan(host, Write(f.Tmp.Path, "a.png")), false, into: art);

        var job = Assert.Single(await host.Jobs.ListBatchAsync(batch));
        Assert.Equal(new FolderTarget(art, [], 1), JsonSerializer.Deserialize(job.Payload, JobJson.Default.ImportJobPayload)!.Folder);
    }

    [Theory]
    [InlineData("files_root_move_pending")]
    [InlineData("files_root_move_cleanup")]
    public async Task The_other_folder_of_an_unfinished_move_is_a_wall_too(string key)
    {
        using var f = new HostFixture();
        await using var host = await f.OpenAsync(create: true);
        var other = Path.Combine(f.Tmp.Path, "other-files-root");
        var inOther = Write(other, "ab/stored.png");
        var outside = Write(Path.Combine(f.Tmp.Path, "src"), "a.png");
        await host.Session.Db.Writer.RunAsync((c, tx) =>
        {
            using var cmd = c.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "INSERT OR REPLACE INTO settings(key, value) VALUES($k, $v)";
            cmd.Parameters.AddWithValue("$k", key);
            cmd.Parameters.AddWithValue("$v", other);
            return cmd.ExecuteNonQuery();
        }, TestContext.Current.CancellationToken);

        var scan = await Scan(host, inOther, other, outside);

        Assert.Equal([outside], scan.Files);
        Assert.Equal(1, scan.InsideLibrary);
    }
}
