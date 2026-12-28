using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Curio.App.Resources;
using Curio.App.Services;
using Curio.App.ViewModels;
using Curio.App.Views;
using Curio.Core.Search;
using Curio.Data.Tags;
using Xunit;
using SortKey = Curio.Core.Search.SortKey;

namespace Curio.App.Tests;

/// <summary>The row above the grid: what is shown, its number, the folder's controls, the sort and what the search says.</summary>
public class TitleRowTests
{
    private static string Text(FolderFixture f, string name) => f.Named<TextBlock>(name).Text ?? "";

    private static void Settle(FolderFixture f)
    {
        Dispatcher.UIThread.RunJobs();
        f.Window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
    }

    private static bool Shows(FolderFixture f, string name)
    {
        Settle(f);
        return f.Window.GetVisualDescendants().OfType<Control>().Any(c => c.Name == name && c.IsEffectivelyVisible);
    }

    private static void Click(FolderFixture f, Button button)
    {
        var at = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), f.Window)!.Value;
        Avalonia.Headless.HeadlessWindowExtensions.MouseDown(f.Window, at, Avalonia.Input.MouseButton.Left);
        Avalonia.Headless.HeadlessWindowExtensions.MouseUp(f.Window, at, Avalonia.Input.MouseButton.Left);
        Settle(f);
    }

    private static string SortText(FolderFixture f) =>
        f.Named<Button>("SortButton").GetVisualDescendants().OfType<TextBlock>().Single().Text!;

    // The sort button's menu, opened; each entry by its text.
    private static List<MenuItem> SortMenu(FolderFixture f)
    {
        Settle(f);
        var button = f.Named<Button>("SortButton");
        button.Flyout!.ShowAt(button);
        Settle(f);
        var items = Assert.IsType<MenuFlyout>(button.Flyout).ItemsSource!.OfType<MenuItem>().ToList();
        button.Flyout.Hide();
        Settle(f);
        return items;
    }

    private static void Choose(FolderFixture f, string text)
    {
        var item = SortMenu(f).Single(i => (string)i.Header! == text);
        item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Settle(f);
    }

    [AvaloniaFact]
    public async Task The_title_names_the_place_folder_or_smart_folder()
    {
        await using var f = await FolderFixture.OpenAsync();
        await f.ShowsAsync(6);
        Settle(f);
        Assert.Equal(Strings.NavInbox, Text(f, "TitleText"));
        Assert.Equal("6 files", Text(f, "StatusText"));
        foreach (var (key, title) in new[] { ("all", Strings.NavAllFiles), ("trash", Strings.NavTrash), ("tags", Strings.NavTags) })
        {
            f.Page.SelectedView = f.Page.NavItems.Single(n => n.Key == key);
            Settle(f);
            Assert.Equal(title, Text(f, "TitleText"));
        }

        await f.FolderAsync("Fate");
        await f.OpenFolderAsync("Fate", 0);
        Settle(f);
        Assert.Equal("Fate", Text(f, "TitleText"));
        await f.UntilAsync(() => Text(f, "StatusText") == "0 files", "the folder's number");
        Assert.False(Shows(f, "ParentsText"));
        Assert.False(Shows(f, "ScopeIncludeSubfolders"));
        Assert.True(Shows(f, "ScopeClose"));

        f.Search.Folder!.CloseCommand.Execute(null);
        f.Search.Text = "width:>1";
        await f.Host.Folders.SaveSmartAsync("Wide", new Curio.Data.Folders.SmartSearch("width:>1", LibraryView.All, SortOrder.Default),
            TestContext.Current.CancellationToken);
        await f.UntilAsync(() => f.Page.SmartFolders!.Rows.Count == 1, "the saved search");
        f.Page.SmartFolders!.Open(f.Page.SmartFolders.Rows[0]);
        Settle(f);
        Assert.Equal("Wide", Text(f, "TitleText"));
        Assert.False(Shows(f, "ScopeClose"));
        f.Search.Text = "width:>2";
        Settle(f);
        Assert.Equal("Wide", Text(f, "TitleText"));   // changed, still that one: "Update" is offered
    }

    [AvaloniaFact]
    public async Task Parents_stand_before_a_subfolder()
    {
        await using var f = await FolderFixture.OpenAsync();
        var art = await f.FolderAsync("Art");
        var series = await f.FolderAsync("Series", art);
        await f.FolderAsync("Fate", series);
        f.Tree.Reveal(f.Host.Folders.Tree.Children(series)[0].Id);
        await f.OpenFolderAsync("Fate", 0);
        Settle(f);
        Assert.Equal("Fate", Text(f, "TitleText"));
        Assert.Equal("Art / Series /", Text(f, "ParentsText"));
        var parents = f.Named<TextBlock>("ParentsText");
        var title = f.Named<TextBlock>("TitleText");
        Assert.True(parents.FontSize < title.FontSize);
        Assert.True(parents.TranslatePoint(new Point(parents.Bounds.Width, 0), f.Window)!.Value.X
            <= title.TranslatePoint(default, f.Window)!.Value.X);
        Assert.Equal(Baseline(f, parents), Baseline(f, title), 0.6);
        Assert.Equal(Baseline(f, f.Named<TextBlock>("StatusText")), Baseline(f, title), 0.6);

        // A rename of a parent shows.
        await f.Host.Folders.RenameAsync(art, "Pictures", TestContext.Current.CancellationToken);
        await f.UntilAsync(() => Text(f, "ParentsText") == "Pictures / Series /", "the new name");

        await f.OpenFolderAsync("Series", 0);
        Settle(f);
        Assert.True(Shows(f, "ScopeIncludeSubfolders"));
        var toggle = f.Named<ToggleButton>("ScopeIncludeSubfolders");
        Assert.Equal(Strings.TitleWithSubfolders, toggle.Content);
        Assert.True(toggle.IsChecked);
        Click(f, toggle);
        Assert.False(f.Search.Folder!.IncludeSubfolders);
    }

    private static double Baseline(FolderFixture f, TextBlock text) =>
        text.TranslatePoint(default, f.Window)!.Value.Y + text.Padding.Top + text.TextLayout.TextLines[0].Baseline;

    [AvaloniaFact]
    public async Task Leaving_the_folder_keeps_the_search_text()
    {
        await using var f = await FolderFixture.OpenAsync();
        await f.FolderAsync("Fate");
        f.Search.Text = "width:>1";
        await f.OpenFolderAsync("Fate", 0);
        // The number may still be on its way, and it moves the close button along when it arrives.
        await f.UntilAsync(() => f.Page.Title.CountText == "0 files", "the folder's number");
        Settle(f);
        var close = f.Named<Button>("ScopeClose");
        Assert.Equal("Close the folder Fate", AutomationProperties.GetName(close));
        Assert.Equal("Close the folder Fate", ToolTip.GetTip(close));
        Click(f, close);
        await f.ShowsAsync(6);
        Settle(f);
        Assert.Null(f.Search.Folder);
        Assert.Equal("width:>1", f.Search.Text);
        Assert.Equal(Strings.NavAllFiles, Text(f, "TitleText"));
        Assert.False(Shows(f, "ScopeClose"));
    }

    [AvaloniaFact]
    public async Task The_number_stays_until_the_new_one_is_there()
    {
        await using var f = await FolderFixture.OpenAsync();
        await f.ShowsAsync(6);
        await f.UntilAsync(() => f.Page.Title.CountText == "6 files", "the inbox");
        var seen = new List<string>();
        f.Page.Title.PropertyChanged += (_, _) =>
        {
            if (seen.LastOrDefault() != f.Page.Title.CountText) seen.Add(f.Page.Title.CountText);
        };
        f.Search.Text = "width:>1000000";   // the same title: another place shows its own number at once
        f.Search.SubmitNow();
        await f.UntilAsync(() => f.Page.Title.CountText == "0 files", "the search");
        Assert.Equal(["6 files", "0 files"], seen);
        Assert.NotNull(f.Named<TextBlock>("StatusText").FontFeatures);
    }

    [AvaloniaTheory]
    [InlineData(SortKey.Imported, "Newest first", "Oldest first")]
    [InlineData(SortKey.Size, "Largest first", "Smallest first")]
    [InlineData(SortKey.Resolution, "Most pixels first", "Fewest pixels first")]
    [InlineData(SortKey.Duration, "Longest first", "Shortest first")]
    [InlineData(SortKey.FolderOrder, "My order", "My order")]
    public async Task The_sort_button_names_the_order(SortKey key, string descending, string ascending)
    {
        await using var f = await FolderFixture.OpenAsync();
        if (key == SortKey.FolderOrder)
        {
            await f.FolderAsync("Fate");
            await f.OpenFolderAsync("Fate", 0);
        }

        foreach (var (direction, expected) in new[] { (0, descending), (1, ascending) })
        {
            f.Search.DirectionIndex = direction;
            f.Search.SortIndex = (int)key;
            Settle(f);
            Assert.Equal(expected, SortText(f));
            Assert.Equal($"Sort: {expected}", AutomationProperties.GetName(f.Named<Button>("SortButton")));
            var menu = SortMenu(f);
            var name = key switch
            {
                SortKey.Imported => Strings.SearchSortImported,
                SortKey.Size => Strings.SearchSortSize,
                SortKey.Resolution => Strings.SearchSortResolution,
                SortKey.Duration => Strings.SearchSortDuration,
                _ => Strings.SearchSortMyOrder,
            };
            var way = direction == 0 ? Strings.SearchDescending : Strings.SearchAscending;
            Assert.Equal([name, way], menu.Where(i => i.IsChecked).Select(i => (string)i.Header!));
            Assert.All(menu, i => Assert.Equal(MenuItemToggleType.Radio, i.ToggleType));
            var directions = menu.Where(i => (string)i.Header! == Strings.SearchDescending || (string)i.Header! == Strings.SearchAscending);
            Assert.All(directions, i => Assert.Equal(key != SortKey.FolderOrder, i.IsEnabled));
        }
    }

    [AvaloniaFact]
    public async Task The_sort_menu_sorts()
    {
        await using var f = await FolderFixture.OpenAsync();
        var requests = new List<SearchRequest>();
        f.Search.SearchRequested += requests.Add;
        Choose(f, Strings.SearchSortSize);
        Choose(f, Strings.SearchAscending);
        Assert.Equal(new SortOrder(SortKey.Size, false), requests[^1].Sort);
        Assert.Equal(2, requests.Count);
        Assert.Equal("Smallest first", SortText(f));
    }

    [AvaloniaTheory]
    [InlineData(TagSort.Name, "By name, Z to A", "By name")]
    [InlineData(TagSort.Files, "Most files first", "Fewest files first")]
    [InlineData(TagSort.Created, "Newest tags first", "Oldest tags first")]
    [InlineData(TagSort.LastUsed, "Last used first", "Longest unused first")]
    public async Task On_the_Tags_page_the_sort_button_sorts_tags(TagSort sort, string descending, string ascending)
    {
        await using var f = await FolderFixture.OpenAsync();
        f.Page.SelectedView = f.Page.NavItems.Single(n => n.Key == "tags");
        Settle(f);
        var tags = f.Page.TagsPage!;
        Assert.Equal("By name", SortText(f));
        foreach (var (direction, expected) in new[] { (0, descending), (1, ascending) })
        {
            tags.SortIndex = (int)sort;
            tags.DirectionIndex = direction;
            Settle(f);
            Assert.Equal(expected, SortText(f));
            var menu = SortMenu(f);
            Assert.Equal(
                [Strings.TagsPageSortName, Strings.TagsPageSortFiles, Strings.TagsPageSortCreated, Strings.TagsPageSortUsed,
                    Strings.SearchDescending, Strings.SearchAscending],
                menu.Select(i => (string)i.Header!));
            Assert.Equal(2, menu.Count(i => i.IsChecked));
        }

        Choose(f, Strings.TagsPageSortFiles);
        Assert.Equal(TagSort.Files, tags.Sort);
        await f.UntilAsync(() => Text(f, "StatusText") == tags.CountText && tags.CountText.Length > 0, "the number of tags");
        Assert.True(Shows(f, "ClearUnused"));
        Assert.False(Shows(f, "SaveSearchButton"));
    }

    [AvaloniaFact]
    public async Task My_order_is_offered_only_in_one_folder()
    {
        await using var f = await FolderFixture.OpenAsync();
        Assert.DoesNotContain(SortMenu(f), i => (string)i.Header! == Strings.SearchSortMyOrder);
        var fate = await f.FolderAsync("Fate");
        await f.FolderAsync("Saber", fate);
        await f.OpenFolderAsync("Fate", 0);
        Assert.DoesNotContain(SortMenu(f), i => (string)i.Header! == Strings.SearchSortMyOrder);
        f.Search.Folder!.IncludeSubfolders = false;
        var item = SortMenu(f).Single(i => (string)i.Header! == Strings.SearchSortMyOrder);
        Assert.True(item.IsEnabled);
    }

    [AvaloniaFact]
    public async Task The_feedback_row_is_gone_when_there_is_nothing_to_say()
    {
        await using var f = await FolderFixture.OpenAsync();
        var slot = f.Named<ContentControl>("SearchSlot");
        Settle(f);
        Assert.False(slot.IsVisible);
        var grid = f.Named<ContentControl>("GridSlot");
        var top = grid.TranslatePoint(default, f.Window)!.Value.Y;
        Assert.Equal(f.Named<TitleRow>("TitleRow").Bounds.Height, grid.TranslatePoint(default, f.Named<DockPanel>("ContentPane"))!.Value.Y);

        f.Search.Text = "width:>1";
        Settle(f);
        Assert.True(slot.IsEffectivelyVisible);
        Assert.True(grid.TranslatePoint(default, f.Window)!.Value.Y > top);
        f.Search.Text = "";
        Settle(f);
        Assert.False(slot.IsVisible);

        f.Search.ShowFailure("boom");
        Settle(f);
        Assert.True(slot.IsEffectivelyVisible);
    }

    [AvaloniaFact]
    public async Task Restore_in_the_title_row_restores_the_selection()
    {
        await using var f = await FolderFixture.OpenAsync();
        await f.ShowsAsync(6);
        Assert.False(Shows(f, "RestoreButton"));
        await f.Host.Trash.TrashAsync(f.Files[0]);
        await f.Host.Trash.TrashAsync(f.Files[1]);
        f.Page.SelectedView = f.Page.NavItems.Single(n => n.Key == "trash");
        await f.ShowsAsync(2);
        Assert.True(Shows(f, "RestoreButton"));
        var restore = f.Named<Button>("RestoreButton");
        Assert.True(f.Named<TitleRow>("TitleRow").IsVisualAncestorOf(restore));
        Assert.False(restore.IsEffectivelyEnabled);
        f.Page.Grid!.Selection.Select(0);
        Settle(f);
        Assert.True(restore.IsEffectivelyEnabled);
        Click(f, restore);
        await f.ShowsAsync(1);
        f.Page.SelectedView = f.Page.NavItems.Single(n => n.Key == "all");
        await f.ShowsAsync(5);
    }

    [AvaloniaFact]
    public async Task The_title_row_offers_three_buttons_in_the_Trash()
    {
        await using var f = await FolderFixture.OpenAsync();
        await f.ShowsAsync(6);
        string[] names = ["RestoreButton", "DeleteForeverButton", "EmptyTrashButton"];
        foreach (var place in new[] { "inbox", "all", "tags" })
        {
            f.Page.SelectedView = f.Page.NavItems.Single(n => n.Key == place);
            Assert.All(names, name => Assert.False(Shows(f, name), $"{name} in {place}"));
        }

        // An empty Trash: all three show, none can be pressed.
        f.Page.SelectedView = f.Page.NavItems.Single(n => n.Key == "trash");
        await f.UntilAsync(() => f.Page.Grid!.FoundNothing, "the empty Trash");
        Settle(f);
        var buttons = names.Select(f.Named<Button>).ToArray();
        Assert.All(buttons, b => Assert.False(b.IsEffectivelyEnabled, b.Name));

        await f.Host.Trash.TrashAsync(f.Files[0]);
        f.Page.SelectedView = f.Page.NavItems.Single(n => n.Key == "all");
        await f.ShowsAsync(5);
        f.Page.SelectedView = f.Page.NavItems.Single(n => n.Key == "trash");
        await f.ShowsAsync(1);
        Assert.All(names, name => Assert.True(Shows(f, name), name));
        Assert.Equal([Strings.GridRestore, Strings.GridDeleteForever, Strings.GridEmptyTrash], buttons.Select(b => b.Content));
        Assert.All(buttons, b => Assert.Contains("quiet", b.Classes));
        var row = f.Named<TitleRow>("TitleRow");
        Assert.All(buttons, b => Assert.True(row.IsVisualAncestorOf(b)));
        var lefts = buttons.Select(b => In(b, f.Window).Left).ToList();
        Assert.Equal(lefts.Order(), lefts);
        Assert.Equal([false, false, true], buttons.Select(b => b.IsEffectivelyEnabled));   // nothing selected

        f.Page.Grid!.Selection.Select(0);
        Settle(f);
        Assert.All(buttons, b => Assert.True(b.IsEffectivelyEnabled, b.Name));

        f.Dialogs.ConfirmAnswer = false;
        Click(f, buttons[1]);
        await f.UntilAsync(() => f.Dialogs.Confirms.Count == 1, "the question");
        Assert.Equal(Strings.DeleteForeverTitle, f.Dialogs.Confirms[0].Title);
        Click(f, buttons[2]);
        await f.UntilAsync(() => f.Dialogs.Confirms.Count == 2, "the second question");
        Assert.Equal(Strings.EmptyTrashTitle, f.Dialogs.Confirms[1].Title);
    }

    // Everything the row offers at once: a long folder five deep, its search saved and changed, a message and work.
    private static async Task<FolderFixture> LongNamesAsync(string variant, int width, int height)
    {
        var f = await FolderFixture.OpenAsync(6, variant, width: width, height: height);
        long? parent = null;
        foreach (var i in Enumerable.Range(1, 5))
            parent = await f.FolderAsync($"{i} " + new string('П', 196) + " a", parent);
        await f.FolderAsync("Sub", parent);
        var last = parent!.Value;
        f.Tree.Reveal(last);
        f.Tree.Open(f.Tree.Rows.Single(r => r.Id == last));
        await f.UntilAsync(() => f.Search.Folder?.Folder == last, "the folder");
        f.Search.Text = "width:>1";
        return f;
    }

    private static ToastHostViewModel Message(FolderFixture f)
    {
        var messages = new ToastHostViewModel(AvaloniaUiDispatcher.Instance);
        f.Page.Messages = messages;
        f.Page.ActivityText = "Importing 120 of 3,000…";
        messages.Show(new ToastMessage("Moved 3 files to Trash.", [new ToastAction(Strings.ToastUndo, () => Task.CompletedTask)]));
        return messages;
    }

    private static Rect In(Visual visual, Visual root) => new(visual.TranslatePoint(default, root)!.Value, visual.Bounds.Size);

    private static void AssertInside(FolderFixture f)
    {
        Settle(f);
        var row = f.Named<TitleRow>("TitleRow");
        var pane = In(f.Named<DockPanel>("ContentPane"), f.Window);
        var buttons = row.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible && b.Name is not (null or "CloseMessage")).ToList();
        Assert.Contains(buttons, b => b.Name == "SortButton");
        Assert.Contains(buttons, b => b.Name == "ScopeClose");
        var all = In(row, f.Window);
        Assert.All(buttons, b =>
        {
            var at = In(b, f.Window);
            Assert.True(at.Left >= pane.Left && at.Right <= pane.Right && at.Top >= all.Top && at.Bottom <= all.Bottom,
                $"{b.Name} at {at} leaves the row {all} in {pane}");
            Assert.True(at.Width >= b.DesiredSize.Width - 0.5, $"{b.Name} is cut");
        });
        for (var i = 0; i < buttons.Count; i++)
        {
            foreach (var other in buttons.Skip(i + 1))
                Assert.False(In(buttons[i], f.Window).Deflate(0.5).Intersects(In(other, f.Window).Deflate(0.5)), $"{buttons[i].Name} lies on {other.Name}");
        }

        var count = f.Named<TextBlock>("StatusText");
        Assert.True(count.Bounds.Width >= count.DesiredSize.Width - 0.5, "the number is cut");
        Assert.True(In(count, f.Window).Right <= pane.Right);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Long_names_push_nothing_out(bool rightSideClosed)
    {
        await using var f = await LongNamesAsync("dark", 900, 560);
        using var messages = Message(f);
        if (rightSideClosed) CloseRightSide(f);
        AssertInside(f);
        var title = f.Named<TextBlock>("TitleText");
        Assert.Equal(Avalonia.Media.TextTrimming.CharacterEllipsis, title.TextTrimming);
        // Beside a right side that stays open there is hardly room for anything.
        Assert.True(title.Bounds.Width >= (rightSideClosed ? 96 : 64), $"the name got {title.Bounds.Width}");
        Assert.StartsWith("5 ", (string)ToolTip.GetTip(title)!);

        // Update and Save as new too.
        f.Search.Text = "";
        f.Search.Folder!.CloseCommand.Execute(null);
        var name = new string('n', 200);
        await f.Host.Folders.SaveSmartAsync(name, new Curio.Data.Folders.SmartSearch("width:>1", LibraryView.All, SortOrder.Default),
            TestContext.Current.CancellationToken);
        await f.UntilAsync(() => f.Page.SmartFolders!.Rows.Count == 1, "the saved search");
        f.Page.SmartFolders!.Open(f.Page.SmartFolders.Rows[0]);
        f.Search.Text = "width:>2";
        Settle(f);
        var row = f.Named<TitleRow>("TitleRow");
        var pane = In(f.Named<DockPanel>("ContentPane"), f.Window);
        foreach (var button in new[] { "UpdateSearchButton", "SaveAsNewButton", "SortButton" })
        {
            Assert.True(Shows(f, button), button);
            var at = In(f.Named<Button>(button), f.Window);
            Assert.True(at.Left >= pane.Left && at.Right <= pane.Right && In(row, f.Window).Contains(at), $"{button} at {at} in {pane}");
        }
    }

    // As the right side of a window this narrow will be once it opens over the grid.
    private static void CloseRightSide(FolderFixture f) =>
        f.Named<Grid>("LayoutGrid").ColumnDefinitions[4].Width = new GridLength(0);

    [AvaloniaTheory]
    [InlineData("dark")]
    [InlineData("light")]
    public async Task Title_snapshots(string variant)
    {
        var app = Application.Current!;
        var previous = app.RequestedThemeVariant;
        app.RequestedThemeVariant = variant == "dark" ? Avalonia.Styling.ThemeVariant.Dark : Avalonia.Styling.ThemeVariant.Light;
        try
        {
            await using var f = await FolderFixture.OpenAsync(12, variant, width: 1440, height: 900);
            await f.ShowsAsync(12);
            f.Page.Banners = [];
            Settle(f);
            Snapshots.Capture(f.Window, $"mda-title-inbox-{variant}");

            var art = await f.FolderAsync("Japanese prints");
            var edo = await f.FolderAsync("Edo views", art);
            await f.FolderAsync("Hiroshige", edo);
            await f.PutAsync(edo, f.Files[..5]);
            f.Tree.Reveal(edo);
            await f.OpenFolderAsync("Edo views", 5);
            Settle(f);
            Snapshots.Capture(f.Window, $"mda-title-folder-{variant}");
            var sort = f.Named<Button>("SortButton");
            sort.Flyout!.ShowAt(sort);
            Settle(f);
            var shown = f.Window.GetVisualDescendants().OfType<MenuItem>().Where(i => i.Bounds.Height > 0).ToList();
            Assert.Equal(6, shown.Count);
            Snapshots.Capture(f.Window, $"mda-title-sort-menu-{variant}");
            sort.Flyout!.Hide();

            f.Search.Folder!.CloseCommand.Execute(null);
            await f.Host.Folders.SaveSmartAsync("Night scenes",
                new Curio.Data.Folders.SmartSearch("width:>1", LibraryView.All, SortOrder.Default), TestContext.Current.CancellationToken);
            await f.UntilAsync(() => f.Page.SmartFolders!.Rows.Count == 1, "the saved search");
            f.Page.SmartFolders!.Open(f.Page.SmartFolders.Rows[0]);
            await f.ShowsAsync(12);
            f.Search.Text = "width:>1 height:>1";
            await f.ShowsAsync(12);
            using (Message(f))
            {
                Settle(f);
                Snapshots.Capture(f.Window, $"mda-title-smart-{variant}");
            }

            f.Page.Messages = null;
            f.Page.ActivityText = "";
            f.Search.Text = "type:image widht:>100 nosuchtag";
            await f.UntilAsync(() => f.Search.Chips.Count == 3, "the chips");
            f.Search.ShowDeleted([new DeletedHashNotice(HashAlgoFilter.Sha256, false, 0)]);
            Settle(f);
            Snapshots.Capture(f.Window, $"mda-title-search-warning-{variant}");
            f.Search.Text = "type:image nosuchtag";
            await f.UntilAsync(() => f.Search.Chips.Any(c => c.HasWarning), "the warning");
            f.Search.SubmitNow();
            f.Search.ShowDeleted([new DeletedHashNotice(HashAlgoFilter.Sha256, false, 0)]);
            Settle(f);
            Snapshots.Capture(f.Window, $"mda-title-search-deleted-{variant}");

            f.Search.Text = "";
            Task Done() => Task.CompletedTask;
            f.Page.Banners =
            [
                new BannerViewModel("The library folder is inside a folder that is synced to the cloud. Syncing can damage the library.",
                    [], true, BannerTone.Warning),
                new BannerViewModel("The disk is almost full. Free up space before you import more files.",
                    [new BannerAction(Strings.ReviewRestore, Done)], true, BannerTone.Error),
                new BannerViewModel("The backup from 21 December was restored.", [], true, BannerTone.Info),
            ];
            Settle(f);
            Snapshots.Capture(f.Window, $"mda-title-banners-{variant}");

            f.Page.Banners = [];
            f.Page.SelectedView = f.Page.NavItems.Single(n => n.Key == "tags");
            await f.UntilAsync(() => f.Page.Title.CountText.Contains("tag", StringComparison.Ordinal), "the tags");
            Settle(f);
            Snapshots.Capture(f.Window, $"mda-title-tags-{variant}");
            await f.Host.Trash.TrashAsync(f.Files[0]);
            f.Page.SelectedView = f.Page.NavItems.Single(n => n.Key == "trash");
            await f.ShowsAsync(1);
            Settle(f);
            Snapshots.Capture(f.Window, $"mda-title-trash-{variant}");

            f.Window.Close();
            await using var narrow = await LongNamesAsync(variant, 900, 560);
            using var message = Message(narrow);
            Settle(narrow);
            Snapshots.Capture(narrow.Window, $"mda-title-900-{variant}");
            CloseRightSide(narrow);
            Settle(narrow);
            Snapshots.Capture(narrow.Window, $"mda-title-900-wide-{variant}");
        }
        finally
        {
            app.RequestedThemeVariant = previous;
        }
    }
}
