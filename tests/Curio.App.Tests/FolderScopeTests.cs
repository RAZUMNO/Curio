using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Curio.App.Resources;
using Curio.App.Services;
using Curio.App.ViewModels;
using Curio.Core.Search;
using SortKey = Curio.Core.Search.SortKey;

namespace Curio.App.Tests;

/// <summary>An open folder as a scope of the search: what shows, the sort "My order", and the warnings of folder: terms.</summary>
public class FolderScopeTests
{
    // Fate holds file 0, Fate/Saber holds 1 and 2; 3 to 5 are in no folder.
    private static async Task<(FolderFixture F, long Fate, long Saber)> SeedAsync()
    {
        var f = await FolderFixture.OpenAsync();
        var fate = await f.FolderAsync("Fate");
        var saber = await f.FolderAsync("Saber", fate);
        await f.PutAsync(fate, f.Files[0]);
        await f.PutAsync(saber, f.Files[1], f.Files[2]);
        return (f, fate, saber);
    }

    private static string Title(FolderFixture f) => f.Named<TextBlock>("TitleText").Text ?? "";

    [AvaloniaFact]
    public async Task Opening_a_folder_shows_its_files_and_names_it_in_the_title()
    {
        var (f, _, _) = await SeedAsync();
        await using var _f = f;
        await f.ShowsAsync(6);   // the Inbox
        f.Search.Text = "width:>1";
        await f.OpenFolderAsync("Fate", 3);
        Assert.Equal("width:>1", f.Search.Text);
        Assert.Null(f.Page.SelectedView);
        Assert.DoesNotContain(f.Page.Places, place => place.IsCurrent);
        Assert.Equal(LibraryView.All, f.Search.View);
        Assert.True(f.Row("Fate").IsCurrent);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("Fate", Title(f));
        Assert.True(f.Named<Button>("ScopeClose").IsEffectivelyVisible);

        f.Search.Folder!.CloseCommand.Execute(null);
        await f.ShowsAsync(6);
        Assert.Null(f.Search.Folder);
        Dispatcher.UIThread.RunJobs();
        Assert.False(f.Named<Button>("ScopeClose").IsEffectivelyVisible);
        Assert.False(f.Row("Fate").IsCurrent);
        Assert.Equal("all", f.Page.SelectedView!.Key);
        Assert.Equal("width:>1", f.Search.Text);
    }

    [AvaloniaFact]
    public async Task Choosing_a_view_closes_the_folder()
    {
        var (f, _, _) = await SeedAsync();
        await using var _f = f;
        var requests = new List<SearchRequest>();
        f.Search.SearchRequested += requests.Add;
        foreach (var (key, files) in new[] { ("inbox", 6), ("all", 6), ("trash", 0), ("tags", -1) })
        {
            await f.OpenFolderAsync("Fate", 3);
            requests.Clear();
            f.Page.SelectedView = f.Page.NavItems.Single(n => n.Key == key);
            Dispatcher.UIThread.RunJobs();
            Assert.Null(f.Search.Folder);
            Assert.Null(Assert.Single(requests).Folder);
            Assert.False(f.Row("Fate").IsCurrent);
            if (files >= 0) await f.ShowsAsync(files);
        }

        Assert.True(f.Page.IsTagsView);
        await f.OpenFolderAsync("Fate", 3);   // from the Tags page
        Assert.False(f.Page.IsTagsView);
    }

    [AvaloniaFact]
    public async Task A_later_view_is_not_offered_and_the_folder_stays_open()
    {
        var (f, _, _) = await SeedAsync();
        await using var _f = f;
        await f.OpenFolderAsync("Fate", 3);
        Assert.DoesNotContain(f.Page.NavItems, i => i.Key == "downloads");
        Assert.DoesNotContain(f.Page.Places, p => p.Key == "downloads");
        Assert.Null(f.Page.SelectedView);
        Assert.NotNull(f.Search.Folder);
    }

    [AvaloniaFact]
    public async Task Include_subfolders_is_on_at_first_can_be_switched_off_and_is_remembered()
    {
        var (f, _, _) = await SeedAsync();
        await using var _f = f;
        Assert.True(f.Tree.IncludeSubfolders);
        await f.OpenFolderAsync("Fate", 3);
        f.Search.Folder!.IncludeSubfolders = false;
        await f.ShowsAsync(1);
        Assert.False(f.Tree.IncludeSubfolders);
        Assert.False(new AppSettingsStore(f.SettingsPath).Load().IncludeSubfolders);

        var toggle = f.Named<ToggleButton>("ScopeIncludeSubfolders");
        Assert.Equal(Strings.TitleWithSubfolders, toggle.Content);
        Assert.False(toggle.IsChecked);
        toggle.IsChecked = true;
        await f.ShowsAsync(3);
        Assert.True(f.Search.Folder.IncludeSubfolders);
    }

