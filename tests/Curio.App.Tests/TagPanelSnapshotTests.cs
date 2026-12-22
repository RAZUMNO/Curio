using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Curio.App.ViewModels;
using Curio.App.Views;
using Curio.Data.Tags;
using static Curio.App.Tests.TagFixture;

namespace Curio.App.Tests;

/// <summary>The Info tab as the user sees it; read the PNGs in artifacts/snapshots.</summary>
public class TagPanelSnapshotTests
{
    private static readonly TagRequest[] Many =
    [
        Tag("1girl"), Tag("blue_eyes"), Tag("a_very_long_tag_name_that_cannot_possibly_fit_on_one_line_of_the_panel"), Tag("空と雲"),
        Tag("wlop", "artist"), Tag("セイバー・オルタ", "character"), Tag("saber", "character"), Tag("highres", "meta"),
    ];

    [AvaloniaTheory]
    [InlineData("one-file", "dark")]
    [InlineData("one-file", "light")]
    [InlineData("many-files", "dark")]
    [InlineData("many-files", "light")]
    [InlineData("trash", "dark")]
    [InlineData("trash", "light")]
    public async Task Tags(string what, string variant)
    {
        await using var p = await GridRefreshTests.Page.OpenAsync(5);
        p.Window.RequestedThemeVariant = variant == "dark" ? ThemeVariant.Dark : ThemeVariant.Light;
        p.Window.Height = 900;
        await p.PumpAsync(() => p.Grid.Items.Count == 5);
        long[] ids = [.. Enumerable.Range(0, 5).Select(p.Grid.Items.IdAt)];
        var tags = p.Library.Host!.Tags;
        var ct = TestContext.Current.CancellationToken;
        await tags.AddAsync([ids[0]], Many, null, ct);
        await tags.AddAsync([ids[1], ids[2]], [Tag("1girl"), Tag("sky"), Tag("saber", "character")], null, ct);
        await tags.AddParentAsync(await tags.EnsureTagAsync(Tag("saber", "character"), ct), await tags.EnsureTagAsync(Tag("fate", "series"), ct), ct);
        await tags.SetRatingAsync([ids[0]], Core.Tags.FileRating.Sensitive, null, ct);
        if (what == "trash")
        {
            p.ClickTile(0);
            await p.Grid.Commands.TrashSelectedAsync();
            p.Library.SelectedView = p.Library.NavItems.First(n => n.Key == "trash");
            await p.PumpAsync(() => p.Grid.IsTrashView && p.Grid.Items.Count == 1);
        }

        p.ClickTile(0);
        if (what == "many-files")
        {
            p.Grid.Selection.Select(1);
            p.Grid.Selection.Select(2);
        }

        var panel = p.Library.Tags!;
        await p.PumpAsync(() => panel.Idle.IsCompleted && panel.Entries.Count > 0 && panel.Items().Any(i => i == "fate"), "the panel");
        await p.PumpAsync(() => p.Library.Inspector!.HasFile || what == "many-files", "the details");
        Dispatcher.UIThread.RunJobs();
        p.Window.UpdateLayout();

        var shown = p.Window.GetVisualDescendants().OfType<TagPanel>().Single();
        Assert.All(shown.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible),
            b => Assert.True(b.TranslatePoint(new Point(b.Bounds.Width, 0), shown)!.Value.X <= shown.Bounds.Width + 0.5, b.Name));
        Snapshots.Capture(p.Window, $"tags-{what}-{variant}");
    }
}

internal static class TagPanelTestExtensions
{
    public static IEnumerable<string> Items(this TagPanelViewModel panel) => panel.Groups.SelectMany(g => g.Tags).Select(i => i.Row.Name);
}
