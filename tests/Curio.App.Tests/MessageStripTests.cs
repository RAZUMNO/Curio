using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Chrome;
using Avalonia.Controls.Presenters;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Curio.App.Controls;
using Curio.App.Resources;
using Curio.App.Services;
using Curio.App.Themes;
using Curio.App.ViewModels;
using Curio.App.Views;
using Curio.Data.Tests;
using Xunit;

namespace Curio.App.Tests;

/// <summary>The window's own frame and where a message shows.</summary>
public class MessageStripTests
{
    private const string Restored = "Restored the backup from 21 December 2026, 14:05.";

    private static MainWindow Show(ShellViewModel shell, double width = 1280)
    {
        var window = new MainWindow { DataContext = shell, Width = width };
        window.Show();
        Settle(window);
        return window;
    }

    // Below 1040 the right side has no column of its own, which gives the title row its room. A sidebar dragged wide takes
    // it again, so the row is as narrow as it can be in such a window.
    private static void NarrowTheRow(Window window)
    {
        var page = UiTestHarness.LibraryPageOf(window);
        page.FindControl<Grid>("LayoutGrid")!.ColumnDefinitions[0].Width = new GridLength(520);
        Settle(window);
    }

    private static void Settle(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
    }

    private static ShellViewModel StartShell(TempDir tmp) =>
        UiTestHarness.Shell(new AppSettingsStore(Path.Combine(tmp.Path, "settings.json")));

    // A strip in a hidden part gets no template, so what its name scope finds hangs in no window at all.
    private static bool OnScreen(Visual visual) =>
        visual.GetSelfAndVisualAncestors().OfType<Window>().Any() && visual.GetSelfAndVisualAncestors().All(v => v.IsVisible);

    private static T Named<T>(Visual root, string name) where T : Control =>
        root.GetVisualDescendants().OfType<T>().Single(c => c.Name == name && OnScreen(c));

    /// <summary>The message strips the user can see.</summary>
    private static List<Border> Shown(Window window) =>
        [.. window.GetVisualDescendants().OfType<MessageStrip>().Select(s => s.FindControl<Border>("Strip")!)
            .Where(OnScreen)];

    private static Rect In(Visual visual, Visual root) =>
        new(visual.TranslatePoint(default, root)!.Value, visual.Bounds.Size);

    private static void NoMotion(Window window)
    {
        foreach (var strip in window.GetVisualDescendants().OfType<MessageStrip>()) strip.Animations = () => false;
    }

    private static void Say(Window window, ShellViewModel shell, string text, params ToastAction[] actions)
    {
        NoMotion(window);
        shell.ToastHost.Show(new ToastMessage(text, actions));
        Settle(window);
    }

    [AvaloniaTheory, MemberData(nameof(PackData.PacksAndModes), MemberType = typeof(PackData))]
    public void The_close_cross_shows_under_the_pointer_and_pressed(string key, bool dark)
    {
        var shell = UiTestHarness.DemoShell(100);
        App.Themes.Apply(key, dark ? ThemeMode.Dark : ThemeMode.Light);
        var window = Show(shell);
        try
        {
            Say(window, shell, Restored);
            var strip = Assert.Single(Shown(window));
            var close = Named<Button>(window, "CloseMessage");
            var fill = close.GetVisualDescendants().OfType<ContentPresenter>().Single(p => p.Name == "PART_ContentPresenter");
            var cross = close.GetVisualDescendants().OfType<ThemeIcon>().Single();

            foreach (var state in new[] { ":pointerover", ":pressed" })
            {
                ((IPseudoClasses)close.Classes).Set(state, true);
                Settle(window);
                var behind = fill.Background is ISolidColorBrush { Color.A: 255 } own ? own.Color : ((ISolidColorBrush)strip.Background!).Color;
                var colour = ((ISolidColorBrush)cross.Foreground!).Color;
                var contrast = ThemeKitTests.Contrast(colour, behind);
                Assert.True(contrast >= 3, $"{contrast:0.0} : 1 at {state}, {colour} on {behind}");
            }
        }
        finally
        {
            window.Close();
            App.Themes.Apply("curio", ThemeMode.System);
        }
    }

