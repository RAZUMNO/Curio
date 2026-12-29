using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Curio.App.Resources;
using Curio.App.Services;
using Curio.App.Themes;
using Curio.App.ViewModels;
using Curio.App.Views;
using Curio.Data.Maintenance;
using Xunit;

namespace Curio.App.Tests;

public class SettingsSnapshotTests
{
    [AvaloniaTheory]
    [InlineData("appearance", 0)]
    [InlineData("library", 1)]
    [InlineData("import", 2)]
    [InlineData("grid", 3)]
    [InlineData("error", 2)]
    public async Task Settings_window(string name, int section)
    {
        await using var f = await SettingsFixture.CreateAsync();
        var vm = await f.OpenAsync();
        foreach (var variant in new[] { ThemeVariant.Dark, ThemeVariant.Light })
        {
            var window = new SettingsWindow { DataContext = vm, RequestedThemeVariant = variant };
            window.Show();
            try
            {
                if (name == "error")
                {
                    vm.TrashDays = "0";
                    vm.PixelLimitMegapixels = "x";
                }

                Dispatcher.UIThread.RunJobs();
                window.GetVisualDescendants().OfType<ListBox>().Single(l => l.Name == "SectionList").SelectedIndex = section;
                if (name == "error") vm.SaveCommand.Execute(null);
                Dispatcher.UIThread.RunJobs();
                var texts = window.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text).ToList();
                if (name == "library")
                    Assert.Contains(vm.FilesRoot, window.GetVisualDescendants().OfType<TextBox>().Select(t => t.Text));
                if (name == "error") Assert.Contains(vm.Errors["TrashDays"], texts);
                if (name == "grid") Assert.Contains(vm.CacheSizesText, texts);
                Assert.Equal(name == "appearance", texts.Contains(Strings.ThemeHint));
                var frame = Snapshots.Capture(window, $"mda-settings-{name}-{(variant == ThemeVariant.Dark ? "dark" : "light")}");
                Assert.True(Snapshots.DistinctColors(frame) >= 3);
            }
            finally
            {
                vm.TrashDays = "30";
                vm.PixelLimitMegapixels = "268";
                window.Close();
            }
        }
    }

    // The theme choice: in Silver Palace, in Curio dark, and in the smallest window.
    [AvaloniaTheory]
    [InlineData("sp-settings", "silver-palace", 1440, 900)]
    [InlineData("sp-settings-curio-dark", "curio", 1440, 900)]
    [InlineData("sp-settings-small", "silver-palace", 900, 560)]
    [InlineData("ef-dark-settings-choice", "endfield", 1440, 900)]
    [InlineData("ef-light-settings-choice", "endfield", 1440, 900, ThemeMode.Light)]
    [InlineData("ef-dark-settings-small", "endfield", 900, 560)]
    [InlineData("ef-light-settings-small", "endfield", 900, 560, ThemeMode.Light)]
    public async Task Settings_with_the_theme_choice(string snapshot, string theme, int width, int height,
        ThemeMode mode = ThemeMode.Dark)
    {
        await using var f = await SettingsFixture.CreateAsync();
        App.Themes.Apply(theme, mode);
        var vm = await f.OpenAsync();
        var owner = new Window { Width = width, Height = height };
        owner.Show();
        var window = new SettingsWindow { DataContext = vm };
        try
        {
            _ = window.ShowDialog(owner);
            Dispatcher.UIThread.RunJobs();
            var themes = window.GetVisualDescendants().OfType<ListBox>().Single(l => l.Name == "ThemeBox");

            var frame = Snapshots.Capture(window, snapshot);

            Assert.True(Snapshots.DistinctColors(frame) >= 16);
            if (theme == "endfield")
            {
                // Its section headings are the game's: yellow words, black in the light.
                var heading = window.GetVisualDescendants().OfType<TextBlock>().First(t => t.Text == Strings.ThemeHeading);
                Assert.Equal(Color.Parse(mode == ThemeMode.Dark ? "#FFFFF500" : "#FF191919"),
                    ((ISolidColorBrush)heading.Foreground!).Color);
                var found = LookChecks.Contrast(window, snapshot + "-bare");
                Assert.True(found.Count == 0, string.Join(Environment.NewLine, found));
            }

            // Two beside each other, inside the section.
            var cards = Enumerable.Range(0, themes.ItemCount).Select(i => (Control)themes.ContainerFromIndex(i)!).ToArray();
            Assert.Equal(cards[0].Bounds.Y, cards[1].Bounds.Y);
            Assert.True(cards[1].TranslatePoint(new Point(cards[1].Bounds.Width, 0), window)!.Value.X <= window.ClientSize.Width);
        }
        finally
        {
            window.Close();
            owner.Close();
            App.Themes.Apply("curio", ThemeMode.System);
        }
    }

    [AvaloniaFact]
    public async Task Escape_asks_before_changes_are_lost_and_Enter_saves()
    {
        await using var f = await SettingsFixture.CreateAsync();
        var vm = await f.OpenAsync();
        var owner = new Window();
        owner.Show();
        var window = new SettingsWindow { DataContext = vm };
        try
        {
            var closed = window.ShowDialog(owner);
            Dispatcher.UIThread.RunJobs();
            vm.TrashDays = "31";
            f.Dialogs.ConfirmAnswer = false;

            void Press(Key key, PhysicalKey physical)
            {
                window.KeyPress(key, RawInputModifiers.None, physical, null);
                Dispatcher.UIThread.RunJobs();
                if (!window.IsVisible) return;   // the key closed it
                window.KeyRelease(key, RawInputModifiers.None, physical, null);
                Dispatcher.UIThread.RunJobs();
            }

            Press(Key.Escape, PhysicalKey.Escape);
            Assert.True(window.IsVisible);
            Assert.Single(f.Dialogs.Confirms);

            window.GetVisualDescendants().OfType<ListBox>().Single(l => l.Name == "SectionList").SelectedIndex = 2;
            Dispatcher.UIThread.RunJobs();
            window.GetVisualDescendants().OfType<TextBox>().Single(t => t.Name == "TrashDaysBox").Focus();
            Press(Key.A, PhysicalKey.A);   // the user is in the dialog: Enter is theirs
            vm.TrashDays = "32";
            Press(Key.Enter, PhysicalKey.Enter);
            await closed.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

            Assert.Equal(32, f.Host.Session.Settings.TrashDays);
            Assert.False(window.IsVisible);
        }
        finally
        {
            owner.Close();
        }
    }

    [AvaloniaFact]
    public async Task Closing_the_progress_window_cancels_the_move_and_leaves_it_open_to_say_so()
    {
        await using var f = await SettingsFixture.CreateAsync();
        var gate = new TaskCompletionSource<MoveResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var vm = new MoveFilesRootViewModel(f.Host, Path.Combine(f.Library.Tmp.Path, "to"),
            (_, _, _, ct) => gate.Task.WaitAsync(ct), ImmediateUiDispatcher.Instance);
        var run = vm.RunAsync(TestContext.Current.CancellationToken);
        var owner = new Window();
        owner.Show();
        var window = new MoveFilesRootDialog { DataContext = vm };
        try
        {
            var closed = window.ShowDialog(owner);
            Dispatcher.UIThread.RunJobs();

            window.Close();
            Assert.True(window.IsVisible);
            await run.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(Strings.MoveCancelled, vm.ResultText);
            Assert.False(window.FindControl<Button>("CancelButton")!.IsVisible);
            Assert.True(window.FindControl<Button>("CloseButton")!.IsVisible);

            window.Close();
            await closed.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        }
        finally
        {
            owner.Close();
        }
    }
}
