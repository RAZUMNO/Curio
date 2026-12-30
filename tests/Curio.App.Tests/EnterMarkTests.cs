using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Curio.App.Controls;
using Curio.App.Services;
using Curio.App.Views;
using Xunit;

namespace Curio.App.Tests;

public class EnterMarkTests
{
    [AvaloniaTheory]
    [InlineData(false, "ConfirmButton", "CancelButton")]
    [InlineData(true, "CancelButton", "ConfirmButton")]
    public void The_default_button_is_marked_when_the_window_opens(bool cancelByDefault, string marked, string plain)
    {
        var dialog = new ConfirmDialog("Restore", "Restore the newest backup?", "Restore", cancelByDefault);
        using var shown = Show(dialog);
        var button = dialog.FindControl<Button>(marked)!;

        Assert.Equal([button], Marked(dialog));
        Assert.Equal(Token("AccentBrush"), Fill(button));
        Assert.Equal(Colors.Transparent, Fill(dialog.FindControl<Button>(plain)!));
        var outline = Outline(button);
        Assert.True(outline.IsVisible);
        Assert.Equal(new Thickness(3), outline.BorderThickness);
        Assert.Equal(Token("FocusBrush"), ((ISolidColorBrush)outline.BorderBrush!).Color);
        // 3 px of line and 3 px of gap around the button.
        Assert.Equal(button.Bounds.Size.Inflate(new Thickness(6)), outline.Bounds.Size);
        Assert.False(Outline(dialog.FindControl<Button>(plain)!).IsVisible);
    }

