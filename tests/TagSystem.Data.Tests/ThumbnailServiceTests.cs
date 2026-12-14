using System.Security.Cryptography;
using System.Text.Json;
using TagSystem.Core.Hashing;
using TagSystem.Core.Import;
using TagSystem.Core.Jobs;
using TagSystem.Core.Thumbs;
using TagSystem.Data.Library;
using TagSystem.Data.Maintenance;
using TagSystem.Data.Repositories;
using TagSystem.Data.Sql;
using TagSystem.Data.Thumbs;
using TagSystem.Media.Files;
using TagSystem.Media.Imaging;

namespace TagSystem.Data.Tests;

/// <summary>Renders a tiny fake thumbnail per call, counting calls; <see cref="Hold"/> keeps every render waiting.</summary>
public sealed class CountingMaker : IThumbnailMaker
{
    private readonly List<(string Path, FileType Type, int MaxSide, long? AtMs)> _calls = [];

    public TaskCompletionSource? Hold { get; set; }

    /// <summary>Runs after each call is recorded (before the hold), with the number of calls so far.</summary>
    public Action<int>? OnCall { get; set; }

    public IReadOnlyList<(string Path, FileType Type, int MaxSide, long? AtMs)> Calls
    {
        get
        {
            lock (_calls) return [.. _calls];
        }
    }

    public async Task<EncodedThumb?> MakeAsync(string path, FileType type, int maxSide, long? atMs, CancellationToken ct)
    {
        int n;
        lock (_calls)
        {
            _calls.Add((path, type, maxSide, atMs));
            n = _calls.Count;
        }

        OnCall?.Invoke(n);
        if (Hold is { } hold) await hold.Task.WaitAsync(ct);
        ct.ThrowIfCancellationRequested();
        return new EncodedThumb([(byte)n, 7, 7], maxSide, maxSide / 2);
    }
}

