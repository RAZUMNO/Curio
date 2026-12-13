using System.Security.Cryptography;
using TagSystem.Core.Import;
using TagSystem.Media.Files;

namespace TagSystem.Media.Tests;

public sealed class StagingCopierTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("ts-copy-").FullName;
    public void Dispose() => Directory.Delete(_dir, true);

    [Fact]
    public async Task Copies_and_hashes_in_one_pass()
    {
        var src = Path.Combine(_dir, "src.bin");
        var data = RandomNumberGenerator.GetBytes(300_000);
        await File.WriteAllBytesAsync(src, data, TestContext.Current.CancellationToken);
        var written = new DateTime(2026, 3, 4, 5, 6, 7, 890, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(src, written);
        var temp = Path.Combine(_dir, ".staging", "x.part");
        var r = await new StagingCopier(new FileStore()).CopyAndHashAsync(src, temp, TestContext.Current.CancellationToken);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(data)), r.Sha256.ToHex());
        Assert.Equal(Convert.ToHexStringLower(MD5.HashData(data)), r.Md5.ToHex());
        Assert.Equal(data.Length, r.Size);
        Assert.Equal(new DateTimeOffset(written).ToUnixTimeMilliseconds(), r.SourceLastWriteMs);   // the source as copied
        Assert.Equal(data, await File.ReadAllBytesAsync(temp, TestContext.Current.CancellationToken));
        Assert.Equal(data.Take(4096), r.Head);
    }

    [Fact]
    public async Task Staging_file_is_closed_when_the_copy_returns()
    {
        var src = Path.Combine(_dir, "src.bin");
        await File.WriteAllBytesAsync(src, new byte[10], TestContext.Current.CancellationToken);
        var temp = Path.Combine(_dir, ".staging", "z.part");
        await new StagingCopier(new FileStore()).CopyAndHashAsync(src, temp, TestContext.Current.CancellationToken);
        // Opening with FileShare.None fails (sharing violation) if the copier left a handle open; release it before the move.
        using (new FileStream(temp, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
        new FileStore().MoveAtomic(temp, Path.Combine(_dir, "final.bin"));
        Assert.True(File.Exists(Path.Combine(_dir, "final.bin")));
    }

    [Fact]
    public async Task Source_open_for_writing_elsewhere_can_still_be_copied()
    {
        var src = Path.Combine(_dir, "src.bin");
        await File.WriteAllBytesAsync(src, new byte[1000], TestContext.Current.CancellationToken);
        await using var other = new FileStream(src, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete);
        var r = await new StagingCopier(new FileStore()).CopyAndHashAsync(src, Path.Combine(_dir, ".staging", "w.part"), TestContext.Current.CancellationToken);
        Assert.Equal(1000, r.Size);
    }

    [Fact]
    public async Task Source_changing_once_is_retried()
    {
        var src = Path.Combine(_dir, "src.bin");
        await File.WriteAllBytesAsync(src, new byte[200_000], TestContext.Current.CancellationToken);
        var temp = Path.Combine(_dir, ".staging", "once.part");
        var calls = 0;
        var copier = new StagingCopier(new FileStore()) { AfterChunkForTests = (attempt, chunk) => { calls++; if (attempt == 0 && chunk == 0) File.AppendAllText(src, "x"); } };
        var r = await copier.CopyAndHashAsync(src, temp, TestContext.Current.CancellationToken);
        Assert.Equal(200_001, r.Size);
        Assert.Equal(200_001, new FileInfo(temp).Length);
        Assert.Equal(new FileStore().Stat(src)!.Value.LastWriteMs, r.SourceLastWriteMs);   // the retried copy's stat, not the first one
    }

    [Fact]
    public async Task Source_changing_twice_fails_and_cleans_up()
    {
        var src = Path.Combine(_dir, "src.bin");
        await File.WriteAllBytesAsync(src, new byte[200_000], TestContext.Current.CancellationToken);
        var temp = Path.Combine(_dir, ".staging", "y.part");
        // Change the source on the first chunk of every attempt, whatever the read chunking is.
        var copier = new StagingCopier(new FileStore()) { AfterChunkForTests = (_, chunk) => { if (chunk == 0) File.AppendAllText(src, "x"); } };
        await Assert.ThrowsAsync<SourceChangedException>(() => copier.CopyAndHashAsync(src, temp, TestContext.Current.CancellationToken));
        Assert.False(File.Exists(temp));
    }

    [Fact]
    public async Task Cancellation_removes_the_temp_file()
    {
        var src = Path.Combine(_dir, "src.bin");
        await File.WriteAllBytesAsync(src, new byte[2_000_000], TestContext.Current.CancellationToken);
        var temp = Path.Combine(_dir, ".staging", "c.part");
        using var cts = new CancellationTokenSource();
        var copier = new StagingCopier(new FileStore()) { AfterChunkForTests = (_, _) => cts.Cancel() };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => copier.CopyAndHashAsync(src, temp, cts.Token));
        Assert.False(File.Exists(temp));
    }

    [Fact]
    public async Task Source_that_keeps_growing_is_not_copied_unboundedly()
    {
        var src = Path.Combine(_dir, "src.bin");
        await File.WriteAllBytesAsync(src, new byte[200_000], TestContext.Current.CancellationToken);
        var temp = Path.Combine(_dir, ".staging", "g.part");
        var calls = 0;
        // A download in progress: the file grows after every chunk, up to a test-side bound of 100 appends.
        var copier = new StagingCopier(new FileStore()) { AfterChunkForTests = (_, _) => { if (calls++ < 100) File.AppendAllText(src, "x"); } };
        await Assert.ThrowsAsync<SourceChangedException>(() => copier.CopyAndHashAsync(src, temp, TestContext.Current.CancellationToken));
        Assert.True(calls < 10, $"copy kept reading a growing source ({calls} chunks)");
        Assert.False(File.Exists(temp));
    }
}
