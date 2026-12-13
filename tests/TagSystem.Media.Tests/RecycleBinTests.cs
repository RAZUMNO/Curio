using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32;
using TagSystem.Core.Files;
using TagSystem.Media.Platform;

namespace TagSystem.Media.Tests;

public sealed partial class RecycleBinTests(ITestOutputHelper output) : IDisposable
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

        var result = WindowsRecycleBin.RecycleWithoutPreChecks(unc);

        Assert.True(File.Exists(kept));
        Assert.Contains(result, (RecycleResult[])[RecycleResult.NoRecycleBin, RecycleResult.Failed]);
    }

    private const string ChangesBinSettings =
        "changes this user's Recycle Bin settings (and restores them), so it runs only on CI (CI=true)";

    private static bool OnCi => string.Equals(Environment.GetEnvironmentVariable("CI"), "true", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// "Don't move files to the Recycle Bin" on the temp folder's volume. <c>SHQueryRecycleBinW</c> still answers there, so it
    /// is the settings check that keeps the file, and the volume says it cannot recycle.
    /// </summary>
    [Fact]
    public void Windows_keeps_a_file_on_a_volume_whose_bin_is_turned_off()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows only");
        Assert.SkipUnless(OnCi, ChangesBinSettings);
        if (!OperatingSystem.IsWindows()) return;   // never taken (skipped above); the platform analyzer (CA1416) needs this form
        var kept = NewFile("bin-off.txt", "n");
        using var binOff = new BinSettingOverride(_dir, "NukeOnDelete", 1);

        var bin = RecycleBinFactory.Create();
        Assert.Equal(RecycleBinSettingsVerdict.BinTurnedOff, WindowsRecycleBin.SettingsVerdict(kept));
        Assert.False(bin.CanRecycleVolume(kept));
        Assert.Equal(RecycleResult.NoRecycleBin, bin.TryRecycle(kept));
        Assert.True(File.Exists(kept));
    }

    /// <summary>
    /// The same volume, past the settings check: the shell would delete without recycling, and the progress sink's guard must
    /// cancel that (<see cref="AssertNeverDeletedPermanently"/>).
    /// </summary>
    [Fact]
    public void Windows_never_deletes_a_file_on_a_volume_whose_bin_is_turned_off_even_past_the_pre_checks()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows only");
        Assert.SkipUnless(OnCi, ChangesBinSettings);
        if (!OperatingSystem.IsWindows()) return;   // never taken (skipped above); the platform analyzer (CA1416) needs this form
        var kept = NewFile("bin-off-guarded.txt", "n");
        using var binOff = new BinSettingOverride(_dir, "NukeOnDelete", 1);

        AssertNeverDeletedPermanently(WindowsRecycleBin.RecycleWithoutPreChecks(kept), kept);
    }

    /// <summary>
    /// A 3 MB file and a Recycle Bin of 1 MB on its volume: the bin is on, so the volume can recycle, but the settings check
    /// keeps this file.
    /// </summary>
    [Fact]
    public void Windows_keeps_a_file_larger_than_the_bins_maximum_size()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows only");
        Assert.SkipUnless(OnCi, ChangesBinSettings);
        if (!OperatingSystem.IsWindows()) return;   // never taken (skipped above); the platform analyzer (CA1416) needs this form
        var big = NewFileOfSize("too-big.bin", 3 * 1024 * 1024);
        using var smallBin = new BinSettingOverride(_dir, "MaxCapacity", 1);

        var bin = RecycleBinFactory.Create();
        Assert.Equal(RecycleBinSettingsVerdict.FileTooBig, WindowsRecycleBin.SettingsVerdict(big));
        Assert.True(bin.CanRecycleVolume(big));
        Assert.Equal(RecycleResult.NoRecycleBin, bin.TryRecycle(big));
        Assert.True(File.Exists(big));
    }

    /// <summary>
    /// The same file and bin, past the settings check: the shell would delete a file too big for the bin, and the progress
    /// sink's guard must cancel that (<see cref="AssertNeverDeletedPermanently"/>).
    /// </summary>
    [Fact]
    public void Windows_never_deletes_a_file_larger_than_the_bins_maximum_size_even_past_the_pre_checks()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows only");
        Assert.SkipUnless(OnCi, ChangesBinSettings);
        if (!OperatingSystem.IsWindows()) return;   // never taken (skipped above); the platform analyzer (CA1416) needs this form
        var big = NewFileOfSize("too-big-guarded.bin", 3 * 1024 * 1024);
        using var smallBin = new BinSettingOverride(_dir, "MaxCapacity", 1);

        AssertNeverDeletedPermanently(WindowsRecycleBin.RecycleWithoutPreChecks(big), big);
    }

    /// <summary>
    /// Judges a recycle past the pre-checks, after writing its result to the test output. Never DeletedPermanently. Recycled
    /// is accepted: the shell put the file in the Recycle Bin after all (it may still use the settings it read before the
    /// test changed them), so nothing is lost, but the sink's guard was not exercised. The test then ends skipped with that
    /// reason, because CI's test log lists skipped tests by name and never shows a passing test's output. Any other result
    /// (NoRecycleBin when the sink cancels, Failed for a shell that refuses first) leaves the file where it was.
    /// </summary>
    private void AssertNeverDeletedPermanently(RecycleResult result, string path)
    {
        var stillThere = File.Exists(path);
        output.WriteLine($"RecycleWithoutPreChecks: {result}; the file is {(stillThere ? "still in its folder" : "gone from its folder")}.");
        Assert.NotEqual(RecycleResult.DeletedPermanently, result);
        Assert.SkipWhen(
            result == RecycleResult.Recycled,
            "The shell recycled the file, so the progress sink's guard was not exercised. Nothing is lost: it is in the Recycle Bin.");
        Assert.True(stillThere, $"RecycleWithoutPreChecks ended {result}, but the file is gone from its folder.");
    }

    /// <summary>
    /// The volume size behind the default bin size (5% of the volume, when no MaxCapacity is set) is the volume's total size,
    /// as Windows reports it for the drive; a wrong read would leave that default unchecked.
    /// </summary>
    [Fact]
    public void Windows_reads_the_total_size_of_a_volume()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows only");
        if (!OperatingSystem.IsWindows()) return;   // never taken (skipped above); the platform analyzer (CA1416) needs this form
        var root = Path.GetPathRoot(Path.GetFullPath(_dir))!;

        Assert.Equal(new DriveInfo(root).TotalSize, WindowsRecycleBin.VolumeSize(root));
    }

    private string NewFileOfSize(string name, int bytes)
    {
        var p = Path.Combine(_dir, name);
        File.WriteAllBytes(p, new byte[bytes]);
        return p;
    }

    /// <summary>
    /// Sets one DWORD of this user's Recycle Bin settings for the volume that holds <c>folder</c>
    /// (HKCU <c>Software\Microsoft\Windows\CurrentVersion\Explorer\BitBucket\Volume\{volume GUID}</c>), and on Dispose
    /// puts back what was there: the old value with its kind, no value, or no key.
    /// </summary>
    [SupportedOSPlatform("windows")]
    private sealed class BinSettingOverride : IDisposable
    {
        private const string VolumesKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\BitBucket\Volume";
        private readonly string _keyPath;
        private readonly string _name;
        private readonly bool _keyExisted;
        private readonly object? _oldValue;
        private readonly RegistryValueKind _oldKind;

        public BinSettingOverride(string folder, string name, int value)
        {
            _keyPath = $@"{VolumesKey}\{VolumeGuidOf(folder)}";
            _name = name;
            using (var existing = Registry.CurrentUser.OpenSubKey(_keyPath))
            {
                _keyExisted = existing is not null;
                _oldValue = existing?.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
                if (existing is not null && _oldValue is not null) _oldKind = existing.GetValueKind(name);
            }

            using var key = Registry.CurrentUser.CreateSubKey(_keyPath, writable: true);
            key.SetValue(name, value, RegistryValueKind.DWord);
        }

        public void Dispose()
        {
            if (!_keyExisted)
            {
                Registry.CurrentUser.DeleteSubKeyTree(_keyPath, throwOnMissingSubKey: false);
                return;
            }

            using var key = Registry.CurrentUser.OpenSubKey(_keyPath, writable: true);
            if (key is null) return;
            if (_oldValue is null) key.DeleteValue(_name, throwOnMissingValue: false);
            else key.SetValue(_name, _oldValue, _oldKind);
        }

        /// <summary><c>{GUID}</c> of the volume whose root holds <paramref name="folder"/>.</summary>
        private static string VolumeGuidOf(string folder)
        {
            var root = Path.GetPathRoot(Path.GetFullPath(folder))!;
            var buffer = new char[50];   // \\?\Volume{GUID}\ and its NUL; 50 is the size Microsoft documents
            if (!GetVolumeNameForVolumeMountPoint(root, buffer, (uint)buffer.Length))
            {
                throw new InvalidOperationException($"No volume GUID for '{root}' (error {Marshal.GetLastPInvokeError()}).");
            }

            var name = new string(buffer).TrimEnd('\0');
            return name[name.IndexOf('{', StringComparison.Ordinal)..(name.IndexOf('}', StringComparison.Ordinal) + 1)];
        }
    }

    [LibraryImport("kernel32.dll", EntryPoint = "GetVolumeNameForVolumeMountPointW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetVolumeNameForVolumeMountPoint(string volumeMountPoint, [Out] char[] volumeName, uint bufferLength);
}
