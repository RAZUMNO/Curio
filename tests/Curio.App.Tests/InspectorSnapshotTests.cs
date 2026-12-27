using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Curio.App.Resources;
using Curio.App.Services;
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
}
