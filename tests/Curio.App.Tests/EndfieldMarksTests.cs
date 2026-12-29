using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Curio.App.Controls;
using Curio.App.Services;
using Curio.App.Themes;
using Curio.App.Themes.Endfield;
using Curio.App.ViewModels;
using Curio.App.Views;
using Xunit;

namespace Curio.App.Tests;

/// <summary>Endfield's marks: chosen and hovered edged rows, the focus on a segment, the height lines of the larger surfaces.</summary>
public sealed class EndfieldMarksTests : IDisposable
{
    public void Dispose() => App.Themes.Apply("curio", ThemeMode.System);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_selected_and_a_hovered_tag_row_differ_from_a_plain_one(bool dark)
    {
        Apply(dark);
        await using var f = await TagsAsync("landscape", "sky", "water");
        var list = f.Named<ListBox>("TagList");
        list.SelectedIndex = 0;
        await WholeLook.SettleAsync(f.Window);
        var rows = list.GetRealizedContainers().OrderBy(c => c.TranslatePoint(default, f.Window)!.Value.Y).ToList();
        f.Window.MouseMove(Box(f.Window, rows[1]).Center);
        await WholeLook.SettleAsync(f.Window);

        using var frame = Snapshots.Capture(f.Window, $"ef-{Mode(dark)}-tags-marks");

        MarkedRows(frame, dark, Box(f.Window, rows[0]), Box(f.Window, rows[1]), Box(f.Window, rows[2]));
        Assert.Empty(LookChecks.Contrast(f.Window, $"ef-{Mode(dark)}-tags-marks-contrast"));
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_selected_and_a_hovered_settings_section_differ_from_a_plain_one(bool dark)
    {
        Apply(dark);
        await using var subject = await DialogLookTests.CreateAsync("settings");
        var window = subject.Dialog;
        window.RequestedThemeVariant = ThemeVariant.Default;
        window.Show();
        await WholeLook.SettleAsync(window);
        var rows = window.GetVisualDescendants().OfType<ListBoxItem>().Where(i => i.Name?.EndsWith("Item") == true && i.IsVisible)
            .OrderBy(i => i.TranslatePoint(default, window)!.Value.Y).ToList();
        window.MouseMove(Box(window, rows[1]).Center);
        await WholeLook.SettleAsync(window);

        using var frame = Snapshots.Capture(window, $"ef-{Mode(dark)}-settings-marks");

        // The row's picture is its box without the 2 above and below it.
        Rect Seen(int i) => Box(window, rows[i]).Deflate(new Thickness(0, 2));
        MarkedRows(frame, dark, Seen(0), Seen(1), Seen(2));
        Assert.Empty(LookChecks.Contrast(window, $"ef-{Mode(dark)}-settings-marks-contrast"));
    }

    // Selected, hovered, plain: by their grey at both ends, and the bar at the selected one's left.
    private static void MarkedRows(WriteableBitmap frame, bool dark, Rect selected, Rect hovered, Rect plain)
    {
        var way = dark ? 1 : -1;   // lighter in the dark, darker in the light
        foreach (var end in new Func<Rect, int>[] { r => (int)r.X + 10, r => (int)r.Right - 6 })
        {
            int At(Rect row) => Grey(frame, end(row), (int)row.Y + 4);
            Assert.True(way * (At(hovered) - At(plain)) >= 8, $"hovered {At(hovered)}, plain {At(plain)}");
            Assert.True(way * (At(selected) - At(hovered)) >= 12, $"selected {At(selected)}, hovered {At(hovered)}");
        }

        var bar = Grey(frame, (int)selected.X + 3, (int)selected.Center.Y);
        Assert.True(dark ? bar > 230 : bar < 40, $"bar {bar}");
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Keyboard_focus_shows_on_a_chosen_and_on_another_segment(bool dark)
    {
        Apply(dark);
        var list = new ListBox { ItemsSource = new[] { "System", "Light", "Dark" }, SelectedIndex = 0 };
        list.Classes.Add("segments");
        var window = new Window { Width = 320, Height = 80, Content = new Border { Padding = new Thickness(20), Child = list } };
        try
        {
            window.Show();
            await WholeLook.SettleAsync(window);
            foreach (var index in new[] { 0, 1 })
            {
                var item = (ListBoxItem)list.ContainerFromIndex(index)!;
                var at = Box(window, item);
                window.FocusManager!.Focus(null);
                await WholeLook.SettleAsync(window);
                using var without = Snapshots.Capture(window, $"ef-{Mode(dark)}-segment-{index}-plain");
                item.Focus(NavigationMethod.Tab);
                await WholeLook.SettleAsync(window);
                using var with = Snapshots.Capture(window, $"ef-{Mode(dark)}-segment-{index}-focus");

                Assert.Equal(index == 0, item.IsSelected);
                // At the middle of each side, not only at the corners.
                var missing = FocusLook.Missing(without, with, at);
                Assert.True(missing.Count == 0, $"segment {index}: nothing at the {string.Join(", ", missing)}");
            }
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Keyboard_focus_shows_on_the_chosen_theme_card(bool dark)
    {
        Apply(dark);
        await using var subject = await DialogLookTests.CreateAsync("settings");
        var window = subject.Dialog;
        window.RequestedThemeVariant = ThemeVariant.Default;
        window.Show();
        await WholeLook.SettleAsync(window);
        var list = window.GetVisualDescendants().OfType<ListBox>().Single(l => l.Name == "ThemeBox");
        var card = (ListBoxItem)list.ContainerFromIndex(list.SelectedIndex)!;
        window.FocusManager!.Focus(null);
        await WholeLook.SettleAsync(window);
        using var without = Snapshots.Capture(window, $"ef-{Mode(dark)}-card-plain");
        card.Focus(NavigationMethod.Tab);
        await WholeLook.SettleAsync(window);
        using var with = Snapshots.Capture(window, $"ef-{Mode(dark)}-card-focus");

        Assert.Empty(FocusLook.Missing(without, with, Box(window, card)));
    }

    // Measuring an empty page again at the same size keeps the screen's shrinking, and so its geometries.
    [AvaloniaTheory]
    [InlineData(480, 520)]
    [InlineData(420, 460)]
    public async Task A_smaller_round_screen_is_not_rebuilt_on_each_measure(int width, int height)
    {
        Apply(dark: true);
        var note = new EmptyNote { IconKey = "EmptyTagsGeometry", Title = "Nothing here", Text = "Add something." };
        var window = new Window { Width = width, Height = 800, Content = new Border { Height = height, Child = note } };
        try
        {
            window.Show();
            await WholeLook.SettleAsync(window);
            var round = note.GetVisualDescendants().OfType<RoundNote>().Single();
            var screen = note.GetVisualDescendants().OfType<RadarField>().Single();
            var shrunk = Assert.IsType<ScaleTransform>(screen.RenderTransform);

            round.InvalidateMeasure();
            await WholeLook.SettleAsync(window);

            Assert.Same(shrunk, screen.RenderTransform);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_larger_edged_surfaces_have_height_lines(bool dark)
    {
        Apply(dark);
        await using var f = await TagsAsync("landscape", "sky");
        f.Named<ListBox>("TagList").SelectedIndex = 0;
        var groups = f.Page.TagsPage!.GroupList;
        groups.BeginAddCommand.Execute(null);
        await WholeLook.SettleAsync(f.Window);
        f.Window.FocusManager!.Focus(null);   // no caret, which would blink between the two pictures
        await WholeLook.SettleAsync(f.Window);

        foreach (var name in new[] { "TagDetail", "GroupEditor" })
            Lined(f.Window, f.Named<Border>(name), dark, $"ef-{Mode(dark)}-lines-{name}");
        Assert.DoesNotContain(f.Named<ListBox>("TagList").GetVisualDescendants(), v => v is ContourLines);
        Assert.Empty(LookChecks.Contrast(f.Window, $"ef-{Mode(dark)}-lines-tags-contrast"));
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_settings_cards_and_sections_have_height_lines(bool dark)
    {
        Apply(dark);
        await using var subject = await DialogLookTests.CreateAsync("settings");
        var window = subject.Dialog;
        window.RequestedThemeVariant = ThemeVariant.Default;
        window.Show();
        await WholeLook.SettleAsync(window);

        var rows = window.GetVisualDescendants().OfType<ListBoxItem>().Where(i => i.Name?.EndsWith("Item") == true && i.IsVisible).ToList();
        foreach (var row in rows) Lined(window, row, dark, $"ef-{Mode(dark)}-lines-section");
        var cards = window.GetVisualDescendants().OfType<ListBox>().Single(l => l.Name == "ThemeBox").GetRealizedContainers().ToList();
        Assert.NotEmpty(cards);
        foreach (var card in cards) Assert.Single(card.GetVisualDescendants().OfType<ContourLines>(), l => l.IsEffectivelyVisible);
        Assert.Empty(LookChecks.Contrast(window, $"ef-{Mode(dark)}-lines-settings-contrast"));
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_facts_box_has_height_lines(bool dark)
    {
        Apply(dark);
        await using var f = await FolderFixture.OpenAsync(1, width: 1440, height: 900);
        f.Window.RequestedThemeVariant = ThemeVariant.Default;
        f.Page.Grid!.Selection.Source = f.Page.Grid.Items;
        TagChipsTests.Pump(f);
        f.Page.Grid.Selection.Select(0);
        f.Page.ShowSelection();
        await f.UntilAsync(() => f.Page.Inspector!.HasFile, "the file");
        await WholeLook.SettleAsync(f.Window);

        Lined(f.Window, f.Named<ItemsControl>("Facts"), dark, $"ef-{Mode(dark)}-lines-facts");
        Assert.Empty(LookChecks.Contrast(f.Window, $"ef-{Mode(dark)}-lines-facts-contrast"));
    }

    // The surface has lines, and they change its pixels by a few levels: lighter in the dark, darker in the light.
    private static void Lined(Window window, Control surface, bool dark, string name)
    {
        var lines = Assert.Single(surface.GetVisualDescendants().OfType<ContourLines>(),
            l => l.TemplatedParent is Control art && art.Classes.Contains("surfaceArt"));
        var at = Box(window, surface);
        using var with = Snapshots.Capture(window, name);
        lines.Opacity = 0;
        Dispatcher.UIThread.RunJobs();
        using var bare = Snapshots.Capture(window, name + "-bare");
        lines.Opacity = 1;
        Dispatcher.UIThread.RunJobs();

        var changes = (from y in Enumerable.Range((int)at.Y + 2, (int)at.Height - 4)
            from x in Enumerable.Range((int)at.X + 2, (int)at.Width - 4)
            let change = Grey(with, x, y) - Grey(bare, x, y)
            where change != 0
            select change).ToList();
        Assert.True(changes.Count > 40, $"{name}: {changes.Count} pixels of lines");
        Assert.All(changes, c => Assert.InRange(dark ? c : -c, 1, 14));
        Assert.True(changes.Max(Math.Abs) >= 4, $"{name}: too faint, {changes.Max(Math.Abs)}");
    }

    private static void Apply(bool dark) => App.Themes.Apply(EndfieldTheme.ThemeKey, dark ? ThemeMode.Dark : ThemeMode.Light);

    private static string Mode(bool dark) => dark ? "dark" : "light";

    private static Rect Box(Window window, Visual control) => new(control.TranslatePoint(default, window)!.Value, control.Bounds.Size);

    private static int Grey(WriteableBitmap frame, int x, int y)
    {
        var pixel = Snapshots.PixelAt(frame, x, y);
        return (int)((pixel & 0xFF) + ((pixel >> 8) & 0xFF) + ((pixel >> 16) & 0xFF)) / 3;
    }

    private static async Task<FolderFixture> TagsAsync(params string[] names)
    {
        var f = await FolderFixture.OpenAsync(3, width: 1440, height: 900);
        f.Window.RequestedThemeVariant = ThemeVariant.Default;
        await f.UntilAsync(() => f.Page.Grid!.Items.Count == 3, "the files");
        await f.Host.Tags.AddAsync([.. f.Files], [.. names.Select(n => TagFixture.Tag(n))], null, Ct);
        f.Page.SelectedView = f.Page.NavItems.Single(n => n.Key == "tags");
        await f.UntilAsync(() => f.Page.TagsPage!.Idle.IsCompleted && f.Page.TagsPage.Rows.Count == names.Length, "the tags");
        await WholeLook.SettleAsync(f.Window);
        return f;
    }
}
