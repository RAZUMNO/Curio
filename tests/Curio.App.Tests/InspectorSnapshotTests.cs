using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Curio.App.Controls;
using Curio.App.Resources;
using Curio.App.Services;
using Curio.App.Themes;
using Curio.App.Themes.SilverPalace;
using Curio.App.ViewModels;
using Curio.App.Views;
using Curio.Data.Queries;
using static Curio.App.Tests.InspectorViewModelTests;

namespace Curio.App.Tests;

public class InspectorSnapshotTests
{
    [AvaloniaFact]
    public async Task Inspector_file()
    {
        var longName = new string('n', 300) + ".png";
        var file = File(size: 2_500_000, names:
            [new FileName("holiday\u202Egnp.exe", "download", 1), new FileName(longName, "import", 2)],
            hashes:
            [
                new FileHashRow("sha256", new string('1', 64), "in_library", false),
                new FileHashRow("md5", new string('2', 32), "in_library", false),
            ]);
        var ui = new UiContext(AvaloniaUiDispatcher.Instance, new FakeDialogService(), new FakeToastService(),
            new AppSettingsStore(Path.Combine(Path.GetTempPath(), "curio-unused-settings.json")));
        var vm = new InspectorViewModel(ui, (_, _) => Task.FromResult<FileDetails?>(file), (_, _) => Task.FromResult(0L));
        var window = new Window { Width = 280, Height = 720, Content = new FactsPanel { DataContext = vm } };
        vm.IsMoreOpen = true;
        window.Show();
        try
        {
            vm.Show([1], 1);
            await vm.Idle;
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            var blocks = window.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).ToList();
            var texts = blocks.Select(t => t.Text ?? "").ToList();
            Assert.Contains("holidaygnp.exe", texts);
            Assert.Contains(string.Format(Strings.InspectorRealType, "png"), texts);
            Assert.DoesNotContain(texts, t => t.Contains('\u202E'));
            var name = blocks.Single(t => t.Text == longName);
            Assert.True(name.Bounds.Width <= 280, "a long name stays inside the panel");
            Assert.Equal(longName, ToolTip.GetTip(name));
            var hex = blocks.Single(t => t.Text == string.Format(Strings.InspectorHashShort, Strings.InspectorHashSha256, new string('1', 12)));
            Assert.Equal(new string('1', 64), ToolTip.GetTip(hex));

            var copies = window.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible && b.Name == "CopyHash").ToList();
            Assert.Equal(2, copies.Count);
            Assert.All(copies, b => Assert.True(b.Bounds.Width > 0 && b.Bounds.Right <= 280));
            Assert.Equal(string.Format(Strings.InspectorCopyName, Strings.InspectorHashSha256), AutomationProperties.GetName(copies[0]));
            var items = window.GetVisualDescendants().OfType<ListBoxItem>().Select(AutomationProperties.GetName).ToList();
            Assert.Contains("holidaygnp.exe", items);

            var frame = Snapshots.Capture(window, "inspector-file");
            Assert.True(Snapshots.DistinctColors(frame) >= 3);

            // The tooltip of a very long name wraps instead of running off the screen.
            ToolTip.SetIsOpen(name, true);
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            var tip = window.GetVisualDescendants().OfType<ToolTip>().Single();
            var tipText = tip.GetVisualDescendants().OfType<TextBlock>().Single();
            Assert.Equal(longName, tipText.Text);
            Assert.True(tipText.Bounds.Height > tipText.FontSize * 2, "the tooltip wraps");
        }
        finally
        {
            window.Close();
        }
    }

    // Silver Palace's right side where the page tests do not go: the empty panels, and a file without a picture.
    [AvaloniaTheory]
    [InlineData(RightPaneTab.Jobs, "sp-panel-jobs-empty")]
    [InlineData(RightPaneTab.Review, "sp-panel-review-empty")]
    [InlineData(RightPaneTab.Check, "sp-panel-check-empty")]
    public Task Silver_Palace_empty_panel(RightPaneTab tab, string name) =>
        PanelSnapshots.TakeAsync(tab, ThemeMode.Dark, 1440, 900, name, _ => Task.CompletedTask, theme: "silver-palace");

    [AvaloniaTheory]
    [InlineData(ThemeMode.Dark, RightPaneTab.Jobs, "ef-dark-panel-jobs-empty")]
    [InlineData(ThemeMode.Dark, RightPaneTab.Review, "ef-dark-panel-review-empty")]
    [InlineData(ThemeMode.Dark, RightPaneTab.Check, "ef-dark-panel-check-empty")]
    [InlineData(ThemeMode.Light, RightPaneTab.Jobs, "ef-light-panel-jobs-empty")]
    [InlineData(ThemeMode.Light, RightPaneTab.Review, "ef-light-panel-review-empty")]
    [InlineData(ThemeMode.Light, RightPaneTab.Check, "ef-light-panel-check-empty")]
    public Task Endfield_empty_panel(ThemeMode mode, RightPaneTab tab, string name) =>
        PanelSnapshots.TakeAsync(tab, mode, 1440, 900, name, _ => Task.CompletedTask, theme: "endfield");

    [AvaloniaFact]
    public async Task Silver_Palace_file_without_a_picture_has_an_empty_frame()
    {
        App.Themes.Apply("silver-palace", ThemeMode.System);
        try
        {
            await using var f = await FolderFixture.OpenAsync(3, width: 1440, height: 900);
            await f.Host.Session.Db.Writer.RunAsync((c, tx) =>
            {
                using var cmd = c.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = "UPDATE files SET decode_state = 'unsupported', ext = 'xyz', width = NULL, height = NULL";
                return cmd.ExecuteNonQuery();
            });
            f.Page.Grid!.Selection.Source = f.Page.Grid.Items;
            TagChipsTests.Pump(f);
            f.Page.Grid.Selection.Select(0);
            f.Page.ShowSelection();
            await f.UntilAsync(() => f.Page.Preview!.PlaceholderIcon is not null && f.Page.Inspector!.HasFile, "the file");
            await WholeLook.SettleAsync(f.Window);
            var frame = f.Window.GetVisualDescendants().OfType<SilverFrame>().Single();
            var icon = f.Named<ThemeIcon>("PreviewIcon");
            Assert.True(icon.IsEffectivelyVisible);
            // The frame stands round the icon, inside its room.
            var inside = frame.Inside();
            Assert.Equal(frame.EmptySize, inside.Size);
            Assert.Equal(frame.Bounds.Width / 2, inside.Center.X, 0.5);
            Snapshots.Capture(f.Window, "sp-info-no-picture").Dispose();
        }
        finally
        {
            App.Themes.Apply("curio", ThemeMode.System);
        }
    }
}
