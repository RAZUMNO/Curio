using TagSystem.Core.Files;
using TagSystem.Media.Platform;

namespace TagSystem.Media.Tests;

public sealed class RecycleBinTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("ts-bin-").FullName;
    public void Dispose() => Directory.Delete(_dir, true);

    private string NewFile(string name, string content)
    {
        var p = Path.Combine(_dir, name);
        File.WriteAllText(p, content);
        return p;
    }

    [Fact]
    public void Non_windows_never_deletes()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Linux/macOS behaviour");
        var p = NewFile("a.txt", "x");
        var bin = RecycleBinFactory.Create();
        Assert.IsType<UnsupportedRecycleBin>(bin);
        Assert.False(bin.CanRecycleVolume(p));
        Assert.Equal(RecycleResult.NoRecycleBin, bin.TryRecycle(p));
        Assert.True(File.Exists(p));
    }

    [Fact]
    public void The_unsupported_bin_never_deletes_on_any_os()
    {
        var p = NewFile("b.txt", "x");
        var bin = new UnsupportedRecycleBin();
        Assert.False(bin.CanRecycleVolume(p));
        Assert.Equal(RecycleResult.NoRecycleBin, bin.TryRecycle(p));
        Assert.True(File.Exists(p));
    }

    [Fact]
    public void Windows_recycles_local_files()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows only");
        var bin = RecycleBinFactory.Create();
        var local = NewFile("local.txt", "x");
        Assert.True(bin.CanRecycleVolume(local));
        Assert.Equal(RecycleResult.Recycled, bin.TryRecycle(local));
        Assert.False(File.Exists(local));
    }

    [Fact]
    public void Windows_keeps_files_reached_through_a_unc_path()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows only");
        var kept = NewFile("kept.txt", "y");
        var full = Path.GetFullPath(kept);
        Assert.SkipUnless(full.Length > 3 && full[1] == ':', $"the temp folder '{full}' is not on a drive letter");
        var unc = $@"\\localhost\{full[0]}$\{full[3..]}";   // UNC paths have no Recycle Bin
        Assert.SkipUnless(File.Exists(unc), $"the administrative share is not reachable here: {unc}");

        var bin = RecycleBinFactory.Create();
        Assert.False(bin.CanRecycleVolume(unc));
        Assert.Equal(RecycleResult.NoRecycleBin, bin.TryRecycle(unc));
        Assert.True(File.Exists(kept));
    }
}
