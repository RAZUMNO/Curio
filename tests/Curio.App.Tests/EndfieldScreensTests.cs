using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Curio.App.Controls;
using Curio.App.Resources;
using Curio.App.Services;
using Curio.App.Themes;
using Curio.App.Themes.Endfield;
using Curio.App.ViewModels;
using Curio.App.Views;
using Curio.Data.Tests;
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

    // The page's slow gradients step by one level of 255 at a time, which a dark, even screen shows as bands. With the
    // dithering each row is a mix of two levels, and the mean of a row moves on by less than a level.
    [AvaloniaTheory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public void The_page_has_no_bands(bool dark, bool direct)
    {
        App.Themes.Apply(EndfieldTheme.ThemeKey, dark ? ThemeMode.Dark : ThemeMode.Light);
        var window = new Window
        {
            Width = 600, Height = 700, Content = new Backdrop(), RequestedThemeVariant = ThemeVariant.Default,
            WindowDecorations = WindowDecorations.None,
        };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            var page = Glows(window, direct);
            using var frame = Snapshots.Capture(window,
                $"ef-{(dark ? "dark" : "light")}-page-glows{(direct ? "-direct" : "")}");
            Assert.Equal(direct, page.Software.Bytes == 0);
            using var pixels = frame.Lock();
            var row = new int[pixels.Size.Width];
            var means = new List<double>();
            for (var y = 0; y < pixels.Size.Height; y++)
            {
                Marshal.Copy(pixels.Address + (y * pixels.RowBytes), row, 0, row.Length);
                means.Add(row.Skip(380).Take(128).Average(p => (p >> 8) & 0xFF));   // green, clear of the sidebar's veil
            }

            // The light mode's fine lines repeat every 3 rows: take three rows as one.
            var of3 = means.Chunk(3).Where(c => c.Length == 3).Select(c => c.Average()).ToList();
            var steps = of3.Zip(of3.Skip(1), (a, b) => Math.Abs(a - b)).ToList();
            Assert.InRange(steps.Max(), 0, 0.75);   // one level without it
        }
        finally
        {
            window.Close();
        }
    }

    private static PageGlows Glows(Window window, bool direct)
    {
        var page = window.GetVisualDescendants().OfType<PageGlows>().Single();
        window.CaptureRenderedFrame()?.Dispose();   // the paint that showing the window asked for
        page.Direct = direct;
        page.Software.Release();
        page.InvalidateVisual();
        Dispatcher.UIThread.RunJobs();
        return page;
    }

    // The processor's picture against the graphics card's, the dither averaged out over 8 x 8 pixels.
    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void Both_ways_draw_the_same_page(bool dark)
    {
        App.Themes.Apply(EndfieldTheme.ThemeKey, dark ? ThemeMode.Dark : ThemeMode.Light);

        // Each way in its own window, so that neither picture has anything of the other's.
        static List<double> Means(bool direct)
        {
            var window = new Window
            {
                Width = 600, Height = 700, Content = new Backdrop(), RequestedThemeVariant = ThemeVariant.Default,
                WindowDecorations = WindowDecorations.None,
            };
            try
            {
                window.Show();
                Dispatcher.UIThread.RunJobs();
                var page = Glows(window, direct);
                using var frame = window.CaptureRenderedFrame()!;
                Assert.Equal(direct, page.Software.Bytes == 0);
                using var pixels = frame.Lock();
                var (width, height) = (pixels.Size.Width, pixels.Size.Height);
                var all = new int[width * height];
                for (var y = 0; y < height; y++)
                    Marshal.Copy(pixels.Address + (y * pixels.RowBytes), all, y * width, width);

                var means = new List<double>();
                for (var top = 0; top + 8 <= height; top += 8)
                {
                    for (var left = 0; left + 8 <= width; left += 8)
                    {
                        for (var shift = 0; shift < 24; shift += 8)
                        {
                            means.Add(Enumerable.Range(0, 64)
                                .Average(i => (all[((top + (i / 8)) * width) + left + (i % 8)] >> shift) & 0xFF));
                        }
                    }
                }

                return means;
            }
            finally
            {
                window.Close();
            }
        }

        var (software, direct) = (Means(false), Means(true));

        Assert.Equal(software.Count, direct.Count);
        Assert.InRange(software.Zip(direct, (a, b) => Math.Abs(a - b)).Max(), 0, 1);
    }

    // Where the processor draws, the page is composed once for its size and colours; a paint after that only reads it.
    [AvaloniaFact]
    public void The_page_is_composed_once_for_a_size_and_colours()
    {
        App.Themes.Apply(EndfieldTheme.ThemeKey, ThemeMode.Dark);
        var window = new Window { Width = 600, Height = 400, Content = new Backdrop(), RequestedThemeVariant = ThemeVariant.Default };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            var page = window.GetVisualDescendants().OfType<PageGlows>().Single();
            void Paint()
            {
                page.InvalidateVisual();
                Dispatcher.UIThread.RunJobs();
                using var frame = window.CaptureRenderedFrame();
            }

            Paint();
            Paint();
            Assert.Equal(1, page.Software.Composed);

            App.Themes.Apply(EndfieldTheme.ThemeKey, ThemeMode.Light);
            Paint();
            Assert.Equal(2, page.Software.Composed);

            window.Width = 700;
            Paint();
            Assert.Equal(3, page.Software.Composed);
            Assert.InRange(page.Software.Bytes, 1, 1_500_000);

            window.Content = null;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(0, page.Software.Bytes);
        }
        finally
        {
            window.Close();
        }
    }

    // A grid of points 8 apart would be 8 MB here.
    [AvaloniaFact]
    public void A_very_large_page_is_composed_within_2_MB()
    {
        App.Themes.Apply(EndfieldTheme.ThemeKey, ThemeMode.Dark);
        var window = new Window { Width = 7680, Height = 4320, Content = new Backdrop(), RequestedThemeVariant = ThemeVariant.Default };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            using var frame = window.CaptureRenderedFrame();
            var page = window.GetVisualDescendants().OfType<PageGlows>().Single();
            Assert.InRange(page.Software.Bytes, 1, 1_500_000);
        }
        finally
        {
            window.Close();
        }
    }

    // The game's second outline is yellow. A red button keeps white, and the light mode black.
    [AvaloniaTheory]
    [InlineData(true, false, "#FFFFF500")]
    [InlineData(true, true, "#FFFFFFFF")]
    [InlineData(false, false, "#FF191919")]
    [InlineData(false, true, "#FF191919")]
    public void The_outline_round_the_marked_button_has_the_games_colour(bool dark, bool danger, string colour)
    {
        App.Themes.Apply(EndfieldTheme.ThemeKey, dark ? ThemeMode.Dark : ThemeMode.Light);
        var button = new Button { Content = "Ok", IsDefault = true, Classes = { "enter" } };
        button.Classes.Add(danger ? "danger" : "main");
        var window = new Window { Content = button, RequestedThemeVariant = ThemeVariant.Default };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();

            var ring = button.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "EnterOutline");
            Assert.True(ring.IsVisible);
            Assert.Equal(Color.Parse(colour), ((ISolidColorBrush)ring.BorderBrush!).Color);
        }
        finally
        {
            window.Close();
        }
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

    private static bool Round(EmptyNote note) => note.GetVisualDescendants().OfType<RadarField>().Any(r => r.Bounds.Width > 0);

    // The empty Inbox, whose two buttons make it the fullest empty page.
    [AvaloniaTheory]
    [InlineData(900, 560, false)]
    [InlineData(1440, 900, true)]
    public async Task The_round_screen_leaves_room_for_the_buttons(int width, int height, bool round)
    {
        await using var f = await FolderFixture.OpenAsync(0, width: width, height: height);
        f.Window.RequestedThemeVariant = ThemeVariant.Default;
        var note = f.Named<EmptyNote>("EmptyState");
        await f.UntilAsync(() => note.IsEffectivelyVisible && !string.IsNullOrEmpty(note.Title), "the empty Inbox");
        await WholeLook.SettleAsync(f.Window);
        Snapshots.Capture(f.Window, $"ef-dark-round-{width}");

        Assert.Equal(round, Round(note));
        var area = Box(f.Window, (Control)note.GetVisualParent()!);
        var parts = note.GetVisualDescendants().OfType<Control>()
            .Where(c => c.IsEffectivelyVisible && c.Bounds.Width > 0 && c.Opacity > 0
                && c is Button or ThemeIcon { TemplatedParent: EmptyNote } or TextBlock { Text.Length: > 0, TemplatedParent: EmptyNote })
            .Select(c => (c, At: Box(f.Window, c))).ToList();
        Assert.Equal(5, parts.Count);   // icon, title, hint and two buttons
        foreach (var (part, at) in parts)
        {
            Assert.True(area.Contains(at), $"{part.GetType().Name} at {at} in {area}");
            Assert.True(part.Bounds.Width >= part.DesiredSize.Width - part.Margin.Left - part.Margin.Right - 0.5, $"{part} is cut");
            foreach (var (other, there) in parts)
            {
                var both = at.Intersect(there);
                Assert.False(other != part && both is { Width: > 0.5, Height: > 0.5 }, $"{part} {at} over {other} {there}");
            }
        }

        if (!round) return;
        // All of it inside the disc, round its middle.
        var field = note.GetVisualDescendants().OfType<RadarField>().Single();
        // No dot and no dash of the disc under a word, the icon or a button.
        Assert.NotEmpty(field.Marks);
        var toWindow = field.TransformToVisual(f.Window)!.Value;
        foreach (var mark in field.Marks)
        {
            var there = mark.TransformToAABB(toWindow);
            foreach (var (part, at) in parts)
            {
                var own = part is TextBlock text ? WordRects.Words(text, at.Size).Translate(at.Position) : at;
                Assert.False(own.Intersects(there), $"{there} under {part.GetType().Name} at {own}");
            }
        }

        var centre = field.TranslatePoint(new Point(field.Bounds.Width / 2, field.Bounds.Height / 2), f.Window)!.Value;
        foreach (var (part, at) in parts)
        {
            foreach (var corner in new[] { at.TopLeft, at.TopRight, at.BottomLeft, at.BottomRight })
            {
                var away = corner - centre;
                Assert.True(Math.Sqrt((away.X * away.X) + (away.Y * away.Y)) <= 232, $"{part} {at} leaves the disc at {centre}");
            }
        }
    }

    // 464, 400 or 340 across, as the room allows; in a low window and a narrow panel icon and text alone.
    [AvaloniaTheory]
    [InlineData(900, 900, 800, 720, 464)]
    [InlineData(900, 760, 800, 480, 400)]
    [InlineData(900, 760, 800, 400, 340)]
    [InlineData(900, 760, 800, 360, 0)]
    [InlineData(900, 900, 336, 700, 0)]
    [InlineData(900, 690, 800, 600, 0)]
    public void The_round_screen_is_as_large_as_the_room(int width, int height, int roomWidth, int roomHeight, int disc)
    {
        var note = new EmptyNote { IconKey = "EmptyTrashGeometry", Title = Strings.EmptyTrash };
        var window = new Window
        {
            Width = width, Height = height, Content = new Border { Width = roomWidth, Height = roomHeight, Child = note },
        };
        try
        {
            window.Show();
            window.UpdateLayout();

            var field = note.GetVisualDescendants().OfType<RadarField>().Single();
            Assert.Equal(disc > 0, Round(note));
            if (disc > 0) Assert.Equal(disc, 464 * (field.RenderTransform?.Value.M11 ?? 1), 0.5);
            var title = note.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Name == "Title");
            Assert.Equal(disc > 0 ? 19 : 16, title.FontSize);
        }
        finally
        {
            window.Close();
        }
    }

    public static TheoryData<string, bool> Dialogs()
    {
        var data = new TheoryData<string, bool>();
        foreach (var name in DialogLookTests.AllDialogs.Select(d => d.Data).Concat(["delete-forever", "empty-trash"]))
        {
            data.Add(name, true);
            data.Add(name, false);
        }

        return data;
    }

    // Spec §7's dialogs: the yellow band, the drawn surface, buttons 40 high, all of it in the smallest window.
    [AvaloniaTheory]
    [MemberData(nameof(Dialogs))]
    public async Task A_dialog_has_its_band_and_fits(string name, bool dark)
    {
        App.Themes.Apply(EndfieldTheme.ThemeKey, dark ? ThemeMode.Dark : ThemeMode.Light);
        await using var subject = name switch
        {
            "delete-forever" => Confirm(Strings.DeleteForeverTitle, string.Format(Strings.DeleteForeverMany, 500_000, "1.2 TB"),
                Strings.GridDeleteForever),
            "empty-trash" => Confirm(Strings.EmptyTrashTitle,
                string.Format(Strings.DeleteForeverMany, 12_345, "48 GB") + " " + Strings.EmptyTrashHidden, Strings.GridEmptyTrash),
            _ => await DialogLookTests.CreateAsync(name),
        };
        var dialog = subject.Dialog;
        var owner = new MainWindow { DataContext = UiTestHarness.DemoShell(0), Width = 900, Height = 560 };
        owner.Show();
        try
        {
            dialog.RequestedThemeVariant = ThemeVariant.Default;
            _ = dialog.ShowDialog(owner);
            await WholeLook.SettleAsync(dialog);
            var picture = $"ef-{(dark ? "dark" : "light")}-dialog-{name}";
            var found = LookChecks.Contrast(dialog, picture);
            using var frame = Snapshots.Capture(dialog, picture);

            Assert.True(found.Count == 0, string.Join(Environment.NewLine, found));
            if (!dialog.CanResize) Assert.True(dialog.Bounds.Height <= 544, $"{dialog.Bounds.Height} high");
            if (name is "confirm" or "unused-tags") Assert.Equal(470, dialog.ClientSize.Width);
            var band = dialog.GetVisualDescendants().OfType<Panel>().Single(p => p.Name == "Band");
            Assert.Equal(new Rect(0, 0, dialog.ClientSize.Width, 22), Box(dialog, band));
            // Yellow with its lines: most of the band is the bare yellow, some of it a line.
            var yellow = Enumerable.Range(0, (int)dialog.ClientSize.Width).Count(at => Rgb(frame, at, 11) == Color.Parse("#FFFFF500"));
            Assert.InRange(yellow, (int)dialog.ClientSize.Width / 2, (int)dialog.ClientSize.Width - 8);
            Assert.Equal(Color.Parse(dark ? "#FF1F2020" : "#FFF2F2F1"), ((ISolidColorBrush)dialog.Background!).Color);
            var title = dialog.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Name == "DialogTitle");
            Assert.Equal(FontWeight.Medium, title.FontWeight);
            var buttons = dialog.GetVisualDescendants().OfType<ContentPresenter>().Single(p => p.Name == "Foot")
                .GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible).ToList();
            Assert.NotEmpty(buttons);
            foreach (var button in buttons)
            {
                Assert.Equal(40, button.Bounds.Height, 0.5);
                // With the 4 px of the second outline round it.
                Assert.True(new Rect(dialog.ClientSize).Contains(Box(dialog, button).Inflate(4)), $"{button.Name} at {Box(dialog, button)}");
                Assert.True(button.Bounds.Width >= button.DesiredSize.Width - button.Margin.Left - button.Margin.Right - 0.5,
                    $"{button.Name} is cut");
            }
        }
        finally
        {
            owner.Close();
        }

        static DialogLookTests.Subject Confirm(string title, string message, string confirm) =>
            new(new ConfirmDialog(title, message, confirm, cancelByDefault: true, danger: true));
    }

    // The table's rows stand in the game's edge, as the facts do.
    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_tags_table_has_edged_rows(bool dark)
    {
        App.Themes.Apply(EndfieldTheme.ThemeKey, dark ? ThemeMode.Dark : ThemeMode.Light);
        await using var f = await FolderFixture.OpenAsync(3, width: 1440, height: 900);
        f.Window.RequestedThemeVariant = ThemeVariant.Default;
        await f.UntilAsync(() => f.Page.Grid!.Items.Count == 3, "the files");
        await f.Host.Tags.AddAsync([.. f.Files], [TagFixture.Tag("landscape"), TagFixture.Tag("sky")], null,
            TestContext.Current.CancellationToken);
        f.Page.SelectedView = f.Page.NavItems.Single(n => n.Key == "tags");
        await f.UntilAsync(() => f.Page.TagsPage!.Idle.IsCompleted && f.Page.TagsPage.Rows.Count == 2, "the tags");
        await WholeLook.SettleAsync(f.Window);
        var list = f.Named<ListBox>("TagList");
        var rows = list.GetRealizedContainers().Select(c => Box(f.Window, c)).OrderBy(b => b.Y).ToList();
        using var frame = Snapshots.Capture(f.Window, $"ef-{(dark ? "dark" : "light")}-tags-rows");

        Assert.Equal(2, rows.Count);
        var edge = Color.Parse(dark ? "#FF4F5153" : "#FFC2C2C1");
        var x = (int)rows[0].X + 100;
        Assert.Equal(edge, Rgb(frame, x, (int)rows[0].Y + 1));
        Assert.Equal(edge, Rgb(frame, x, (int)rows[0].Bottom - 2));
        Assert.NotEqual(edge, Rgb(frame, x, (int)rows[0].Y + 4));
    }

    private static Color Rgb(Avalonia.Media.Imaging.WriteableBitmap frame, int x, int y)
    {
        var pixel = Snapshots.PixelAt(frame, x, y);
        using var locked = frame.Lock();
        var red = locked.Format == Avalonia.Platform.PixelFormat.Rgba8888 ? 0 : 16;
        return Color.FromRgb((byte)(pixel >> red), (byte)(pixel >> 8), (byte)(pixel >> (16 - red)));
    }
}
