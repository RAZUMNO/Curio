using Avalonia.Headless.XUnit;
using Avalonia.Threading;

namespace Curio.App.Tests;

public class FolderSnapshotTests
{
    [AvaloniaTheory]
    [InlineData("dark")]
    [InlineData("light")]
    public async Task Folder_tree(string variant)
    {
        await using var f = await FolderFixture.OpenAsync(12, variant);
        var art = await f.FolderAsync("Art");
        var fate = await f.FolderAsync("Fate", art);
        var saber = await f.FolderAsync("Saber", fate);
        await f.FolderAsync("Rin", fate);
        await f.FolderAsync("Sketches and a very long folder name that cannot fit", art);
        await f.FolderAsync("Photos");
        await f.PutAsync(saber, f.Files[..3]);
        await f.PutAsync(fate, f.Files[3..5]);
        f.Tree.Reveal(saber);
        await f.OpenFolderAsync("Fate", 5);
        f.FocusRow("Saber");
        f.Window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        var frame = Snapshots.Capture(f.Window, variant == "dark" ? "folder-tree" : "folder-tree-light");
        Assert.True(Snapshots.DistinctColors(frame) >= 4);
    }
}
