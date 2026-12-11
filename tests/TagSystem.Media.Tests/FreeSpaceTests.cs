using TagSystem.Media.Files;

namespace TagSystem.Media.Tests;

public sealed class FreeSpaceTests : IDisposable
{
    private const long Tolerance = 1L << 30;   // other processes write meanwhile
    private readonly string _dir = Directory.CreateTempSubdirectory("ts-free-").FullName;

    public void Dispose() => Directory.Delete(_dir, true);

    [Fact]
    public void Reports_the_free_space_of_an_existing_directory()
    {
        var free = new FreeSpace().AvailableBytes(_dir);
        Assert.InRange(free, 1, long.MaxValue - 1);   // long.MaxValue would mean "unknown"
    }

    [Fact]
    public void A_missing_directory_is_measured_at_its_nearest_existing_parent()
    {
        var free = new FreeSpace().AvailableBytes(Path.Combine(_dir, "not", "yet"));
        Assert.InRange(free, 1, long.MaxValue - 1);
        Assert.InRange(Math.Abs(free - new FreeSpace().AvailableBytes(_dir)), 0, Tolerance);
    }

    [Fact]
    public void Measures_the_volume_the_directory_is_on_not_the_root()
    {
        Assert.SkipUnless(Directory.Exists("/dev/shm"), "needs a tmpfs mount at /dev/shm (Linux)");
        var root = new FreeSpace().AvailableBytes("/");
        var shm = new FreeSpace().AvailableBytes("/dev/shm");
        var shmByDrive = new DriveInfo("/dev/shm").AvailableFreeSpace;
        Assert.SkipUnless(Math.Abs(root - shmByDrive) > 4 * Tolerance, "/dev/shm and / have about the same free space here");
        Assert.InRange(Math.Abs(shm - shmByDrive), 0, Tolerance);
    }
}
