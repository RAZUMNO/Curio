using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Curio.App.Controls;
using Curio.App.Resources;
using Curio.App.ViewModels;
using Curio.App.Views;
using Curio.Core.Search;
using Curio.Core.Tags;
using Curio.Data.Folders;
using Curio.Data.Tags;

namespace Curio.App.Tests;

/// <summary>Which place, folder or saved search shows, what the title row says about it, and the keys that get back.</summary>
public class PlacesFixTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static void Settle(FolderFixture f)
    {
        Dispatcher.UIThread.RunJobs();
        f.Window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
    }

    private static void Go(FolderFixture f, string key)
    {
        f.Page.SelectedView = f.Page.NavItems.Single(n => n.Key == key);
        Settle(f);
    }

    private static string[] Marked(FolderFixture f) => [.. f.Page.Places.Where(p => p.IsCurrent).Select(p => p.Key)];

    private static bool Shows(FolderFixture f, string name)
    {
        Settle(f);
        return f.Window.GetVisualDescendants().OfType<Control>().Any(c => c.Name == name && c.IsEffectivelyVisible);
    }

    private static void PressEnter(FolderFixture f)
    {
        f.Named<TextBox>("SearchText").Focus(NavigationMethod.Tab);
        f.Press(Key.Enter, PhysicalKey.Enter);
        Settle(f);
    }

    private static async Task<SmartRowViewModel> SaveAsync(FolderFixture f, string name, string text, LibraryView view)
    {
        var change = await f.Host.Folders.SaveSmartAsync(name, new SmartSearch(text, view, SortOrder.Default), Ct);
        Assert.Null(change.Refusal);
        await f.UntilAsync(() => f.Page.SmartFolders!.Rows.Any(r => r.Name == name), "the saved search");
        return f.Page.SmartFolders!.Rows.Single(r => r.Name == name);
    }

    [AvaloniaTheory]
    [InlineData(LibraryView.Inbox)]
    [InlineData(LibraryView.All)]
    [InlineData(LibraryView.Trash)]
    public async Task A_smart_folder_opened_from_the_Tags_page_shows_its_own_view(LibraryView view)
    {
        await using var f = await FolderFixture.OpenAsync();
        var row = await SaveAsync(f, "Wide", "width:>1", view);
        f.Search.Text = "width:>2";
        Go(f, "tags");

        f.Page.SmartFolders!.Open(row);
        Settle(f);

        Assert.False(f.Page.IsTagsView);
        Assert.Equal(view, f.Search.View);
        Assert.Equal("width:>1", f.Search.Text);
        Assert.True(row.IsCurrent);
        Assert.Equal("Wide", f.Page.Title.Title);
        Assert.Empty(Marked(f));
        Assert.False(Shows(f, "UpdateSearchButton"));
        Assert.False(Shows(f, "SaveSearchButton"));
    }

    [AvaloniaFact]
    public async Task Enter_on_the_Tags_page_searches_the_text_that_is_already_there()
    {
        await using var f = await FolderFixture.OpenAsync();
        Go(f, "all");
        f.Search.Text = "width:>1";
        f.Search.SubmitNow();
        Go(f, "tags");
        Assert.True(f.Page.IsTagsView);

        PressEnter(f);

        Assert.False(f.Page.IsTagsView);
        Assert.Equal(["all"], Marked(f));
    }

    [AvaloniaFact]
    public async Task The_same_text_typed_again_on_the_Tags_page_opens_All_files()
    {
        await using var f = await FolderFixture.OpenAsync();
        f.Search.Text = "width:>1";
        f.Search.SubmitNow();
        Go(f, "tags");

        f.Search.Text = "";
        Settle(f);
        Assert.True(f.Page.IsTagsView);   // clearing alone asks for nothing
        f.Search.Text = "width:>1";

        await f.UntilAsync(() => !f.Page.IsTagsView, "All files");
        Assert.Equal(LibraryView.All, f.Search.View);
    }

    [AvaloniaFact]
    public async Task A_picked_suggestion_that_changes_nothing_opens_All_files()
    {
        await using var f = await FolderFixture.OpenAsync();
        await f.Page.Edits!.AddAsync(f.Files[..1], [new TagRequest(new TagRef("", "cat"), "cat")]);
        Go(f, "all");
        f.Search.Text = "cat ";
        f.Search.SubmitNow();
        Go(f, "tags");
        f.Named<TextBox>("SearchText").Focus(NavigationMethod.Tab);
        f.Search.CaretIndex = 3;
        f.Search.Next();
        await f.UntilAsync(() => f.Search.IsOpen && f.Search.Suggestions.Count > 0, $"the list: caret {f.Search.CaretIndex} text [{f.Search.Text}] focused {f.Named<TextBox>("SearchText").IsFocused} n {f.Search.Suggestions.Count}");

        f.Search.Pick(0);
        Settle(f);

        Assert.Equal("cat ", f.Search.Text);
        Assert.False(f.Page.IsTagsView);
    }

    [AvaloniaFact]
    public async Task A_search_with_an_error_typed_on_the_Tags_page_says_why()
    {
        await using var f = await FolderFixture.OpenAsync();
        Go(f, "tags");

        f.Search.Text = "widht:>100";
        Settle(f);

        Assert.True(f.Page.IsTagsView);
        Assert.True(f.Search.HasError);
        Assert.True(f.Named<ContentControl>("SearchSlot").IsEffectivelyVisible);
        f.Search.Text = "";
        Settle(f);
        Assert.False(f.Named<ContentControl>("SearchSlot").IsVisible);
    }

    [AvaloniaTheory]
    [InlineData("JobsButton")]
    [InlineData("ReviewButton")]
    [InlineData("CheckButton")]
    public async Task Esc_on_a_header_button_closes_its_panel(string name)
    {
        await using var f = await FolderFixture.OpenAsync();
        await f.ShowsAsync(6);
        Settle(f);
        var button = f.Named<StateButton>(name);
        var at = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), f.Window)!.Value;
        f.Window.MouseDown(at, MouseButton.Left);
        f.Window.MouseUp(at, MouseButton.Left);
        Settle(f);
        Assert.False(f.Page.RightPane.IsInfo);
        Assert.True(button.IsFocused);

        f.Press(Key.Escape, PhysicalKey.Escape);

        Assert.True(f.Page.RightPane.IsInfo);
        await f.UntilAsync(() => f.Window.FocusManager!.GetFocusedElement() is ListBoxItem { DataContext: FileTile }, "the grid");
    }

    [AvaloniaTheory]
    [InlineData(LibraryView.Inbox, "inbox")]
    [InlineData(LibraryView.Trash, "trash")]
    public async Task Deleting_the_open_smart_folder_marks_the_last_place_again(LibraryView view, string place)
    {
        await using var f = await FolderFixture.OpenAsync();
        await f.ShowsAsync(6);
        var row = await SaveAsync(f, "Wide", "width:>1", view);
        f.Page.SmartFolders!.Open(row);
        Settle(f);
        Assert.Empty(Marked(f));

        await f.Host.Folders.DeleteSmartAsync(row.Id, Ct);
        await f.UntilAsync(() => f.Page.SmartFolders.Rows.Count == 0, "gone");
        Settle(f);

        Assert.Equal([place], Marked(f));
        Assert.Equal(view, f.Search.View);
        Assert.Equal(f.Page.Places.Single(p => p.Key == place).Title, f.Page.Title.Title);
        await f.UntilAsync(() => !f.Page.Grid!.CountText.EndsWith('…') && f.Page.Title.CountText == f.Page.Grid.CountText, "its number");
    }

    // Every title and number the row showed, in order.
    private static List<(string Title, string Count)> Watch(FolderFixture f)
    {
        var seen = new List<(string, string)>();
        f.Page.Title.PropertyChanged += (_, _) =>
        {
            var now = (f.Page.Title.Title, f.Page.Title.CountText);
            if (seen.Count == 0 || seen[^1] != now) seen.Add(now);
        };
        return seen;
    }

    [AvaloniaFact]
    public async Task A_new_title_never_stands_over_the_old_number()
    {
        await using var f = await FolderFixture.OpenAsync();
        var fate = await f.FolderAsync("Fate");
        await f.PutAsync(fate, f.Files[0], f.Files[1]);
        var row = await SaveAsync(f, "Wide", "width:>1000000", LibraryView.All);
        await f.UntilAsync(() => f.Page.Title.CountText == "6 files" && row.Count == 0 && f.Tree.Rows.Single(r => r.Id == fate).Count == 2
            && f.Page.Places.Single(p => p.Key == "trash").Count == 0, "the numbers");
        var seen = Watch(f);

        Go(f, "trash");
        await f.UntilAsync(() => !f.Page.Grid!.IsStreaming && f.Page.StatusText == "0 files", "the folder");
        await f.OpenFolderAsync("Fate", 2);
        Settle(f);
        f.Page.SmartFolders!.Open(row);
        await f.UntilAsync(() => !f.Page.Grid!.CountText.EndsWith('…'));
        Settle(f);
        Go(f, "inbox");
        await f.UntilAsync(() => f.Page.Title.CountText == "0 files");   // the search is still on

        Assert.All(seen.Where(s => s.Title == Strings.NavTrash), s => Assert.Equal("0 files", s.Count));
        Assert.All(seen.Where(s => s.Title == "Fate"), s => Assert.Equal("2 files", s.Count));
        Assert.All(seen.Where(s => s.Title == "Wide"), s => Assert.Equal("0 files", s.Count));
        Assert.DoesNotContain(seen, s => s.Title == Strings.NavInbox && s.Count is not ("" or "0 files"));
    }

    [AvaloniaFact]
    public async Task With_a_search_on_another_place_shows_no_number_until_its_answer()
    {
        await using var f = await FolderFixture.OpenAsync();
        f.Search.Text = "width:>0";
        f.Search.SubmitNow();
        await f.UntilAsync(() => f.Page.Title.CountText == "6 files");
        var seen = Watch(f);

        Go(f, "all");
        await f.UntilAsync(() => f.Page.Title.CountText == "6 files" && f.Page.Title.Title == Strings.NavAllFiles);

        Assert.Equal((Strings.NavAllFiles, ""), seen.First(s => s.Title == Strings.NavAllFiles));
    }

    private static void Drag(GridSplitter splitter, double by)
    {
        splitter.RaiseEvent(new VectorEventArgs { RoutedEvent = Thumb.DragStartedEvent });
        splitter.RaiseEvent(new VectorEventArgs { RoutedEvent = Thumb.DragDeltaEvent, Vector = new(by, 0) });
        splitter.RaiseEvent(new VectorEventArgs { RoutedEvent = Thumb.DragCompletedEvent, Vector = new(by, 0) });
    }

    private static Rect In(FolderFixture f, Control c) => new(c.TranslatePoint(default, f.Window)!.Value, c.Bounds.Size);

    [AvaloniaTheory]
    [InlineData(1440, false)]
    [InlineData(1440, true)]
    [InlineData(900, false)]
    public async Task The_narrowest_pane_keeps_the_number_and_the_folder_controls(int width, bool thenRight)
    {
        await using var f = await FolderFixture.OpenAsync(width: width, height: 700);
        var fate = await f.FolderAsync("Fate grand order and everything around it");
        await f.FolderAsync("Saber", fate);
        await f.OpenFolderAsync("Fate grand order and everything around it", 0);
        await f.UntilAsync(() => !f.Page.Grid!.IsStreaming && f.Page.StatusText == "0 files", "the folder");
        var splitters = f.Named<Grid>("LayoutGrid").Children.OfType<GridSplitter>().ToList();
        if (thenRight)
        {
            Drag(splitters[1], -3000);
            Settle(f);
        }

        Drag(splitters[0], 3000);
        Settle(f);
        typeof(LibraryPageViewModel).GetProperty(nameof(LibraryPageViewModel.StatusText))!.SetValue(f.Page, "1,234,567 files");
        Settle(f);
        Assert.Equal("1,234,567 files", f.Named<TextBlock>("StatusText").Text);

        var pane = In(f, f.Named<DockPanel>("ContentPane"));
        Assert.True(pane.Right <= width, $"the pane {pane} leaves the window");
        if (width >= 1040) Assert.True(In(f, f.Named<Border>("Inspector")).Right <= width + 0.5, "the right side leaves the window: " + string.Join(" ", f.Named<Grid>("LayoutGrid").ColumnDefinitions.Select(c => $"{c.Width}={c.ActualWidth}")));
        string[] names = ["StatusText", "ScopeIncludeSubfolders", "ScopeClose", "SortButton"];
        var parts = names.Select(n => f.Window.GetVisualDescendants().OfType<Control>().Single(c => c.Name == n)).ToList();
        Assert.All(parts, c =>
        {
            var at = In(f, c);
            Assert.True(at.Left >= pane.Left && at.Right <= pane.Right + 0.5, $"{c.Name} at {at} leaves the pane {pane}");
            Assert.True(c.Bounds.Width + 0.5 >= c.DesiredSize.Width - c.Margin.Left - c.Margin.Right, $"{c.Name} is cut");
        });
        foreach (var (a, i) in parts.Select((c, i) => (c, i)))
        {
            foreach (var b in parts.Skip(i + 1))
                Assert.False(In(f, a).Deflate(0.5).Intersects(In(f, b).Deflate(0.5)), $"{a.Name} lies on {b.Name}");
        }

        var title = f.Named<TextBlock>("TitleText");
        Assert.True(title.Bounds.Width >= 96, $"the name got {title.Bounds.Width}");
        Snapshots.Capture(f.Window, $"mda-title-narrowest-{width}{(thenRight ? "-right" : "")}");
    }

    [AvaloniaFact]
    public async Task A_window_made_narrower_keeps_the_right_side_beside_a_wide_sidebar()
    {
        await using var f = await FolderFixture.OpenAsync(width: 1600, height: 700);
        Settle(f);
        var splitters = f.Named<Grid>("LayoutGrid").Children.OfType<GridSplitter>().ToList();
        Drag(splitters[0], 500);
        Settle(f);

        f.Window.Width = 1100;
        await f.UntilAsync(() => { f.Window.UpdateLayout(); return f.Window.GetVisualDescendants().OfType<LibraryPage>().Single().Bounds.Width == 1100; });
        Settle(f);

        Assert.True(In(f, f.Named<Border>("Inspector")).Right <= 1100.5, "the right side leaves the window");
    }
}
