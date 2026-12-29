using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Curio.App.Themes;
using NetVips;
using Xunit;

namespace Curio.App.Tests;

/// <summary>
/// Makes the pictures of the themes in Settings and the README's picture of each theme but Curio, from the real library page over the boards' sample pictures (Cleveland
/// Museum of Art, CC0: docs/design/README.md). Skipped unless CURIO_MAKE_THEME_PICTURES is set.
/// </summary>
public sealed class ThemePictures
{
    private const int Width = 656;
    private const int Height = 410;

    [AvaloniaFact]
    public async Task Make_the_theme_pictures()
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("CURIO_MAKE_THEME_PICTURES") is { Length: > 0 },
            "set CURIO_MAKE_THEME_PICTURES to make them");
        string[] samples =
        [
            "shower", "tiger", "fuji", "coral", "flowers", "fox", "turner", "helmet", "crow", "takigawa",
            "planes", "passion", "heade", "redon", "rain", "peaches", "flirt", "nocturne", "denis", "court",
        ];
        var folder = Path.Combine(RepoPaths.Root, "src", "Curio.App", "Assets", "Themes");
        Directory.CreateDirectory(folder);
        try
        {
            foreach (var entry in ThemeList.All)
            {
                App.Themes.Apply(entry.Key, ThemeMode.Dark);
                await using var f = await FolderFixture.OpenAsync(samples.Length, width: 1312, height: 820);
                await RightSideTests.PutPicturesAsync(f, f.Files, samples);
                var prints = await f.FolderAsync("Japanese prints");
                await f.FolderAsync("Paintings");
                await f.FolderAsync("Studies", prints);
                await f.PutAsync(prints, f.Files[..6]);
                // Facts like a real library's, in place of the seeded ones.
                await f.Host.Session.Db.Writer.RunAsync((c, tx) =>
                {
                    using var cmd = c.CreateCommand();
                    cmd.Transaction = tx;
                    cmd.CommandText = "UPDATE files SET width = 2400, height = 3000, size = 1843200, imported_at = 1796300000000, " +
                        "mime = 'image/jpeg', ext = 'jpg'";
                    return cmd.ExecuteNonQuery();
                });
                await f.Host.Tags.AddAsync(f.Files,
                    [TagFixture.Tag("utagawa_hiroshige", "artist"), TagFixture.Tag("woodblock_print", "meta"), TagFixture.Tag("landscape")],
                    null, TestContext.Current.CancellationToken);
                var grid = f.Page.Grid!;
                grid.Selection.Source = grid.Items;
                grid.Selection.Select(1);
                await f.UntilAsync(() => f.Page.Preview!.Picture is not null, "the preview");
                await f.UntilAsync(() =>
                {
                    var tiles = f.Window.GetVisualDescendants().OfType<Controls.TileView>().ToList();
                    return tiles.Count > 0 && tiles.All(t => t.DataContext is ViewModels.FileTile { Thumbnail: not null });
                }, "the tiles");
                await f.UntilAsync(() => f.Page.Tags!.Idle.IsCompleted && f.Page.Tags.Entries.Count > 0, "the tags");
                f.Window.UpdateLayout();

                var shot = Path.Combine(RepoPaths.Snapshots, $"theme-picture-{entry.Key}.png");
                Snapshots.Capture(f.Window, Path.GetFileNameWithoutExtension(shot));
                using var small = NetVips.Image.Thumbnail(shot, Width, height: Height);
                var file = Path.Combine(folder, entry.Key + ".webp");
                for (var quality = 85; ; quality -= 5)
                {
                    small.Webpsave(file, q: quality, effort: 6, smartSubsample: true);
                    if (new FileInfo(file).Length <= 60 * 1024) break;
                    Assert.True(quality > 30, "the picture cannot be made small enough");
                }

                if (entry.Key == ThemeList.Default.Key) continue;
                f.Window.Width = 1440;
                f.Window.Height = 900;
                await f.UntilAsync(() => f.Window.GetVisualDescendants().OfType<Controls.TileView>()
                    .All(t => t.DataContext is ViewModels.FileTile { Thumbnail: not null }), "the tiles of the wider window");
                f.Window.UpdateLayout();
                Snapshots.Capture(f.Window, $"readme-{entry.Key}");
                using var shown = NetVips.Image.NewFromFile(Path.Combine(RepoPaths.Snapshots, $"readme-{entry.Key}.png"));
                shown.Webpsave(Path.Combine(RepoPaths.Root, "docs", "pictures", entry.Key + ".webp"), q: 85, effort: 6,
                    smartSubsample: true);
            }
        }
        finally
        {
            App.Themes.Apply("curio", ThemeMode.System);
        }
    }
}
