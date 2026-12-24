using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Curio.App.Controls;
using Curio.App.Resources;
using Curio.App.Services;
using Curio.App.ViewModels;
using Curio.App.Views;
using Curio.Core.Thumbs;
using Curio.Core.Hashing;

namespace Curio.App.Tests;

/// <summary>The right side of the library page over a real library; read the PNGs in artifacts/snapshots.</summary>
public class RightSideTests
{
    private static async Task SelectAsync(FolderFixture f, int index)
    {
        f.Page.Grid!.Selection.Clear();
        f.Page.Grid.Selection.Select(index);
        await f.UntilAsync(() => f.Page.Inspector!.HasFile && f.Page.Preview!.State == PreviewState.One, "the file");
        f.Window.UpdateLayout();
    }

    private static Control Side(FolderFixture f) => f.Named<Border>("Inspector");

    private static void Click(FolderFixture f, Control control) => ClickAt(f,
        control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), f.Window)!.Value);

    private static void ClickAt(FolderFixture f, Point at)
    {
        f.Window.MouseDown(at, MouseButton.Left);
        f.Window.MouseUp(at, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        f.Window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
    }

    private static void Pump(FolderFixture f)
    {
        Dispatcher.UIThread.RunJobs();
        f.Window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
    }

    private static List<string> Shown(Control within) => [.. within.GetVisualDescendants().OfType<TextBlock>()
        .Where(t => t.IsEffectivelyVisible && !string.IsNullOrEmpty(t.Text)).Select(t => t.Text!)];

    private static bool FocusInGrid(FolderFixture f) =>
        f.Window.FocusManager!.GetFocusedElement() is Visual v && v.FindAncestorOfType<ResultsGrid>() is not null;

    private static Task ExecuteAsync(FolderFixture f, string sql) => f.Host.Session.Db.Writer.RunAsync((c, tx) =>
    {
        using var cmd = c.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        return cmd.ExecuteNonQuery();
    });

    [AvaloniaFact]
    public async Task Six_facts_show_and_the_rest_is_under_More()
    {
        await using var f = await FolderFixture.OpenAsync(2, width: 1440, height: 900);
        await ExecuteAsync(f, "UPDATE files SET width = 800, height = 600, duration_ms = 5000, frame_count = 12, has_audio = 1, mime = 'video/mp4'");
        await ExecuteAsync(f, "INSERT INTO file_names(file_id, name, source, first_seen) SELECT id, 'holiday.mp4', 'import', 1 FROM files");
        await ExecuteAsync(f, "INSERT INTO known_hashes(hash, algo, status, file_id, first_seen, status_changed_at) SELECT zeroblob(32), 'sha256', 'in_library', id, 1, 1 FROM files LIMIT 1");
        var rows = f.Page.Inspector!;
        f.Page.Grid!.Selection.Source = f.Page.Grid.Items;
        await SelectAsync(f, 0);

        string[] facts = [Strings.InspectorType, Strings.InspectorSize, Strings.InspectorDimensions, Strings.InspectorDuration,
            Strings.InspectorImported, Strings.InspectorStatus];
        Assert.Equal(facts, rows.Rows.Select(r => r.Label));
        Assert.Equal([Strings.InspectorModified, Strings.InspectorFrames, Strings.InspectorAudio], rows.MoreRows.Select(r => r.Label));

        var side = Side(f);
        var expander = side.GetVisualDescendants().OfType<Expander>().Single(e => e.Name == "More");
        Assert.False(expander.IsExpanded);
        var closed = Shown(side);
        Assert.All(facts, label => Assert.Contains(label, closed));
        Assert.DoesNotContain(Strings.InspectorModified, closed);
        Assert.DoesNotContain(Strings.InspectorNames, closed);

        expander.IsExpanded = true;
        Pump(f);
        var open = Shown(side);
        Assert.All([Strings.InspectorModified, Strings.InspectorFrames, Strings.InspectorAudio, Strings.InspectorNames],
            text => Assert.Contains(text, open));
        Assert.Equal("holiday.mp4", f.Page.Preview!.FileName);
        Assert.Contains("holiday.mp4", open);

        // Its state is kept: over another file, and on a page opened later.
        await SelectAsync(f, 1);
        Assert.True(expander.IsExpanded);
        Assert.True(new InspectorViewModel(f.Host, f.Page.Ui).IsMoreOpen);
    }

    [AvaloniaFact]
    public async Task Nothing_selected_shows_the_empty_frame_and_the_sentence()
    {
        await using var f = await FolderFixture.OpenAsync(2, width: 1440, height: 900);
        Pump(f);
        var side = Side(f);
        Assert.Contains(Strings.InspectorEmpty, Shown(side));
        Assert.True(f.Named<Border>("PreviewMat").IsEffectivelyVisible);
        Assert.Equal(PreviewState.Nothing, f.Page.Preview!.State);
    }

    [AvaloniaFact]
    public async Task A_resize_or_another_theme_mode_keeps_the_picture()
    {
        await using var f = await FolderFixture.OpenAsync(2, width: 1440, height: 900);
        f.Page.Grid!.Selection.Source = f.Page.Grid.Items;
        await SelectAsync(f, 0);
        await f.UntilAsync(() => f.Page.Preview!.PlaceholderIcon is not null, "the icon of a file without bytes");
        var changes = 0;
        f.Page.Preview!.PropertyChanged += (_, e) => changes += e.PropertyName is "Picture" or "PlaceholderIcon" ? 1 : 0;

        f.Window.Width = 950;
        Pump(f);
        f.Window.RequestedThemeVariant = ThemeVariant.Light;
        Pump(f);
        f.Window.Width = 1440;
        Pump(f);

        Assert.Equal(0, changes);
    }

    [AvaloniaFact]
    public async Task A_narrow_window_opens_the_right_side_over_the_grid()
    {
        await using var f = await FolderFixture.OpenAsync(6, width: 1440, height: 900);
        var side = Side(f);
        var grid = f.Named<DockPanel>("ContentPane");
        var docked = side.Bounds.Width;
        Assert.True(side.IsEffectivelyVisible);
        Assert.False(f.Named<Button>("InfoButton").IsEffectivelyVisible);
        f.Page.RightPane.ToggleCommand.Execute(RightPaneTab.Check);
        Pump(f);

        f.Window.Width = 900;
        f.Window.Height = 560;
        Pump(f);
        await f.UntilAsync(() => f.Page.Layout.RightOverlay);
        Pump(f);
        Assert.False(side.IsEffectivelyVisible);
        var wide = grid.Bounds.Width;
        Assert.Equal(900 - 220 - 1, wide, 1.0);
        var info = f.Named<Button>("InfoButton");
        Assert.True(info.IsEffectivelyVisible);

        Click(f, info);
        Assert.True(side.IsEffectivelyVisible);
        Assert.True(f.Page.RightPane.IsInfo);
        Assert.Equal(wide, grid.Bounds.Width);   // over the grid, which does not move
        var right = side.TranslatePoint(new Point(side.Bounds.Width, 0), f.Window)!.Value.X;
        Assert.Equal(900, right, 1.0);

        // A press inside keeps it; a press on the sidebar closes it.
        ClickAt(f, side.TranslatePoint(new Point(10, 10), f.Window)!.Value);
        Assert.True(side.IsEffectivelyVisible);
        ClickAt(f, new Point(100, 450));
        Assert.False(side.IsEffectivelyVisible);
        Assert.True(FocusInGrid(f), "the focus goes back to the grid");

        // The header's buttons open it too, and Esc closes it.
        Click(f, f.Named<StateButton>("CheckButton"));
        Assert.True(side.IsEffectivelyVisible);
        Assert.True(f.Page.RightPane.IsCheck);
        f.Press(Key.Escape, PhysicalKey.Escape);
        Pump(f);
        Assert.False(side.IsEffectivelyVisible);
        Assert.True(FocusInGrid(f), "the focus goes back to the grid");

        Click(f, f.Named<StateButton>("JobsButton"));
        Click(f, f.Named<StateButton>("JobsButton"));
        Assert.False(side.IsEffectivelyVisible);

        // Widened, it is in its column again with what it showed.
        Click(f, f.Named<StateButton>("JobsButton"));
        f.Window.Width = 1440;
        Pump(f);
        await f.UntilAsync(() => !f.Page.Layout.RightOverlay);
        Pump(f);
        Assert.True(side.IsEffectivelyVisible);
        Assert.True(f.Page.RightPane.IsJobs);
        Assert.Equal(docked, side.Bounds.Width);
        Assert.Equal(1440, side.TranslatePoint(new Point(side.Bounds.Width, 0), f.Window)!.Value.X, 1.0);
        Assert.True(grid.Bounds.Width < 1440 - 220 - docked);
    }

    [AvaloniaFact]
    public async Task A_tab_picked_by_itself_does_not_open_the_closed_right_side()
    {
        await using var f = await FolderFixture.OpenAsync(2, width: 900, height: 560);
        Pump(f);
        f.Page.RightPane.SelectedTab = RightPaneTab.Jobs;   // as an import does
        Pump(f);
        Assert.False(Side(f).IsEffectivelyVisible);
        Assert.False(f.Named<StateButton>("JobsButton").IsChecked);

        Click(f, f.Named<StateButton>("JobsButton"));
        Assert.True(Side(f).IsEffectivelyVisible);
        Assert.True(f.Page.RightPane.IsJobs);
        Assert.True(f.Named<StateButton>("JobsButton").IsChecked);
    }

    [AvaloniaFact]
    public async Task T_opens_the_closed_right_side_and_focuses_the_box()
    {
        await using var f = await FolderFixture.OpenAsync(3, width: 900, height: 560);
        f.Page.Grid!.Selection.Source = f.Page.Grid.Items;
        Pump(f);
        var grid = f.Window.GetVisualDescendants().OfType<ResultsGrid>().Single();
        grid.FocusTile(0);
        f.Press(Key.Space, PhysicalKey.Space);
        await f.UntilAsync(() => f.Page.Tags!.CanEdit, "the panel");

        f.Press(Key.T, PhysicalKey.T);
        Pump(f);

        Assert.True(Side(f).IsEffectivelyVisible);
        var box = f.Named<TextBox>("TagText");
        await f.UntilAsync(() => box.IsFocused, "the box");

        f.Press(Key.Escape, PhysicalKey.Escape);
        Pump(f);
        Assert.False(Side(f).IsEffectivelyVisible);
        Assert.True(FocusInGrid(f));
    }

    [AvaloniaFact]
    public async Task A_press_or_Esc_in_a_popup_of_the_panel_keeps_it_open()
    {
        await using var f = await FolderFixture.OpenAsync(3, width: 900, height: 560);
        await f.Host.Tags.AddAsync([f.Files[1]], [TagFixture.Tag("sky"), TagFixture.Tag("skirt")], null, TestContext.Current.CancellationToken);
        f.Page.Grid!.Selection.Source = f.Page.Grid.Items;
        await SelectAsync(f, 0);
        f.Page.RightPane.Open(RightPaneTab.Info);
        Pump(f);
        var box = f.Named<TextBox>("TagText");
        box.Focus(NavigationMethod.Tab);
        f.Window.KeyTextInput("sk");
        await f.UntilAsync(() => f.Page.Tags!.Box.IsOpen, "the suggestions");
        Pump(f);

        var list = f.Window.GetVisualDescendants().OfType<TagSuggestionList>().Single(l => l.IsEffectivelyVisible);
        ClickAt(f, list.TranslatePoint(new Point(list.Bounds.Width / 2, list.Bounds.Height - 2), f.Window)!.Value);

        Assert.True(f.Page.RightPane.IsOpen);
    }

    [AvaloniaFact]
    public async Task Long_names_push_nothing_out()
    {
        await using var f = await FolderFixture.OpenAsync(1, width: 1440, height: 900);
        var name = new string('Я', 200) + ".png";
        await ExecuteAsync(f, $"INSERT INTO file_names(file_id, name, source, first_seen) SELECT id, '{name}', 'import', 1 FROM files");
        f.Page.Grid!.Selection.Source = f.Page.Grid.Items;
        await SelectAsync(f, 0);
        var side = Side(f);
        var shown = side.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Name == "PreviewName");
        Assert.Equal(name, ToolTip.GetTip(shown));
        Assert.InRange(shown.Bounds.Height, 20, 46);   // two lines
        side.GetVisualDescendants().OfType<Expander>().Single(e => e.Name == "More").IsExpanded = true;
        Pump(f);
        foreach (var width in new[] { 1440, 900 })
        {
            f.Window.Width = width;
            f.Window.Height = width == 900 ? 560 : 900;
            Pump(f);
            if (width == 900) f.Page.RightPane.Open(RightPaneTab.Info);
            Pump(f);
            foreach (var control in side.GetVisualDescendants().OfType<Control>()
                         .Where(c => c is TextBlock or Button or TextBox or Expander && c.IsEffectivelyVisible))
            {
                var left = control.TranslatePoint(default, side)!.Value.X;
                Assert.True(left >= 0 && left + control.Bounds.Width <= side.Bounds.Width + 0.5,
                    $"{control.GetType().Name} {control.Name} {(control as TextBlock)?.Text} leaves the panel at {width}");
            }
        }
    }

    /// <summary>Thumbnails of the boards' sample pictures, as the import would have stored them.</summary>
    internal static async Task PutPicturesAsync(FolderFixture f, long[] ids, string[]? assets = null)
    {
        var samples = assets ?? ["linbu", "rain", "fuji", "flowers", "fox", "crow", "helmet", "heade"];
        for (var i = 0; i < ids.Length; i++)
        {
            Hash256 sha;
            using (var c = f.Host.Session.Db.OpenReader())
            using (var cmd = c.CreateCommand())
            {
                cmd.CommandText = $"SELECT sha256 FROM files WHERE id = {ids[i]}";
                sha = Hash256.FromBytes((byte[])cmd.ExecuteScalar()!);
            }

            var path = Path.Combine(RepoPaths.Root, "docs", "design", "boards", "assets", samples[i % samples.Length] + ".jpg");
            foreach (var (kind, side) in new[] { (ThumbKind.T256, 256), (ThumbKind.T768, 768) })
            {
                using var image = NetVips.Image.Thumbnail(path, side, height: side);
                await f.Host.Session.Thumbs.PutAsync(ids[i], kind, new EncodedThumb(image.WebpsaveBuffer(), image.Width, image.Height),
                    ThumbSpec.SourceKey(sha, null));
            }
        }

        f.Page.Grid!.Tiles.Reload();
    }

    [AvaloniaTheory]
    [InlineData("dark")]
    [InlineData("light")]
    public async Task Snapshots_of_the_right_side(string variant)
    {
        await using var f = await FolderFixture.OpenAsync(8, variant, width: 1440, height: 900);
        var ids = f.Files;
        await ExecuteAsync(f, "UPDATE files SET width = 12503, height = 11202, size = 43200000");
        await ExecuteAsync(f, $"INSERT INTO file_names(file_id, name, source, first_seen) SELECT id, 'rousseau_tiger_buffalo_' || id || '.png', 'import', 1 FROM files");
        await ExecuteAsync(f, $"UPDATE files SET decode_state = 'unsupported', ext = 'xyz', width = NULL, height = NULL WHERE id = {ids[^1]}");
        await PutPicturesAsync(f, ids[..^1]);

        f.Page.Grid!.Selection.Source = f.Page.Grid.Items;
        Pump(f);
        Snapshots.Capture(f.Window, $"mda-info-nothing-{variant}");

        await f.Page.Tags!.Idle;
        await f.Host.Tags.AddAsync([ids[0], ids[1]],
            [TagFixture.Tag("henri_rousseau", "artist"), TagFixture.Tag("jungle"), TagFixture.Tag("tiger"), TagFixture.Tag("oil_painting", "meta")],
            null, TestContext.Current.CancellationToken);
        var first = Enumerable.Range(0, ids.Length).First(i => f.Page.Grid.Items.IdAt(i) == ids[0]);
        await SelectAsync(f, first);
        await f.UntilAsync(() => f.Page.Preview!.Picture is not null || f.Page.Preview.PlaceholderIcon is not null, "a picture");
        await f.UntilAsync(() => f.Page.Tags.Idle.IsCompleted && f.Page.Tags.Entries.Count > 0, "tags");
        Pump(f);
        Snapshots.Capture(f.Window, $"mda-info-one-{variant}");

        f.Page.Grid.Selection.SelectAll();
        await f.UntilAsync(() => f.Page.Inspector!.HasTotal && f.Page.Preview!.State == PreviewState.Several, "the total");
        Pump(f);
        Snapshots.Capture(f.Window, $"mda-info-several-{variant}");

        var broken = Enumerable.Range(0, ids.Length).First(i => f.Page.Grid.Items.IdAt(i) == ids[^1]);
        await SelectAsync(f, broken);
        await f.UntilAsync(() => f.Page.Preview!.PlaceholderIcon is not null, "the icon");
        Pump(f);
        Snapshots.Capture(f.Window, $"mda-info-undecodable-{variant}");

        await SelectAsync(f, first);
        await f.UntilAsync(() => f.Page.Preview!.Picture is not null, "the picture");
        f.Window.Width = 900;
        f.Window.Height = 560;
        f.Page.ActivityText = "Importing 120 of 3,000…";
        Pump(f);
        Snapshots.Capture(f.Window, $"mda-info-narrow-{variant}");
        var info = f.Named<Button>("InfoButton");
        Assert.True(info.TranslatePoint(new Point(info.Bounds.Width, 0), f.Window)!.Value.X <= 900);
        f.Page.RightPane.Open(RightPaneTab.Info);
        Pump(f);
        Snapshots.Capture(f.Window, $"mda-info-overlay-{variant}");
    }
}