    [AvaloniaFact]
    public void A_message_shows_beside_the_title_and_nowhere_else()
    {
        var shell = UiTestHarness.DemoShell(100);
        var window = Show(shell);
        try
        {
            Assert.Empty(Shown(window));
            Say(window, shell, Restored);

            var strip = Assert.Single(Shown(window));
            var page = UiTestHarness.LibraryPageOf(window);
            Assert.Same(shell.ToastHost, ((LibraryPageViewModel)page.DataContext!).Messages);
            var row = In(Named<TitleRow>(window, "TitleRow"), window);
            var at = In(strip, window);
            var count = In(Named<TextBlock>(window, "StatusText"), window);
            Assert.True(row.Contains(at), $"{at} is not in the title row {row}");
            Assert.True(at.Left >= count.Right);
            Assert.Equal(count.Center.Y, at.Center.Y, 1.0);
            var text = strip.GetVisualDescendants().OfType<TextBlock>().First(t => t.Text == Restored);
            Assert.Equal(2, text.MaxLines);
            Assert.Equal(Restored, ToolTip.GetTip(text));
            Assert.Equal(AutomationLiveSetting.Polite, AutomationProperties.GetLiveSetting(text));
            Assert.True(strip.BorderThickness.Left >= 4);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void The_count_the_message_and_the_work_stand_on_one_line()
    {
        var shell = UiTestHarness.DemoShell(100);
        var window = Show(shell, 1296);
        try
        {
            Say(window, shell, Restored);
            ((LibraryPageViewModel)shell.CurrentPage!).ActivityText = "Importing 120 of 3,000…";
            Settle(window);

            var count = In(Named<TextBlock>(window, "StatusText"), window);
            var message = In(Named<TextBlock>(window, "MessageText"), window);
            var work = In(Named<TextBlock>(window, "ActivityText"), window);
            Assert.Equal(count.Top, message.Top);
            Assert.Equal(count.Top, work.Top);
            Assert.Equal(count.Height, message.Height);
            Assert.Equal(count.Height, work.Height);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task A_message_outlives_the_library_page()
    {
        var shell = UiTestHarness.DemoShell(10);
        var window = Show(shell);
        try
        {
            Say(window, shell, Restored);
            await shell.CloseLibraryAsync();
            Settle(window);

            Assert.IsType<StartPageViewModel>(shell.CurrentPage);
            var strip = Assert.Single(Shown(window));
            Assert.Contains(strip.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == Restored);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task A_message_shows_on_the_start_and_opening_pages()
    {
        using var f = new HostFixture();
        using var tmp = new TempDir();
        var shell = StartShell(tmp);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        shell.OpenForTests = async (_, _, ct) =>
        {
            await gate.Task.WaitAsync(ct);
            throw new OperationCanceledException(ct);
        };
        var window = Show(shell);
        try
        {
            Say(window, shell, Restored);
            void AtTheTop()
            {
                var at = In(Assert.Single(Shown(window)), window);
                Assert.InRange(at.Top, 56, 90);
                Assert.Equal(window.ClientSize.Width / 2, at.Center.X, 1.0);
            }

            AtTheTop();
            var open = shell.OpenLibraryAsync(new HostOpenRequest(f.Root, false));
            Settle(window);
            Assert.IsType<OpeningPageViewModel>(shell.CurrentPage);
            AtTheTop();

            gate.TrySetResult();
            await open;
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void A_narrow_title_row_puts_the_message_over_the_grid_without_moving_it()
    {
        var shell = UiTestHarness.DemoShell(200);
        var window = Show(shell);
        try
        {
            var page = UiTestHarness.LibraryPageOf(window);
            var layout = page.FindControl<Grid>("LayoutGrid")!;
            var grid = page.FindControl<ListBox>("FileGrid")!;
            var row = Named<TitleRow>(window, "TitleRow");
            Say(window, shell, Restored);
            Assert.True(row.Bounds.Width > 500);
            Assert.True(In(row, window).Contains(In(Assert.Single(Shown(window)), window)));

            layout.ColumnDefinitions[0].Width = new GridLength(640);   // leaves less than 280 beside the count
            Settle(window);
            var before = In(grid, window);
            var strip = In(Assert.Single(Shown(window)), window);
            Assert.True(strip.Top >= before.Top && strip.Top < before.Top + 24, $"{strip} is not at the top of {before}");
            Assert.True(strip.Left >= before.Left && strip.Right <= before.Right);

            shell.ToastHost.Current!.CloseCommand.Execute(null);
            Settle(window);
            Assert.Equal(before, In(grid, window));

            layout.ColumnDefinitions[0].Width = new GridLength(220);
            Say(window, shell, Restored);
            Assert.True(In(row, window).Contains(In(Assert.Single(Shown(window)), window)));
        }
        finally
        {
            window.Close();
        }
    }

    private const string Moved = "Moved 3 files to Trash.";

    private static ToastAction Action(string label) => new(label, () => Task.CompletedTask);

    private static ToastAction[] InTrashActions =>
        [Action(Strings.ReviewRestore), Action(Strings.ReviewDiscardShort), Action(Strings.ReviewLater)];

    private static string InTrashText =>
        string.Format(System.Globalization.CultureInfo.CurrentCulture, Strings.ReviewToastInTrash, "rousseau_tiger_buffalo.png");

    // Whole on one line, or at least 200 px wide: the count of px a message's text is promised.
    private static void AssertRoomForText(Window window)
    {
        var text = Named<TextBlock>(window, "MessageText");
        var whole = new Avalonia.Media.FormattedText(text.Text!, System.Globalization.CultureInfo.CurrentCulture,
            Avalonia.Media.FlowDirection.LeftToRight,
            new Avalonia.Media.Typeface(text.FontFamily, text.FontStyle, text.FontWeight), text.FontSize, text.Foreground).Width;
        Assert.True(text.Bounds.Width >= Math.Min(200, whole) - 1, $"the text got {text.Bounds.Width} px of {whole}");
        if (whole < 200) Assert.Single(text.TextLayout.TextLines);
    }

    [AvaloniaTheory]
    [InlineData(900, false)]
    [InlineData(960, false)]
    [InlineData(900, true)]
    [InlineData(960, true)]
    [InlineData(1280, true)]
    public void A_narrow_window_leaves_a_message_its_room(double width, bool working)
    {
        var shell = UiTestHarness.DemoShell(12_345);
        var window = Show(shell, width);
        try
        {
            if (width < 1040) NarrowTheRow(window);
            var page = (LibraryPageViewModel)shell.CurrentPage!;
            if (working) page.ActivityText = "Importing 120 of 3,000…";
            Say(window, shell, Moved, Action(Strings.ToastUndo));

            AssertRoomForText(window);
            var strip = In(Assert.Single(Shown(window)), window);
            var pane = In(Named<DockPanel>(window, "ContentPane"), window);
            Assert.True(strip.Left >= pane.Left && strip.Right <= pane.Right, $"{strip} leaves {pane}");
            var undo = Named<Button>(window, "CloseMessage");
            Assert.True(In(undo, window).Right <= strip.Right);
            if (!working) return;

            var work = In(Named<TextBlock>(window, "ActivityText"), window);
            Assert.True(work.Right <= pane.Right);
            var over = !In(Named<TitleRow>(window, "TitleRow"), window).Contains(strip.Center);
            Assert.Equal(width < 1280, over);
            if (!over) return;

            // Its own line under the message, on a plate of its own.
            var plate = Named<Border>(window, "Work");
            Assert.True(In(plate, window).Top >= strip.Bottom, $"the work at {work} is not under {strip}");
            Assert.NotNull(plate.Background);
            Assert.True(plate.Padding.Left >= 8);

            // Without a message the work alone goes back beside the title, or keeps its plate.
            shell.ToastHost.Current!.CloseCommand.Execute(null);
            Settle(window);
            var alone = Named<Border>(window, "Work");
            var inRow = In(Named<TitleRow>(window, "TitleRow"), window).Contains(In(alone, window).Center);
            Assert.Equal(inRow, alone.Background is null);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void Several_actions_go_under_the_text_when_they_do_not_fit_beside_it()
    {
        var shell = UiTestHarness.DemoShell(12_345);
        var window = Show(shell, 900);
        try
        {
            NarrowTheRow(window);
            Say(window, shell, InTrashText, InTrashActions);

            AssertRoomForText(window);
            var text = In(Named<TextBlock>(window, "MessageText"), window);
            var strip = Assert.Single(Shown(window));
            var buttons = strip.GetVisualDescendants().OfType<Button>().Where(b => b.Classes.Contains("link")).ToList();
            Assert.Equal(3, buttons.Count);
            Assert.All(buttons, b =>
            {
                Assert.True(In(b, window).Top >= text.Bottom, $"{In(b, window)} is not under {text}");
                Assert.True(In(strip, window).Contains(In(b, window)));
            });
            Assert.True(In(Named<Button>(window, "CloseMessage"), window).Left >= text.Right);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void An_action_stands_on_the_messages_baseline()
    {
        var shell = UiTestHarness.DemoShell(100);
        var window = Show(shell);
        try
        {
            Say(window, shell, Moved, Action(Strings.ToastUndo));

            var text = In(Named<TextBlock>(window, "MessageText"), window);
            var label = Assert.Single(Shown(window)).GetVisualDescendants().OfType<Button>()
                .Single(b => b.Classes.Contains("link")).GetVisualDescendants().OfType<TextBlock>().Single();
            Assert.Equal((text.Top, text.Height), (In(label, window).Top, In(label, window).Height));
            Assert.Equal(Named<TextBlock>(window, "MessageText").TextLayout.TextLines[0].Baseline,
                label.TextLayout.TextLines[0].Baseline);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void A_message_never_takes_the_focus()
    {
        var shell = UiTestHarness.DemoShell(10);
        var window = Show(shell);
        try
        {
            var grid = UiTestHarness.LibraryPageOf(window).FindControl<ListBox>("FileGrid")!;
            grid.GetVisualDescendants().OfType<ListBoxItem>().First().Focus(NavigationMethod.Tab);
            var focused = window.FocusManager!.GetFocusedElement();
            var ran = false;
            Say(window, shell, "Moved 1 file to Trash.", new ToastAction("Undo", () =>
            {
                ran = true;
                return Task.CompletedTask;
            }));

            Assert.Same(focused, window.FocusManager.GetFocusedElement());
            var buttons = Assert.Single(Shown(window)).GetVisualDescendants().OfType<Button>().ToList();
            Assert.Equal(2, buttons.Count);
            Assert.All(buttons, b =>
            {
                Assert.False(b.Focusable);
                Assert.False(KeyboardNavigation.GetIsTabStop(b));
            });
            var close = Assert.Single(buttons, b => b.Name == "CloseMessage");
            Assert.Equal(Strings.CommonClose, AutomationProperties.GetName(close));
            Assert.Equal(Strings.CommonClose, ToolTip.GetTip(close));

            var undo = Assert.Single(buttons, b => b.Classes.Contains("link"));
            Assert.True(window.TryFindResource("LinkBrush", window.ActualThemeVariant, out var ink));
            var label = undo.GetVisualDescendants().OfType<TextBlock>().Single();
            Assert.Equal(((Avalonia.Media.ISolidColorBrush)ink!).Color, ((Avalonia.Media.ISolidColorBrush)label.Foreground!).Color);
            var middle = In(undo, window).Center;
            Avalonia.Headless.HeadlessWindowExtensions.MouseDown(window, middle, MouseButton.Left);
            Avalonia.Headless.HeadlessWindowExtensions.MouseUp(window, middle, MouseButton.Left);
            Settle(window);
            Assert.True(ran);
            Assert.Same(focused, window.FocusManager.GetFocusedElement());
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task A_message_slides_in_and_ends_in_place()
    {
        var shell = UiTestHarness.DemoShell(10);
        var window = Show(shell);
        try
        {
            var strips = window.GetVisualDescendants().OfType<MessageStrip>().ToList();
            foreach (var each in strips) each.Animations = () => true;
            shell.ToastHost.Show(new ToastMessage(Restored, []));
            Settle(window);
            var strip = Assert.Single(Shown(window));
            Avalonia.Headless.AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Assert.True(strip.Opacity < 1, "it did not start from nothing");

            for (var i = 0; i < 100 && strip.Opacity < 1; i++)
            {
                await Task.Delay(20, TestContext.Current.CancellationToken);
                Avalonia.Headless.AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                Dispatcher.UIThread.RunJobs();
            }

            Assert.Equal(1, strip.Opacity);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void Without_animations_a_message_is_there_at_once()
    {
        var shell = UiTestHarness.DemoShell(10);
        var window = Show(shell);
        try
        {
            Say(window, shell, Restored);
            Avalonia.Headless.AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Assert.Equal(1, Assert.Single(Shown(window)).Opacity);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void The_window_buttons_have_roles_and_names()
    {
        using var tmp = new TempDir();
        foreach (var shell in new[] { UiTestHarness.DemoShell(10), StartShell(tmp) })
        {
            var window = Show(shell);
            try
            {
                Assert.True(window.ExtendClientAreaToDecorationsHint);
                Assert.Equal(WindowDecorations.BorderOnly, window.WindowDecorations);
                // The start page has the plain strip; the library page has its theme's header.
                var library = shell.CurrentPage is LibraryPageViewModel;
                var header = library ? Named<Control>(window, "HeaderSlot") : Named<HeaderStrip>(window, "Header");
                Assert.Equal(library ? 90 : 56, header.Bounds.Height);
                Assert.Equal(window.ClientSize.Width, header.Bounds.Width);
                Assert.Contains(header.GetVisualDescendants().OfType<Border>(),
                    b => WindowDecorationProperties.GetElementRole(b) == WindowDecorationsElementRole.TitleBar);

                Button Check(string name, WindowDecorationsElementRole role, string label)
                {
                    var button = Named<Button>(window, name);
                    Assert.Equal(role, WindowDecorationProperties.GetElementRole(button));
                    Assert.Equal(label, AutomationProperties.GetName(button));
                    Assert.Equal(label, ToolTip.GetTip(button));
                    Assert.False(button.Focusable);
                    Assert.Equal(new Size(46, 34), button.Bounds.Size);
                    Assert.Equal(0, In(button, window).Top);
                    return button;
                }

                var minimize = Check("MinimizeButton", WindowDecorationsElementRole.MinimizeButton, Strings.WindowMinimize);
                var maximize = Check("MaximizeButton", WindowDecorationsElementRole.MaximizeButton, Strings.WindowMaximize);
                var close = Check("CloseButton", WindowDecorationsElementRole.CloseButton, Strings.CommonClose);
                Assert.Equal(window.ClientSize.Width, In(close, window).Right);

                Click(maximize);
                Assert.Equal(WindowState.Maximized, window.WindowState);
                Assert.Equal(Strings.WindowRestore, AutomationProperties.GetName(maximize));
                Click(maximize);
                Assert.Equal(WindowState.Normal, window.WindowState);
                Assert.Equal(Strings.WindowMaximize, AutomationProperties.GetName(maximize));
                Click(minimize);
                Assert.Equal(WindowState.Minimized, window.WindowState);

                var closing = 0;
                window.Closing += (_, _) => closing++;
                Click(close);
                Assert.Equal(1, closing);
            }
            finally
            {
                window.Close();
            }
        }

        static void Click(Button button)
        {
            button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaTheory]
    [InlineData("dark")]
    [InlineData("light")]
    public void Message_snapshots(string variant)
    {
        var app = Application.Current!;
        var previous = app.RequestedThemeVariant;
        app.RequestedThemeVariant = variant == "dark" ? ThemeVariant.Dark : ThemeVariant.Light;
        using var tmp = new TempDir();
        var start = StartShell(tmp);
        var library = UiTestHarness.DemoShell(200);
        MainWindow? window = null;
        try
        {
            window = Show(start);
            Say(window, start, Restored);
            Snapshots.Capture(window, $"mda-message-start-{variant}");
            window.Close();

            window = Show(library);
            Say(window, library, "Imported 12 files.");
            ((LibraryPageViewModel)library.CurrentPage!).ActivityText = "Importing 120 of 3,000…";
            Settle(window);
            Snapshots.Capture(window, $"mda-message-library-{variant}");
            library.ToastHost.Current!.CloseCommand.Execute(null);
            ((LibraryPageViewModel)library.CurrentPage!).ActivityText = "";
            Say(window, library, "Moved 3 files to Trash. They stay there for 30 days and can be restored until then.",
                new ToastAction("Undo", () => Task.CompletedTask));
            Snapshots.Capture(window, $"mda-message-undo-{variant}");

            ((LibraryPageViewModel)library.CurrentPage!).ActivityText = "Importing 120 of 3,000…";
            UiTestHarness.LibraryPageOf(window).FindControl<Grid>("LayoutGrid")!.ColumnDefinitions[0].Width = new GridLength(640);
            Settle(window);
            Snapshots.Capture(window, $"mda-message-narrow-{variant}");

            window.Close();
            library = UiTestHarness.DemoShell(12_345);
            window = Show(library, 900);
            ((LibraryPageViewModel)library.CurrentPage!).ActivityText = "Importing 120 of 3,000…";
            Say(window, library, Moved, Action(Strings.ToastUndo));
            Snapshots.Capture(window, $"mda-message-900-{variant}");
            library.ToastHost.Current!.CloseCommand.Execute(null);
            Say(window, library, InTrashText, InTrashActions);
            Snapshots.Capture(window, $"mda-message-trash-{variant}");
        }
        finally
        {
            window?.Close();
            app.RequestedThemeVariant = previous;
        }
    }
}
