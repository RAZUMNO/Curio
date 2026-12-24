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
    [InlineData("one", "dark")]
    [InlineData("one", "light")]
    [InlineData("several", "dark")]
    [InlineData("several", "light")]
    [InlineData("many", "dark")]
    [InlineData("many", "light")]
    [InlineData("trash", "dark")]
    [InlineData("trash", "light")]
    public async Task Tags(string what, string variant)
    {
        await using var f = await TagChipsTests.OpenAsync(5);
        f.Window.RequestedThemeVariant = variant == "dark" ? ThemeVariant.Dark : ThemeVariant.Light;
        await RightSideTests.PutPicturesAsync(f, f.Files);
        long[] ids = f.Files;
        var tags = f.Host.Tags;
        var ct = TestContext.Current.CancellationToken;
        await tags.AddAsync([ids[0]], Many, null, ct);
        await tags.AddAsync([ids[1], ids[2]], [Tag("1girl"), Tag("sky"), Tag("saber", "character")], null, ct);
        await tags.AddParentAsync(await tags.EnsureTagAsync(Tag("saber", "character"), ct), await tags.EnsureTagAsync(Tag("fate", "series"), ct), ct);
        await tags.SetRatingAsync([ids[0]], Core.Tags.FileRating.Sensitive, null, ct);
        if (what == "many") await tags.AddAsync([ids[0]], [.. Enumerable.Range(0, 340).Select(i => Tag($"tag{i:000}"))], null, ct);
        if (what == "trash")
        {
            await TagChipsTests.SelectAsync(f, 0);
            await f.Page.Grid!.Commands.TrashSelectedAsync();
            f.Page.SelectedView = f.Page.NavItems.First(n => n.Key == "trash");
            await f.UntilAsync(() => f.Page.Grid.IsTrashView && f.Page.Grid.Items.Count == 1);
            f.Page.Grid.Selection.Clear();
            f.Page.Grid.Selection.Select(0);
            TagChipsTests.Pump(f);
        }
        else if (what == "several") await TagChipsTests.SelectAsync(f, 0, 1, 2);
        else await TagChipsTests.SelectAsync(f, 0);

        var panel = f.Page.Tags!;
        await f.UntilAsync(() => panel.Idle.IsCompleted && panel.Items().Contains("fate"), "the panel");
        await f.UntilAsync(() => what == "several" ? f.Page.Preview!.Stack.Count == 3 && f.Page.Inspector!.HasTotal
            : f.Page.Inspector!.HasFile && f.Page.Preview!.Picture is not null, "the file");
        TagChipsTests.Pump(f);

        var shown = f.Window.GetVisualDescendants().OfType<TagPanel>().Single();
        Assert.All(shown.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible),
            b => Assert.True(b.TranslatePoint(new Point(b.Bounds.Width, 0), shown)!.Value.X <= shown.Bounds.Width + 0.5, b.Name));
        Snapshots.Capture(f.Window, $"mda-tags-{what}-{variant}");
    }
}

internal static class TagPanelTestExtensions
{
    public static IEnumerable<string> Items(this TagPanelViewModel panel) => panel.Groups.SelectMany(g => g.Tags).Select(i => i.Row.Name);
}
