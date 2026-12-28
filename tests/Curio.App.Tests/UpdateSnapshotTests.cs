using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Curio.App.Resources;
using Curio.App.Services;
using Curio.App.Themes;
using Curio.App.ViewModels;
using Curio.App.Views;
using Curio.Data.Library;
using Curio.Online.Updates;
using Xunit;

namespace Curio.App.Tests;

/// <summary>The three places that speak of updates, each in the smallest window; read the artifacts/snapshots/mu-*.png.</summary>
public class UpdateSnapshotTests
{
    private static readonly (ThemeMode Mode, string Name)[] Modes = [(ThemeMode.Dark, "dark"), (ThemeMode.Light, "light")];

    private static IEnumerable<T> Visible<T>(Visual root) where T : Visual =>
        root.GetVisualDescendants().OfType<T>().Where(v => v.IsEffectivelyVisible);

    private static T Named<T>(Visual root, string name) where T : Control => Visible<T>(root).Single(c => c.Name == name);

    private static async Task WaitForAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(20);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "timed out waiting");
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(5, TestContext.Current.CancellationToken);
        }

        Dispatcher.UIThread.RunJobs();
    }

    // Brings the service into the state of the name.
    private static async Task BringAsync(UpdateRig rig, string state)
    {
        rig.Updater.Offered = state is "ready" or "not-installed-version" or "failed-ready" ? FakeUpdater.Offer(UpdateRig.Next) : null;
        if (state == "failed") rig.Updater.FindFails = new UpdateException(UpdateProblem.NotSigned);
        if (state == "running-test") rig.Updater.InstalledIsTest = true;
        if (state != "not-installed") await rig.Updates.CheckCommand.ExecuteAsync(null);
        if (state == "failed-ready")
        {
            // The longest sentence, beside both buttons.
            rig.Updater.FindFails = new UpdateException(UpdateProblem.NotSigned);
            await rig.Updates.CheckCommand.ExecuteAsync(null);
        }

        Dispatcher.UIThread.RunJobs();
    }

    private static UpdateRig Rig(string state) =>
        new(u => u.IsInstalled = state != "not-installed", state == "not-installed-version"
            ? s => s with { UpdateTried = Curio.Core.Updates.ReleaseVersion.Text(UpdateRig.Next) }
            : null);

    // Inside the window, and the pointer reaches it.
    private static void AssertReachable(Window window, Control control)
    {
        control.BringIntoView();
        window.UpdateLayout();
        var size = control.Bounds.Size;
        // The hit test asks what was drawn.
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        window.CaptureRenderedFrame();
        var corner = control.TranslatePoint(new Point(size.Width, size.Height), window)!.Value;
        Assert.True(corner.X <= window.Width && corner.Y <= window.Height, $"{control.Name} at {corner}");
        var hit = window.InputHitTest(control.TranslatePoint(new Point(size.Width / 2, size.Height / 2), window)!.Value) as Visual;
        if (control.IsEffectivelyEnabled) Assert.Contains(control, hit!.GetSelfAndVisualAncestors());
    }

    [AvaloniaTheory]
    [InlineData("idle")]
    [InlineData("too-new")]
    [InlineData("ready")]
    [InlineData("failed")]
    [InlineData("not-installed")]
    [InlineData("not-installed-version")]
    public async Task Update_snapshots_of_the_start_page(string state)
    {
        foreach (var (mode, name) in Modes)
        {
            App.Themes.Apply("curio", mode);
            await using var rig = Rig(state);
            rig.Shell.OpenForTests = (_, _, _) =>
                Task.FromException<LibraryHost>(new LibraryOpenException(OpenFailure.TooNew, "", null));
            var window = new MainWindow { DataContext = rig.Shell, Width = 900, Height = 560 };
            try
            {
                window.Show();
                if (state == "too-new") await rig.Shell.OpenLibraryAsync(new HostOpenRequest(rig.Library.Root, false));
                await BringAsync(rig, state);
                window.UpdateLayout();

                var version = Named<TextBlock>(window, "VersionText");
                var said = Named<TextBlock>(window, "UpdateStateText");
                var button = Named<Button>(window, state == "ready" ? "RestartButton" : "CheckButton");
                Assert.Equal(rig.Updates.StateText, said.Text);
                Assert.Equal(state != "not-installed", button.IsEffectivelyEnabled);
                Snapshots.Capture(window, $"mu-start-{state}-{name}");
                // One line, but for the long sentence with both buttons, which may wrap.
                if (state == "not-installed-version")
                {
                    AssertReachable(window, Named<Button>(window, "RestartButton"));
                    AssertReachable(window, button);
                    Snapshots.Capture(window, $"mu-start-{state}-{name}");
                    continue;
                }

                double Middle(Control c) => c.TranslatePoint(new Point(0, c.Bounds.Height / 2), window)!.Value.Y;
                Assert.Equal(Middle(version), Middle(said), 2.0);
                Assert.Equal(Middle(version), Middle(button), 2.0);
                AssertReachable(window, button);
                // Too new: the way back stands with the sentence.
                if (state == "too-new") AssertReachable(window, Named<Button>(window, "RestoreButton"));
                Snapshots.Capture(window, $"mu-start-{state}-{name}");
            }
            finally
            {
                window.Close();
                await WaitForAsync(() => !window.IsVisible);
                App.Themes.Apply("curio", ThemeMode.System);
            }
        }
    }

    [AvaloniaTheory]
    [InlineData("idle")]
    [InlineData("ready")]
    [InlineData("failed")]
    [InlineData("not-installed")]
    [InlineData("not-installed-version")]
    [InlineData("failed-ready")]
    [InlineData("running-test")]
    public async Task Update_snapshots_of_Settings(string state)
    {
        await using var f = await SettingsFixture.CreateAsync();
        await using var rig = Rig(state);
        await BringAsync(rig, state);
        var vm = new SettingsViewModel(f.Host, f.Ui with { Updates = rig.Updates });
        await vm.SettledAsync();
        foreach (var (mode, name) in Modes)
        {
            App.Themes.Apply("curio", mode);
            var window = new SettingsWindow { DataContext = vm };
            (window.Width, window.Height) = (window.MinWidth, window.MinHeight);
            try
            {
                window.Show();
                Dispatcher.UIThread.RunJobs();
                var list = window.GetVisualDescendants().OfType<ListBox>().Single(l => l.Name == "SectionList");
                Assert.Equal(5, list.ItemCount);
                list.SelectedIndex = 4;
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();

                var automatic = Named<CheckBox>(window, "AutomaticBox");
                Assert.Equal(state != "not-installed", automatic.IsEffectivelyEnabled);
                Assert.Equal(state != "not-installed", Named<CheckBox>(window, "TestsBox").IsEffectivelyEnabled);
                Assert.Equal(rig.Updates.StateText, Named<TextBlock>(window, "UpdateStateText").Text);
                AssertReachable(window, Named<Button>(window, "CheckButton"));
                if (state is "ready" or "not-installed-version" or "failed-ready")
                {
                    AssertReachable(window, Named<Button>(window, "RestartButton"));
                }
                if (state == "running-test")
                {
                    var note = Named<TextBlock>(window, "TestsNote");
                    Assert.Equal(Strings.UpdateTestsHintRunning, note.Text);
                    // It wraps inside the window.
                    note.BringIntoView();
                    window.UpdateLayout();
                    Assert.True(note.TextLayout.TextLines.Count > 1);
                    Assert.True(note.TranslatePoint(new Point(note.Bounds.Width, note.Bounds.Height), window)!.Value.X <= window.Width);
                }

                Snapshots.Capture(window, $"mu-settings-{state}-{name}");

                if (state == "idle" && mode == ThemeMode.Dark)
                {
                    // A click on the box itself acts at once.
                    automatic.IsChecked = false;
                    await rig.Updates.Saving;
                    Assert.False(rig.Settings.Load().GetUpdates);
                    // On again for the light picture: that is the default.
                    automatic.IsChecked = true;
                    await rig.Updates.Saving;
                }
            }
            finally
            {
                window.Close();
                App.Themes.Apply("curio", ThemeMode.System);
            }
        }

        await vm.CloseAsync();
    }

    [AvaloniaFact]
    public async Task Update_snapshots_of_the_message()
    {
        foreach (var (mode, name) in Modes)
        {
            App.Themes.Apply("curio", mode);
            await using var rig = Rig("ready");
            var window = new MainWindow { DataContext = rig.Shell, Width = 900, Height = 560 };
            try
            {
                window.Show();
                await rig.Shell.OpenLibraryAsync(new HostOpenRequest(rig.Library.Root, true));
                await BringAsync(rig, "ready");
                await WaitForAsync(() => Visible<TextBlock>(window).Any(t => t.Name == "MessageText"));
                // The strip slides in.
                await Task.Delay(300, TestContext.Current.CancellationToken);
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();

                Assert.Contains(Visible<TextBlock>(window), t => t.Text == Strings.UpdateNews);
                Snapshots.Capture(window, $"mu-message-{name}");
                await rig.Shell.CloseLibraryAsync();
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                Snapshots.Capture(window, $"mu-message-start-{name}");
            }
            finally
            {
                window.Close();
                await WaitForAsync(() => !window.IsVisible);
                App.Themes.Apply("curio", ThemeMode.System);
            }
        }
    }
}
