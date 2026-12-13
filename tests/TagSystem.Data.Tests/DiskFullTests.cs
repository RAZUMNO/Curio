using Microsoft.Data.Sqlite;
using TagSystem.Data.Import;

namespace TagSystem.Data.Tests;

public class DiskFullTests
{
    [Theory]
    [InlineData(unchecked((int)0x80070070))]   // ERROR_DISK_FULL
    [InlineData(unchecked((int)0x80070027))]   // ERROR_HANDLE_DISK_FULL
    [InlineData(28)]                           // ENOSPC as .NET reports it on Linux and macOS
    public void Disk_full_io_errors_are_recognised(int hresult) =>
        Assert.True(DiskFull.Is(new IOException("full", hresult)));

    [Theory]
    [InlineData(unchecked((int)0x80070020))]   // sharing violation
    [InlineData(unchecked((int)0x80131620))]   // plain IOException
    [InlineData(unchecked((int)0x8007001C))]   // ERROR_OUT_OF_PAPER: errno 28's number as a Win32 code, not a disk-full code
    [InlineData(27)]
    public void Other_io_errors_are_not(int hresult) =>
        Assert.False(DiskFull.Is(new IOException("other", hresult)));

    [Fact]
    public void Sqlite_full_is_recognised_and_other_sqlite_errors_are_not()
    {
        Assert.True(DiskFull.Is(new SqliteException("database or disk is full", 13)));
        Assert.False(DiskFull.Is(new SqliteException("constraint", 19)));
        Assert.False(DiskFull.Is(new InvalidOperationException("x")));
        Assert.False(DiskFull.Is(new SourceChangedLike()));
    }

    [Fact]
    public void A_real_enospc_write_is_recognised()
    {
        Assert.SkipUnless(File.Exists("/dev/full"), "needs /dev/full (Linux)");
        var e = Assert.Throws<IOException>(() =>
        {
            using var s = new FileStream("/dev/full", FileMode.Open, FileAccess.Write);
            s.Write(new byte[8192]);
            s.Flush();
        });
        Assert.True(DiskFull.Is(e));
    }

    private sealed class SourceChangedLike() : IOException("changed");
}