    [AvaloniaFact]
    public void A_focused_part_of_a_tag_chip_is_outlined()
    {
        var chip = new TagChip
        {
            Text = "tiger", CountText = "4",
            Command = new CommunityToolkit.Mvvm.Input.RelayCommand(() => { }),
            RemoveCommand = new CommunityToolkit.Mvvm.Input.RelayCommand(() => { }), RemoveName = "Remove",
        };
        var window = new Window { Content = chip, Width = 300, Height = 100 };
        EnterMark.Attach(window);
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();

            foreach (var part in new[] { "PART_Name", "PART_Remove" })
            {
                var button = chip.GetVisualDescendants().OfType<Button>().Single(b => b.Name == part);
                button.Focus(NavigationMethod.Tab);
                Dispatcher.UIThread.RunJobs();

                Assert.Equal([button], Marked(window));
                Assert.True(Outline(button).IsVisible);
                // On the accent fill, what is dim elsewhere is drawn as the rest.
                foreach (var count in button.GetVisualDescendants().OfType<TextBlock>())
                    Assert.Equal(Token("OnAccentFillBrush"), ((ISolidColorBrush)count.Foreground!).Color);
                foreach (var icon in button.GetVisualDescendants().OfType<ThemeIcon>())
                    Assert.Equal(Token("OnAccentFillBrush"), ((ISolidColorBrush)icon.Foreground!).Color);
            }
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void The_mark_follows_Tab_and_Enter_presses_the_marked_button()
    {
        var dialog = new ConfirmDialog("Restore", "Restore the newest backup?", "Restore");
        var closed = false;
        dialog.Closed += (_, _) => closed = true;
        using var shown = Show(dialog);
        var cancel = dialog.FindControl<Button>("CancelButton")!;
        var confirm = dialog.FindControl<Button>("ConfirmButton")!;

        Press(dialog, Key.Tab);
        Assert.True(cancel.IsFocused);
        Assert.Equal([cancel], Marked(dialog));
        Assert.Equal(Token("AccentBrush"), Fill(cancel));
        Assert.Equal(Colors.Transparent, Fill(confirm));
        // The mark is the only outline: the keyboard's own would lie over it.
        Assert.DoesNotContain(dialog.GetVisualDescendants().OfType<Border>(), b => b.Name == "FocusOutline");
        var clicked = new List<Button>();
        cancel.Click += (_, _) => clicked.Add(cancel);
        confirm.Click += (_, _) => clicked.Add(confirm);

        Press(dialog, Key.Enter);

        Assert.Equal([cancel], clicked);
        Assert.True(closed);
    }

    [AvaloniaFact]
    public void A_held_back_Enter_keeps_the_mark()
    {
        var dialog = new ConfirmDialog("Restore", "Restore the newest backup?", "Restore");
        using var shown = Show(dialog);

        Press(dialog, Key.Enter);

        Assert.True(dialog.IsVisible);
        Assert.Equal([dialog.FindControl<Button>("ConfirmButton")!], Marked(dialog));
    }

    [AvaloniaFact]
    public void In_a_text_box_the_default_button_is_marked()
    {
        var sample = new Sample();
        using var shown = Show(sample.Window);
        EnterMark.Attach(sample.Window);

        Focus(sample.Box);

        Assert.Equal([sample.Ok], Marked(sample.Window));
    }

    [AvaloniaFact]
    public void Nothing_is_marked_while_Enter_does_nothing()
    {
        var works = false;
        var sample = new Sample();
        EnterMark.Attach(sample.Window, () => works);
        using var shown = Show(sample.Window);
        Focus(sample.Box);
        Assert.Empty(Marked(sample.Window));

        // A button with the focus is what Enter presses, whatever the dialog says about its default.
        Focus(sample.Cancel);
        Assert.Equal([sample.Cancel], Marked(sample.Window));

        Focus(sample.Box);
        works = true;
        EnterMark.Refresh(sample.Window);
        Assert.Equal([sample.Ok], Marked(sample.Window));

        void Check(Action change, Button? expected)
        {
            change();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(expected is null ? [] : new[] { expected }, Marked(sample.Window));
        }

        Check(() => sample.Ok.IsEnabled = false, null);
        Check(() => sample.Ok.IsEnabled = true, sample.Ok);
        Check(() => sample.Buttons.IsEnabled = false, null);
        Check(() => sample.Buttons.IsEnabled = true, sample.Ok);
        Check(() => sample.Ok.IsVisible = false, null);
        Check(() => sample.Ok.IsVisible = true, sample.Ok);
        Check(() => sample.Buttons.IsVisible = false, null);
        Check(() => sample.Buttons.IsVisible = true, sample.Ok);
        Check(() => sample.Ok.IsDefault = false, null);
        Check(() => sample.Cancel.IsDefault = true, sample.Cancel);
    }

    [AvaloniaFact]
    public void A_button_added_later_is_marked()
    {
        var panel = new StackPanel();
        var window = new Window { Content = panel };
        EnterMark.Attach(window);
        using var shown = Show(window);
        var late = new Button { Content = "Late", IsDefault = true };

        panel.Children.Add(late);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal([late], Marked(window));

        panel.Children.Remove(late);
        Dispatcher.UIThread.RunJobs();
        Assert.DoesNotContain("enter", late.Classes);
    }

    // Every place the keyboard can be: never two marks, and the mark is on the button that Enter then presses.
    [AvaloniaFact]
    public void Never_two_buttons_are_marked()
    {
        var places = new Sample().Stops.Count;
        for (var i = 0; i < places; i++)
        {
            var sample = new Sample();
            EnterMark.Attach(sample.Window);
            using var shown = Show(sample.Window);
            var pressed = new List<Button>();
            foreach (var button in new[] { sample.Ok, sample.Cancel, sample.Link })
                button.Click += (_, _) => pressed.Add(button);
            var stop = sample.Stops[i];
            var focused = Focus(stop);

            var marked = Marked(sample.Window);
            Press(sample.Window, Key.Enter);

            Assert.True(marked.Count <= 1, $"{focused}: {marked.Count} marks");
            Assert.True(marked.SequenceEqual(pressed),
                $"{focused}: marked {Names(marked)}, Enter pressed {Names(pressed)}");
        }
    }

    [AvaloniaFact]
    public void A_window_that_passes_Enter_on_marks_the_default_on_a_check_box()
    {
        var sample = new Sample();
        EnterMark.SetPassesEnter(sample.Window, true);
        EnterMark.Attach(sample.Window);
        using var shown = Show(sample.Window);

        Focus(sample.Check);
        Assert.Equal([sample.Ok], Marked(sample.Window));

        Focus(sample.Cancel);
        Assert.Equal([sample.Cancel], Marked(sample.Window));
    }

    [AvaloniaFact]
    public void A_danger_button_keeps_its_fill_and_gets_the_outline()
    {
        var delete = new Button { Content = "Delete", IsDefault = true, Classes = { "danger" } };
        var main = new Button { Content = "Keep", Classes = { "main" } };
        var window = new Window { Content = new StackPanel { Children = { delete, main } } };
        EnterMark.Attach(window);
        using var shown = Show(window);

        Assert.Equal([delete], Marked(window));
        Assert.Equal(Token("DangerBrush"), Fill(delete));
        Assert.True(Outline(delete).IsVisible);
        // Only the marked one looks filled.
        Assert.Equal(Colors.Transparent, Fill(main));

        Focus(main);
        Assert.Equal(Token("AccentBrush"), Fill(main));
        Assert.Equal(Token("DangerBrush"), Fill(delete));
        Assert.False(Outline(delete).IsVisible);
    }

    [AvaloniaFact]
    public void The_outline_moves_nothing_and_is_not_cut_off()
    {
        var dialog = new ConfirmDialog("Restore", "Restore the newest backup?", "Restore");
        using var shown = Show(dialog);
        var cancel = dialog.FindControl<Button>("CancelButton")!;
        var confirm = dialog.FindControl<Button>("ConfirmButton")!;
        Rect[] Places() => [cancel.Bounds, confirm.Bounds];
        var before = Places();
        var size = dialog.ClientSize;

        foreach (var button in new[] { confirm, cancel })
        {
            Focus(button);
            var outline = Outline(button);
            var area = new Rect(outline.TranslatePoint(default, dialog)!.Value, outline.Bounds.Size);
            Assert.True(new Rect(dialog.ClientSize).Contains(area), $"outside the window: {area}");
            foreach (var clip in outline.GetVisualAncestors().OfType<Control>().Where(c => c.ClipToBounds && c != dialog))
                Assert.True(new Rect(clip.TranslatePoint(default, dialog)!.Value, clip.Bounds.Size).Contains(area), $"cut by {clip}");
        }

        Assert.Equal(before, Places());
        Assert.Equal(size, dialog.ClientSize);
    }

    [AvaloniaFact]
    public void A_focused_button_outside_the_scope_is_not_marked_and_nothing_in_the_scope_is()
    {
        var ok = new Button { Content = "OK", IsDefault = true };
        var page = new ContentControl { Content = ok };
        var outside = new Button { Content = "Logo" };
        var window = new Window { Content = new StackPanel { Children = { outside, page } } };
        EnterMark.Attach(page);
        using var shown = Show(window);
        Assert.Equal([ok], Marked(window));

        // Enter goes to the button that has the focus, so no button of the page has it.
        Focus(outside);
        EnterMark.Refresh(page);
        Assert.Empty(Marked(window));
    }

    [AvaloniaFact]
    public void A_button_in_a_flyout_of_the_scope_is_marked_while_it_has_the_focus()
    {
        var inside = new Button { Content = "Inside" };
        var opener = new Button { Content = "Open", Flyout = new Flyout { Content = inside } };
        var page = new ContentControl { Content = opener };
        var window = new Window { Content = page, Width = 300, Height = 200 };
        EnterMark.Attach(page);
        using var shown = Show(window);

        opener.Flyout.ShowAt(opener);
        Dispatcher.UIThread.RunJobs();
        Focus(inside);
        EnterMark.Refresh(page);

        Assert.Contains("enter", inside.Classes);
    }

    // The way it was found: Settings from the logo's menu, then closed. The closing window saw the logo button, to which
    // the focus had returned, and marked it; nothing took the mark off again.
    [AvaloniaTheory]
    [InlineData("CancelButton")]
    [InlineData("Escape")]
    public async Task Closing_Settings_leaves_the_logo_button_as_it_was(string close)
    {
        using var library = new HostFixture();
        MainWindow? window = null;
        var shell = UiTestHarness.Shell(new AppSettingsStore(Path.Combine(library.Tmp.Path, "settings.json")), library.Platform(),
            new DialogService(() => window, new FakeToastService()), new FakeToastService());
        shell.OpenForTests = (r, p, ct) => LibraryHost.OpenAsync(r, library.Platform(), p, ct, library.Options());
        await shell.OpenLibraryAsync(new HostOpenRequest(library.Root, true));
        window = new MainWindow { DataContext = shell };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            var logo = window.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "LibraryMenuButton");
            Click(logo);
            var item = ((MenuFlyout)logo.Flyout!).Items.OfType<MenuItem>().Single(i => i.Name == "SettingsMenuItem");
            Click(item);
            var settings = Assert.IsType<SettingsWindow>(Assert.Single(window.OwnedWindows));

            if (close == "Escape")
            {
                settings.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            }
            else
            {
                Click(settings.GetVisualDescendants().OfType<Button>().Single(b => b.Name == close));
            }

            for (var i = 0; i < 3; i++) Dispatcher.UIThread.RunJobs();

            Assert.False(settings.IsVisible);
            Assert.Same(logo, window.FocusManager!.GetFocusedElement());
            // On Windows the closing window looks once more when the focus is already back on the logo (its posted
            // LostFocus). Headless runs that before the focus returns, so it is asked for here.
            EnterMark.Refresh(settings);
            Assert.DoesNotContain("enter", logo.Classes);
            // Nor the keyboard's outline, after a way gone with the mouse.
            Assert.DoesNotContain(":focus-visible", logo.Classes);
            Assert.DoesNotContain(window.GetVisualDescendants().OfType<Border>(), b => b.Name == "FocusOutline");
        }
        finally
        {
            // The library first: closing the window starts its own close, which nothing here could wait for.
            await shell.CloseLibraryAsync();
            window.Close();
        }
    }

    private static void Click(Control control)
    {
        var top = TopLevel.GetTopLevel(control)!;
        var at = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), top)!.Value;
        top.MouseDown(at, MouseButton.Left);
        top.MouseUp(at, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
    }

    private sealed class Sample
    {
        public Sample()
        {
            Buttons = new StackPanel { Children = { Cancel, Ok } };
            Window = new Window
            {
                Content = new StackPanel
                {
                    Margin = new Thickness(16),
                    Children =
                    {
                        Box, Notes, Check, Toggle, Combo, List, Expander, Slider, Link, Buttons,
                    },
                },
                Width = 400,
                Height = 700,
            };
        }

        public Window Window { get; }
        public TextBox Box { get; } = new();
        public TextBox Notes { get; } = new() { AcceptsReturn = true };
        public CheckBox Check { get; } = new() { Content = "Keep" };
        public ToggleButton Toggle { get; } = new() { Content = "On" };
        public ComboBox Combo { get; } = new() { ItemsSource = new[] { "a" }, SelectedIndex = 0 };
        public ListBox List { get; } = new() { ItemsSource = new[] { "a", "b" } };
        public Expander Expander { get; } = new() { Header = "More" };
        public Slider Slider { get; } = new();
        public HyperlinkButton Link { get; } = new() { Content = "Help" };
        public Button Cancel { get; } = new() { Content = "Cancel" };
        public Button Ok { get; } = new() { Content = "OK", IsDefault = true };
        public StackPanel Buttons { get; }

        public List<Control> Stops => [Box, Notes, Check, Toggle, Combo, List, Expander, Slider, Link, Cancel, Ok];
    }

    private sealed class Shown(Window window) : IDisposable
    {
        public void Dispose() => window.Close();
    }

    private static Shown Show(Window window)
    {
        window.Show();
        Dispatcher.UIThread.RunJobs();
        return new Shown(window);
    }

    // The control itself, or what takes the keyboard inside it (a list's row, an expander's header).
    private static string Focus(Control control)
    {
        var target = control.Focusable ? control : control.GetVisualDescendants().OfType<Control>().First(c => c.Focusable);
        Assert.True(target.Focus(NavigationMethod.Tab));
        Dispatcher.UIThread.RunJobs();
        return $"{control.GetType().Name} ({target.GetType().Name})";
    }

    private static void Press(Window window, Key key)
    {
        var physical = key == Key.Tab ? PhysicalKey.Tab : PhysicalKey.Enter;
        window.KeyPress(key, RawInputModifiers.None, physical, null);
        Dispatcher.UIThread.RunJobs();
        if (!window.IsVisible) return;   // the key closed it
        window.KeyRelease(key, RawInputModifiers.None, physical, null);
        Dispatcher.UIThread.RunJobs();
    }

    private static List<Button> Marked(Window window) =>
        window.GetVisualDescendants().OfType<Button>().Where(b => b.Classes.Contains("enter")).ToList();

    private static string Names(IEnumerable<Button> buttons) => string.Join(", ", buttons.Select(b => b.Content));

    private static Color Fill(Button button)
    {
        var presenter = button.GetVisualDescendants().OfType<Avalonia.Controls.Presenters.ContentPresenter>()
            .First(p => p.Name == "PART_ContentPresenter");
        return ((ISolidColorBrush)presenter.Background!).Color;
    }

    private static Border Outline(Button button) =>
        button.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "EnterOutline");

    private static Color Token(string key)
    {
        Assert.True(Application.Current!.TryFindResource(key, Application.Current!.ActualThemeVariant, out var value), key);
        return ((ISolidColorBrush)value!).Color;
    }
}
