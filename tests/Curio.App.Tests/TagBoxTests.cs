using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Curio.App.Services;
using Curio.App.ViewModels;
using Curio.App.Views;
using Curio.Data.Tags;
using Xunit;

namespace Curio.App.Tests;

public class TagBoxTests
{
    private sealed class Host : IDisposable
    {
        private readonly string _folder = Directory.CreateTempSubdirectory("curio-tagbox").FullName;

        public Host()
        {
            Source.Add("saber_alter").Add("saber_lily");
            Source.Recent.Add(new Curio.Core.Tags.TagRef("", "saber_lily"));
            // No wait: the fake answers at once, so a key's list is there after the dispatcher ran.
            Vm = new TagBoxViewModel(Source, SearchTestSupport.Ui(AvaloniaUiDispatcher.Instance, _folder), (_, _) => Task.CompletedTask);
            Vm.Submitted += Submitted.Add;
            Vm.LeaveRequested += () => Left++;
            var view = new TagBox { DataContext = Vm };
            Other = new Button();
            Window = new Window { Width = 320, Height = 400, Content = new StackPanel { Children = { view, Other } } };
            Window.Show();
            Dispatcher.UIThread.RunJobs();
            Input = view.FindControl<TextBox>("TagText")!;
            Input.Focus(NavigationMethod.Tab);   // as the T key does
            Dispatcher.UIThread.RunJobs();
        }

        public FakeTagSource Source { get; } = new();

        public TagBoxViewModel Vm { get; }

        public List<IReadOnlyList<TagRequest>> Submitted { get; } = [];

        public int Left { get; private set; }

        public Window Window { get; }

        public TextBox Input { get; }

        public Button Other { get; }

        public void Type(string text)
        {
            Window.KeyTextInput(text);
            Settle();
        }

        public static void Settle() => Dispatcher.UIThread.RunJobs();

        public void Press(Key key, PhysicalKey physical)
        {
            Window.KeyPress(key, RawInputModifiers.None, physical, null);
            Dispatcher.UIThread.RunJobs();
        }

        public void Enter() => Press(Key.Enter, PhysicalKey.Enter);

        public void Down() => Press(Key.Down, PhysicalKey.ArrowDown);

        public void Tab() => Press(Key.Tab, PhysicalKey.Tab);

        public void Escape() => Press(Key.Escape, PhysicalKey.Escape);

        public void Dispose()
        {
            Window.Close();
            Directory.Delete(_folder, true);
        }
    }

    private static string[] Tags(Host host) => [.. Assert.Single(host.Submitted).Select(r => r.Tag.ToString())];

    [AvaloniaFact]
    public void Enter_adds_what_was_typed_and_the_focus_stays()
    {
        using var host = new Host();
        host.Type("saber");
        Assert.True(host.Vm.IsOpen);

        host.Enter();

        Assert.Equal(["saber"], Tags(host));
        Assert.Equal("", host.Input.Text);
        Assert.True(host.Input.IsFocused);
    }

    [AvaloniaFact]
    public void Down_then_enter_adds_the_suggestion_and_the_box_keeps_the_focus()
    {
        using var host = new Host();
        host.Type("saber");

        host.Down();
        host.Down();
        host.Enter();

        Assert.Equal(["saber_lily"], Tags(host));
        Assert.True(host.Input.IsFocused);
    }

    [AvaloniaFact]
    public void Tab_picks_the_first_suggestion()
    {
        using var host = new Host();
        host.Type("saber");

        host.Tab();

        Assert.Equal(0, host.Vm.SelectedIndex);
        Assert.True(host.Input.IsFocused);
        host.Enter();
        Assert.Equal(["saber_alter"], Tags(host));
    }

    [AvaloniaFact]
    public void Tab_in_the_empty_box_moves_on()
    {
        using var host = new Host();

        host.Tab();

        Assert.False(host.Input.IsFocused);
        Assert.False(host.Vm.IsOpen);
    }

