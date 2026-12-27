using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Curio.App.Controls;
using Curio.App.Services;
using Curio.App.ViewModels;
using Curio.App.Views;
using Xunit;

namespace Curio.App.Tests;

/// <summary>
/// A button that opens a picker or a dialog keeps the focus, its look and the Enter mark. Headless opens no window over
/// another, so what Windows then does to the one below is done by hand: it loses the focus and is deactivated.
/// </summary>
public class PickerButtonTests
{
    [AvaloniaTheory]
    [InlineData("OpenButton", "CreateButton")]
    [InlineData("CreateButton", "OpenButton")]
    public void The_pressed_button_of_the_start_page_stays_marked_while_the_picker_is_open_and_after(string pressed, string other)
    {
        var dialogs = new FakeDialogService { PendingFolder = new() };
        var opened = new List<HostOpenRequest>();
        var page = new StartPage
        {
            DataContext = new StartPageViewModel(dialogs, r => { opened.Add(r); return Task.CompletedTask; }),
        };
        var window = new Window { Content = page, Width = 900, Height = 560 };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            var button = page.FindControl<Button>(pressed)!;
            var rest = page.FindControl<Button>(other)!;

            void Holds()
            {
                Assert.Contains("enter", button.Classes);
                Assert.DoesNotContain("enter", rest.Classes);
                Assert.True(button.IsEffectivelyEnabled);
                Assert.True(rest.IsEffectivelyEnabled);
            }

            Click(window, button);
            Holds();
            Assert.Same(button, window.FocusManager!.GetFocusedElement());

            Deactivate(window);
            Holds();

            // A second press, of this button or the other, while the picker is open.
            Click(window, button);
            Click(window, rest);
            Assert.Single(dialogs.FolderTitles);

            // Cancelled. The clicks above moved the focus, which the real picker does not let happen.
            button.Focus();
            Deactivate(window);
            dialogs.PendingFolder.SetResult(null);
            Dispatcher.UIThread.RunJobs();
            Holds();

            Activate(window);
            Holds();
            Assert.Same(button, window.FocusManager!.GetFocusedElement());
            Assert.Empty(opened);

            // And the next press asks again.
            dialogs.PendingFolder = null;
            Click(window, rest);
            Assert.Equal(2, dialogs.FolderTitles.Count);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void A_window_that_is_not_active_keeps_its_mark_until_the_button_cannot_have_it()
    {
        var cancel = new Button { Content = "Cancel" };
        var ok = new Button { Content = "OK", IsDefault = true };
        var window = new Window { Content = new StackPanel { Children = { cancel, ok } } };
        EnterMark.Attach(window);
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            Assert.True(cancel.Focus(NavigationMethod.Tab));
            Dispatcher.UIThread.RunJobs();

            Deactivate(window);
            Assert.Contains("enter", cancel.Classes);
            Assert.DoesNotContain("enter", ok.Classes);

            cancel.IsVisible = false;
            Dispatcher.UIThread.RunJobs();
            Assert.DoesNotContain("enter", cancel.Classes);
            Assert.Contains("enter", ok.Classes);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void Coming_back_to_a_window_looks_at_the_mark_again()
    {
        var box = new TextBox();
        var cancel = new Button { Content = "Cancel" };
        var ok = new Button { Content = "OK", IsDefault = true };
        var page = new ContentControl { Content = new StackPanel { Children = { box, cancel, ok } } };
        var window = new Window { Content = page };
        EnterMark.Attach(page);
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            Assert.True(cancel.Focus(NavigationMethod.Tab));
            Dispatcher.UIThread.RunJobs();
            Deactivate(window);
            Assert.Contains("enter", cancel.Classes);

            // Nothing gets the focus back: the default button has Enter.
            Call(window, "Activated");
            window.FocusManager!.Focus(null);
            Dispatcher.UIThread.RunJobs();

            Assert.DoesNotContain("enter", cancel.Classes);
            Assert.Contains("enter", ok.Classes);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task Choose_in_the_export_dialog_stays_enabled_and_asks_once()
    {
        await using var f = await FolderFixture.OpenAsync(files: 1);
        var vm = new ExportViewModel(f.Host, f.Page.Ui, new ExportSource(f.Files, null));
        f.Dialogs.PendingFolder = new();
        var asked = f.Dialogs.FolderTitles.Count;

        await StaysEnabledAndAsksOnce(f.Dialogs, vm.ChooseCommand, asked);
    }

    [AvaloniaTheory]
    [InlineData("browse")]
    [InlineData("move")]
    public async Task A_folder_button_of_Settings_stays_enabled_and_asks_once(string which)
    {
        await using var f = await FolderFixture.OpenAsync(files: 1);
        var vm = new SettingsViewModel(f.Host, f.Page.Ui);
        f.Dialogs.PendingFolder = new();
        var asked = f.Dialogs.FolderTitles.Count;

        await StaysEnabledAndAsksOnce(f.Dialogs, which == "browse" ? vm.BrowseBackupCommand : vm.MoveFilesRootCommand, asked);
        await vm.CloseAsync();
    }

    private static async Task StaysEnabledAndAsksOnce(FakeDialogService dialogs, CommunityToolkit.Mvvm.Input.IAsyncRelayCommand command,
        int asked)
    {
        var first = command.ExecuteAsync(null);
        Assert.True(command.CanExecute(null));
        await command.ExecuteAsync(null);
        Assert.Equal(asked + 1, dialogs.FolderTitles.Count);

        dialogs.PendingFolder!.SetResult(null);
        await first;
        await command.ExecuteAsync(null);
        Assert.Equal(asked + 2, dialogs.FolderTitles.Count);
    }

    private static void Click(Window window, Control control)
    {
        var at = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;
        window.MouseDown(at, MouseButton.Left);
        window.MouseUp(at, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
    }

    // As Win32 does it for WM_ACTIVATE and WM_KILLFOCUS.
    private static void Deactivate(Window window)
    {
        Call(window, "Deactivated");
        Call(window, "LostFocus");
        Dispatcher.UIThread.RunJobs();
        Assert.False(window.IsActive);
        Assert.Null(window.FocusManager!.GetFocusedElement());
    }

    private static void Activate(Window window)
    {
        Call(window, "Activated");
        Dispatcher.UIThread.RunJobs();
        Assert.True(window.IsActive);
    }

    private static void Call(Window window, string callback)
    {
        var impl = typeof(TopLevel).GetProperty("PlatformImpl", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!
            .GetValue(window)!;
        ((Action)impl.GetType().GetProperty(callback)!.GetValue(impl)!).Invoke();
    }
}
