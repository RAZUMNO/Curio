using System.Security.Cryptography;
using System.Text.Json;
using Curio.Core.Hashing;
using Curio.Core.Import;
using Curio.Core.Jobs;
using Curio.Core.Thumbs;
using Curio.Data.Library;
using Curio.Data.Maintenance;
using Curio.Data.Repositories;
using Curio.Data.Sql;
using Curio.Data.Thumbs;
using Curio.Media.Files;
using Curio.Media.Imaging;
using Curio.TestSupport;

namespace Curio.Data.Tests;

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

        var hold = Hold;   // before the call is announced: a test may change it once it heard of this one
        OnCall?.Invoke(n);
        if (hold is not null) await hold.Task.WaitAsync(ct);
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
    public async Task A_stored_only_read_gives_the_current_thumbnail_and_renders_nothing()
    {
        using var tmp = new TempDir();
        await using var s = await NewSession(tmp);
        var maker = new CountingMaker();
        var svc = new ThumbnailService(s, maker);
        var (id, sha) = await AddFileAsync(s, [1, 2, 3]);

        Assert.Null(svc.GetStored(id, ThumbKind.T256));
        await s.Thumbs.PutAsync(id, ThumbKind.T256, new EncodedThumb([1], 1, 1), "stale-key");
        Assert.Null(svc.GetStored(id, ThumbKind.T256));
        await s.Thumbs.PutAsync(id, ThumbKind.T256, new EncodedThumb([42], 9, 8), ThumbSpec.SourceKey(sha, null));

        Assert.Equal([42], svc.GetStored(id, ThumbKind.T256)!.Data);
        Assert.Null(svc.GetStored(id + 1, ThumbKind.T256));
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

    // Task 6 fix round 1, I2: a maker that gives nothing now (an SVG with no free render slot) is asked again next time:
    // the service stores and remembers nothing for it.
    [Fact]
    public async Task A_render_that_gives_nothing_is_tried_again_on_the_next_request()
    {
        using var tmp = new TempDir();
        await using var s = await NewSession(tmp);
        var maker = new NothingFirstMaker();
        var svc = new ThumbnailService(s, maker);
        var (id, _) = await AddFileAsync(s, [1, 2, 3], "image/svg+xml", "svg");

        Assert.Null(await svc.GetAsync(id, ThumbKind.T768, Ct));
        Assert.Null(s.Thumbs.Get(id, ThumbKind.T768));
        var later = await svc.GetAsync(id, ThumbKind.T768, Ct);

        Assert.NotNull(later);
        Assert.Equal(2, maker.Calls);
        Assert.NotNull(s.Thumbs.Get(id, ThumbKind.T768));
    }

    private sealed class NothingFirstMaker : IThumbnailMaker
    {
        private int _calls;
        public int Calls => Volatile.Read(ref _calls);

        public Task<EncodedThumb?> MakeAsync(string path, FileType type, int maxSide, long? atMs, CancellationToken ct) =>
            Task.FromResult(Interlocked.Increment(ref _calls) == 1 ? null : new EncodedThumb([9], maxSide, maxSide));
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
    public async Task Without_a_loop_maker_loops_are_only_served_from_the_store()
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
    public async Task Loop_regenerates_when_missing()
    {
        using var tmp = new TempDir();
        await using var s = await NewSession(tmp);
        var loops = new CountingLoopMaker();
        var stills = new CountingMaker();
        var svc = new ThumbnailService(s, stills, loops);
        var (id, sha) = await AddFileAsync(s, [1, 2, 3], "video/mp4", "mp4");
        await s.Db.Writer.RunAsync((c, tx) => c.Cmd("UPDATE files SET frame_count=90, duration_ms=3000 WHERE id=$id", tx).P("$id", id).RunNonQuery(), Ct);

        var loop = await svc.GetAsync(id, ThumbKind.Loop, Ct);

        Assert.Equal([1, 9], loop!.Data);
        var call = Assert.Single(loops.Calls);
        Assert.Equal((s.Layout.StoredPath(sha, "mp4"), new FileType("video/mp4", "mp4", MediaKind.Video), (int?)90, (long?)3000), call);
        Assert.Equal(ThumbSpec.SourceKey(sha, null), s.Thumbs.Get(id, ThumbKind.Loop)!.SourceKey);
        await svc.GetAsync(id, ThumbKind.Loop, Ct);
        Assert.Single(loops.Calls);

        await s.Thumbs.ClearAsync();
        Assert.NotNull(await svc.GetAsync(id, ThumbKind.Loop, Ct));
        Assert.Equal(2, loops.Calls.Count);
        Assert.Empty(stills.Calls);
    }

    [Fact]
    public async Task Loop_source_key_ignores_thumb_time()
    {
        using var tmp = new TempDir();
        await using var s = await NewSession(tmp);
        var loops = new CountingLoopMaker();
        var svc = new ThumbnailService(s, new CountingMaker(), loops);
        var (id, sha) = await AddFileAsync(s, [1, 2, 3], "video/mp4", "mp4");
        await svc.GetAsync(id, ThumbKind.Loop, Ct);

        await SetThumbTimeAsync(s, id, 5000);
        await svc.InvalidateAsync(id, Ct);
        await svc.GetAsync(id, ThumbKind.Loop, Ct);

        Assert.Single(loops.Calls);
        Assert.Equal(ThumbSpec.SourceKey(sha, null), s.Thumbs.Get(id, ThumbKind.Loop)!.SourceKey);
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
        await svc.InvalidateAsync(id, Ct);
        Assert.Equal(ThumbSpec.SourceKey(sha, 5000), s.Thumbs.Get(id, ThumbKind.T256)!.SourceKey);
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
    public async Task Invalidate_regenerates_t256_with_new_key_and_drops_t768()
    {
        using var tmp = new TempDir();
        await using var s = await NewSession(tmp);
        var maker = new CountingMaker();
        await using var svc = new ThumbnailService(s, maker);
        var (id, sha) = await AddFileAsync(s, [1, 2, 3], "video/mp4", "mp4");
        await svc.GetAsync(id, ThumbKind.T256, Ct);
        await svc.GetAsync(id, ThumbKind.T768, Ct);

        await SetThumbTimeAsync(s, id, 5000);
        await svc.InvalidateAsync(id, Ct);

        var row = s.Thumbs.Get(id, ThumbKind.T256)!;
        Assert.Equal(ThumbSpec.SourceKey(sha, 5000), row.SourceKey);
        Assert.Equal(3, row.Data[0]);                                   // the third render
        Assert.Null(s.Thumbs.Get(id, ThumbKind.T768));
        Assert.Equal((ThumbSpec.SmallSide, 5000L), (maker.Calls[^1].MaxSide, maker.Calls[^1].AtMs!.Value));
    }

    [Fact]
    public async Task A_render_of_the_old_time_that_ends_late_does_not_overwrite_the_new_one()
    {
        using var tmp = new TempDir();
        await using var s = await NewSession(tmp);
        var maker = new CountingMaker { Hold = new TaskCompletionSource() };
        var started = new TaskCompletionSource();
        maker.OnCall = n => { if (n == 1) started.TrySetResult(); };
        await using var svc = new ThumbnailService(s, maker);
        var (id, sha) = await AddFileAsync(s, [1, 2, 3], "video/mp4", "mp4");
        var old = svc.GetAsync(id, ThumbKind.T256, Ct);
        await started.Task.WaitAsync(Ct);
        var release = maker.Hold;
        maker.Hold = null;

        await svc.ChooseThumbTimeAsync(id, 5000, Ct);
        release.SetResult();
        await old;

        Assert.Equal(ThumbSpec.SourceKey(sha, 5000), s.Thumbs.Get(id, ThumbKind.T256)!.SourceKey);
    }

    [Fact]
    public async Task Choosing_a_time_is_refused_while_a_move_holds_the_files()
    {
        using var tmp = new TempDir();
        await using var s = await NewSession(tmp);
        await using var svc = new ThumbnailService(s, new CountingMaker());
        var (id, _) = await AddFileAsync(s, [1, 2, 3], "video/mp4", "mp4");

        using (await s.Maintenance.EnterExclusiveAsync(Ct))
        {
            await Assert.ThrowsAsync<LibraryBusyException>(() => svc.ChooseThumbTimeAsync(id, 5000, Ct));
            Assert.Null(await svc.RenderPreviewAsync(id, 0, Ct));
        }

        using var c = s.Db.OpenReader();
        Assert.Null(FilesRepository.GetThumbSource(c, null, id)!.ThumbTimeMs);
    }

    [Fact]
    public async Task Choice_and_preview_of_a_video_use_the_stored_values_and_the_chosen_time()
    {
        using var tmp = new TempDir();
        await using var s = await NewSession(tmp);
        var maker = new CountingMaker();
        await using var svc = new ThumbnailService(s, maker);
        var (id, _) = await AddFileAsync(s, [1, 2, 3], "video/mp4", "mp4");
        await SetThumbTimeAsync(s, id, 1234);

        var choice = (await svc.GetChoiceAsync(id, Ct))!;
        Assert.False(choice.IsAnimation);
        Assert.Equal(1234, choice.ThumbTimeMs);
        Assert.NotNull(await svc.RenderPreviewAsync(id, 800, Ct));
        Assert.Equal((ThumbSpec.LargeSide, 800L), (maker.Calls[^1].MaxSide, maker.Calls[^1].AtMs!.Value));
        Assert.Null(s.Thumbs.Get(id, ThumbKind.T768));                  // a preview is not stored

        var (quarantined, _) = await AddFileAsync(s, [9, 9], "video/mp4", "mp4", state: DecodeState.Quarantined);
        Assert.Null(await svc.GetChoiceAsync(quarantined, Ct));
        Assert.Null(await svc.RenderPreviewAsync(quarantined, 0, Ct));
        Assert.Single(maker.Calls);
    }

    [Theory]
    [InlineData("maker")]
    [InlineData("thumbs.db")]
    public async Task A_chosen_time_stands_when_the_new_thumbnail_cannot_be_made_or_stored(string broken)
    {
        using var tmp = new TempDir();
        await using var s = await NewSession(tmp);
        var maker = new CountingMaker();
        await using var svc = new ThumbnailService(s, maker);
        var (id, _) = await AddFileAsync(s, [1, 2, 3], "video/mp4", "mp4");
        if (broken == "maker") maker.OnCall = _ => throw new InvalidOperationException("decoder fault");
        else await s.Thumbs.DisposeAsync();

        await svc.ChooseThumbTimeAsync(id, 5000, Ct);

        using var c = s.Db.OpenReader();
        Assert.Equal(5000L, FilesRepository.GetThumbSource(c, null, id)!.ThumbTimeMs);
    }

    [Fact]
    public async Task A_time_is_not_chosen_for_a_file_that_cannot_be_read_any_more()
    {
        using var tmp = new TempDir();
        await using var s = await NewSession(tmp);
        await using var svc = new ThumbnailService(s, new CountingMaker());
        var (id, sha) = await AddFileAsync(s, [1, 2, 3], "video/mp4", "mp4");
        await svc.GetAsync(id, ThumbKind.T256, Ct);
        File.Delete(s.Layout.StoredPath(sha, "mp4"));

        await Assert.ThrowsAsync<FileNotFoundException>(() => svc.ChooseThumbTimeAsync(id, 5000, Ct));
        await Assert.ThrowsAsync<FileNotFoundException>(() => svc.ChooseThumbTimeAsync(id + 100, 5000, Ct));

        Assert.NotNull(s.Thumbs.Get(id, ThumbKind.T256));   // the one that shows stays
        using var c = s.Db.OpenReader();
        Assert.Null(FilesRepository.GetThumbSource(c, null, id)!.ThumbTimeMs);
    }

    [Fact]
    public async Task A_time_chosen_while_a_loop_renders_leaves_the_loop_current()
    {
        using var tmp = new TempDir();
        await using var s = await NewSession(tmp);
        var loops = new HeldLoopMaker();
        await using var svc = new ThumbnailService(s, new CountingMaker(), loops);
        var (id, sha) = await AddFileAsync(s, [1, 2, 3], "video/mp4", "mp4");
        var render = svc.GetAsync(id, ThumbKind.Loop, Ct);
        await loops.Started.Task.WaitAsync(Ct);

        await svc.ChooseThumbTimeAsync(id, 5000, Ct);
        loops.Release.SetResult();
        await render;

        Assert.Equal(ThumbSpec.SourceKey(sha, null), s.Thumbs.Get(id, ThumbKind.Loop)!.SourceKey);
        Assert.NotNull(await svc.GetAsync(id, ThumbKind.Loop, Ct));
        Assert.Equal(1, loops.Calls);
    }

    private sealed class HeldLoopMaker : IPreviewLoopMaker
    {
        public TaskCompletionSource Started { get; } = new();
        public TaskCompletionSource Release { get; } = new();
        public int Calls { get; private set; }

        public async Task<EncodedThumb?> MakeAsync(string path, FileType type, int? frameCount, long? durationMs, CancellationToken ct)
        {
            Calls++;
            Started.TrySetResult();
            await Release.Task.WaitAsync(ct);
            return new EncodedThumb([1, 9], 4, 4);
        }

        public bool LacksDecoder(string path, FileType type) => false;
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
    public async Task Eviction_goes_down_to_nine_tenths_of_the_cap()
    {
        using var tmp = new TempDir();
        await using var s = await NewSession(tmp);
        var svc = new ThumbnailService(s, new CountingMaker()) { CapBytes = () => 30 };   // each fake thumbnail is 3 bytes
        var ids = new List<long>();
        for (var i = 0; i < 11; i++)
        {
            var (id, _) = await AddFileAsync(s, [(byte)i, 8, 8]);
            ids.Add(id);
            ((FakeClock)s.Clock).NowMs += 10;
            await svc.GetAsync(id, ThumbKind.T768, Ct);
        }

        // 33 bytes > 30: evicted down to 27, the two oldest go, so the next put does not evict again at once.
        Assert.Equal(27L, s.Thumbs.CachedBytes);
        Assert.Null(s.Thumbs.Get(ids[0], ThumbKind.T768));
        Assert.Null(s.Thumbs.Get(ids[1], ThumbKind.T768));
        Assert.All(ids.Skip(2), id => Assert.NotNull(s.Thumbs.Get(id, ThumbKind.T768)));
    }

    [Theory]
    [InlineData(30L, 3L)]
    [InlineData(256L << 20, (256L << 20) / 10)]
    [InlineData(320L << 20, 32L << 20)]
    [InlineData(2L << 30, 32L << 20)]   // the default cap: a trim at the cap stays under the 64 MB that starts a vacuum
    public void Eviction_margin_is_a_tenth_of_the_cap_at_most_32_MB(long cap, long margin) =>
        Assert.Equal(margin, ThumbnailService.EvictionMargin(cap));

    [Fact]
    public async Task A_damaged_thumbs_db_read_is_a_miss_and_the_thumbnail_is_rendered()
    {
        using var tmp = new TempDir();
        long id;
        await using (var s = await NewSession(tmp))
        {
            (id, var sha) = await AddFileAsync(s, [1, 2, 3]);
            await s.Thumbs.PutAsync(id, ThumbKind.T256, new EncodedThumb([42], 9, 8), ThumbSpec.SourceKey(sha, null));
        }

        // Pages of the thumbs table and its key index are overwritten; the file still opens (page 1 and the totals are intact).
        var thumbsDb = Path.Combine(tmp.File("lib"), "thumbs.db");
        LibrarySessionTests.OverwriteTablePages(thumbsDb, "thumbs");
        await using var again = await LibrarySession.OpenAsync(tmp.File("lib"), new FakeClock(1_000), new FileStore());
        Assert.ThrowsAny<Microsoft.Data.Sqlite.SqliteException>(() => again.Thumbs.Get(id, ThumbKind.T256));
        var maker = new CountingMaker();
        var svc = new ThumbnailService(again, maker);
        using var trace = CapturingTraceListener.Attach();

        var t = await svc.GetAsync(id, ThumbKind.T256, Ct);

        Assert.Equal([1, 7, 7], t!.Data);
        Assert.Single(maker.Calls);
        Assert.Contains(trace.Lines, l => l.Contains($"file {id}", StringComparison.Ordinal) && l.Contains("read", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_render_that_fails_after_its_waiters_left_is_observed()
    {
        using var tmp = new TempDir();
        await using var s = await NewSession(tmp);
        var marker = $"render failed {Guid.NewGuid():N}";
        var unobserved = new List<string>();
        EventHandler<UnobservedTaskExceptionEventArgs> handler = (_, e) =>
        {
            lock (unobserved) unobserved.AddRange(e.Exception.Flatten().InnerExceptions.Select(x => x.Message));
        };
        TaskScheduler.UnobservedTaskException += handler;
        try
        {
            await RunAbandonedFailingRenderAsync(s, new FailingMaker(marker));
            for (var i = 0; i < 3; i++)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
            }
        }
        finally
        {
            TaskScheduler.UnobservedTaskException -= handler;
        }

        lock (unobserved) Assert.DoesNotContain(marker, unobserved);

        // Kept out of the test method's frame, so nothing there keeps the render task alive for the GC.
        static async Task RunAbandonedFailingRenderAsync(LibrarySession s, FailingMaker maker)
        {
            var svc = new ThumbnailService(s, maker);
            var (id, _) = await AddFileAsync(s, [1, 2, 3]);
            using var cts = new CancellationTokenSource();
            var waiter = svc.GetAsync(id, ThumbKind.T256, cts.Token);
            await maker.Started.Task;
            await cts.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiter);
            maker.Release();
            await maker.Failed.Task;
            await Task.Delay(200);   // the render task completes and its continuation runs
        }
    }

    /// <summary>Waits for <see cref="Release"/> (ignoring cancellation, like a native decode), then throws.</summary>
    private sealed class FailingMaker(string message) : IThumbnailMaker
    {
        private readonly TaskCompletionSource _go = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Failed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Release() => _go.TrySetResult();

        public async Task<EncodedThumb?> MakeAsync(string path, FileType type, int maxSide, long? atMs, CancellationToken ct)
        {
            Started.TrySetResult();
            await _go.Task;
            try
            {
                throw new InvalidOperationException(message);
            }
            finally
            {
                Failed.TrySetResult();
            }
        }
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

    private static async Task<JobRecord> NewRebuildJobAsync(LibrarySession s)
    {
        var store = new JobStore(s.Db, s.Clock);
        var id = await store.AddAsync(ThumbnailService.RebuildJobType,
            JsonSerializer.Serialize(new ThumbRebuildPayload(0), JobJson.Default.ThumbRebuildPayload), 0, null);
        return await StoredJobAsync(s, id);
    }

    /// <summary>The job as the scheduler loads it after a restart (a Running job was interrupted).</summary>
    private static async Task<JobRecord> StoredJobAsync(LibrarySession s, long id) =>
        (await new JobStore(s.Db, s.Clock).LoadUnfinishedAsync()).Single(j => j.Id == id);

    private static long AfterIdOf(JobRecord job) => JsonSerializer.Deserialize(job.Payload, JobJson.Default.ThumbRebuildPayload)!.AfterId;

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
        var job = await NewRebuildJobAsync(s);

        // The first run stops (the app closes) during the third render: slice 1 (ids 0 and 1) is finished.
        using var cts = new CancellationTokenSource();
        maker.OnCall = n =>
        {
            if (n != 3) return;
            cts.Cancel();
            throw new OperationCanceledException(cts.Token);
        };
        var progress = new ListProgress();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => svc.AsRebuildHandler()(job, progress, cts.Token));
        Assert.Equal(3, maker.Calls.Count);
        Assert.Null(s.Thumbs.Get(ids[0], ThumbKind.T768));
        Assert.Null(s.Thumbs.Get(unsupported, ThumbKind.T256));
        Assert.Equal(((byte)1, (byte)2), (s.Thumbs.Get(ids[0], ThumbKind.T256)!.Data[0], s.Thumbs.Get(ids[1], ThumbKind.T256)!.Data[0]));
        Assert.Null(s.Thumbs.Get(ids[2], ThumbKind.T256));
        Assert.Equal([0.33], progress.Values.Select(v => Math.Round(v, 2)));   // 2 of 6 files

        // After a restart the same job, loaded again from the store, resumes after the last finished id without clearing again.
        var resumed = await StoredJobAsync(s, job.Id);
        Assert.Equal(ids[1], AfterIdOf(resumed));
        maker.OnCall = null;
        progress = new ListProgress();
        Assert.Null(await svc.AsRebuildHandler()(resumed, progress, Ct));
        Assert.Equal(6, maker.Calls.Count);   // ids 2, 3 (from the Trash) and 4; the unsupported file is not rendered
        Assert.Equal(s.Layout.TrashPath(Hash256.FromBytes(SHA256.HashData(new byte[] { 3, 1, 1 })), "png"), maker.Calls[4].Path);
        Assert.All(ids, id => Assert.NotNull(s.Thumbs.Get(id, ThumbKind.T256)));
        Assert.Equal(1.0, progress.Values[^1]);
        Assert.True(progress.Values.SequenceEqual(progress.Values.Order()));

        // Done: a new rebuild job starts over with a clear.
        Assert.Null(await svc.AsRebuildHandler()(await NewRebuildJobAsync(s), new ListProgress(), Ct));
        Assert.Equal(11, maker.Calls.Count);
    }

    [Fact]
    public async Task A_rebuild_pauses_at_the_file_where_the_files_folder_was_lost()
    {
        using var tmp = new TempDir();
        await using var s = await NewSession(tmp);
        var maker = new CountingMaker();
        var svc = new ThumbnailService(s, maker) { RebuildSlice = 1 };
        var first = (await AddFileAsync(s, [1, 1, 1])).Id;
        await AddFileAsync(s, [2, 1, 1]);
        var job = await NewRebuildJobAsync(s);
        maker.OnCall = _ =>
        {
            Directory.Move(s.Layout.FilesRoot, s.Layout.FilesRoot + "-away");
            Assert.False(s.ProveFilesRoot());
        };

        await Assert.ThrowsAsync<PauseQueueException>(() => svc.AsRebuildHandler()(job, new ListProgress(), Ct));

        Assert.Equal(first, AfterIdOf(await StoredJobAsync(s, job.Id)));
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
        var stopped = await NewRebuildJobAsync(s);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => svc.AsRebuildHandler()(stopped, new ListProgress(), cts.Token));

        maker.OnCall = null;
        Assert.Null(await svc.AsRebuildHandler()(await NewRebuildJobAsync(s), new ListProgress(), Ct));
        Assert.Equal(5, maker.Calls.Count);   // 2 from the stopped job, then all 3 again
    }

    [Fact]
    public async Task A_cancelled_rebuild_leaves_its_resume_point_only_in_its_own_job()
    {
        using var tmp = new TempDir();
        await using var s = await NewSession(tmp);
        var maker = new CountingMaker();
        var svc = new ThumbnailService(s, maker) { RebuildSlice = 1 };
        var first = (await AddFileAsync(s, [1, 1, 1])).Id;
        await AddFileAsync(s, [2, 1, 1]);
        var job = await NewRebuildJobAsync(s);
        using var cts = new CancellationTokenSource();
        maker.OnCall = n =>
        {
            if (n != 2) return;
            cts.Cancel();
            throw new OperationCanceledException(cts.Token);
        };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => svc.AsRebuildHandler()(job, new ListProgress(), cts.Token));

        Assert.Equal(first, AfterIdOf(await StoredJobAsync(s, job.Id)));
        using var c = s.Db.OpenReader();
        Assert.Equal(0L, (long)c.Cmd("SELECT count(*) FROM settings WHERE key LIKE 'thumbs%'").RunScalar()!);
    }

    [Fact]
    public async Task Dispose_cancels_renders_in_flight_and_refuses_new_requests()
    {
        using var tmp = new TempDir();
        await using var s = await NewSession(tmp);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var maker = new CountingMaker { Hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously), OnCall = _ => started.TrySetResult() };
        var svc = new ThumbnailService(s, maker);
        var (id, _) = await AddFileAsync(s, Png(64, 48, 1));
        var pending = svc.GetAsync(id, ThumbKind.T256, Ct);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);

        await svc.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(30), Ct);   // returns once the render has ended

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => svc.GetAsync(id, ThumbKind.T256, Ct));
        await svc.DisposeAsync();   // twice is fine
        Assert.Null(s.Thumbs.Get(id, ThumbKind.T256));   // nothing was stored after the library could close
    }

    /// <summary>Two renders that ignore cancellation (like a native decode) until released; the first throws a non-I/O exception, the second succeeds.</summary>
    private sealed class FaultThenFineMaker : IThumbnailMaker
    {
        private readonly TaskCompletionSource _releaseFault = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _releaseFine = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _calls;

        public TaskCompletionSource BothStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Faulted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource FineEnded { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void ReleaseFault() => _releaseFault.TrySetResult();
        public void ReleaseFine() => _releaseFine.TrySetResult();

        public async Task<EncodedThumb?> MakeAsync(string path, FileType type, int maxSide, long? atMs, CancellationToken ct)
        {
            var mine = Interlocked.Increment(ref _calls);
            if (mine == 2) BothStarted.TrySetResult();
            if (mine == 1)
            {
                await _releaseFault.Task;
                try
                {
                    throw new InvalidOperationException("the decoder failed in a way nobody listed");
                }
                finally
                {
                    Faulted.TrySetResult();
                }
            }

            await _releaseFine.Task;
            FineEnded.TrySetResult();
            return new EncodedThumb([1, 2, 3], maxSide, maxSide / 2);
        }
    }

    private static async Task<Exception?> Observe(Task<EncodedThumb?> render)
    {
        try
        {
            await render;
            return null;
        }
        catch (Exception e)
        {
            return e;
        }
    }

    [Fact]
    public async Task Dispose_waits_for_every_render_even_when_one_ends_in_an_unexpected_exception()
    {
        using var tmp = new TempDir();
        await using var s = await NewSession(tmp);
        var maker = new FaultThenFineMaker();
        var svc = new ThumbnailService(s, maker);
        var (a, _) = await AddFileAsync(s, Png(64, 48, 1));
        var (b, _) = await AddFileAsync(s, Png(64, 48, 2));
        var first = svc.GetAsync(a, ThumbKind.T256, Ct);
        var second = svc.GetAsync(b, ThumbKind.T256, Ct);
        await maker.BothStarted.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);

        var dispose = svc.DisposeAsync().AsTask();
        maker.ReleaseFault();
        await maker.Faulted.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        maker.ReleaseFine();
        await dispose.WaitAsync(TimeSpan.FromSeconds(30), Ct);   // does not throw, and does not return before the other render ended

        Assert.True(maker.FineEnded.Task.IsCompleted);
        // The maker's first call fails and its second succeeds, whichever file asked first: one waiter heard of the failure.
        var outcomes = await Task.WhenAll(Observe(first), Observe(second));
        Assert.Single(outcomes, o => o is InvalidOperationException);
        Assert.Single(outcomes, o => o is null);
    }
}
