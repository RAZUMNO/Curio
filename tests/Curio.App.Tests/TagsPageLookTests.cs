using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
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
using Curio.Core.Tags;
using Curio.Data.Tags;
using Xunit;

namespace Curio.App.Tests;

/// <summary>The Tags page's look: the row over the table, the table's columns and the strip of the chosen tag.</summary>
public class TagsPageLookTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static void Settle(FolderFixture f)
    {
        Dispatcher.UIThread.RunJobs();
        f.Window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
    }

    private static TagsPageViewModel Tags(FolderFixture f) => f.Page.TagsPage!;

    private static ListBox List(FolderFixture f) => f.Named<ListBox>("TagList");

    private static List<T> Under<T>(Visual root) where T : Control =>
        [.. root.GetVisualDescendants().OfType<T>().Where(c => c.IsEffectivelyVisible)];

    private static bool Shows(FolderFixture f, string name) =>
        f.Window.GetVisualDescendants().OfType<Control>().Any(c => c.Name == name && c.IsEffectivelyVisible);

    // Where a control stands in the window.
    private static Rect At(FolderFixture f, Control c) => new(c.TranslatePoint(default, f.Window)!.Value, c.Bounds.Size);

    private static async Task<long> TagAsync(FolderFixture f, string group, string name)
    {
        var id = await f.Host.Tags.EnsureTagAsync(new TagRequest(new TagRef(group, name.Replace(' ', '_')), name), Ct);
        return id;
    }

    private static async Task ShowTagsAsync(FolderFixture f)
    {
        f.Page.SelectedView = f.Page.NavItems.Single(n => n.Key == "tags");
        await ReadAsync(f);
        await f.UntilAsync(() => Tags(f).Rows.Count == 0
            || List(f).GetRealizedContainers().Any() && List(f).GetRealizedContainers()
                .All(c => ((TagRowViewModel)c.DataContext!).IsLoaded), "the rows");
        Settle(f);
    }

    private static async Task ReadAsync(FolderFixture f)
    {
        for (var i = 0; i < 3; i++)
        {
            Settle(f);
            await Tags(f).Idle;
            await Tags(f).Detail.Idle;
        }

        Settle(f);
    }

    private static async Task ChooseAsync(FolderFixture f, string name)
    {
        var rows = Tags(f).Rows;
        await f.UntilAsync(() => Enumerable.Range(0, rows.Count).All(i => rows[i].IsLoaded), "all rows");
        var index = Enumerable.Range(0, rows.Count).First(i => rows[i].Name == name);
        Tags(f).Selection.Clear();
        List(f).ScrollIntoView(index);
        Settle(f);
        Tags(f).Selection.Select(index);
        await ReadAsync(f);
    }

    /// <summary>A tag "blue sky" with a rule of each kind.</summary>
    private static async Task RulesAsync(FolderFixture f, int children = 1)
    {
        var sky = await TagAsync(f, "", "blue sky");
        await f.Host.Tags.AddSynonymAsync(await TagAsync(f, "", "azure sky"), sky, Ct);
        await f.Host.Tags.AddParentAsync(sky, await TagAsync(f, "", "sky"), Ct);
        for (var i = 0; i < children; i++) await f.Host.Tags.AddParentAsync(await TagAsync(f, "", $"clear sky {i:D3}"), sky, Ct);
    }

    [AvaloniaFact]
    public async Task Every_command_of_the_Tags_page_is_on_screen()
    {
        await using var f = await FolderFixture.OpenAsync(0, width: 1440, height: 900);
        await RulesAsync(f);
        await ShowTagsAsync(f);

        foreach (var name in (string[])["TagFilter", "AddGroup", "ClearUnused", "SortButton", "TagList"]) Assert.True(Shows(f, name), name);
        Assert.Equal(280, f.Named<TextBox>("TagFilter").Bounds.Width);
        Assert.Equal(f.Host.Tags.Groups.Count, Under<Button>(f.Named<ItemsControl>("Groups")).Count);
        // The strip is only for a chosen tag.
        Assert.False(Shows(f, "TagDetail"));

        await ChooseAsync(f, "blue sky");
        foreach (var name in (string[])["TagDetail", "DetailChip", "TagRename", "TagSynonym", "TagParent", "TagDelete"])
            Assert.True(Shows(f, name), name);
        Assert.Equal("blue sky", f.Named<TagChip>("DetailChip").Text);
        var chips = Under<TagChip>(f.Named<ItemsControl>("RuleList"));
        Assert.Equal(["azure sky", "sky", "clear sky 000"], chips.Select(c => c.Text));
        Assert.Equal(Tags(f).Detail.Rules.Select(r => r.RemoveName), chips.Select(c => c.RemoveName));
        Assert.All(chips, c => Assert.Single(Under<Button>(c), b => AutomationProperties.GetName(b) == c.RemoveName));
        // Only the ✕ of a rule's chip is a stop on the way: its name does nothing.
        Assert.All(chips, c => Assert.False(Under<Button>(c).Single(b => b.Name == "PART_Name").Focusable));
        Assert.Equal(Strings.TagsStripName, AutomationProperties.GetName(f.Named<Border>("TagDetail")));

        Tags(f).Selection.Select(Tags(f).Selection.SelectedIndex == 0 ? 1 : 0);
        await ReadAsync(f);
        Assert.True(Shows(f, "TagDelete"));
        Assert.False(Shows(f, "TagRename"));
        Assert.False(Shows(f, "DetailChip"));
        Assert.Equal(string.Format(Strings.TagsDetailMany, 2), f.Named<TextBlock>("DetailTitle").Text);
    }

    [AvaloniaFact]
    public async Task Many_rules_are_shown_a_few_at_a_time()
    {
        await using var f = await FolderFixture.OpenAsync(0, width: 1440, height: 900);
        await RulesAsync(f, children: 70);
        await ShowTagsAsync(f);
        await ChooseAsync(f, "blue sky");

        var rules = f.Named<ItemsControl>("RuleList");
        Assert.Equal(62, Under<TagChip>(rules).Count);   // 60 of its children, and one of each other kind
        var more = Under<Button>(rules).Single(b => b.Name == "MoreRules");
        Assert.Equal(string.Format(Strings.TagsPanelShowMore, 10), more.Content);
        Assert.True(At(f, f.Named<Border>("TagDetail")).Height <= 220, "the strip leaves the table its room");
        more.Command!.Execute(null);
        Settle(f);
        Assert.Equal(72, Under<TagChip>(rules).Count);
    }

    [AvaloniaTheory]
    [InlineData(900, 560)]
    [InlineData(1200, 760)]
    [InlineData(1440, 900)]
    public async Task Heads_line_up_with_cells(int width, int height)
    {
        await using var f = await FolderFixture.OpenAsync(0, width: width, height: height);
        await RulesAsync(f, children: 40);
        await ShowTagsAsync(f);
        var row = (ListBoxItem)List(f).GetRealizedContainers().First();
        Assert.InRange(row.Bounds.Height, 32, 36);

        foreach (var (head, cell, right) in new[]
        {
            ("HeadName", "cellName", false), ("HeadGroup", "cellGroup", false), ("HeadFiles", "cellFiles", true),
            ("HeadSynonyms", "cellSynonyms", true), ("HeadParents", "cellParents", true),
        })
        {
            var over = At(f, f.Named<TextBlock>(head));
            var under = At(f, row.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Classes.Contains(cell)));
            Assert.True(Math.Abs((right ? over.Right - under.Right : over.X - under.X)) < 0.6,
                $"{head} at {(right ? over.Right : over.X)}, its cells at {(right ? under.Right : under.X)}");
        }

        var page = At(f, f.Window.GetVisualDescendants().OfType<TagsPage>().Single());
        Assert.All(Under<Control>(f.Window.GetVisualDescendants().OfType<TagsPage>().Single())
                .Where(c => c is Button or TextBox or TextBlock),
            c => Assert.True(At(f, c).Right <= page.Right + 0.5 && At(f, c).X >= page.X - 0.5, $"{c.Name ?? c.ToString()} leaves the page"));
    }

    [AvaloniaFact]
    public async Task The_strip_leaves_the_rows_where_they_are_and_keeps_the_chosen_one_in_view()
    {
        await using var f = await FolderFixture.OpenAsync(0, width: 1200, height: 720);
        for (var i = 0; i < 40; i++) await TagAsync(f, "", $"t{i:D2}");
        await ShowTagsAsync(f);
        var list = List(f);
        var first = At(f, list.ContainerFromIndex(0)!).Y;

        await ChooseAsync(f, "t01");
        Assert.Equal(first, At(f, list.ContainerFromIndex(0)!).Y);

        Tags(f).Selection.Clear();
        await ReadAsync(f);
        // The last row wholly in view, under where the strip will be.
        var viewport = At(f, list);
        var last = list.GetRealizedContainers().Where(c => At(f, c).Bottom <= viewport.Bottom)
            .MaxBy(c => At(f, c).Y)!;
        var index = list.IndexFromContainer(last);
        var at = At(f, last).Center;
        f.Window.MouseDown(at, MouseButton.Left);
        f.Window.MouseUp(at, MouseButton.Left);
        await ReadAsync(f);

        Assert.True(Shows(f, "TagDetail"));
        var row = At(f, list.ContainerFromIndex(index)!);
        Assert.True(row.Bottom <= At(f, list).Bottom + 0.5, $"row ends at {row.Bottom}, the list at {At(f, list).Bottom}");
        Assert.True(row.Y >= At(f, list).Y);
    }

    [AvaloniaFact]
    public async Task A_double_click_searches_for_a_tag_that_the_strip_moved_away_from_the_pointer()
    {
        await using var f = await FolderFixture.OpenAsync(0, width: 1200, height: 720);
        for (var i = 0; i < 40; i++) await TagAsync(f, "", $"t{i:D2}");
        await ShowTagsAsync(f);
        var list = List(f);
        var viewport = At(f, list);
        var last = list.GetRealizedContainers().Where(c => At(f, c).Bottom <= viewport.Bottom)
            .MaxBy(c => At(f, c).Y)!;
        var name = ((TagRowViewModel)last.DataContext!).Name;
        // Far enough right that the strip's buttons are what lies there afterwards.
        var at = new Point(At(f, last).Right - 60, At(f, last).Center.Y);

        f.Window.MouseDown(at, MouseButton.Left);
        f.Window.MouseUp(at, MouseButton.Left);
        await ReadAsync(f);
        f.Window.MouseDown(at, MouseButton.Left);
        f.Window.MouseUp(at, MouseButton.Left);
        await f.UntilAsync(() => f.Page.Search!.Text == name, "the search");

        Assert.False(f.Page.IsTagsView);
        Assert.Empty(f.Dialogs.TagNameDialogs);
        Assert.Empty(f.Dialogs.Confirms);
    }

    [AvaloniaFact]
    public async Task Removing_a_rule_keeps_the_focus_in_the_strip()
    {
        await using var f = await FolderFixture.OpenAsync(0, width: 1200, height: 720);
        await RulesAsync(f);
        await ShowTagsAsync(f);
        await ChooseAsync(f, "blue sky");
        List<Button> Crosses() => [.. Under<TagChip>(f.Named<ItemsControl>("RuleList"))
            .Select(c => Under<Button>(c).Single(b => b.Name == "PART_Remove"))];

        for (var left = 3; left > 0; left--)
        {
            var cross = Crosses()[0];
            var removed = AutomationProperties.GetName(cross);
            cross.Focus(NavigationMethod.Tab);
            f.Press(Key.Enter, PhysicalKey.Enter);
            await f.UntilAsync(() => Tags(f).Detail.Rules.Count == left - 1, "one rule less");
            await ReadAsync(f);

            Assert.DoesNotContain(Crosses(), b => AutomationProperties.GetName(b) == removed);
            var expected = left > 1 ? Crosses()[0] : f.Named<Button>("TagRename");
            Assert.True(expected.IsFocused, $"with {left - 1} left");
        }

        Assert.True(Shows(f, "NoRules"));
    }

    [AvaloniaFact]
    public async Task The_title_rows_sort_sorts_tags()
    {
        await using var f = await FolderFixture.OpenAsync(2, width: 1200, height: 720);
        foreach (var name in (string[])["bbb", "aaa", "ccc"]) await TagAsync(f, "", name);
        await f.Host.Tags.AddAsync(f.Files, [new TagRequest(new TagRef("", "ccc"), "ccc")], null, Ct);
        // The library's clock stands still: ccc is made the newest.
        await f.Host.Session.Db.Writer.RunAsync((c, tx) =>
        {
            using var cmd = c.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "UPDATE tags SET created_at = created_at + 1 WHERE name = 'ccc'";
            return cmd.ExecuteNonQuery();
        });
        await ShowTagsAsync(f);
        async Task<string[]> NamesAsync()
        {
            await ReadAsync(f);
            var rows = Enumerable.Range(0, Tags(f).Rows.Count).Select(i => Tags(f).Rows[i]).ToList();
            await f.UntilAsync(() => rows.All(r => r.IsLoaded), "the rows");
            return [.. rows.Select(r => r.Name)];
        }

        async Task ChooseSortAsync(string text)
        {
            var button = f.Named<Button>("SortButton");
            button.Flyout!.ShowAt(button);
            Settle(f);
            var item = ((MenuFlyout)button.Flyout).ItemsSource!.OfType<MenuItem>().Single(i => (string)i.Header! == text);
            button.Flyout.Hide();
            item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            await ReadAsync(f);
        }

        Assert.Equal(["aaa", "bbb", "ccc"], await NamesAsync());
        await ChooseSortAsync(Strings.TagsPageSortFiles);
        Assert.Equal("ccc", (await NamesAsync())[0]);
        await ChooseSortAsync(Strings.SearchAscending);
        Assert.Equal("ccc", (await NamesAsync())[^1]);
        await ChooseSortAsync(Strings.TagsPageSortCreated);
        Assert.Equal(["ccc", "aaa", "bbb"], await NamesAsync());
        await ChooseSortAsync(Strings.TagsPageSortUsed);
        Assert.Equal("ccc", (await NamesAsync())[0]);
        await ChooseSortAsync(Strings.TagsPageSortName);
        Assert.Equal(["aaa", "bbb", "ccc"], await NamesAsync());
    }

    // Pictures for the user: a library as on the boards, with the tags in the groups the board shows.
    private static readonly (string Group, string Names)[] MoreTags =
    [
        ("series", "a selection of eastern beauties,briar rose,fifty-three stations of the tokaido,one hundred views of edo,pomona britannica,temple of flora,ten types of women,thirty-six views of mount fuji"),
        ("character", "paul gachet,takigawa,ariadne,ophelia,the lady of shalott"),
        ("", "1boy,1girl,autumn,bamboo,beach,blossom,crowd,dancing,dusk,kimono,lantern,mist,monochrome,snow,waterfall,wave"),
        ("meta", "animated,photo,textile,commentary,scan"),
    ];

    private static readonly string LongName =
        "a very long tag name that somebody pasted from the description of a picture " +
        "and that goes on and on about the light, the weather, the time of day, the colours of the sky and much else besides, " +
        "until it ends here";

    private static async Task SeedBoardAsync(FolderFixture f)
    {
        var ids = await PageSnapshotTests.FillAsync(f);
        var n = 0;
        foreach (var (group, names) in MoreTags)
        {
            foreach (var name in names.Split(','))
            {
                n++;
                await f.Host.Tags.AddAsync([.. ids.Where((_, i) => (i + n) % (3 + (n % 11)) == 0)],
                    [new TagRequest(new TagRef(group, name.Replace(' ', '_')), name)], null, Ct);
            }
        }

        await TagAsync(f, "", LongName[..200]);
        await f.Host.Tags.AddAsync([ids[2], ids[9]], [new TagRequest(new TagRef("", "mount_fuji"), "mount fuji")], null, Ct);
        var mountain = await TagAsync(f, "", "mountain");
        var fuji = await TagAsync(f, "", "mount fuji");
        await f.Host.Tags.AddSynonymAsync(await TagAsync(f, "", "fujisan"), fuji, Ct);
        await f.Host.Tags.AddSynonymAsync(await TagAsync(f, "", "fuji yama"), fuji, Ct);
        await f.Host.Tags.AddParentAsync(fuji, mountain, Ct);
        await f.Host.Tags.AddParentAsync(await TagAsync(f, "series", "thirty-six views of mount fuji"), fuji, Ct);
    }

    [AvaloniaTheory]
    [InlineData(ThemeMode.Dark, 1440, 900, "mda-tagspage-dark")]
    [InlineData(ThemeMode.Light, 1440, 900, "mda-tagspage-light")]
    [InlineData(ThemeMode.Dark, 900, 560, "mda-tagspage-900")]
    [InlineData(ThemeMode.Light, 900, 560, "mda-tagspage-900-light")]
    public async Task Pictures(ThemeMode mode, int width, int height, string name)
    {
        App.Themes.Apply("curio", mode);
        try
        {
            await using var f = await FolderFixture.OpenAsync(PageSnapshotTests.Library.Length, width: width, height: height);
            f.Window.RequestedThemeVariant = ThemeVariant.Default;
            await SeedBoardAsync(f);
            await ShowTagsAsync(f);
            await f.UntilAsync(() => f.Tree.Rows.Count == 4 && f.Tree.Rows.All(r => r.Cover is not null), "the folders' covers");
            if (width >= 1040) await f.UntilAsync(() => f.Page.Places.All(p => p.Count is not null), "the counts");
            Assert.InRange(Tags(f).Rows.Count, 90, 130);
            Snapshots.Capture(f.Window, name);

            await ChooseAsync(f, "mount fuji");
            await Task.Delay(50, Ct);
            Settle(f);
            Snapshots.Capture(f.Window, $"{name}-chosen");

            if (width < 1040)
            {
                var messages = new ToastHostViewModel(AvaloniaUiDispatcher.Instance);
                f.Page.Messages = messages;
                f.Page.ActivityText = "Importing 120 of 3,000…";
                messages.Show(new ToastMessage("Moved 3 files to Trash.",
                    [new ToastAction(Strings.ToastUndo, () => Task.CompletedTask)]));
                Settle(f);
                Snapshots.Capture(f.Window, $"{name}-busy");
                // Over the table's rows, as over the grid: never over the filter, the groups or the column titles.
                var notice = At(f, f.Named<Decorator>("NoticeOverlay"));
                Assert.True(notice.Height > 0, "the message is over the page");
                Assert.True(notice.Y >= At(f, f.Named<TextBlock>("HeadName")).Bottom, $"the message starts at {notice.Y}");
                return;
            }

            Tags(f).Selection.SelectRange(2, 5);
            await ReadAsync(f);
            Snapshots.Capture(f.Window, $"{name}-several");
            Tags(f).Selection.Clear();
            await ChooseAsync(f, LongName[..200]);
            Snapshots.Capture(f.Window, $"{name}-long");
            Tags(f).Selection.Clear();
            Tags(f).GroupList.Edit(Tags(f).GroupList.Groups[^1]);
            await ReadAsync(f);
            Snapshots.Capture(f.Window, $"{name}-group");
            await f.Host.Tags.AddGroupAsync("studio", "teal", false, Ct);
            await ReadAsync(f);
            Tags(f).GroupList.Edit(Tags(f).GroupList.Groups[^1]);
            Settle(f);
            // The chosen colour is framed, not only filled.
            var colours = f.Named<ListBox>("GroupColors");
            var frames = colours.GetRealizedContainers().Cast<ListBoxItem>().Select(i => (i.IsSelected,
                Frame: i.GetVisualDescendants().OfType<Avalonia.Controls.Presenters.ContentPresenter>().First().BorderBrush)).ToList();
            Assert.All(frames, x => Assert.Equal(x.IsSelected, x.Frame is ISolidColorBrush { Color.A: > 0 }));
            Snapshots.Capture(f.Window, $"{name}-own-group");
        }
        finally
        {
            App.Themes.Apply("curio", ThemeMode.System);
        }
    }

    [AvaloniaTheory]
    [InlineData(ThemeMode.Dark, "mda-tagspage-empty")]
    [InlineData(ThemeMode.Light, "mda-tagspage-empty-light")]
    public async Task An_empty_library(ThemeMode mode, string name)
    {
        App.Themes.Apply("curio", mode);
        try
        {
            await using var f = await FolderFixture.OpenAsync(0, width: 1440, height: 900);
            f.Window.RequestedThemeVariant = ThemeVariant.Default;
            await ShowTagsAsync(f);
            Assert.Equal(Strings.TagsPageNoTags, Under<EmptyNote>(f.Window.GetVisualDescendants().OfType<TagsPage>().Single()).Single().Text);
            Assert.False(Shows(f, "TagDetail"));
            Snapshots.Capture(f.Window, name);
        }
        finally
        {
            App.Themes.Apply("curio", ThemeMode.System);
        }
    }
}
