using TagSystem.Core.Files;
using TagSystem.Media.Platform;

namespace TagSystem.Media.Tests;

public class SyncFolderDetectorTests
{
    private sealed class FakeRoots(params (string Provider, string Root)[] roots) : IKnownClientRoots
    {
        public IEnumerable<(string Provider, string Root)> Roots() => roots;
    }

    [Theory]
    [InlineData(@"\\server\share\lib", true)]
    [InlineData(@"\\?\UNC\server\share\lib", true)]
    [InlineData(@"\\.\UNC\server\share\lib", true)]
    [InlineData(@"\\?\C:\lib", false)]
    [InlineData(@"\\.\C:\lib", false)]
    [InlineData(@"C:\lib", false)]
    public void Recognizes_unc_paths(string path, bool expected) => Assert.Equal(expected, SyncFolderDetector.IsUncPath(path));

    [Theory]
    [InlineData(@"C:\Users\me\OneDrive - Contoso\lib", "OneDrive")]
    [InlineData(@"D:\Dropbox\pics", "Dropbox")]
    [InlineData(@"E:\My Drive\x", "Google Drive")]
    [InlineData("/home/me/pictures", null)]
    public void Matches_client_folder_names(string path, string? expected) => Assert.Equal(expected, SyncFolderDetector.MatchFolderName(path));

    [Fact]
    public void Known_client_root_is_a_hit_but_a_sibling_is_not()
    {
        var d = new SyncFolderDetector(new FakeRoots(("Yandex Disk", @"D:\YandexDisk")));
        Assert.Equal(new SyncFolderHit(SyncHitKind.KnownClient, "Yandex Disk"), d.Detect(@"D:\YandexDisk\Lib"));
        Assert.False(SyncFolderDetector.IsUnder(@"D:\YandexDiskOther", @"D:\YandexDisk"));
        Assert.True(SyncFolderDetector.IsUnder("D:/yandexdisk/Lib", @"D:\YandexDisk"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData(@"\")]
    public void Empty_root_never_matches(string root)
    {
        Assert.False(SyncFolderDetector.IsUnder(@"\Lib", root));
        Assert.False(SyncFolderDetector.IsUnder("", root));
        Assert.False(SyncFolderDetector.IsUnder("/home/me", root));
    }

    [Theory]
    [InlineData(@"C:\Users\me\Sync\new\lib", @"C:\Users\me\Sync", @"C:\Users\me\Sync")]
    [InlineData(@"C:\Users\me\Sync\new\lib\", @"C:\Users\me\Sync", @"C:\Users\me\Sync")]
    [InlineData("/data/a/b/c", "/data", "/data")]
    [InlineData("/data/a/b/c", "/data/a/b/c", "/data/a/b/c")]
    [InlineData(@"D:\x\y", "D:", "D:")]
    [InlineData("/a/b", "/", "/")]
    [InlineData("/a/b", "none", null)]
    public void Nearest_existing_ancestor_is_found(string path, string existing, string? expected) =>
        Assert.Equal(expected, SyncFolderDetector.NearestExisting(path, p => p == existing));

    [Fact]
    public void Plain_local_folder_is_not_flagged()
    {
        var path = OperatingSystem.IsWindows() ? Path.GetTempPath() : "/home/me/pictures";
        Assert.Null(new SyncFolderDetector(new FakeRoots()).Detect(path));
    }

    [Fact]
    public void Unc_path_is_a_network_drive_on_windows()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows only");
        Assert.Equal(SyncHitKind.NetworkDrive, new SyncFolderDetector(new FakeRoots()).Detect(@"\\server\share\lib")!.Kind);
    }
}
