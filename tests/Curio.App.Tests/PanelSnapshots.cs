using Avalonia.Headless;
using Avalonia.Styling;
using Curio.App.Themes;
using Curio.App.ViewModels;

namespace Curio.App.Tests;

/// <summary>Jobs, Review and Check as they stand on the library page; read the PNGs in artifacts/snapshots.</summary>
internal static class PanelSnapshots
{
    /// <summary>A file name of about 200 characters.</summary>
    public static string LongName(string ending) =>
        "holiday_in_the_mountains_with_everyone_" + string.Concat(Enumerable.Repeat("0123456789abcdef", 10)) + ending;

    public static async Task TakeAsync(RightPaneTab tab, ThemeMode mode, int width, int height, string name,
        Func<FolderFixture, Task> fill,
        Func<ValueTask>? release = null, string theme = "curio")
    {
        App.Themes.Apply(theme, mode);
        try
        {
            await using var f = await FolderFixture.OpenAsync(3, width: width, height: height);
            f.Window.RequestedThemeVariant = ThemeVariant.Default;
            f.Page.RightPane.Open(tab);
            PanelTests.Settle(f.Window);
            await fill(f);
            for (var i = 0; i < 10; i++)
            {
                PanelTests.Settle(f.Window);
                await Task.Delay(30, TestContext.Current.CancellationToken);
            }

            var frame = Snapshots.Capture(f.Window, name);
            Assert.True(Snapshots.DistinctColors(frame) >= 3);
            if (release is not null) await release();
        }
        finally
        {
            App.Themes.Apply("curio", ThemeMode.System);
        }
    }

    /// <summary>A folder beside the library with pictures to import.</summary>
    public static string Source(FolderFixture f, string name)
    {
        var folder = Path.Combine(Path.GetDirectoryName(f.SettingsPath)!, "in");
        Directory.CreateDirectory(folder);
        return Path.Combine(folder, name);
    }

    public static string Picture(FolderFixture f, string name, int seed, double scale = 1)
    {
        var path = Source(f, name);
        using var photo = ReviewFixture.Photo(400, 300, seed);
        using var sized = photo.Resize(scale);
        // Written by .NET: with a long name the path passes 260 characters, which Windows allows .NET and not libvips.
        File.WriteAllBytes(path, sized.WriteToBuffer(Path.GetExtension(name)));
        return path;
    }
}
