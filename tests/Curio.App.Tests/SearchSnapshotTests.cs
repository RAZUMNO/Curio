using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Curio.App.Resources;
using Curio.App.Services;
using Curio.App.ViewModels;
using Curio.App.Views;
using Curio.Core.Tags;

namespace Curio.App.Tests;

public class SearchSnapshotTests
{
    [AvaloniaFact]
    public void Search_bar_chips()
    {
        var bar = new SearchBarViewModel(ImmediateUiDispatcher.Instance) { Text = "type:image widht:>100 cat" };
        var window = new Window { Width = 720, Height = 180, Content = new SearchFeedback { DataContext = bar } };
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();

            var texts = window.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text).ToList();
            Assert.Contains("type:image", texts);
            Assert.Contains("widht:>100", texts);
            Assert.Contains(Strings.SearchErrorUnknownPredicate, texts);
            Assert.Contains(window.GetVisualDescendants().OfType<Control>(), c => ToolTip.GetTip(c) as string == Strings.SearchErrorUnknownPredicate);
            var frame = Snapshots.Capture(window, "search-bar-chips");
            Assert.True(Snapshots.DistinctColors(frame) >= 4);
        }
        finally
        {
            bar.Close();
            window.Close();
        }
    }

    [AvaloniaFact]
    public void Enter_in_the_search_box_searches_at_once()
    {
        var delay = new ManualDelay();
        var requests = new List<Curio.Core.Search.SearchRequest>();
        var bar = new SearchBarViewModel(ImmediateUiDispatcher.Instance, delay: delay.Delay);
        bar.SearchRequested += requests.Add;
        var view = new SearchBox { DataContext = bar };
        var window = new Window { Width = 720, Height = 180, Content = view };
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            view.Field.Focus();
            window.KeyTextInput("type:video");
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("type:video", bar.Text);
            Assert.Empty(requests);

            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            Dispatcher.UIThread.RunJobs();

            Assert.Single(requests);
        }
        finally
        {
            bar.Close();
            window.Close();
        }
    }

    private sealed class TagHost : IDisposable
    {
        public TagHost(ThemeVariant? variant = null)
        {
            Tags.Add("saber", "character", 1204).Add("sabaku_no_gaara", "series", 12).Add("blue_eyes", files: 318).Add("sky", files: 9);
            // No wait: the fake answers at once, so a key's result is there after the dispatcher ran.
            Bar = new SearchBarViewModel(AvaloniaUiDispatcher.Instance, Tags, (_, _) => Task.CompletedTask);
            Bar.SearchRequested += Requests.Add;
            var box = new SearchBox { DataContext = Bar };
            var view = new SearchFeedback { DataContext = Bar };
            Other = new Button();
            // As on the page, a title row lies between the box and what the search says. The suggestion list may cover
            // the chips below it: it is a drop-down, and that is accepted.
            var titleRow = new Border { Height = 46 };
            DockPanel.SetDock(titleRow, Dock.Top);
            Window = new Window
            {
                Width = 720, Height = 300, Content = new DockPanel { Children = { box, titleRow, view, Other } },
                RequestedThemeVariant = variant ?? ThemeVariant.Dark,
            };
            DockPanel.SetDock(box, Dock.Top);
            DockPanel.SetDock(view, Dock.Top);
            Window.Show();
            Settle();
            View = view;
            Input = box.Field;
            Input.Focus();
            Settle();
        }

        public FakeTagSource Tags { get; } = new();

        public SearchBarViewModel Bar { get; }

        public List<Curio.Core.Search.SearchRequest> Requests { get; } = [];

        public Window Window { get; }

        public SearchFeedback View { get; }

        public TextBox Input { get; }

        public Button Other { get; }

        public static void Settle() => Dispatcher.UIThread.RunJobs();

        public void Type(string text)
        {
            Window.KeyTextInput(text);
            Settle();
        }

        public void Press(Key key, PhysicalKey physical)
        {
            Window.KeyPress(key, RawInputModifiers.None, physical, null);
            Settle();
        }

        public void Click(Control control)
        {
            var root = TopLevel.GetTopLevel(control)!;
            var at = control.TranslatePoint(new Avalonia.Point(control.Bounds.Width / 2, control.Bounds.Height / 2), root)!.Value;
            root.MouseDown(at, MouseButton.Left);
            root.MouseUp(at, MouseButton.Left);
            Settle();
        }

        public List<Button> Fixes() =>
            [.. Window.GetVisualDescendants().OfType<Button>().Where(b => b.Classes.Contains("fix") && b.IsEffectivelyVisible)];

        public void Dispose()
        {
            Bar.Close();
            Window.Close();
        }
    }

    [AvaloniaFact]
    public void Typing_in_the_middle_suggests_for_the_word_at_the_caret_and_enter_writes_the_pick()
    {
        using var host = new TagHost();
        host.Type(" type:image");
        host.Input.CaretIndex = 0;
        TagHost.Settle();
        host.Type("sab");
        Assert.True(host.Bar.IsOpen);

        host.Press(Key.Down, PhysicalKey.ArrowDown);
        host.Press(Key.Enter, PhysicalKey.Enter);

        Assert.Equal("character:saber type:image", host.Input.Text);
        Assert.Equal("character:saber ".Length, host.Input.CaretIndex);
        Assert.False(host.Bar.IsOpen);
        Assert.True(host.Input.IsFocused);
    }

    [AvaloniaFact]
    public void Tab_picks_and_escape_closes()
    {
        using var host = new TagHost();
        host.Type("sab");

        host.Press(Key.Tab, PhysicalKey.Tab);
        Assert.Equal(0, host.Bar.SelectedIndex);
        Assert.True(host.Input.IsFocused);

        host.Press(Key.Escape, PhysicalKey.Escape);
        Assert.False(host.Bar.IsOpen);

        host.Press(Key.Tab, PhysicalKey.Tab);
        Assert.False(host.Input.IsFocused);
    }

    [AvaloniaFact]
    public void Moving_the_caret_and_leaving_the_box_move_and_close_the_list()
    {
        using var host = new TagHost();
        host.Type("sab sk");
        Assert.Equal("sky", host.Bar.Suggestions[0].Text);

        host.Press(Key.Home, PhysicalKey.Home);
        Assert.False(host.Bar.IsOpen);
        host.Press(Key.Right, PhysicalKey.ArrowRight);
        Assert.Equal("saber", host.Bar.Suggestions[0].Text);

        host.Other.Focus();
        TagHost.Settle();
        Assert.False(host.Bar.IsOpen);
    }

    [AvaloniaFact]
    public void A_click_on_a_suggestion_writes_it()
    {
        using var host = new TagHost();
        host.Type("blue ey");
        Assert.True(host.Bar.IsOpen);

        host.Click(Assert.IsType<ListBoxItem>(
            host.Window.GetVisualDescendants().OfType<ListBoxItem>().First(i => i.IsEffectivelyVisible)));

        Assert.Equal("blue_eyes ", host.Input.Text);
        Assert.True(host.Input.IsFocused);
    }

    [AvaloniaFact]
    public void An_input_method_that_is_composing_keeps_its_keys()
    {
        using var host = new TagHost();
        host.Type("sab");
        host.Press(Key.Down, PhysicalKey.ArrowDown);
        host.Requests.Clear();
        host.Input.GetVisualDescendants().OfType<Avalonia.Controls.Presenters.TextPresenter>().Single().PreeditText = "せ";

        host.Press(Key.Enter, PhysicalKey.Enter);
        host.Press(Key.Escape, PhysicalKey.Escape);

        Assert.Equal("sab", host.Input.Text);
        Assert.Empty(host.Requests);
        Assert.True(host.Bar.IsOpen);
    }

    [AvaloniaTheory]
    [InlineData("click")]
    [InlineData("keyboard")]
    public void The_warning_chip_fixes_the_text_and_the_caret_returns_to_it(string how)
    {
        using var host = new TagHost();
        host.Tags.Closest["saberr"] = new TagRef("character", "saber");
        host.Type("saberr sky");
        var fix = Assert.Single(host.Fixes());
        Assert.Equal("saberr", ToolTip.GetTip(fix));   // the term it stands in place of
        Assert.Equal("No tag saberr. Did you mean character:saber?", Avalonia.Automation.AutomationProperties.GetName(fix));
        host.Requests.Clear();

        if (how == "click")
        {
            host.Click(fix);
        }
        else
        {
            fix.Focus();
            host.Press(Key.Enter, PhysicalKey.Enter);
        }

        Assert.Equal("character:saber sky", host.Input.Text);
        Assert.Empty(host.Fixes());
        Assert.NotEmpty(host.Requests);
        Assert.True(host.Input.IsFocused);
        Assert.False(host.Bar.IsOpen);
    }

    [AvaloniaTheory]
    [InlineData("dark")]
    [InlineData("light")]
    public void Search_tag_warning(string variant)
    {
        using var host = new TagHost(variant == "dark" ? ThemeVariant.Dark : ThemeVariant.Light);
        host.Tags.Closest["saberr"] = new TagRef("character", "saber");
        host.Type("saberr blue eyes qqq -sky size:x type:image ");

        var texts = host.Window.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text).ToList();
        Assert.Contains("No tag saberr. Did you mean character:saber?", texts);
        Assert.Contains("No tag blue. Did you mean blue_eyes?", texts);
        Assert.Contains("No tag qqq.", texts);
        Assert.Contains("-sky", texts);
        Assert.DoesNotContain("saberr", texts);
        Assert.Equal(3, host.Fixes().Count);
        Snapshots.Capture(host.Window, $"search-tag-warning-{variant}");
    }

    [AvaloniaTheory]
    [InlineData("dark")]
    [InlineData("light")]
    public void Search_suggestions(string variant)
    {
        using var host = new TagHost(variant == "dark" ? ThemeVariant.Dark : ThemeVariant.Light);
        host.Type("type:image -sab");
        host.Press(Key.Down, PhysicalKey.ArrowDown);

        Assert.Equal(2, host.Window.GetVisualDescendants().OfType<ListBoxItem>().Count(i => i.IsEffectivelyVisible && i.DataContext is TagSuggestionViewModel));
        Snapshots.Capture(host.Window, $"search-suggestions-{variant}");
    }
}