public class ThumbnailServiceTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class ListProgress : IProgress<double>
    {
        public List<double> Values { get; } = [];
        public void Report(double value)
        {
            lock (Values) Values.Add(value);
        }
    }

    private static Task<LibrarySession> NewSession(TempDir tmp) =>
        LibrarySession.CreateAsync(tmp.File("lib"), new FakeClock(1_000), new FileStore());

    /// <summary>Adds a file row and puts <paramref name="bytes"/> where its status says.</summary>
    private static async Task<(long Id, Hash256 Sha)> AddFileAsync(LibrarySession s, byte[] bytes, string mime = "image/png", string ext = "png",
        string status = "inbox", DecodeState state = DecodeState.Ok)
    {
        var sha = Hash256.FromBytes(SHA256.HashData(bytes));
        var file = new NewFile(sha, Md5Hash.FromBytes(MD5.HashData(bytes)), ext, bytes.Length, mime, 64, 48, null, null, null, null, null, null, state, 1, null);
        var id = await s.Db.Writer.RunAsync((c, tx) =>
        {
            var newId = FilesRepository.Insert(c, tx, file, 1);
            if (status == "trashed") FilesRepository.SetStatus(c, tx, newId, "trashed", "inbox", 1, 1);
            return newId;
        }, Ct);
        var path = status == "trashed" ? s.Layout.TrashPath(sha, ext) : s.Layout.StoredPath(sha, ext);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllBytesAsync(path, bytes, Ct);
        return (id, sha);
    }

    private static byte[] Png(int w, int h, int seed)
    {
        using var img = PipelineFixture.Photoish(w, h, seed);
        return img.WriteToBuffer(".png");
    }

    private static Task SetThumbTimeAsync(LibrarySession s, long id, long? ms) =>
        s.Db.Writer.RunAsync((c, tx) => c.Cmd("UPDATE files SET thumb_time_ms=$t WHERE id=$id", tx).P("$t", ms).P("$id", id).RunNonQuery(), Ct);

    private static ThumbnailMaker RealMaker(LibrarySession s) => new(new DecodeMemoryGate(), new QuarantineMarkers(s.Layout, s.Files));

    [Fact]
    public async Task Returns_stored_when_key_matches()
    {
        using var tmp = new TempDir();
        await using var s = await NewSession(tmp);
        var maker = new CountingMaker();
        var svc = new ThumbnailService(s, maker);
        var (id, sha) = await AddFileAsync(s, [1, 2, 3]);
        await s.Thumbs.PutAsync(id, ThumbKind.T256, new EncodedThumb([42], 9, 8), ThumbSpec.SourceKey(sha, null));

        var t = await svc.GetAsync(id, ThumbKind.T256, Ct);

        Assert.NotNull(t);
        Assert.Equal([42], t.Data);
        Assert.Equal((9, 8), (t.Width, t.Height));
        Assert.Empty(maker.Calls);
    }

    [Fact]
    public async Task Regenerates_when_missing_or_stale()
    {
        using var tmp = new TempDir();
        await using var s = await NewSession(tmp);
        var svc = new ThumbnailService(s, RealMaker(s));
        var (id, sha) = await AddFileAsync(s, Png(1000, 600, 3));

        var small = await svc.GetAsync(id, ThumbKind.T256, Ct);
        Assert.NotNull(small);
        Assert.Equal((256, 154), (small.Width, small.Height));
        Assert.Equal("RIFF", System.Text.Encoding.ASCII.GetString(small.Data, 0, 4));
        var row = s.Thumbs.Get(id, ThumbKind.T256)!;
        Assert.Equal(ThumbSpec.SourceKey(sha, null), row.SourceKey);
        Assert.Equal(small.Data, row.Data);

        var large = await svc.GetAsync(id, ThumbKind.T768, Ct);
        Assert.Equal((768, 461), (large!.Width, large.Height));
        Assert.NotNull(s.Thumbs.Get(id, ThumbKind.T768));

        // A stale row (another generator version, other bytes) is made again.
        await s.Thumbs.PutAsync(id, ThumbKind.T256, new EncodedThumb([1], 1, 1), "stale-key");
        var again = await svc.GetAsync(id, ThumbKind.T256, Ct);
        Assert.Equal((256, 154), (again!.Width, again.Height));
        Assert.Equal(ThumbSpec.SourceKey(sha, null), s.Thumbs.Get(id, ThumbKind.T256)!.SourceKey);
    }

    [Fact]
    public async Task Render_passes_the_stored_type_and_thumbnail_time()
    {
        using var tmp = new TempDir();
        await using var s = await NewSession(tmp);
        var maker = new CountingMaker();
        var svc = new ThumbnailService(s, maker);
        var (video, vsha) = await AddFileAsync(s, [5, 5, 5], "video/mp4", "mp4");
        var (svg, _) = await AddFileAsync(s, [6, 6, 6], "image/svg+xml", "svg");
        await SetThumbTimeAsync(s, video, 1234);

        await svc.GetAsync(video, ThumbKind.T768, Ct);
        await svc.GetAsync(svg, ThumbKind.T256, Ct);

        Assert.Equal(2, maker.Calls.Count);
        Assert.Equal((s.Layout.StoredPath(vsha, "mp4"), new FileType("video/mp4", "mp4", MediaKind.Video), 768, (long?)1234),
            maker.Calls[0]);
        Assert.Equal((new FileType("image/svg+xml", "svg", MediaKind.Vector), 256, (long?)null), (maker.Calls[1].Type, maker.Calls[1].MaxSide, maker.Calls[1].AtMs));
        Assert.Equal(ThumbSpec.SourceKey(vsha, 1234), s.Thumbs.Get(video, ThumbKind.T768)!.SourceKey);
    }

    [Fact]
    public async Task Concurrent_requests_render_once()
    {
        using var tmp = new TempDir();
        await using var s = await NewSession(tmp);
        var maker = new CountingMaker { Hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously) };
        var svc = new ThumbnailService(s, maker);
        var (id, _) = await AddFileAsync(s, [1, 2, 3]);

        var requests = Enumerable.Range(0, 8).Select(_ => Task.Run(() => svc.GetAsync(id, ThumbKind.T768, Ct), Ct)).ToList();
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (maker.Calls.Count == 0 && DateTime.UtcNow < deadline) await Task.Delay(10, Ct);
        await Task.Delay(100, Ct);   // the other requests arrive while the render is held
        maker.Hold.SetResult();
        var results = await Task.WhenAll(requests);

        Assert.Single(maker.Calls);
        Assert.All(results, r => Assert.Equal([1, 7, 7], r!.Data));

        // Once it is done the next request is served from the store.
        await svc.GetAsync(id, ThumbKind.T768, Ct);
        Assert.Single(maker.Calls);
    }

    [Fact]
    public async Task A_cancelled_waiter_does_not_cancel_the_render_for_the_others()
    {
        using var tmp = new TempDir();
        await using var s = await NewSession(tmp);
        var maker = new CountingMaker { Hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously) };
        var svc = new ThumbnailService(s, maker);
        var (id, _) = await AddFileAsync(s, [1, 2, 3]);

        using var cts = new CancellationTokenSource();
        var first = svc.GetAsync(id, ThumbKind.T256, cts.Token);
        var second = svc.GetAsync(id, ThumbKind.T256, Ct);
        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        maker.Hold.SetResult();

        Assert.NotNull(await second);
        Assert.Single(maker.Calls);
    }

    [Fact]
    public async Task A_render_whose_waiters_all_cancelled_is_cancelled()
    {
        using var tmp = new TempDir();
        await using var s = await NewSession(tmp);
        var maker = new CountingMaker { Hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously) };
        var svc = new ThumbnailService(s, maker);
        var (id, _) = await AddFileAsync(s, [1, 2, 3]);

        using var cts = new CancellationTokenSource();
        var first = svc.GetAsync(id, ThumbKind.T256, cts.Token);
        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);

        // The cancelled render stored nothing; a new request renders again.
        maker.Hold = null;
        Assert.NotNull(await svc.GetAsync(id, ThumbKind.T256, Ct));
        Assert.Equal(2, maker.Calls.Count);
    }

    [Fact]
    public async Task Trashed_file_renders_from_trash()
    {
        using var tmp = new TempDir();
        await using var s = await NewSession(tmp);
        var maker = new CountingMaker();
        var svc = new ThumbnailService(s, maker);
        var (id, sha) = await AddFileAsync(s, [1, 2, 3], status: "trashed");

        Assert.NotNull(await svc.GetAsync(id, ThumbKind.T256, Ct));
        Assert.Equal(s.Layout.TrashPath(sha, "png"), maker.Calls.Single().Path);
    }

    [Fact]
    public async Task Missing_file_returns_null()
    {
        using var tmp = new TempDir();
        await using var s = await NewSession(tmp);
        var maker = new CountingMaker();
        var svc = new ThumbnailService(s, maker);
        var (id, sha) = await AddFileAsync(s, [1, 2, 3]);
        File.Delete(s.Layout.StoredPath(sha, "png"));
        var (trashed, tsha) = await AddFileAsync(s, [4, 5, 6], status: "trashed");
        File.Delete(s.Layout.TrashPath(tsha, "png"));

        Assert.Null(await svc.GetAsync(id, ThumbKind.T256, Ct));
        Assert.Null(await svc.GetAsync(trashed, ThumbKind.T768, Ct));
        Assert.Null(await svc.GetAsync(9999, ThumbKind.T256, Ct));   // no such row (purged)
        Assert.Empty(maker.Calls);
    }

    [Theory]
    [InlineData(DecodeState.Unsupported)]
    [InlineData(DecodeState.Quarantined)]
    public async Task Unsupported_file_returns_null(DecodeState state)
    {
        using var tmp = new TempDir();
        await using var s = await NewSession(tmp);
        var maker = new CountingMaker();
        var svc = new ThumbnailService(s, maker);
        var (id, _) = await AddFileAsync(s, [1, 2, 3], state: state);

        Assert.Null(await svc.GetAsync(id, ThumbKind.T256, Ct));
        Assert.Null(await svc.GetAsync(id, ThumbKind.T768, Ct));
        Assert.Empty(maker.Calls);
    }

    [Fact]
    public async Task Loops_are_served_from_the_store_and_not_rendered_yet()
    {
        using var tmp = new TempDir();
        await using var s = await NewSession(tmp);
        var maker = new CountingMaker();
        var svc = new ThumbnailService(s, maker);
        var (id, sha) = await AddFileAsync(s, [1, 2, 3], "image/gif", "gif");

        Assert.Null(await svc.GetAsync(id, ThumbKind.Loop, Ct));
        await s.Thumbs.PutAsync(id, ThumbKind.Loop, new EncodedThumb([3], 1, 1), ThumbSpec.SourceKey(sha, null));
        Assert.Equal([3], (await svc.GetAsync(id, ThumbKind.Loop, Ct))!.Data);
        Assert.Empty(maker.Calls);
    }

    [Fact]
    public async Task Invalidate_changes_key_for_t256_and_t768_not_loop()
    {
        using var tmp = new TempDir();
        await using var s = await NewSession(tmp);
        var maker = new CountingMaker();
        var svc = new ThumbnailService(s, maker);
        var (id, sha) = await AddFileAsync(s, [1, 2, 3], "video/mp4", "mp4");
        await svc.GetAsync(id, ThumbKind.T256, Ct);
        await svc.GetAsync(id, ThumbKind.T768, Ct);
        await s.Thumbs.PutAsync(id, ThumbKind.Loop, new EncodedThumb([3], 1, 1), ThumbSpec.SourceKey(sha, null));
        Assert.Equal(2, maker.Calls.Count);

        // "Make a thumbnail" stores a new time, then invalidates.
        await SetThumbTimeAsync(s, id, 5000);
        await svc.InvalidateAsync(id);
        Assert.Null(s.Thumbs.Get(id, ThumbKind.T256));
        Assert.Null(s.Thumbs.Get(id, ThumbKind.T768));
        Assert.NotNull(s.Thumbs.Get(id, ThumbKind.Loop));

        await svc.GetAsync(id, ThumbKind.T256, Ct);
        await svc.GetAsync(id, ThumbKind.T768, Ct);
        Assert.NotNull(await svc.GetAsync(id, ThumbKind.Loop, Ct));
        Assert.Equal(4, maker.Calls.Count);
        Assert.Equal([5000L, 5000L], maker.Calls.Skip(2).Select(c => c.AtMs!.Value));
        Assert.Equal(ThumbSpec.SourceKey(sha, 5000), s.Thumbs.Get(id, ThumbKind.T256)!.SourceKey);

        // A new time without an invalidate also makes the stored t256/t768 stale, but not the loop.
        await SetThumbTimeAsync(s, id, 7000);
        await svc.GetAsync(id, ThumbKind.T256, Ct);
        await svc.GetAsync(id, ThumbKind.T768, Ct);
        await svc.GetAsync(id, ThumbKind.Loop, Ct);
        Assert.Equal(6, maker.Calls.Count);
    }

    [Fact]
    public async Task Cached_thumbnails_are_evicted_to_the_cap_after_a_put()
    {
        using var tmp = new TempDir();
        await using var s = await NewSession(tmp);
        var svc = new ThumbnailService(s, new CountingMaker()) { CapBytes = () => 7 };   // each fake thumbnail is 3 bytes
        var ids = new List<long>();
        for (var i = 0; i < 3; i++)
        {
            var (id, _) = await AddFileAsync(s, [(byte)i, 9, 9]);
            ids.Add(id);
            ((FakeClock)s.Clock).NowMs += 10;
            await svc.GetAsync(id, ThumbKind.T768, Ct);
            await svc.GetAsync(id, ThumbKind.T256, Ct);
        }

        Assert.Null(s.Thumbs.Get(ids[0], ThumbKind.T768));
        Assert.NotNull(s.Thumbs.Get(ids[1], ThumbKind.T768));
        Assert.NotNull(s.Thumbs.Get(ids[2], ThumbKind.T768));
        Assert.All(ids, id => Assert.NotNull(s.Thumbs.Get(id, ThumbKind.T256)));
        Assert.Equal(6L, s.Thumbs.CachedBytes);
    }

    [Fact]
    public async Task The_cap_comes_from_the_library_settings()
    {
        using var tmp = new TempDir();
        await using var s = await NewSession(tmp);
        await s.SaveSettingsAsync(s.Settings with { ThumbCacheCapBytes = 300L << 20 });
        var svc = new ThumbnailService(s, new CountingMaker());
        Assert.Equal(300L << 20, svc.CapBytes());
    }

    [Fact]
    public async Task Render_staged_renders_in_memory_only()
    {
        using var tmp = new TempDir();
        await using var s = await NewSession(tmp);
        var maker = new CountingMaker();
        var svc = new ThumbnailService(s, maker);
        var staged = Path.Combine(s.Layout.StagingDir, "x.png");
        var type = new FileType("image/png", "png", MediaKind.Image);

        var t = await svc.RenderStagedAsync(staged, type, 768, Ct);

        Assert.NotNull(t);
        Assert.Equal((staged, type, 768, (long?)null), maker.Calls.Single());
        using var c = s.Thumbs.Db.OpenReader();
        Assert.Equal(0L, (long)c.Cmd("SELECT count(*) FROM thumbs").RunScalar()!);
    }

    private static JobRecord RebuildJob(long id, int attempts, long afterId = 0) =>
        new(id, ThumbnailService.RebuildJobType, JsonSerializer.Serialize(new ThumbRebuildPayload(afterId), JobJson.Default.ThumbRebuildPayload),
            JobState.Running, null, 0, attempts, null, null);

    [Fact]
    public async Task Rebuild_regenerates_and_resumes()
    {
        using var tmp = new TempDir();
        await using var s = await NewSession(tmp);
        var maker = new CountingMaker();
        var svc = new ThumbnailService(s, maker) { RebuildSlice = 2 };
        var ids = new List<long>();
        for (var i = 0; i < 5; i++) ids.Add((await AddFileAsync(s, [(byte)i, 1, 1], status: i == 3 ? "trashed" : "inbox")).Id);
        var (unsupported, _) = await AddFileAsync(s, [9, 9, 9], state: DecodeState.Unsupported);
        // Old thumbnails, including a cached one, are cleared by a fresh rebuild.
        await s.Thumbs.PutAsync(ids[0], ThumbKind.T256, new EncodedThumb([200], 1, 1), "old");
        await s.Thumbs.PutAsync(ids[0], ThumbKind.T768, new EncodedThumb([200], 1, 1), "old");
        await s.Thumbs.PutAsync(unsupported, ThumbKind.T256, new EncodedThumb([200], 1, 1), "old");

        // The first run stops (the app closes) during the third render: slice 1 (ids 0 and 1) is finished.
        using var cts = new CancellationTokenSource();
        maker.OnCall = n =>
        {
            if (n != 3) return;
            cts.Cancel();
            throw new OperationCanceledException(cts.Token);
        };
        var progress = new ListProgress();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => svc.AsRebuildHandler()(RebuildJob(77, 1), progress, cts.Token));
        Assert.Equal(3, maker.Calls.Count);
        Assert.Null(s.Thumbs.Get(ids[0], ThumbKind.T768));
        Assert.Null(s.Thumbs.Get(unsupported, ThumbKind.T256));
        Assert.Equal(((byte)1, (byte)2), (s.Thumbs.Get(ids[0], ThumbKind.T256)!.Data[0], s.Thumbs.Get(ids[1], ThumbKind.T256)!.Data[0]));
        Assert.Null(s.Thumbs.Get(ids[2], ThumbKind.T256));
        Assert.Equal([0.33], progress.Values.Select(v => Math.Round(v, 2)));   // 2 of 6 files

        // After a restart the same job resumes after the last finished id, without clearing again.
        maker.OnCall = null;
        progress = new ListProgress();
        Assert.Null(await svc.AsRebuildHandler()(RebuildJob(77, 2), progress, Ct));
        Assert.Equal(6, maker.Calls.Count);   // ids 2, 3 (from the Trash) and 4; the unsupported file is not rendered
        Assert.Equal(s.Layout.TrashPath(Hash256.FromBytes(SHA256.HashData(new byte[] { 3, 1, 1 })), "png"), maker.Calls[4].Path);
        Assert.All(ids, id => Assert.NotNull(s.Thumbs.Get(id, ThumbKind.T256)));
        Assert.Equal(1.0, progress.Values[^1]);
        Assert.True(progress.Values.SequenceEqual(progress.Values.Order()));

        // Done: a new rebuild job starts over with a clear.
        Assert.Null(await svc.AsRebuildHandler()(RebuildJob(78, 1), new ListProgress(), Ct));
        Assert.Equal(11, maker.Calls.Count);
    }

    [Fact]
    public async Task A_new_rebuild_job_does_not_resume_an_older_unfinished_one()
    {
        using var tmp = new TempDir();
        await using var s = await NewSession(tmp);
        var maker = new CountingMaker();
        var svc = new ThumbnailService(s, maker) { RebuildSlice = 1 };
        for (var i = 0; i < 3; i++) await AddFileAsync(s, [(byte)i, 1, 1]);
        using var cts = new CancellationTokenSource();
        maker.OnCall = n =>
        {
            if (n != 2) return;
            cts.Cancel();
            throw new OperationCanceledException(cts.Token);
        };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => svc.AsRebuildHandler()(RebuildJob(5, 1), new ListProgress(), cts.Token));

        maker.OnCall = null;
        Assert.Null(await svc.AsRebuildHandler()(RebuildJob(6, 1), new ListProgress(), Ct));
        Assert.Equal(5, maker.Calls.Count);   // 2 from the stopped job, then all 3 again
    }
}
