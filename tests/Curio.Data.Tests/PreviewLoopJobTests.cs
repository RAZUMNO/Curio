using System.Security.Cryptography;
using NetVips;
using Curio.Core.Hashing;
using Curio.Core.Import;
using Curio.Core.Jobs;
using Curio.Core.Thumbs;
using Curio.Data.Import;
using Curio.Data.Library;
using Curio.Data.Repositories;
using Curio.Data.Thumbs;
using Curio.Media.Files;
using Curio.TestSupport;

namespace Curio.Data.Tests;

/// <summary>Answers every file with a two-byte loop (or none, <see cref="Makes"/>), recording the calls.</summary>
public sealed class CountingLoopMaker : IPreviewLoopMaker
{
    private readonly List<(string Path, FileType Type, int? FrameCount, long? DurationMs)> _calls = [];

    public bool Makes { get; set; } = true;

    public bool NoFfmpeg { get; set; }

    public IReadOnlyList<(string Path, FileType Type, int? FrameCount, long? DurationMs)> Calls
    {
        get
        {
            lock (_calls) return [.. _calls];
        }
    }

    public Task<EncodedThumb?> MakeAsync(string path, FileType type, int? frameCount, long? durationMs, CancellationToken ct)
    {
        lock (_calls) _calls.Add((path, type, frameCount, durationMs));
        return Task.FromResult<EncodedThumb?>(Makes ? new EncodedThumb([1, 9], 4, 4) : null);
    }

    public bool LacksDecoder(string path, FileType type) => NoFfmpeg && type.Kind == MediaKind.Video;
}

