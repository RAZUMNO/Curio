using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Avalonia.Styling;
using Avalonia.VisualTree;
using Curio.App.Controls;
using Curio.App.Resources;
using Curio.App.Services;
using Curio.App.Themes;
using Curio.App.Themes.Endfield;
using Curio.App.ViewModels;
using Curio.App.Views;
using Xunit;

namespace Curio.App.Tests;

/// <summary>Endfield's page, sidebar and file information as docs/design/boards/endfield-dark.html draws them.</summary>
public sealed class EndfieldScreensTests : IDisposable
{
    public EndfieldScreensTests() => App.Themes.Apply(EndfieldTheme.ThemeKey, ThemeMode.Dark);

    public void Dispose() => App.Themes.Apply("curio", ThemeMode.System);

    private static Rect Box(Window window, Visual control) =>
        new(control.TranslatePoint(default, window)!.Value, control.Bounds.Size);

    private static async Task<FolderFixture> OpenWithSelectionAsync(int width = 1440, string? name = null)
    {
        var f = await FolderFixture.OpenAsync(3, width: width, height: 900);
        f.Window.RequestedThemeVariant = ThemeVariant.Default;   // the mode is the theme service's
        await f.Host.Session.Db.Writer.RunAsync((c, tx) =>
        {
            using var cmd = c.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "INSERT INTO file_names(file_id, name, source, first_seen) SELECT id, $name, 'import', 0 FROM files";
            cmd.Parameters.AddWithValue("$name", name ?? "dancing_fox.png");
            return cmd.ExecuteNonQuery();
        });
        f.Page.Grid!.Selection.Source = f.Page.Grid.Items;
        TagChipsTests.Pump(f);
        f.Page.Grid.Selection.Select(0);
        f.Page.ShowSelection();
        await f.UntilAsync(() => f.Page.Preview!.FileName is not null && f.Page.Inspector!.HasFile, "the file");
        await WholeLook.SettleAsync(f.Window);
        return f;
    }

    [AvaloniaFact]
    public async Task The_preview_has_the_kind_the_strip_and_the_file_name()
    {
        await using var f = await OpenWithSelectionAsync();
        var window = f.Window;

        Assert.Equal(250, Box(window, f.Named<Border>("PreviewSlot")).Height, 0.5);
        Assert.Equal("PNG", f.Named<TextBlock>("PreviewKind").Text);
        Assert.Equal(FontWeight.Medium, f.Named<TextBlock>("PreviewKind").FontWeight);
        var strip = f.Named<Border>("NameStrip");
        Assert.Equal("dancing_fox", f.Named<TextBlock>("PreviewName").Text);
        Assert.Equal(38, strip.Bounds.Height, 0.5);
        var full = f.Named<TextBlock>("PreviewFullName");
        Assert.Equal("dancing_fox.png", full.Text);
        Assert.True(full.IsEffectivelyVisible);
        Assert.True(Box(window, full).Top >= Box(window, strip).Bottom + 9);
    }

