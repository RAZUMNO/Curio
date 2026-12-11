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

    /// <summary>The same file reached through the administrative share <c>\\localhost\C$\…</c>; skips when that is not possible here.</summary>
    private static string UncPathOrSkip(string local)
    {
        var full = Path.GetFullPath(local);
        Assert.SkipUnless(full.Length > 3 && full[1] == ':', $"the temp folder '{full}' is not on a drive letter");
        var unc = $@"\\localhost\{full[0]}$\{full[3..]}";   // UNC paths have no Recycle Bin
        Assert.SkipUnless(File.Exists(unc), $"the administrative share is not reachable here: {unc}");
        return unc;
    }

    [Fact]
    public void Windows_keeps_files_reached_through_a_unc_path()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows only");
        var kept = NewFile("kept.txt", "y");
        var unc = UncPathOrSkip(kept);

        var bin = RecycleBinFactory.Create();
        Assert.False(bin.CanRecycleVolume(unc));
        Assert.Equal(RecycleResult.NoRecycleBin, bin.TryRecycle(unc));
        Assert.True(File.Exists(kept));
    }

    /// <summary>
    /// ST-M1-3's last guard: past the volume check, on a path without a Recycle Bin, the shell's delete must still not be a
    /// permanent one. Expected: NoRecycleBin, because the shell announces the delete without TSF_DELETE_RECYCLE_IF_POSSIBLE
    /// and the progress sink cancels it. Failed is accepted as well, for a shell that refuses the operation before it asks
    /// the sink (FOFX_EARLYFAILURE). Whatever the result, the file is still there.
    /// </summary>
    [Fact]
    public void Windows_never_deletes_a_file_without_a_recycle_bin_even_past_the_volume_check()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows only");
        if (!OperatingSystem.IsWindows()) return;   // never taken (skipped above); the platform analyzer (CA1416) needs this form
        var kept = NewFile("guarded.txt", "z");
        var unc = UncPathOrSkip(kept);

        var result = WindowsRecycleBin.RecycleWithoutVolumeCheck(unc);

        Assert.True(File.Exists(kept));
        Assert.Contains(result, (RecycleResult[])[RecycleResult.NoRecycleBin, RecycleResult.Failed]);
    }
}