    [AvaloniaFact]
    public void Escape_twice_closes_the_list_then_leaves()
    {
        using var host = new Host();
        host.Type("saber");

        host.Escape();
        Assert.False(host.Vm.IsOpen);
        Assert.Equal(0, host.Left);

        host.Escape();
        Assert.Equal(1, host.Left);
    }

    [AvaloniaFact]
    public async Task Pasted_lines_become_several_tags()
    {
        using var host = new Host();
        await host.Window.Clipboard!.SetTextAsync("blue eyes\r\nsky\nsea");

        host.Window.KeyPress(Key.V, RawInputModifiers.Control, PhysicalKey.V, "v");
        for (var i = 0; i < 100 && string.IsNullOrEmpty(host.Vm.Text); i++)
        {
            await Task.Delay(10, TestContext.Current.CancellationToken);
            Dispatcher.UIThread.RunJobs();
        }

        Host.Settle();
        Assert.Equal("blue eyes, sky, sea", host.Input.Text);
        host.Enter();
        Assert.Equal(["blue_eyes", "sky", "sea"], Tags(host));
    }

    [AvaloniaFact]
    public void An_input_method_that_is_composing_keeps_enter_and_the_arrows()
    {
        using var host = new Host();
        host.Type("saber");
        var presenter = host.Input.GetVisualDescendants().OfType<TextPresenter>().Single();
        presenter.PreeditText = "せ";

        host.Down();
        Assert.Equal(-1, host.Vm.SelectedIndex);
        host.Enter();
        host.Escape();

        Assert.Empty(host.Submitted);
        Assert.Equal("saber", host.Input.Text);
        Assert.True(host.Vm.IsOpen);
        Assert.Equal(0, host.Left);

        presenter.PreeditText = null;
        host.Enter();
        Assert.Equal(["saber"], Tags(host));
    }

    [AvaloniaFact]
    public void A_key_the_input_method_processed_is_not_taken()
    {
        using var host = new Host();
        host.Type("saber");

        host.Press(Key.ImeProcessed, PhysicalKey.Enter);

        Assert.Empty(host.Submitted);
        Assert.Equal("saber", host.Input.Text);
    }

    [AvaloniaFact]
    public void Clicking_a_suggestion_adds_it_and_keeps_the_focus()
    {
        using var host = new Host();
        host.Type("saber");
        var item = Items(host)[1];
        var at = item.TranslatePoint(new Point(item.Bounds.Width / 2, item.Bounds.Height / 2), host.Window)!.Value;

        host.Window.MouseDown(at, MouseButton.Left);
        host.Window.MouseUp(at, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(["saber_lily"], Tags(host));
        Assert.True(host.Input.IsFocused);
    }

    [AvaloniaFact]
    public void Each_row_has_a_name_for_screen_readers()
    {
        using var host = new Host();
        host.Type("saber");

        Assert.Equal(["saber_alter, general, 1 file", "saber_lily, general, 1 file", "new general tag saber"],
            Items(host).Select(i => AutomationProperties.GetName(i)));
        Assert.All(Items(host), i => Assert.False(i.Focusable));
    }

    [AvaloniaFact]
    public void The_picked_row_is_announced_while_the_focus_stays_in_the_box()
    {
        using var host = new Host();
        host.Type("saber");
        var announcer = host.Window.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Name == "Announcer");
        Assert.True(string.IsNullOrEmpty(announcer.Text));

        host.Down();

        Assert.Equal("saber_alter, general, 1 file", announcer.Text);
        Assert.Equal(AutomationLiveSetting.Polite, AutomationProperties.GetLiveSetting(announcer));
        host.Escape();
        Assert.True(string.IsNullOrEmpty(announcer.Text));
    }

    [AvaloniaFact]
    public void Leaving_the_box_closes_the_list()
    {
        using var host = new Host();
        host.Type("saber");

        host.Other.Focus();
        Dispatcher.UIThread.RunJobs();

        Assert.False(host.Vm.IsOpen);
    }