    // TagColor binds again when the group changes while it is shown; the name stays grey, the dot takes the colour.
    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_group_name_stays_grey_when_its_group_changes(bool dark)
    {
        App.Themes.Apply(EndfieldTheme.ThemeKey, dark ? ThemeMode.Dark : ThemeMode.Light);
        await using var f = await TagChipsTests.OpenAsync(1);
        f.Window.RequestedThemeVariant = ThemeVariant.Default;
        await f.Host.Tags.AddAsync([f.Files[0]], [TagFixture.Tag("jungle")], null, TestContext.Current.CancellationToken);
        await TagChipsTests.SelectAsync(f, 0);
        await f.UntilAsync(() => f.Window.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Name == "GroupName"), "the group");
        TagChipsTests.Pump(f);
        var name = f.Window.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Name == "GroupName");
        var grey = ((ISolidColorBrush)name.Foreground!).Color;

        TagColor.SetKey(name, "red");
        TagChipsTests.Pump(f);

        Assert.Equal(grey, ((ISolidColorBrush)name.Foreground!).Color);
        Assert.True(name.TryFindResource("TextSecondaryBrush", name.ActualThemeVariant, out var secondary));
        Assert.Equal(((ISolidColorBrush)secondary!).Color, grey);
    }

    // As drawn at 1440 x 900: tiles 218 high from y 178, rows 234 apart.
    [AvaloniaFact]
    public async Task The_rows_of_tiles_are_the_drawings()
    {
        await using var f = await FolderFixture.OpenAsync(12, width: 1440, height: 900);
        f.Window.RequestedThemeVariant = ThemeVariant.Default;
        await WholeLook.SettleAsync(f.Window);

        var tiles = f.Window.GetVisualDescendants().OfType<TileView>().Where(t => t.IsEffectivelyVisible)
            .Select(t => Box(f.Window, t)).OrderBy(b => b.Y).ThenBy(b => b.X).ToList();
        Assert.All(tiles, t => Assert.Equal(218, t.Height, 0.5));
        var rows = tiles.Select(t => t.Y).Distinct().ToList();
        Assert.Equal(178, rows[0], 0.5);
        Assert.Equal(234, rows[1] - rows[0], 0.5);
    }

    [AvaloniaFact]
    public async Task The_facts_stand_in_two_columns()
    {
        await using var f = await OpenWithSelectionAsync();
        var facts = f.Named<ItemsControl>("Facts");
        var labels = facts.GetVisualDescendants().OfType<TextBlock>().Where(t => t.Classes.Contains("secondary"))
            .ToDictionary(t => t.Text!, t => Box(f.Window, t));

        Assert.Equal(labels[Strings.InspectorType].Y, labels[Strings.InspectorSize].Y, 0.5);
        Assert.True(labels[Strings.InspectorSize].X > labels[Strings.InspectorType].Right);
        Assert.Equal(labels[Strings.InspectorType].X, labels[Strings.InspectorDimensions].X, 0.5);
    }

    [AvaloniaFact]
    public async Task A_long_name_wraps_inside_the_strip()
    {
        var name = string.Concat(Enumerable.Repeat("абвгдежзик", 8));
        await using var f = await OpenWithSelectionAsync(name: name + ".png");
        var inspector = f.Named<Border>("Inspector");
        var column = f.Named<Grid>("LayoutGrid").ColumnDefinitions[4];
        column.MinWidth = 0;
        column.Width = new GridLength(280);
        await WholeLook.SettleAsync(f.Window);
        Snapshots.Capture(f.Window, "ef-dark-long-name");

        var (strip, text) = (f.Named<Border>("NameStrip"), f.Named<TextBlock>("PreviewName"));
        var lines = text.TextLayout.TextLines;
        Assert.InRange(lines.Count, 2, 3);
        Assert.True(strip.Bounds.Height >= (lines.Count * text.LineHeight) + 13 - 0.5, $"the strip is {strip.Bounds.Height} high");
        Assert.All(lines, l => Assert.True(l.Width <= text.Bounds.Width + 0.5));
        var (at, panel) = (Box(f.Window, strip), Box(f.Window, inspector));
        Assert.True(at.Left >= panel.Left && at.Right <= panel.Right + 0.5, $"{at} leaves {panel}");
        Assert.True(at.Contains(Box(f.Window, text)), "the name leaves the strip");
        Assert.Equal(name + ".png", ToolTip.GetTip(text));
    }

    // The page's picture runs under the sidebar and the grid alike: at the splitter both sides have one colour.
    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_page_has_no_seam_at_the_splitter(bool dark)
    {
        App.Themes.Apply(EndfieldTheme.ThemeKey, dark ? ThemeMode.Dark : ThemeMode.Light);
        await using var f = await FolderFixture.OpenAsync(0, width: 1440, height: 900);
        f.Window.RequestedThemeVariant = ThemeVariant.Default;
        await WholeLook.SettleAsync(f.Window);
        var sidebar = Box(f.Window, f.Named<Border>("Sidebar"));
        using var frame = Snapshots.Capture(f.Window, $"ef-{(dark ? "dark" : "light")}-seam");

        for (var y = (int)sidebar.Top + 2; y < 898; y += 8)
        {
            var left = Rgb(frame, (int)sidebar.Right - 3, y);
            var right = Rgb(frame, (int)sidebar.Right + 3, y);
            Assert.True(Math.Abs(left.R - right.R) <= 3 && Math.Abs(left.G - right.G) <= 3 && Math.Abs(left.B - right.B) <= 3,
                $"at {y}: {left} and {right}");
        }

        // And it is the glowing page: the yellow glow at the lower left.
        var glow = Rgb(frame, 60, 738);
        if (dark) Assert.True(glow.R - glow.B >= 8, $"no glow: {glow}");
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_message_has_its_orange_diamond(bool shown)
    {
        await using var f = await FolderFixture.OpenAsync(3, width: 1440, height: 900);
        using var messages = new ToastHostViewModel(AvaloniaUiDispatcher.Instance, (_, c) => Task.Delay(Timeout.InfiniteTimeSpan, c));
        f.Page.Messages = messages;
        if (shown) messages.Show(new ToastMessage("Archived 1 file.", []));
        await WholeLook.SettleAsync(f.Window);

        var diamonds = f.Window.GetVisualDescendants().OfType<Border>().Where(b => b.Name == "Diamond").ToList();
        Assert.Equal(shown, diamonds.Any(d => d.IsEffectivelyVisible && d.Bounds.Width > 0));
        f.Page.Messages = null;
    }

    private static Color Rgb(Avalonia.Media.Imaging.WriteableBitmap frame, int x, int y)
    {
        var pixel = Snapshots.PixelAt(frame, x, y);
        using var locked = frame.Lock();
        var red = locked.Format == Avalonia.Platform.PixelFormat.Rgba8888 ? 0 : 16;
        return Color.FromRgb((byte)(pixel >> red), (byte)(pixel >> 8), (byte)(pixel >> (16 - red)));
    }
}
