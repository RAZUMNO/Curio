using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Curio.App.Controls;
using Curio.App.Resources;
using Curio.App.Views;
using Xunit;

namespace Curio.App.Tests;

/// <summary>The sections of the settings window.</summary>
public sealed class SettingsWindowTests
{
    private static readonly string[] Items = ["AppearanceItem", "LibraryItem", "ImportItem", "GridItem"];

    private static readonly string[][] Controls =
    [
        ["ThemeBox", "ModeBox"],
        ["FilesRootBox", "MoveButton", "ForgetOldFolderButton", "BackupBox", "BrowseButton"],
        ["TrashDaysBox", "RememberBox", "NearMatchBox"],
        ["PixelLimitBox", "CacheCapBox", "RebuildButton", "PlayBox", "PlayWhileScrollingBox"],
    ];

    private static T Named<T>(Window window, string name) where T : Control =>
        window.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);

    private static void Press(Window window, Key key, PhysicalKey physical)
    {
        window.KeyPress(key, RawInputModifiers.None, physical, null);
        if (window.IsVisible) window.KeyRelease(key, RawInputModifiers.None, physical, null);
        Dispatcher.UIThread.RunJobs();
    }

    private static int Section(Window window) => Named<ListBox>(window, "SectionList").SelectedIndex;

    private static void Go(Window window, int section)
    {
        Named<ListBox>(window, "SectionList").SelectedIndex = section;
        Dispatcher.UIThread.RunJobs();
    }

    private static async Task WithWindow(Func<SettingsFixture, Curio.App.ViewModels.SettingsViewModel, SettingsWindow, Task> test,
        int ownerWidth = 1440, int ownerHeight = 900)
    {
        await using var f = await SettingsFixture.CreateAsync();
        var vm = await f.OpenAsync();
        var owner = new Window { Width = ownerWidth, Height = ownerHeight };
        owner.Show();
        var window = new SettingsWindow { DataContext = vm };
        try
        {
            _ = window.ShowDialog(owner);
            Dispatcher.UIThread.RunJobs();
            await test(f, vm, window);
        }
        finally
        {
            vm.TrashDays = "30";
            f.Dialogs.ConfirmAnswer = true;
            window.Close();
            owner.Close();
        }
    }

    [AvaloniaFact]
    public async Task Every_setting_is_in_a_section() => await WithWindow(async (_, vm, window) =>
    {
        await Task.CompletedTask;
        Assert.Equal(Items, window.GetVisualDescendants().OfType<ListBoxItem>().Where(i => Items.Contains(i.Name)).Select(i => i.Name));
        for (var section = 0; section < 4; section++)
        {
            Go(window, section);
            foreach (var (names, at) in Controls.Select((n, i) => (n, i)))
            {
                foreach (var name in names)
                {
                    var control = Named<Control>(window, name);
                    // "Forget the old files folder" shows only while there is one.
                    if (name != "ForgetOldFolderButton") Assert.Equal(at == section, control.IsEffectivelyVisible);
                }
            }
        }

        var bound = window.GetVisualDescendants().OfType<Button>().Select(b => b.Command).ToList();
        foreach (var command in (System.Windows.Input.ICommand[])[vm.SaveCommand, vm.BrowseBackupCommand,
                     vm.MoveFilesRootCommand, vm.RebuildThumbnailsCommand, vm.ForgetOldFolderCommand])
            Assert.Contains(command, bound);
    });

    [AvaloniaFact]
    public async Task The_section_list_is_one_tab_stop_with_arrows_inside() => await WithWindow(async (_, _, window) =>
    {
        await Task.CompletedTask;
        var list = Named<ListBox>(window, "SectionList");
        Assert.Equal(Strings.SettingsSections, AutomationProperties.GetName(list));
        Assert.Same(Named<ListBoxItem>(window, "AppearanceItem"), window.FocusManager!.GetFocusedElement());
        Press(window, Key.Down, PhysicalKey.ArrowDown);
        Press(window, Key.Down, PhysicalKey.ArrowDown);
        Assert.Equal(2, Section(window));
        Press(window, Key.Up, PhysicalKey.ArrowUp);
        Assert.Equal(1, Section(window));
        Press(window, Key.Tab, PhysicalKey.Tab);
        Assert.Equal("FilesRootBox", ((Control)window.FocusManager!.GetFocusedElement()!).Name);
    });

    [AvaloniaTheory]
    [InlineData(0, "ThemeBox,ModeBox,CancelButton,SaveButton")]
    [InlineData(1, "FilesRootBox,MoveButton,BackupBox,BrowseButton,CancelButton,SaveButton")]
    [InlineData(2, "TrashDaysBox,RememberBox,NearMatchBox,CancelButton,SaveButton")]
    [InlineData(3, "PixelLimitBox,CacheCapBox,RebuildButton,PlayBox,PlayWhileScrollingBox,CancelButton,SaveButton")]
    public async Task Tab_goes_through_a_section_in_visual_order(int section, string expected) => await WithWindow(async (_, _, window) =>
    {
        await Task.CompletedTask;
        Go(window, section);
        var names = expected.Split(',');
        var order = new List<string>();
        for (var i = 0; i < names.Length; i++)
        {
            Press(window, Key.Tab, PhysicalKey.Tab);
            var focused = (Control)window.FocusManager!.GetFocusedElement()!;
            order.Add(focused is ListBoxItem item ? item.FindAncestorOfType<ListBox>()!.Name! : focused.Name ?? "?");
        }

        Assert.Equal(names, order);
    });

    [AvaloniaTheory]
    [InlineData("TrashDays", "0", 2, "TrashDaysBox")]
    [InlineData("NearMatchThreshold", "99", 2, "NearMatchBox")]
    [InlineData("BackupFolder", "not a path", 1, "BackupBox")]
    [InlineData("PixelLimitMegapixels", "x", 3, "PixelLimitBox")]
    [InlineData("ThumbCacheCapGb", "0", 3, "CacheCapBox")]
    public async Task Save_opens_the_section_with_the_error(string field, string text, int section, string box) =>
        await WithWindow(async (f, vm, window) =>
        {
            await Task.CompletedTask;
            typeof(Curio.App.ViewModels.SettingsViewModel).GetProperty(field)!.SetValue(vm, text);
            Dispatcher.UIThread.RunJobs();
            var days = f.Host.Session.Settings.TrashDays;
            var error = vm.Errors[field];
            var item = Named<ListBoxItem>(window, Items[section]);
            // The list says where, by a shape and in words.
            Assert.True(item.GetVisualDescendants().OfType<ThemeIcon>().Single().IsEffectivelyVisible);
            Assert.Equal(Strings.SettingsSectionError, AutomationProperties.GetHelpText(item));
            Assert.Equal(0, Section(window));
            var save = Named<Button>(window, "SaveButton");
            Assert.True(save.IsEffectivelyEnabled);

            save.Command!.Execute(null);
            Dispatcher.UIThread.RunJobs();

            Assert.True(window.IsVisible);
            Assert.Equal(days, f.Host.Session.Settings.TrashDays);
            Assert.Equal(section, Section(window));
            var target = Named<TextBox>(window, box);
            Assert.Same(target, window.FocusManager!.GetFocusedElement());
            var shown = window.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == error && t.IsEffectivelyVisible);
            Assert.True(shown.TranslatePoint(default, window)!.Value.Y > target.TranslatePoint(default, window)!.Value.Y);
            vm.BackupFolder = "";
            vm.PixelLimitMegapixels = "268";
            vm.NearMatchThreshold = "8";
            vm.ThumbCacheCapGb = "2";
        });

    [AvaloniaFact]
    public async Task The_window_fits_the_smallest_owner_and_only_the_section_scrolls() => await WithWindow(async (_, vm, window) =>
    {
        await Task.CompletedTask;
        Assert.InRange(window.ClientSize.Width, 1, 900);
        Assert.InRange(window.ClientSize.Height, 1, 560);
        window.Width = window.MinWidth;
        window.Height = window.MinHeight;
        Dispatcher.UIThread.RunJobs();
        Go(window, 3);
        vm.PixelLimitMegapixels = "x";
        vm.ThumbCacheCapGb = "x";
        Dispatcher.UIThread.RunJobs();
        var scroll = Named<ScrollViewer>(window, "SectionScroll");
        Assert.True(scroll.Extent.Height > scroll.Viewport.Height);
        scroll.ScrollToEnd();
        Dispatcher.UIThread.RunJobs();
        foreach (var name in (string[])["GridItem", "AppearanceItem", "CancelButton", "SaveButton"])
        {
            var control = Named<Control>(window, name);
            var area = new Rect(control.TranslatePoint(default, window)!.Value, control.Bounds.Size);
            Assert.True(new Rect(window.ClientSize).Contains(area), $"{name}: {area} in {window.ClientSize}");
        }

        Snapshots.Capture(window, "mda-settings-smallest");
        vm.PixelLimitMegapixels = "268";
        vm.ThumbCacheCapGb = "2";
    }, 900, 560);

    [AvaloniaFact]
    public async Task Why_something_did_not_happen_stands_beside_the_buttons() => await WithWindow(async (f, vm, window) =>
    {
        f.Dialogs.PickError = new IOException("The folder picker could not be opened because the drive is not ready.");
        await vm.BrowseBackupCommand.ExecuteAsync(null);
        Dispatcher.UIThread.RunJobs();

        var shown = window.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == vm.StatusText && t.IsEffectivelyVisible);
        var cancel = Named<Button>(window, "CancelButton");
        Assert.True(shown.TranslatePoint(new Point(shown.Bounds.Width, 0), window)!.Value.X < cancel.TranslatePoint(default, window)!.Value.X);
        Assert.False(Named<TextBlock>(window, "HintText").IsVisible);
        Snapshots.Capture(window, "mda-settings-status");
    }, 900, 560);

    [AvaloniaFact]
    public async Task A_large_owner_gives_the_window_its_size() => await WithWindow(async (_, _, window) =>
    {
        await Task.CompletedTask;
        Assert.Equal(new Size(880, 664), window.ClientSize);
    });
}
