using System.Collections.Concurrent;
using System.Security.Cryptography;
using Curio.Core.Files;
using Curio.Core.Hashing;
using Curio.Core.Import;
using Curio.Core.Library;
using Curio.Core.Thumbs;
using Curio.Data.Import;
using Curio.Data.Library;
using Curio.Data.Maintenance;
using Curio.Data.Repositories;
using Curio.Data.Sql;
using Curio.Data.Thumbs;
using Curio.Media.Files;

namespace Curio.Data.Tests;

/// <summary>
/// Trash, restore and purge stop the renders reading a file before they move it (on Windows ffmpeg and libvips hold it open
/// without delete sharing). The sharing violation is faked: <see cref="HeldFiles"/> refuses to move or delete a file a
/// render is reading.
/// </summary>
public class RenderStopTests
{
    private const int SharingViolation = unchecked((int)0x80070020);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class HeldFiles : IFileStore
    {
        private readonly FileStore _inner = new();
        public ConcurrentDictionary<string, int> Open { get; } = new(StringComparer.OrdinalIgnoreCase);
        private void Check(string path)
        {
            if (Open.TryGetValue(path, out var n) && n > 0)
                throw new IOException("in use", SharingViolation);
        }

        public Stream OpenRead(string path) => _inner.OpenRead(path);
        public Stream CreateNew(string path) => _inner.CreateNew(path);
        public void Flush(Stream stream) => _inner.Flush(stream);
        public void MoveAtomic(string from, string to) { Check(from); _inner.MoveAtomic(from, to); }
        public void Delete(string path) { Check(path); _inner.Delete(path); }
        public bool Exists(string path) => _inner.Exists(path);
        public FileStat? Stat(string path) => _inner.Stat(path);
        public IEnumerable<FileStat> Enumerate(string directory) => _inner.Enumerate(directory);
        public IEnumerable<string> EnumerateEntries(string directory) => _inner.EnumerateEntries(directory);
        public bool IsReparsePoint(string path) => _inner.IsReparsePoint(path);
        public void EnsureDirectory(string directory) => _inner.EnsureDirectory(directory);
    }

    /// <summary>The first render holds its file until cancelled (or, when <see cref="Deaf"/>, until <see cref="End"/>).</summary>
    private sealed class HoldingMaker(HeldFiles files) : IThumbnailMaker, IPreviewLoopMaker
    {
        private int _calls;
        public bool Deaf;
        public bool ThrowsOnCancel;
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource End { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        private async Task<EncodedThumb?> RenderAsync(string path, CancellationToken ct)
        {
            if (Interlocked.Increment(ref _calls) > 1) return new EncodedThumb([9], 8, 8);
            files.Open.AddOrUpdate(path, 1, (_, n) => n + 1);
            try
            {
                if (ThrowsOnCancel) ct.Register(() => throw new InvalidOperationException("a faulty callback"));   // never taken back
                Started.SetResult();
                await (Deaf ? End.Task : End.Task.WaitAsync(ct));
                return new EncodedThumb([1], 8, 8);
            }
            finally
            {
                files.Open.AddOrUpdate(path, 0, (_, n) => n - 1);
            }
        }

        public Task<EncodedThumb?> MakeAsync(string path, FileType type, int maxSide, long? atMs, CancellationToken ct) => RenderAsync(path, ct);
        public Task<EncodedThumb?> MakeAsync(string path, FileType type, int? frameCount, long? durationMs, CancellationToken ct) => RenderAsync(path, ct);
        public bool LacksDecoder(string path, FileType type) => false;
    }

    private static async Task<(long Id, string Stored, string Trashed)> AddAsync(LibrarySession session, string status)
    {
        var bytes = new byte[] { 1, 2, 3, (byte)status.Length };
        var sha = Hash256.FromBytes(SHA256.HashData(bytes));
        var file = new NewFile(sha, Md5Hash.FromBytes(MD5.HashData(bytes)), "gif", bytes.Length, "image/gif", 64, 48, null, 5, null, null, null,
            null, DecodeState.Ok, 1, null);
        var id = await session.Db.Writer.RunAsync((c, tx) =>
        {
            var newId = FilesRepository.Insert(c, tx, file, 1);
            if (status == "trashed") FilesRepository.SetStatus(c, tx, newId, "trashed", "inbox", 1, 1);
            return newId;
        }, Ct);
        var stored = session.Layout.StoredPath(sha, "gif");
        var trashed = session.Layout.TrashPath(sha, "gif");
        var path = status == "trashed" ? trashed : stored;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllBytesAsync(path, bytes, Ct);
        return (id, stored, trashed);
    }

    private sealed class Fixture : IAsyncDisposable
    {
        public TempDir Tmp { get; } = new();
        public HeldFiles Files { get; } = new();
        public HoldingMaker Maker { get; }
        public LibrarySession Session { get; private set; } = null!;
        public ThumbnailService Thumbs { get; private set; } = null!;
        public TrashService Trash { get; private set; } = null!;

        private Fixture() => Maker = new HoldingMaker(Files);

        public static async Task<Fixture> CreateAsync()
        {
            var f = new Fixture();
            f.Session = await LibrarySession.CreateAsync(f.Tmp.File("lib"), new FakeClock(1_000), f.Files);
            f.Thumbs = new ThumbnailService(f.Session, f.Maker, f.Maker) { StopWait = TimeSpan.FromMilliseconds(500) };
            f.Trash = new TrashService(f.Session, new NearMatchIndex(f.Session.Db, f.Session.Clock));
            return f;
        }

