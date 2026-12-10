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
        var temp = Path.Combine(_dir, ".staging", "x.part");
        var r = await new StagingCopier(new FileStore()).CopyAndHashAsync(src, temp, TestContext.Current.CancellationToken);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(data)), r.Sha256.ToHex());
        Assert.Equal(Convert.ToHexStringLower(MD5.HashData(data)), r.Md5.ToHex());
        Assert.Equal(data.Length, r.Size);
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
        using var exclusive = new FileStream(temp, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        new FileStore().MoveAtomic(temp, Path.Combine(_dir, "final.bin")); // proves no open handle blocks the rename (Windows)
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
        var copier = new StagingCopier(new FileStore()) { AfterChunkForTests = () => { if (calls++ == 0) File.AppendAllText(src, "x"); } };
        var r = await copier.CopyAndHashAsync(src, temp, TestContext.Current.CancellationToken);
        Assert.Equal(200_001, r.Size);
        Assert.Equal(200_001, new FileInfo(temp).Length);
    }

    [Fact]
    public async Task Source_changing_twice_fails_and_cleans_up()
    {
        var src = Path.Combine(_dir, "src.bin");
        await File.WriteAllBytesAsync(src, new byte[200_000], TestContext.Current.CancellationToken);
        var temp = Path.Combine(_dir, ".staging", "y.part");
        // Chunk callbacks: attempt 1 sees the original chunk (0) and the appended byte (1); attempt 2 starts at 2.
        // Appending on every chunk would grow the source forever, so change it once per attempt.
        var calls = 0;
        var copier = new StagingCopier(new FileStore()) { AfterChunkForTests = () => { if (calls++ is 0 or 2) File.AppendAllText(src, "x"); } };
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
        var copier = new StagingCopier(new FileStore()) { AfterChunkForTests = cts.Cancel };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => copier.CopyAndHashAsync(src, temp, cts.Token));
        Assert.False(File.Exists(temp));
    }

    [Fact]
    public void Mark_of_the_web_is_null_off_windows_and_reads_the_zone_on_windows()
    {
        var file = Path.Combine(_dir, "dl.bin");
        File.WriteAllText(file, "x");
        var motw = new MarkOfTheWeb();
        if (!OperatingSystem.IsWindows())
        {
            Assert.Null(motw.ReadZone(file));
            return;
        }

        File.WriteAllText(file + ":Zone.Identifier", "[ZoneTransfer]\r\nZoneId=3\r\n");
        Assert.Equal(3, motw.ReadZone(file));
        Assert.Null(motw.ReadZone(Path.Combine(_dir, "none.bin")));
    }
}
