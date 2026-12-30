using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Curio.App.Controls;
using Curio.App.Resources;
using Curio.App.Services;
using Curio.App.Themes;
using Curio.App.ViewModels;
using Curio.App.Views;
using Curio.Core.Jobs;
using Curio.Core.Search;

namespace Curio.App.Tests;

/// <summary>The header of the library page over a real library.</summary>
public class HeaderTests
{
    private static StateButton Place(FolderFixture f, string key) => f.Window.GetVisualDescendants().OfType<StateButton>()
        .Single(b => b.DataContext is PlaceViewModel place && place.Key == key);

    private static PlaceViewModel Vm(FolderFixture f, string key) => f.Page.Places.Single(p => p.Key == key);

    private static string[] Marked(FolderFixture f) => [.. f.Page.Places.Where(p => p.IsCurrent).Select(p => p.Key)];

    private static void Use(string key) => App.Themes.Apply(key, ThemeMode.System);

    private static void Restore() => App.Themes.Apply("curio", ThemeMode.System);

    private static void Click(FolderFixture f, Control control)
    {
        Dispatcher.UIThread.RunJobs();
        var at = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), f.Window)!.Value;
        f.Window.MouseDown(at, MouseButton.Left);
        f.Window.MouseUp(at, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public async Task A_place_opens_its_view_and_is_marked()
    {
        await using var f = await FolderFixture.OpenAsync();
        Assert.Equal(["inbox", "all", "tags", "trash"], f.Page.Places.Select(p => p.Key));
        Assert.Equal(["inbox"], Marked(f));

        foreach (var (key, view) in new[] { ("all", LibraryView.All), ("trash", LibraryView.Trash), ("inbox", LibraryView.Inbox) })
        {
            Click(f, Place(f, key));
            Assert.Equal([key], Marked(f));
            Assert.Equal(view, f.Search.View);
            Assert.True(Place(f, key).IsChecked);
        }

        Click(f, Place(f, "inbox"));   // again: stays
        Assert.True(Place(f, "inbox").IsChecked);
        Click(f, Place(f, "tags"));
        Assert.True(f.Page.IsTagsView);
        Assert.Equal(["tags"], Marked(f));
    }

    [AvaloniaFact]
    public async Task With_a_folder_or_smart_folder_open_no_place_is_marked()
    {
        await using var f = await FolderFixture.OpenAsync();
        await f.FolderAsync("Art");
        await f.OpenFolderAsync("Art", 0);
        Assert.Empty(Marked(f));
        Click(f, Place(f, "all"));
        Assert.Equal(["all"], Marked(f));
        Assert.Null(f.Search.Folder);

        f.Search.Text = "width:>1";
        f.Dialogs.OnFolderName = async vm =>
        {
            vm.Text = "Wide";
            await vm.ConfirmAsync(byEnter: false);
        };
        f.Page.SmartFolders!.SaveCommand.Execute(null);
        await f.UntilAsync(() => f.Page.SmartFolders!.Rows.Count == 1);
        Click(f, Place(f, "tags"));
        f.Page.SmartFolders!.Open(f.Page.SmartFolders.Rows[0]);
        Dispatcher.UIThread.RunJobs();
        Assert.Empty(Marked(f));
        Assert.Null(f.Page.SelectedView);
        Assert.False(f.Page.IsTagsView);

        // The place with the saved view leaves the smart folder; the search stays.
        Click(f, Place(f, "all"));
        Assert.Equal(["all"], Marked(f));
        Assert.False(f.Page.SmartFolders.Rows[0].IsCurrent);
        Assert.Equal("width:>1", f.Search.Text);
    }

    [AvaloniaFact]
    public async Task A_search_on_the_Tags_page_opens_All_files()
    {
        await using var f = await FolderFixture.OpenAsync();
        Click(f, Place(f, "tags"));
        var box = f.Named<TextBox>("SearchText");
        Assert.True(box.IsEffectivelyVisible);
        Assert.True(f.Page.IsTagsView);

        box.Focus(NavigationMethod.Tab);
        f.Window.KeyTextInput("width:>1");

        await f.UntilAsync(() => !f.Page.IsTagsView);
        Assert.Equal(["all"], Marked(f));
        Assert.Equal(LibraryView.All, f.Search.View);
        Assert.Equal("width:>1", box.Text);
        Assert.True(box.IsFocused);
    }

    [AvaloniaFact]
    public async Task Numbers_appear_grouped_and_what_waits_is_marked()
    {
        await using var f = await FolderFixture.OpenAsync();
        await f.UntilAsync(() => Vm(f, "inbox").Count == 6);
        Assert.Equal("6", Vm(f, "inbox").CountText);
        Assert.True(Vm(f, "inbox").Waits);
        Assert.False(Vm(f, "all").Waits);
        await f.UntilAsync(() => Vm(f, "trash").Count == 0);

        var place = new PlaceViewModel("all", "All files", "FilesGeometry", () => { }) { Count = 12480 };
        Assert.Equal(12480.ToString("N0", CultureInfo.CurrentCulture), place.CountText);
        Assert.Equal("All files, " + place.CountText, place.AccessibleName);
        place.Count = null;
        Assert.Equal("", place.CountText);
    }

    [AvaloniaFact]
    public async Task A_panel_button_opens_and_closes_its_panel()
    {
        await using var f = await FolderFixture.OpenAsync();
        foreach (var (name, tab) in new[] { ("JobsButton", RightPaneTab.Jobs), ("ReviewButton", RightPaneTab.Review), ("CheckButton", RightPaneTab.Check) })
        {
            var button = f.Named<StateButton>(name);
            Click(f, button);
            Assert.Equal(tab, f.Page.RightPane.SelectedTab);
            Assert.True(f.Page.RightPane.IsOpen);
            Assert.True(button.IsChecked);
            Assert.True(f.Named<Control>($"{tab}Slot").IsEffectivelyVisible);
            Assert.False(f.Named<Control>("InfoArea").IsEffectivelyVisible);

            Click(f, button);
            Assert.Equal(RightPaneTab.Info, f.Page.RightPane.SelectedTab);
            Assert.False(f.Page.RightPane.IsOpen);
            Assert.False(button.IsChecked);
            Assert.True(f.Named<Control>("InfoArea").IsEffectivelyVisible);
        }
    }

    [AvaloniaFact]
    public async Task Escape_in_a_panel_goes_back_to_the_file()
    {
        await using var f = await FolderFixture.OpenAsync();
        var button = f.Named<StateButton>("JobsButton");
        Click(f, button);
        var slot = f.Named<ContentControl>("JobsSlot");
        var inside = slot.GetVisualDescendants().OfType<Control>().First();
        inside.Focusable = true;
        inside.Focus(NavigationMethod.Tab);

        f.Window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(RightPaneTab.Info, f.Page.RightPane.SelectedTab);
        Assert.True(button.IsFocused);
    }

    [AvaloniaFact]
    public async Task The_theme_button_names_what_is_on()
    {
        await using var f = await FolderFixture.OpenAsync();
        try
        {
            App.Themes.Apply(App.Themes.Theme, ThemeMode.Dark);
            Dispatcher.UIThread.RunJobs();
            var button = f.Named<Button>("ThemeButton");
            Assert.Equal(Strings.HeaderThemeDark, AutomationProperties.GetName(button));
            Assert.Equal(Strings.HeaderThemeDarkTip, ToolTip.GetTip(button));
            Assert.Equal("MoonGeometry", button.GetVisualDescendants().OfType<ThemeIcon>().Single().IconKey);

            Click(f, button);
            Assert.False(App.Themes.IsDark);
            Assert.Equal(Strings.HeaderThemeLight, AutomationProperties.GetName(button));
            Assert.Equal(Strings.HeaderThemeLightTip, ToolTip.GetTip(button));
            Assert.Equal("SunGeometry", button.GetVisualDescendants().OfType<ThemeIcon>().Single().IconKey);
        }
        finally
        {
            App.Themes.Apply(App.Themes.Theme, ThemeMode.System);
        }
    }

    // A click on the theme button under a resting pointer: the other name is not as wide.
    [AvaloniaFact]
    public async Task The_theme_button_keeps_its_place_and_the_hand_under_a_resting_pointer()
    {
        await using var f = await FolderFixture.OpenAsync(width: 1440, height: 900);
        f.Window.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Default;   // the mode is the theme service's
        try
        {
            App.Themes.Apply(App.Themes.Theme, ThemeMode.Light);
            TagChipsTests.Pump(f);
            var button = f.Named<Button>("ThemeButton");
            var place = new Rect(button.TranslatePoint(default, f.Window)!.Value, button.Bounds.Size);
            foreach (var x in new[] { 1.0, place.Width - 2 })
            {
                var at = new Point(place.X + x, place.Y + 3);   // on the button, off its icon and name
                f.Window.MouseMove(at);
                for (var i = 0; i < 2; i++)
                {
                    f.Window.MouseDown(at, MouseButton.Left);
                    f.Window.MouseUp(at, MouseButton.Left);
                    TagChipsTests.Pump(f);
                    AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                    TagChipsTests.Pump(f);

                    Assert.Equal(place, new Rect(button.TranslatePoint(default, f.Window)!.Value, button.Bounds.Size));
                    Assert.True(button.IsPointerOver, $"{x}: the pointer is off the button");
                    var under = f.Window.GetVisualDescendants().OfType<Control>().Last(c => c.IsPointerOver);
                    Assert.Equal("Hand", under.Cursor?.ToString());
                }
            }
        }
        finally
        {
            App.Themes.Apply(App.Themes.Theme, ThemeMode.System);
        }
    }

    [AvaloniaTheory, MemberData(nameof(PackData.Keys), MemberType = typeof(PackData))]
    public async Task Every_header_part_has_a_command_and_a_name(string key)
    {
        using var theme = new Theme(key);
        await using var f = await FolderFixture.OpenAsync();
        var header = f.Named<Border>("HeaderSlot");
        var buttons = header.GetVisualDescendants().OfType<Button>()
            .Where(b => b.IsEffectivelyVisible && !b.Classes.Contains("caption") && b.TemplatedParent is not TextBox).ToList();
        // logo, add files and its arrow, four places, jobs, review, check, theme (where there is one), settings
        Assert.Equal(App.Themes.Pack.HasLight ? 12 : 11, buttons.Count);
        Assert.All(buttons, b =>
        {
            Assert.False(string.IsNullOrEmpty(AutomationProperties.GetName(b)), b.Name ?? b.DataContext?.ToString());
            Assert.True(b.Command is not null || b.Flyout is not null, b.Name);
        });
        Assert.False(string.IsNullOrEmpty(AutomationProperties.GetName(f.Named<TextBox>("SearchText"))));
        var more = Assert.IsType<MenuFlyout>(f.Named<Button>("AddMoreButton").Flyout);
        Assert.Equal([Strings.ImportAddFiles, Strings.ImportAddFolder], more.Items.OfType<MenuItem>().Select(i => i.Header));
    }

    [AvaloniaTheory, MemberData(nameof(PackData.Keys), MemberType = typeof(PackData))]
    public async Task Tab_goes_through_the_header_in_reading_order(string key)
    {
        using var theme = new Theme(key);
        await using var f = await FolderFixture.OpenAsync();
        f.Named<Button>("LibraryMenuButton").Focus(NavigationMethod.Tab);
        string[] order = ["SearchText", "AddFilesButton", "AddMoreButton", "inbox", "all", "tags", "trash", "JobsButton",
            "ReviewButton", "CheckButton", "ThemeButton", "SettingsButton"];
        if (!App.Themes.Pack.HasLight) order = [.. order.Where(n => n != "ThemeButton")];
        var seen = new List<string>();
        for (var i = 0; i < order.Length; i++)
        {
            f.Window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
            Dispatcher.UIThread.RunJobs();
            var focused = Assert.IsAssignableFrom<Control>(f.Window.FocusManager!.GetFocusedElement());
            seen.Add(focused is { DataContext: PlaceViewModel place } ? place.Key : focused.Name!);
        }

        Assert.Equal(order, seen);
    }

    [AvaloniaTheory]
    [InlineData("dark")]
    [InlineData("light")]
    public async Task The_jobs_button_turns_a_ring_while_something_runs(string variant)
    {
        await using var f = await FolderFixture.OpenAsync(variant: variant);
        var button = f.Named<StateButton>("JobsButton");
        var ring = f.Named<ThemeIcon>("Ring");
        Assert.False(ring.IsVisible);
        Assert.Equal(Strings.RightPaneJobs, AutomationProperties.GetName(button));

        var gate = new TaskCompletionSource();
        var batch = await f.Host.Jobs.NextBatchIdAsync();
        f.Host.Scheduler.Register("header_test", async (_, _, _) =>
        {
            await gate.Task;
            return new ImportJobResult("Imported", null, 1, "None").ToJson();
        });
        await f.Host.Scheduler.EnqueueManyAsync("header_test", ["{}"], batchId: batch);
        await f.UntilAsync(() => f.Page.IsJobsRunning);
        Assert.True(ring.IsEffectivelyVisible);
        Assert.Contains("turning", ring.Classes);
        Assert.Equal(Strings.HeaderJobsRunning, AutomationProperties.GetName(button));
        Click(f, button);
        Snapshots.Capture(f.Window, $"mda-header-jobs-{variant}");

        gate.SetResult();
        await f.UntilAsync(() => !f.Page.IsJobsRunning);
        Assert.False(ring.IsVisible);
    }

    [AvaloniaFact]
    public async Task Closed_library_leaves_no_listener()
    {
        var before = App.Themes.Listeners;
        var f = await FolderFixture.OpenAsync();
        var counts = f.Page.Counts!;
        Assert.True(counts.Listeners > 0);
        Assert.True(App.Themes.Listeners > before);

        await f.DisposeAsync();

        Assert.Equal(0, counts.Listeners);
        Assert.Equal(before, App.Themes.Listeners);
    }

    public static TheoryData<string, int, string> Windows()
    {
        var data = new TheoryData<string, int, string>();
        foreach (var (key, dark) in ThemeList.All.SelectMany(e => e.HasLight ? [(e.Key, true), (e.Key, false)] : new[] { (e.Key, true) }))
        {
            foreach (var width in new[] { 900, 1040, 1200, 1440 }) data.Add(key, width, dark ? "dark" : "light");
        }

        return data;
    }

    [AvaloniaTheory, MemberData(nameof(Windows))]
    public async Task Header_snapshots(string key, int width, string variant)
    {
        using var theme = new Theme(key);
        // Endfield's pictures of its header by size are EndfieldHeaderTests'; these, with folders and long numbers, have
        // names of their own.
        var prefix = key == "curio" ? "mda-header" : key == "endfield" ? $"ef-{variant}-header-full" : "sp-header";
        var app = Application.Current!;
        var previous = app.RequestedThemeVariant;
        app.RequestedThemeVariant = variant == "dark" ? ThemeVariant.Dark : ThemeVariant.Light;
        try
        {
            await using var f = await FolderFixture.OpenAsync(8, variant, width: width, height: width == 900 ? 560 : 900);
            var art = await f.FolderAsync("Japanese prints");
            await f.PutAsync(art, f.Files[0], f.Files[1]);
            await f.UntilAsync(() => Vm(f, "inbox").Count == 8 && f.Page.Grid!.Items.Count == 8);
            f.Page.ActivityText = width == 900 ? "Importing 120 of 3,000…" : "";
            var idle = f.Page.Counts!.WhenIdle;
            await f.UntilAsync(() => idle.IsCompleted);
            // The longest numbers a header has to hold.
            if (width == 900) foreach (var place in f.Page.Places) place.Count = 12480;
            Dispatcher.UIThread.RunJobs();

            var narrow = width < 1200;
            Snapshots.Capture(f.Window, key == "curio" ? $"{prefix}-{width}-{variant}" : key == "endfield" ? $"{prefix}-{width}"
                : width == 900 ? "sp-header-low" : $"{prefix}-{width}");
            // At 900 the long numbers leave no room for the names; everywhere else they show.
            if (key == "curio") Assert.Equal(width > 900, f.Window.GetVisualDescendants().OfType<TextBlock>()
                .Single(t => t.Classes.Contains("placename") && t.Text == Strings.NavAllFiles).IsEffectivelyVisible);
            Assert.Equal(!narrow, f.Page.Layout.PanelLabels);
            Assert.Equal(width < 1040, f.Page.Layout.RightOverlay);
            Assert.True(f.Page.Layout.PlaceLabels);
            Assert.InRange(f.Named<TextBox>("SearchText").Bounds.Width, 240, 420);

            // Nothing is pushed out or on top of its neighbour.
            var last = Box(f, Place(f, "trash"));
            var jobs = Box(f, f.Named<StateButton>("JobsButton"));
            var settings = Box(f, f.Named<Button>("SettingsButton"));
            Assert.True(last.Right <= jobs.Left, $"places end at {last.Right}, panels start at {jobs.Left}");
            Assert.True(settings.Right <= width - 9, $"settings ends at {settings.Right}");
            // Beside the window's buttons, or in a header that stacks them, under them.
            var more = Box(f, f.Named<Button>("AddMoreButton"));
            var minimize = Box(f, f.Named<Button>("MinimizeButton"));
            if (key == "curio") Assert.True(more.Right < minimize.Left);
            else Assert.False(more.Intersects(minimize), $"{more} on {minimize}");
            Assert.True(Box(f, f.Named<TextBox>("SearchText")).Left > Box(f, f.Named<Button>("LibraryMenuButton")).Right);
            // Curio's tabs join the page.
            if (key != "curio") return;
            Assert.Equal(Box(f, f.Named<DockPanel>("ContentPane")).Top, last.Bottom, 0.5);
            Assert.Equal(Box(f, f.Named<DockPanel>("ContentPane")).Left, Box(f, Place(f, "inbox")).Left, 0.5);
        }
        finally
        {
            app.RequestedThemeVariant = previous;
        }
    }

    /// <summary>The theme for a test; Curio again after it.</summary>
    private sealed class Theme : IDisposable
    {
        public Theme(string key) => Use(key);

        public void Dispose() => Restore();
    }

    private static Rect Box(FolderFixture f, Control control) =>
        new(control.TranslatePoint(default, f.Window)!.Value, control.Bounds.Size);
}