        public Task<(long Id, string Stored, string Trashed)> AddAsync(string status = "inbox") => RenderStopTests.AddAsync(Session, status);

        public string Status(long id)
        {
            using var c = Session.Db.OpenReader();
            return FilesRepository.GetById(c, null, id)!.Status;
        }

        public async ValueTask DisposeAsync()
        {
            Maker.End.TrySetResult();
            await Thumbs.DisposeAsync();
            await Session.DisposeAsync();
            Tmp.Dispose();
        }
    }

    [Theory]
    [InlineData(ThumbKind.T256)]
    [InlineData(ThumbKind.Loop)]
    public async Task Trash_stops_the_render_of_the_file_and_its_waiter_still_gets_one(ThumbKind kind)
    {
        await using var f = await Fixture.CreateAsync();
        var (id, stored, trashed) = await f.AddAsync();
        var waiter = f.Thumbs.GetAsync(id, kind, Ct);
        await f.Maker.Started.Task;

        await f.Trash.TrashAsync(id);

        Assert.True(File.Exists(trashed));
        Assert.False(File.Exists(stored));
        Assert.Equal(new byte[] { 9 }, (await waiter)!.Data);   // made again, from the file where it is now
    }

    [Fact]
    public async Task Restore_stops_the_render_of_the_file()
    {
        await using var f = await Fixture.CreateAsync();
        var (id, stored, _) = await f.AddAsync("trashed");
        var waiter = f.Thumbs.GetAsync(id, ThumbKind.T256, Ct);
        await f.Maker.Started.Task;

        await f.Trash.RestoreAsync(id);

        Assert.True(File.Exists(stored));
        Assert.NotNull(await waiter);
    }

    [Fact]
    public async Task Purge_stops_the_render_of_the_file()
    {
        await using var f = await Fixture.CreateAsync();
        await f.AddAsync();   // a file of ours that stays, so the purge can tell its folder
        var (id, _, trashed) = await f.AddAsync("trashed");
        var waiter = f.Thumbs.GetAsync(id, ThumbKind.T256, Ct);
        await f.Maker.Started.Task;
        ((FakeClock)f.Session.Clock).NowMs = 400L * 24 * 3600 * 1000;

        Assert.Equal(1, await f.Trash.PurgeAsync(Ct));

        Assert.False(File.Exists(trashed));
        Assert.Null(await waiter);
    }

    [Fact]
    public async Task A_cancel_callback_that_throws_leaves_the_file_usable()
    {
        await using var f = await Fixture.CreateAsync();
        var (id, _, trashed) = await f.AddAsync();
        f.Maker.ThrowsOnCancel = true;
        var waiter = f.Thumbs.GetAsync(id, ThumbKind.T256, Ct);
        await f.Maker.Started.Task;

        await f.Trash.TrashAsync(id).WaitAsync(TimeSpan.FromSeconds(30), Ct);

        Assert.True(File.Exists(trashed));
        await waiter.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        Assert.NotNull(await f.Thumbs.GetAsync(id, ThumbKind.T256, Ct).WaitAsync(TimeSpan.FromSeconds(30), Ct));   // not held back for good
    }

    // The row says one place and the file is in the other (a trash or restore whose move never ran), while a render reads it.
    [Theory]
    [InlineData("trashed", false)]   // the shard's slice moves it to .trash
    [InlineData("inbox", false)]     // the shard's slice moves it back
    [InlineData("inbox", true)]      // the .trash sweep moves it back
    public async Task The_library_check_stops_the_render_before_it_moves_a_misplaced_file(string status, bool sweep)
    {
        var files = new HeldFiles();
        var maker = new HoldingMaker(files);
        await using var p = await PipelineFixture.CreateAsync(files: files);
        await using var thumbs = new ThumbnailService(p.Session, maker, maker) { StopWait = TimeSpan.FromMilliseconds(500) };
        var (id, stored, trashed) = await AddAsync(p.Session, status);
        var (from, to) = status == "trashed" ? (trashed, stored) : (stored, trashed);
        Directory.CreateDirectory(Path.GetDirectoryName(to)!);
        File.Move(from, to);
        var waiter = thumbs.GetAsync(id, ThumbKind.T256, Ct);
        await maker.Started.Task;

        var check = new LibraryCheck(p.Session, p.Pipeline);
        if (sweep) await check.CheckTrashAsync(Ct);
        else await check.RunStartupSlicesAsync(Ct);

        Assert.True(File.Exists(from));
        Assert.False(File.Exists(to));
        Assert.NotNull(await waiter.WaitAsync(TimeSpan.FromSeconds(30), Ct));
        maker.End.TrySetResult();
    }

    [Fact]
    public async Task A_stuck_render_does_not_block_a_trash_for_ever()
    {
        await using var f = await Fixture.CreateAsync();
        var (id, stored, trashed) = await f.AddAsync();
        f.Maker.Deaf = true;
        var waiter = f.Thumbs.GetAsync(id, ThumbKind.T256, Ct);
        await f.Maker.Started.Task;

        await Assert.ThrowsAsync<IOException>(() => f.Trash.TrashAsync(id).WaitAsync(TimeSpan.FromSeconds(30), Ct));

        // As any failed move: the row says trashed, the file is still in the store, and running the step again finishes it.
        Assert.Equal("trashed", f.Status(id));
        Assert.True(File.Exists(stored));
        f.Maker.End.SetResult();
        await waiter;
        await f.Trash.TrashAsync(id);
        Assert.True(File.Exists(trashed));
    }
}