    [AvaloniaFact]
    public void Settings_without_the_entry_include_subfolders()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".json");
        File.WriteAllText(path, "{}");
        try
        {
            Assert.True(new AppSettingsStore(path).Load().IncludeSubfolders);
        }
        finally
        {
            File.Delete(path);
        }
    }

    // The entries of the sort button's menu.
    private static List<MenuItem> SortMenu(FolderFixture f)
    {
        Dispatcher.UIThread.RunJobs();
        var button = f.Named<Button>("SortButton");
        button.Flyout!.ShowAt(button);
        Dispatcher.UIThread.RunJobs();
        var items = ((MenuFlyout)button.Flyout).ItemsSource!.OfType<MenuItem>().ToList();
        button.Flyout.Hide();
        Dispatcher.UIThread.RunJobs();
        return items;
    }

    private static int SortItems(FolderFixture f)
    {
        return SortMenu(f).Count - 2;   // the two directions
    }

    private static void Sort(FolderFixture f, string text)
    {
        SortMenu(f).Single(i => (string)i.Header! == text).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Dispatcher.UIThread.RunJobs();
    }

    private static bool CanPickDirection(FolderFixture f)
    {
        return SortMenu(f).Single(i => (string)i.Header! == Strings.SearchDescending).IsEnabled;
    }

    [AvaloniaFact]
    public async Task My_order_is_offered_for_one_folder_alone_and_left_for_the_sort_before()
    {
        var (f, _, _) = await SeedAsync();
        await using var _f = f;
        var requests = new List<SearchRequest>();
        f.Search.SearchRequested += requests.Add;
        Assert.Equal(4, SortItems(f));
        f.Search.SortIndex = (int)SortKey.Size;

        await f.OpenFolderAsync("Fate", 3);   // has a subfolder and includes it
        Assert.False(f.Search.OffersMyOrder);
        Assert.Equal(4, SortItems(f));
        Assert.Equal(SortKey.Size, f.Search.Sort);

        f.Search.Folder!.IncludeSubfolders = false;
        await f.ShowsAsync(1);
        Assert.Equal(5, SortItems(f));
        Assert.Equal(SortKey.Size, f.Search.Sort);   // offered, not chosen
        Sort(f, Strings.SearchSortMyOrder);
        Assert.Equal(SortKey.FolderOrder, f.Search.Sort);
        Assert.False(CanPickDirection(f));

        requests.Clear();
        f.Search.Folder.IncludeSubfolders = true;   // no longer offered
        await f.ShowsAsync(3);
        Assert.Equal(SortKey.Size, f.Search.Sort);
        Assert.Equal(SortKey.Size, Assert.Single(requests).Sort.Key);
        Assert.Equal(4, SortItems(f));
        Assert.True(CanPickDirection(f));
    }

    [AvaloniaFact]
    public async Task My_order_is_left_when_the_folder_is_closed_or_gets_a_subfolder()
    {
        var (f, _, saber) = await SeedAsync();
        await using var _f = f;
        f.Tree.Right();
        f.Tree.Reveal(saber);
        await f.OpenFolderAsync("Saber", 2);
        Assert.True(f.Search.OffersMyOrder);   // no subfolders
        f.Search.SortIndex = (int)SortKey.FolderOrder;
        await f.ShowsAsync(2);

        await f.OpenFolderAsync("Fate", 3);
        Assert.Equal(SortKey.Imported, f.Search.Sort);

        await f.OpenFolderAsync("Saber", 2);
        f.Search.SortIndex = (int)SortKey.FolderOrder;
        await f.FolderAsync("Alter", saber);
        await f.UntilAsync(() => !f.Search.OffersMyOrder);
        Assert.Equal(SortKey.Imported, f.Search.Sort);
        await f.ShowsAsync(2);

        f.Search.Folder!.IncludeSubfolders = false;
        f.Search.SortIndex = (int)SortKey.FolderOrder;
        f.Search.Folder.CloseCommand.Execute(null);
        Assert.Equal(SortKey.Imported, f.Search.Sort);
        await f.ShowsAsync(6);
    }

    [AvaloniaFact]
    public async Task An_empty_folder_says_how_to_add_files()
    {
        await using var f = await FolderFixture.OpenAsync();
        await f.FolderAsync("Empty");
        await f.OpenFolderAsync("Empty", 0);
        await f.UntilAsync(() => f.Page.IsEmpty);
        Assert.Equal(Strings.EmptyFolder, f.Page.EmptyText);
        Assert.Equal(Strings.EmptyFolder, f.Named<Curio.App.Controls.EmptyNote>("EmptyState").Title);
        f.Search.Text = "name:zzz";
        f.Search.SubmitNow();
        await f.UntilAsync(() => f.Page.EmptyText == Strings.EmptyNoMatch);
    }

    private static async Task<ChipViewModel> WarningAsync(FolderFixture f, string text)
    {
        f.Search.Text = text;
        await f.UntilAsync(() => f.Search.Chips.Any(c => c.HasWarning), "a warning on " + text);
        return f.Search.Chips.Single(c => c.HasWarning);
    }

    [AvaloniaFact]
    public async Task An_unknown_folder_is_warned_about_and_fixed_with_one_click()
    {
        var (f, _, _) = await SeedAsync();
        await using var _f = f;
        var chip = await WarningAsync(f, "folder:Fat");
        Assert.Equal("No folder Fat. Did you mean Fate?", chip.WarningText);
        Assert.True(chip.CanFix);
        chip.FixCommand!.Execute(null);
        Assert.Equal("folder:Fate", f.Search.Text);
        await f.ShowsAsync(3);
        await f.UntilAsync(() => f.Search.Chips.All(c => !c.HasWarning));

        // A folder of that name anywhere comes first, whatever its path.
        chip = await WarningAsync(f, "folder:saber");
        Assert.Equal("No folder saber. Did you mean Fate/Saber?", chip.WarningText);
        chip.FixCommand!.Execute(null);
        Assert.Equal("folder:Fate/Saber", f.Search.Text);

        chip = await WarningAsync(f, "folder:Nothing");
        Assert.Equal("No folder Nothing.", chip.WarningText);
        Assert.False(chip.CanFix);
    }

    [AvaloniaFact]
    public async Task The_warning_follows_the_folders()
    {
        var (f, _, _) = await SeedAsync();
        await using var _f = f;
        await WarningAsync(f, "folder:Rin");
        await f.FolderAsync("Rin");
        await f.UntilAsync(() => f.Search.Chips.All(c => !c.HasWarning), "the warning to go");
    }
}