public class PreviewLoopJobTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Task<LibrarySession> NewSession(TempDir tmp) =>
        LibrarySession.CreateAsync(tmp.File("lib"), new FakeClock(1_000), new FileStore());

    private static async Task<long> AddVideoAsync(LibrarySession s, DecodeState state = DecodeState.Ok)
    {
        byte[] bytes = [4, 4, 4];
        var sha = Hash256.FromBytes(SHA256.HashData(bytes));
        var file = new NewFile(sha, Md5Hash.FromBytes(MD5.HashData(bytes)), "mp4", 3, "video/mp4", 64, 48, 2000, 50, null, null, null, null, state, 1, null);
        var id = await s.Db.Writer.RunAsync((c, tx) => FilesRepository.Insert(c, tx, file, 1), Ct);
        var path = s.Layout.StoredPath(sha, "mp4");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllBytesAsync(path, bytes, Ct);
        return id;
    }

    private static Task<string?> RunAsync(ThumbnailService thumbs, long fileId) =>
        PreviewLoopJob.Handler(thumbs)(
            new JobRecord(1, PreviewLoopJob.JobType, PreviewLoopJob.Payload(fileId), JobState.Running, null, PreviewLoopJob.Priority, 1, null, null),
            new Progress<double>(), Ct);

    [Fact]
    public async Task A_background_loop_does_not_flush_a_full_cache()
    {
        using var tmp = new TempDir();
        await using var s = await NewSession(tmp);
        var maker = new CountingLoopMaker();
        await using var thumbs = new ThumbnailService(s, new CountingMaker(), maker) { CapBytes = () => 1000 };
        var id = await AddVideoAsync(s);
        await s.Thumbs.PutAsync(99, ThumbKind.T768, new EncodedThumb(new byte[950], 1, 1), "other");   // within the margin of the cap

        Assert.Equal(PreviewLoopJob.CacheFull, await RunAsync(thumbs, id));
        Assert.Empty(maker.Calls);
        Assert.NotNull(s.Thumbs.Get(99, ThumbKind.T768));
        // Asked for on screen, it is still made.
        Assert.NotNull(await thumbs.GetAsync(id, ThumbKind.Loop, Ct));
        // And one that is there needs no room.
        await s.Thumbs.PutAsync(98, ThumbKind.T768, new EncodedThumb(new byte[950], 1, 1), "other");
    }

    [Fact]
    public async Task A_queued_loop_of_a_trashed_file_is_not_rendered()
    {
        using var tmp = new TempDir();
        await using var s = await NewSession(tmp);
        var maker = new CountingLoopMaker();
        await using var thumbs = new ThumbnailService(s, new CountingMaker(), maker);
        var id = await AddVideoAsync(s);
        await s.Db.Writer.RunAsync((c, tx) => { FilesRepository.SetStatus(c, tx, id, "trashed", "inbox", 1, 1); return 0; }, Ct);

        Assert.Equal(PreviewLoopJob.NoLoop, await RunAsync(thumbs, id));
        Assert.Empty(maker.Calls);
    }

    [Fact]
    public async Task Enqueued_only_for_animations_and_videos()
    {
        await using var f = await PipelineFixture.CreateAsync();
        var told = new List<(long Id, string Mime)>();
        f.Pipeline.OnImported = (id, type) => told.Add((id, type.Mime));
        using var still = PipelineFixture.Photoish(64, 64, 1);
        still.Pngsave(f.Src("still.png"));
        still.Gifsave(f.Src("still.gif"));
        using var second = PipelineFixture.Photoish(64, 64, 4);
        using var first = PipelineFixture.Photoish(64, 64, 3);
        using var stack = first.Join(second, Enums.Direction.Vertical);
        using var animation = stack.Mutate(m =>
        {
            m.Set(GValue.GIntType, "page-height", 64);
            m.Set(GValue.ArrayIntType, "delay", new[] { 100, 100 });
        });
        animation.Gifsave(f.Src("moving.gif"));
        File.Copy(Path.Combine(AppContext.BaseDirectory, "fixtures", "video", "tiny.mp4"), f.Src("clip.mp4"));

        await f.Import(f.Src("still.png"));
        await f.Import(f.Src("still.gif"));   // same pixels as the PNG: nothing new
        var gif = await f.Import(f.Src("moving.gif"));
        var video = await f.Import(f.Src("clip.mp4"));
        var again = await f.Import(f.Src("moving.gif"));

        Assert.Equal(ImportOutcomeKind.AlreadyInLibrary, again.Kind);
        Assert.Equal([(gif.FileId!.Value, "image/gif"), (video.FileId!.Value, "video/mp4")], told);
    }

    [Fact]
    public async Task A_video_imported_anyway_is_announced_too()
    {
        using var picture = PipelineFixture.Photoish(96, 64, 5);
        var probe = new FakeVideoProbe(new VideoInfo(1000, 96, 64, false, 10, "h264"), picture.WriteToBuffer(".png"));
        await using var f = await PipelineFixture.CreateAsync(video: probe);
        var clip = await File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "fixtures", "video", "tiny.mp4"), Ct);
        await File.WriteAllBytesAsync(f.Src("one.mp4"), clip, Ct);
        await File.WriteAllBytesAsync(f.Src("two.mp4"), [.. clip, 0], Ct);
        await f.Import(f.Src("one.mp4"));
        Assert.Equal(ImportOutcomeKind.HeldForReview, (await f.Import(f.Src("two.mp4"))).Kind);
        ReviewItem item;
        using (var c = f.Session.Db.OpenReader()) item = Assert.Single(ImportReviewRepository.List(c));
        var told = new List<long>();
        var actions = new ImportReviewActions(f.Session, f.NearMatch) { OnImported = (id, _) => told.Add(id) };

        var outcome = await actions.ImportAnywayAsync(item.Id);

        Assert.Equal([outcome.FileId!.Value], told);
    }

    [Fact]
    public async Task A_failing_follow_up_does_not_change_the_outcome()
    {
        await using var f = await PipelineFixture.CreateAsync();
        f.Pipeline.OnImported = (_, _) => throw new InvalidOperationException("no");
        File.Copy(Path.Combine(AppContext.BaseDirectory, "fixtures", "video", "tiny.mp4"), f.Src("clip.mp4"));

        Assert.Equal(ImportOutcomeKind.Imported, (await f.Import(f.Src("clip.mp4"))).Kind);
    }

    [Fact]
    public async Task Stores_loop_under_cap()
    {
        using var tmp = new TempDir();
        await using var s = await NewSession(tmp);
        var loops = new CountingLoopMaker();
        var svc = new ThumbnailService(s, new CountingMaker(), loops) { CapBytes = () => 3 };
        var id = await AddVideoAsync(s);
        await s.Thumbs.PutAsync(99, ThumbKind.Loop, new EncodedThumb([5, 5], 1, 1), "old");

        Assert.Null(await RunAsync(svc, id));

        Assert.Equal([1, 9], s.Thumbs.Get(id, ThumbKind.Loop)!.Data);
        Assert.Null(s.Thumbs.Get(99, ThumbKind.Loop));   // the oldest went to keep the cache under its cap
        Assert.True(s.Thumbs.CachedBytes <= 3);
    }

    [Theory]
    [InlineData(false, false, DecodeState.Ok, "no_loop", 1)]
    [InlineData(true, false, DecodeState.Quarantined, "no_loop", 0)]
    [InlineData(true, false, DecodeState.Unsupported, "no_loop", 0)]
    [InlineData(true, true, DecodeState.Unsupported, "no_ffmpeg", 0)]
    [InlineData(true, true, DecodeState.Ok, "no_ffmpeg", 0)]
    public async Task No_loop_outcome(bool makes, bool noFfmpeg, DecodeState state, string outcome, int calls)
    {
        using var tmp = new TempDir();
        await using var s = await NewSession(tmp);
        var loops = new CountingLoopMaker { Makes = makes, NoFfmpeg = noFfmpeg };
        var svc = new ThumbnailService(s, new CountingMaker(), loops);
        var id = await AddVideoAsync(s, state);

        Assert.Equal(outcome, await RunAsync(svc, id));

        Assert.Null(s.Thumbs.Get(id, ThumbKind.Loop));
        Assert.Equal(calls, loops.Calls.Count);
    }

    [Fact]
    public async Task A_file_that_is_gone_makes_no_loop()
    {
        using var tmp = new TempDir();
        await using var s = await NewSession(tmp);
        var svc = new ThumbnailService(s, new CountingMaker(), new CountingLoopMaker());

        Assert.Equal("no_loop", await RunAsync(svc, 12345));
    }
}
