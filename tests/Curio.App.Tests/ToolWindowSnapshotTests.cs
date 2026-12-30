using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Curio.App.Controls;
using Curio.App.Services;
using Curio.App.Themes;
using Curio.App.ViewModels;
using Curio.App.Views;
using Curio.Core.Import;

namespace Curio.App.Tests;

/// <summary>Review comparison and Make a thumbnail in their frame; read the PNGs in artifacts/snapshots.</summary>
public class ToolWindowSnapshotTests
{
    private static IEnumerable<T> Visible<T>(Visual root) where T : Visual =>
        root.GetVisualDescendants().OfType<T>().Where(v => v.IsEffectivelyVisible);

    private static Rect In(Control c, Visual root) => new(c.TranslatePoint(default, root)!.Value, c.Bounds.Size);

    // The title and the window buttons the app draws itself; the system draws none.
    private static void HasTheFrame(Window window)
    {
        Assert.True(window.ExtendClientAreaToDecorationsHint);
        Assert.Equal(WindowDecorations.BorderOnly, window.WindowDecorations);
        var strip = Assert.Single(Visible<TitleStrip>(window));
        Assert.Contains(Visible<TextBlock>(strip), t => t.Text == window.Title);
        var buttons = Assert.Single(Visible<WindowButtons>(strip));
        Assert.Equal(["MaximizeButton", "CloseButton"], Visible<Button>(buttons).Select(b => b.Name!));
        Assert.Equal(window.ClientSize.Width, In(buttons, window).Right, 0.5);
    }

    [AvaloniaTheory]
    [InlineData(ThemeMode.Dark, false, "mda-peek-dark")]
    [InlineData(ThemeMode.Light, false, "mda-peek-light")]
    [InlineData(ThemeMode.Light, true, "mda-peek-small-light")]
    [InlineData(ThemeMode.Dark, false, "ef-dark-peek", "endfield")]
    [InlineData(ThemeMode.Dark, true, "ef-dark-peek-small", "endfield")]
    [InlineData(ThemeMode.Light, false, "ef-light-peek", "endfield")]
    [InlineData(ThemeMode.Light, true, "ef-light-peek-small", "endfield")]
    public async Task Peek(ThemeMode mode, bool small, string name, string key = "curio")
    {
        App.Themes.Apply(key, mode);
        try
        {
            await using var f = await ReviewFixture.CreateAsync();
            await f.NearMatchAsync();
            var vm = await f.PanelAsync();
            ReviewPeekViewModel? peek = null;
            vm.PeekRequested += p => peek = p;
            vm.Selection.Select(0);
            vm.PeekCommand.Execute(null);
            await peek!.Loaded;
            var window = new ReviewPeekWindow { DataContext = peek };
            if (small) (window.Width, window.Height) = (window.MinWidth, window.MinHeight);
            var closed = false;
            window.Closed += (_, _) => closed = true;
            window.Show();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            HasTheFrame(window);
            Assert.Equal(2, Visible<Image>(window).Count(i => i.Source is not null && i.Bounds.Height > 80));
            Snapshots.Capture(window, name);

            var close = Visible<Button>(window).Single(b => b.Name == "CloseButton" && b.FindAncestorOfType<WindowButtons>() is not null);
            close.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            Assert.True(closed);
        }
        finally
        {
            App.Themes.Apply("curio", ThemeMode.System);
        }
    }

    [AvaloniaTheory]
    [InlineData(ThemeMode.Dark, false, "mda-make-thumbnail-dark")]
    [InlineData(ThemeMode.Light, false, "mda-make-thumbnail-light")]
    [InlineData(ThemeMode.Dark, true, "mda-make-thumbnail-small-dark")]
    [InlineData(ThemeMode.Light, true, "mda-make-thumbnail-small-light")]
    [InlineData(ThemeMode.Dark, false, "ef-dark-make-thumbnail", "endfield")]
    [InlineData(ThemeMode.Dark, true, "ef-dark-make-thumbnail-small", "endfield")]
    [InlineData(ThemeMode.Light, false, "ef-light-make-thumbnail", "endfield")]
    [InlineData(ThemeMode.Light, true, "ef-light-make-thumbnail-small", "endfield")]
    public async Task Make_thumbnail(ThemeMode mode, bool small, string name, string key = "curio")
    {
        App.Themes.Apply(key, mode);
        try
        {
            await using var f = await CheckFixture.CreateAsync();
            var path = Path.Combine(f.Tmp, "in", "rgb.gif");
            await File.WriteAllBytesAsync(path, MakeThumbnailViewModelTests.Gif(), TestContext.Current.CancellationToken);
            var outcome = await f.Host.Pipeline.ImportAsync(new ImportRequest(path, "rgb.gif", false), TestContext.Current.CancellationToken);
            var ui = f.Ui with { Dispatcher = AvaloniaUiDispatcher.Instance };
            var vm = new MakeThumbnailViewModel(f.Host, ui, outcome.FileId!.Value);
            var window = new MakeThumbnailWindow { DataContext = vm };
            if (small) (window.Width, window.Height) = (window.MinWidth, window.MinHeight);
            window.Show();
            try
            {
                await SearchTestSupport.UntilAsync(() => { Dispatcher.UIThread.RunJobs(); return vm.Preview is not null; }, "the preview");
                vm.Position = 1;
                await SearchTestSupport.UntilAsync(() => { Dispatcher.UIThread.RunJobs(); return vm.UseCommand.CanExecute(null); }, "the second frame");
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();

                HasTheFrame(window);
                Button Named(string n) => Visible<Button>(window).Single(b => b.Name == n && b.FindAncestorOfType<WindowButtons>() is null);
                var slider = In(Assert.Single(Visible<Slider>(window)), window);
                var (reset, cancel, use) = (In(Named("ResetButton"), window), In(Named("CloseButton"), window), In(Named("UseButton"), window));
                // One left and one right edge for the slider and the buttons; the buttons on one line, apart, in sight.
                Assert.Equal(slider.Left, reset.Left, 0.5);
                Assert.Equal(slider.Right, use.Right, 0.5);
                Assert.Equal(reset.Center.Y, use.Center.Y, 0.5);
                Assert.Equal(cancel.Center.Y, use.Center.Y, 0.5);
                Assert.True(reset.Right < cancel.Left);
                Assert.True(use.Bottom <= window.ClientSize.Height);
                Assert.True(Assert.Single(Visible<Image>(window)).Bounds.Height >= 90);
                Assert.Contains("enter", Named("UseButton").Classes);
                Snapshots.Capture(window, name);
            }
            finally
            {
                window.Close();
                await vm.CloseAsync();
            }
        }
        finally
        {
            App.Themes.Apply("curio", ThemeMode.System);
        }
    }
}