    // A dialog that opens over the box and is cancelled, as "Rename" of a tag in the panel does.
    private static void OpenAndCloseDialog(Host host)
    {
        var cancel = new Button();
        var dialog = new Window { Width = 100, Height = 100, Content = cancel };
        var closed = dialog.ShowDialog(host.Window);
        Host.Settle();
        cancel.Focus();
        Host.Settle();
        Assert.False(host.Input.IsFocused);
        dialog.Close();
        Host.Settle();
        Assert.True(closed.IsCompleted);
    }

    private static void OpenAndCloseMenu(Host host)
    {
        var menu = new ContextMenu { Items = { new MenuItem { Header = "Rename" } } };
        host.Other.ContextMenu = menu;
        menu.Open(host.Other);
        Host.Settle();
        Assert.False(host.Input.IsFocused);
        menu.Close();
        Host.Settle();
    }

    private static void LeaveAndReturnToTheWindow(Host host)
    {
        var other = new Window { Width = 100, Height = 100 };
        other.Show();
        other.Activate();
        Host.Settle();
        Assert.False(host.Input.IsFocused);
        other.Close();
        host.Window.Activate();
        Host.Settle();
    }

    private static void Click(Host host, Control control, MouseButton button = MouseButton.Left)
    {
        var at = control.TranslatePoint(new Point(5, 5), host.Window)!.Value;
        host.Window.MouseDown(at, button);
        host.Window.MouseUp(at, button);
        Host.Settle();
    }

    [AvaloniaTheory]
    [InlineData("dialog")]
    [InlineData("menu")]
    [InlineData("window")]
    public void A_focus_that_only_comes_back_opens_no_list(string what)
    {
        using var host = new Host();
        Assert.True(host.Vm.IsOpen);   // the recent tags: the user went to the box

        if (what == "dialog") OpenAndCloseDialog(host);
        else if (what == "menu") OpenAndCloseMenu(host);
        else LeaveAndReturnToTheWindow(host);

        Assert.True(host.Input.IsFocused);
        Assert.False(host.Vm.IsOpen);
    }

    [AvaloniaFact]
    public void Typing_or_down_opens_the_list_after_the_focus_came_back()
    {
        using var host = new Host();
        OpenAndCloseDialog(host);

        host.Down();
        Assert.True(host.Vm.IsOpen);
        Assert.Equal("saber_lily", Assert.Single(host.Vm.Suggestions).Request.Tag.Name);

        OpenAndCloseDialog(host);
        host.Type("saber");
        Assert.True(host.Vm.IsOpen);
    }

    [AvaloniaTheory]
    [InlineData("click")]
    [InlineData("tab")]
    public void Going_to_the_box_opens_the_recent_tags(string how)
    {
        using var host = new Host();
        host.Other.Focus();
        Host.Settle();
        Assert.False(host.Vm.IsOpen);

        if (how == "click") Click(host, host.Input);
        else host.Window.KeyPress(Key.Tab, RawInputModifiers.Shift, PhysicalKey.Tab, null);
        Host.Settle();

        Assert.True(host.Input.IsFocused);
        Assert.True(host.Vm.IsOpen);
    }

    [AvaloniaFact]
    public void A_click_into_the_box_that_got_the_focus_back_opens_the_recent_tags()
    {
        using var host = new Host();
        OpenAndCloseDialog(host);

        Click(host, host.Input, MouseButton.Right);
        host.Press(Key.Escape, PhysicalKey.Escape);   // the box's own menu
        Assert.False(host.Vm.IsOpen);

        Click(host, host.Input);
        Assert.True(host.Vm.IsOpen);
    }

    private static List<ListBoxItem> Items(Host host) => [.. host.Window.GetVisualDescendants().OfType<ListBoxItem>()];
}
