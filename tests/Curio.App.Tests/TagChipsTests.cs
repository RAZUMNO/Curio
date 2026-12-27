using System.Diagnostics;
using Avalonia;
using Avalonia.Automation;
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
using Curio.Core.Tags;
using Curio.Data.Tags;
using static Curio.App.Tests.TagFixture;

namespace Curio.App.Tests;

/// <summary>The tags as chips and the rating as buttons, on the library page over a real library.</summary>
public class TagChipsTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    internal static void Pump2(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
    }

    internal static void Pump(FolderFixture f)
    {
        Dispatcher.UIThread.RunJobs();
        f.Window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
    }

    internal static async Task<FolderFixture> OpenAsync(int files, int width = 1440, int height = 900)
    {
        var f = await FolderFixture.OpenAsync(files, width: width, height: height);
        f.Page.Grid!.Selection.Source = f.Page.Grid.Items;
        Pump(f);
        return f;
    }

    /// <param name="files">Which of <see cref="FolderFixture.Files"/>; the grid shows the newest first.</param>
    internal static async Task SelectAsync(FolderFixture f, params int[] files)
    {
        f.Page.Grid!.Selection.Clear();
        var items = f.Page.Grid.Items;
        foreach (var file in files)
            f.Page.Grid.Selection.Select(Enumerable.Range(0, items.Count).First(i => items.IdAt(i) == f.Files[file]));
        Pump(f);
        await f.UntilAsync(() => f.Page.Tags!.HasFiles && f.Page.Tags.Idle.IsCompleted, "the panel");
        Pump(f);
    }

    private static async Task GiveAsync(FolderFixture f, IReadOnlyList<long> files, params TagRequest[] tags) =>
        await f.Host.Tags.AddAsync(files, tags, null, Ct);

    private static TagPanel Panel(FolderFixture f) => f.Window.GetVisualDescendants().OfType<TagPanel>().Single();

    private static List<TagChip> Chips(FolderFixture f) =>
        [.. Panel(f).GetVisualDescendants().OfType<TagChip>().Where(c => c.IsEffectivelyVisible)];

    private static TagChip Chip(FolderFixture f, string name) => Chips(f).Single(c => c.Text == name);

    private static Button Part(TagChip chip, string name) => chip.GetVisualDescendants().OfType<Button>().Single(b => b.Name == name);

    private static List<Button> More(FolderFixture f) =>
        [.. Panel(f).GetVisualDescendants().OfType<Button>().Where(b => b.Name == "MoreTags" && b.IsEffectivelyVisible)];

    private static List<ToggleButton> Ratings(FolderFixture f) =>
        [.. f.Window.GetVisualDescendants().OfType<ToggleButton>().Where(b => b.Classes.Contains("segment") && b.IsEffectivelyVisible)];

    private static void Click(FolderFixture f, Control control, MouseButton button = MouseButton.Left)
    {
        var at = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), f.Window)!.Value;
        f.Window.MouseDown(at, button);
        f.Window.MouseUp(at, button);
        Pump(f);
    }

    private static TagRequest[] Numbered(int count, string group = "") =>
        [.. Enumerable.Range(0, count).Select(i => Tag($"tag{i:0000}", group))];

    [AvaloniaFact]
    public async Task A_group_shows_60_chips_until_asked()
    {
        await using var f = await OpenAsync(2);
        await GiveAsync(f, [f.Files[0], f.Files[1]], Numbered(340));
        await SelectAsync(f, 0);
        await f.UntilAsync(() => Chips(f).Count > 0, "the chips");

        Assert.Equal(60, Chips(f).Count);
        var more = Assert.Single(More(f));
        Assert.Equal("Show all 340", more.Content);

        more.Command!.Execute(null);
        Pump(f);
        Assert.Equal(340, Chips(f).Count);
        Assert.Empty(More(f));
    }

    [AvaloniaFact]
    public async Task More_than_500_come_in_steps()
    {
        await using var f = await OpenAsync(2);
        await GiveAsync(f, [f.Files[0]], Numbered(1_100));
        await SelectAsync(f, 0);
        await f.UntilAsync(() => Chips(f).Count > 0, "the chips");
        Assert.Equal(60, Chips(f).Count);
        Assert.Equal("Show 500 more", More(f).Single().Content);

        More(f).Single().Command!.Execute(null);
        Pump(f);
        Assert.Equal(560, Chips(f).Count);
        Assert.Equal("Show 500 more", More(f).Single().Content);

        More(f).Single().Command!.Execute(null);
        Pump(f);
        Assert.Equal(1_060, Chips(f).Count);
        Assert.Equal("Show all 1,100", More(f).Single().Content);

        // An edit of the same files keeps what was unfolded.
        await f.Page.Edits!.AddAsync([f.Files[0]], [Tag("zz")]);
        await f.UntilAsync(() => f.Page.Tags!.Groups.Sum(g => g.Tags.Count) == 1_101 && f.Page.Tags.Idle.IsCompleted, "the edit");
        Pump(f);
        Assert.Equal(1_060, Chips(f).Count);
    }

    [AvaloniaFact]
    public async Task Another_selection_folds_the_group()
    {
        await using var f = await OpenAsync(2);
        await GiveAsync(f, [f.Files[0], f.Files[1]], Numbered(100));
        await SelectAsync(f, 0);
        await f.UntilAsync(() => Chips(f).Count == 60, "the chips");
        More(f).Single().Command!.Execute(null);
        Pump(f);
        Assert.Equal(100, Chips(f).Count);

        await SelectAsync(f, 1);
        await f.UntilAsync(() => Chips(f).Count == 60, "the folded group");
        await SelectAsync(f, 0);
        await f.UntilAsync(() => Chips(f).Count == 60, "folded again");
    }

    [AvaloniaFact]
    public async Task Pressing_the_chosen_rating_takes_it_off()
    {
        await using var f = await OpenAsync(2);
        await SelectAsync(f, 0);
        var buttons = Ratings(f);
        Assert.Equal(["General", "Sensitive", "Questionable", "Explicit"], buttons.Select(b => (string)b.Content!));
        Assert.DoesNotContain(buttons, b => b.IsChecked == true);

        Click(f, buttons[1]);
        await f.UntilAsync(() => f.Query($"SELECT count(*) FROM files WHERE rating IS NOT NULL") == 1, "the rating");
        Pump(f);
        Assert.Equal([false, true, false, false], Ratings(f).Select(b => b.IsChecked!.Value));

        Click(f, Ratings(f)[1]);
        await f.UntilAsync(() => f.Query($"SELECT count(*) FROM files WHERE rating IS NOT NULL") == 0, "taken off");
        Pump(f);
        Assert.DoesNotContain(Ratings(f), b => b.IsChecked == true);

        f.Page.UndoCommand!.Execute(null);
        await f.UntilAsync(() => Ratings(f)[1].IsChecked == true, "undone");
    }

    [AvaloniaFact]
    public async Task Mixed_ratings_choose_none_and_say_so()
    {
        await using var f = await OpenAsync(2);
        await f.Host.Tags.SetRatingAsync([f.Files[0]], FileRating.General, null, Ct);
        await SelectAsync(f, 0, 1);

        var mixed = f.Named<TextBlock>("RatingMixedText");
        Assert.True(mixed.IsEffectivelyVisible);
        Assert.Equal(Strings.RatingMixed, mixed.Text);
        Assert.DoesNotContain(Ratings(f), b => b.IsChecked == true);

        Click(f, Ratings(f)[3]);
        await f.UntilAsync(() => f.Query("SELECT count(*) FROM files WHERE rating IS NOT NULL") == 2
            && f.Query("SELECT count(DISTINCT rating) FROM files") == 1, "all rated");
        await f.UntilAsync(() => !mixed.IsEffectivelyVisible, "not mixed");
        Assert.True(Ratings(f)[3].IsChecked);
    }

    [AvaloniaTheory]
    [InlineData(1440, 1.0)]
    [InlineData(1440, 1.75)]
    [InlineData(900, 1.75)]
    public async Task Every_rating_word_can_be_read_in_the_narrowest_column(int width, double scale)
    {
        await using var f = await OpenAsync(2, width, width == 900 ? 560 : 900);
        f.Window.SetRenderScaling(scale);
        await f.Host.Tags.SetRatingAsync([f.Files[0]], FileRating.General, null, Ct);
        await SelectAsync(f, 0, 1);   // "mixed" stands there too
        if (width == 900) f.Page.RightPane.Open(RightPaneTab.Info);
        else
        {
            var column = f.Named<Grid>("LayoutGrid").ColumnDefinitions[4];
            column.Width = new GridLength(1);   // as far as the splitter goes
        }

        Pump(f);
        foreach (var button in Ratings(f))
        {
            var text = button.GetVisualDescendants().OfType<TextBlock>().Single();
            Assert.False(text.TextLayout.TextLines[0].HasCollapsed, $"{text.Text} is cut");
            var needed = new Avalonia.Media.TextFormatting.TextLayout(text.Text,
                new Avalonia.Media.Typeface(text.FontFamily, text.FontStyle, text.FontWeight), text.FontSize, null).Width;
            Assert.True(text.Bounds.Width + 0.6 >= needed, $"{text.Text}: {text.Bounds.Width} of {needed}");
            var side = f.Named<Border>("Inspector");
            Assert.True(button.TranslatePoint(new Point(button.Bounds.Width, 0), side)!.Value.X <= side.Bounds.Width, text.Text);
        }

        var group = f.Named<Border>("RatingBar");
        Assert.Equal(Strings.RatingLabel, AutomationProperties.GetName(group));
    }

    [AvaloniaFact]
    public async Task A_chip_does_all_a_row_did()
    {
        await using var f = await OpenAsync(3);
        var tags = f.Host.Tags;
        await GiveAsync(f, [f.Files[0]], Tag("saber", "character"), Tag("sky"));
        await GiveAsync(f, [f.Files[1]], Tag("sky"));
        await tags.AddParentAsync(await tags.EnsureTagAsync(Tag("saber", "character"), Ct),
            await tags.EnsureTagAsync(Tag("fate", "series"), Ct), Ct);
        await SelectAsync(f, 0);
        await f.UntilAsync(() => Chips(f).Count == 3, "the chips");

        // The groups in their order, each with its colour, the number beside the name.
        var sky = Chip(f, "sky");
        Assert.Equal("2", sky.CountText);
        Assert.Equal("sky", ToolTip.GetTip(sky));
        Assert.Equal("Remove sky", sky.RemoveName);
        Assert.Null(sky.AddCommand);
        var headers = Panel(f).GetVisualDescendants().OfType<TextBlock>().Where(t => t.Name == "GroupName").Select(t => t.Text).ToList();
        Assert.Equal(f.Page.Tags!.Groups.Select(g => g.Header.Title), headers);

        // Implied: dimmed, its source in the tooltip and the name a screen reader gets, no ✕.
        var fate = Chip(f, "fate");
        Assert.True(fate.IsImplied);
        Assert.Null(fate.RemoveCommand);
        Assert.Contains("from saber", (string)ToolTip.GetTip(fate)!);
        Assert.Contains("from saber", AutomationProperties.GetName(Part(fate, "PART_Name")));
        Assert.False(Part(fate, "PART_Remove").IsVisible);

        // A click searches.
        Click(f, Part(sky, "PART_Name"));
        Assert.Equal("sky", f.Search.Text);
        f.Search.Text = "";
        f.Search.SubmitNow();
        await f.ShowsAsync(3);
        await SelectAsync(f, 0);

        // The menu: the same five commands, by right click and by the menu key.
        Click(f, Part(Chip(f, "sky"), "PART_Name"), MouseButton.Right);
        var menu = Chip(f, "sky").ContextMenu!;
        Assert.True(menu.IsOpen);
        var items = menu.Items.OfType<MenuItem>().ToList();
        Assert.Equal(["AddToSearchItem", "ExcludeItem", "RenameItem", "SynonymItem", "ParentItem"], items.Select(i => i.Name));
        var item = f.Page.Tags!.Groups.SelectMany(g => g.Tags).Single(i => i.Row.Name == "sky");
        Assert.Equal([item.AddToSearch, item.Exclude, item.Rename, item.AddSynonym, item.AddParent], items.Select(i => i.Command));
        menu.Close();
        Pump(f);

        Part(Chip(f, "fate"), "PART_Name").Focus(NavigationMethod.Tab);
        f.Press(Key.Apps, PhysicalKey.ContextMenu);
        Pump(f);
        menu = Chip(f, "fate").ContextMenu!;
        Assert.True(menu.IsOpen);
        var fateItem = f.Page.Tags!.Groups.SelectMany(g => g.Tags).Single(i => i.Row.Name == "fate");
        Assert.Same(fateItem.Exclude, menu.Items.OfType<MenuItem>().Single(i => i.Name == "ExcludeItem").Command);
        menu.Close();
        Pump(f);
        Assert.Null(Chips(f).Where(c => c.Text != "fate").Select(c => c.ContextMenu).FirstOrDefault(m => m is not null));

        // The arrows go from chip to chip; Enter presses; Delete takes the tag off.
        var names = Chips(f).Select(c => Part(c, "PART_Name")).ToList();
        names[0].Focus(NavigationMethod.Tab);
        f.Press(Key.Right, PhysicalKey.ArrowRight);
        Assert.Same(names[1], f.Window.FocusManager!.GetFocusedElement());
        f.Press(Key.Down, PhysicalKey.ArrowDown);
        Assert.Same(names[2], f.Window.FocusManager!.GetFocusedElement());
        f.Press(Key.Up, PhysicalKey.ArrowUp);
        Assert.Same(names[1], f.Window.FocusManager!.GetFocusedElement());
        f.Press(Key.Left, PhysicalKey.ArrowLeft);
        Assert.Same(names[0], f.Window.FocusManager!.GetFocusedElement());

        Part(Chip(f, "sky"), "PART_Name").Focus(NavigationMethod.Tab);
        f.Press(Key.Enter, PhysicalKey.Enter);
        Assert.Equal("sky", f.Search.Text);
        f.Search.Text = "";
        f.Search.SubmitNow();
        await f.ShowsAsync(3);
        await SelectAsync(f, 0);
        Part(Chip(f, "sky"), "PART_Name").Focus(NavigationMethod.Tab);
        f.Press(Key.Delete, PhysicalKey.Delete);
        await f.UntilAsync(() => Chips(f).All(c => c.Text != "sky"), "the tag taken off");
        Assert.Equal(3, f.Query("SELECT count(*) FROM files WHERE status = 'inbox'"));   // the file stays

        // ✕ takes it off too.
        Click(f, Part(Chip(f, "saber"), "PART_Remove"));
        await f.UntilAsync(() => Chips(f).Count == 0, "saber and its parent gone");
    }

    [AvaloniaFact]
    public async Task Several_files_give_chips_with_add_to_all()
    {
        await using var f = await OpenAsync(3);
        await GiveAsync(f, [f.Files[0]], Tag("sky"));
        await SelectAsync(f, 0, 1, 2);
        await f.UntilAsync(() => Chips(f).Count == 1, "the chip");

        var sky = Chip(f, "sky");
        Assert.Equal("1 of 3", sky.CountText);
        Assert.True(Part(sky, "PART_Add").IsVisible);
        Assert.Equal("Add sky to all", sky.AddName);
        Assert.True(Part(sky, "PART_Remove").IsVisible);

        Click(f, Part(sky, "PART_Add"));
        await f.UntilAsync(() => Chip(f, "sky").CountText == "all 3", "added");
        Assert.False(Part(Chip(f, "sky"), "PART_Add").IsVisible);
    }

    [AvaloniaFact]
    public async Task Several_files_show_a_stack_and_a_number()
    {
        await using var f = await OpenAsync(5);
        await RightSideTests.PutPicturesAsync(f, f.Files);
        await SelectAsync(f, 0, 1, 2, 3, 4);
        var preview = f.Page.Preview!;
        await f.UntilAsync(() => preview.Stack.Count == 3, "the stack");
        Pump(f);

        Assert.Equal(PreviewState.Several, preview.State);
        var count = f.Named<TextBlock>("PreviewCount");
        Assert.True(count.IsEffectivelyVisible);
        Assert.Equal("5 files", count.Text);
        var stack = f.Named<Control>("PreviewStack");
        Assert.True(stack.IsEffectivelyVisible);
        // The count stands under the cards.
        Assert.True(count.TranslatePoint(default, f.Window)!.Value.Y
            >= stack.TranslatePoint(new Point(0, stack.Bounds.Height), f.Window)!.Value.Y - 0.5);
        Assert.StartsWith("Total size", f.Named<TextBlock>("TotalText").Text, StringComparison.Ordinal);

        await SelectAsync(f, 0);
        await f.UntilAsync(() => preview.Stack.Count == 0 && preview.Picture is not null, "one file");
        Assert.False(stack.IsEffectivelyVisible);
    }

    [AvaloniaFact]
    public async Task The_large_picture_is_asked_only_while_the_information_is_on_screen()
    {
        await using var f = await OpenAsync(2);
        var preview = f.Page.Preview!;
        Assert.True(preview.IsOnScreen);
        f.Page.RightPane.ToggleCommand.Execute(RightPaneTab.Jobs);
        Assert.False(preview.IsOnScreen);
        f.Page.RightPane.ToggleCommand.Execute(RightPaneTab.Jobs);
        Assert.True(preview.IsOnScreen);
        foreach (var tab in new[] { RightPaneTab.Review, RightPaneTab.Check })
        {
            f.Page.RightPane.Open(tab);
            Assert.False(preview.IsOnScreen);
        }

        f.Page.RightPane.ShowInfo();
        Assert.True(preview.IsOnScreen);

        f.Window.Width = 900;
        Pump(f);
        await f.UntilAsync(() => f.Page.Layout.RightOverlay);
        Assert.False(preview.IsOnScreen);   // closed
        f.Page.RightPane.Open(RightPaneTab.Info);
        Assert.True(preview.IsOnScreen);
        f.Page.RightPane.ShowInfo();
        Assert.False(preview.IsOnScreen);
    }

    [AvaloniaFact]
    public async Task The_group_name_and_the_first_chip_share_a_baseline()
    {
        await using var f = await OpenAsync(1);
        await GiveAsync(f, [f.Files[0]], Tag("henri_rousseau", "artist"), Tag("jungle"));
        await SelectAsync(f, 0);
        await f.UntilAsync(() => Chips(f).Count == 2, "the chips");
        Pump(f);

        double Baseline(TextBlock text) => text.TranslatePoint(new Point(0, text.Padding.Top + text.TextLayout.Baseline), f.Window)!.Value.Y;

        foreach (var name in Panel(f).GetVisualDescendants().OfType<TextBlock>().Where(t => t.Name == "GroupName"))
        {
            var row = name.FindAncestorOfType<Grid>()!;
            var chip = row.GetVisualDescendants().OfType<TagChip>().First();
            var text = chip.GetVisualDescendants().OfType<TextBlock>().First(t => t.Text == chip.Text);
            Assert.InRange(Baseline(name) - Baseline(text), -0.5, 0.5);
        }
    }

    [AvaloniaFact]
    public async Task A_very_long_tag_stays_in_the_column()
    {
        await using var f = await OpenAsync(2);
        var long_ = new string('w', 150);
        await GiveAsync(f, [f.Files[0]], Tag(long_));
        await SelectAsync(f, 0, 1);   // with + and ✕
        await f.UntilAsync(() => Chips(f).Count == 1, "the chip");
        Pump(f);

        var chip = Chips(f)[0];
        var panel = Panel(f);
        Assert.True(chip.TranslatePoint(new Point(chip.Bounds.Width, 0), panel)!.Value.X <= panel.Bounds.Width + 0.5);
        var remove = Part(chip, "PART_Remove");
        Assert.True(remove.TranslatePoint(new Point(remove.Bounds.Width, 0), panel)!.Value.X <= panel.Bounds.Width + 0.5);
        Assert.StartsWith(long_, (string)ToolTip.GetTip(chip)!, StringComparison.Ordinal);
    }
}

/// <summary>Spec §6.4: the panel stays quick with 5,000 selected files that have thousands of tags.</summary>
[Trait("Category", "Performance")]
public class TagChipsPerformanceTests(ITestOutputHelper output)
{
    [AvaloniaFact]
    public async Task Thousands_of_tags_do_not_freeze_the_panel()
    {
        await using var f = await TagFixture.OpenAsync(5_000);
        var ct = TestContext.Current.CancellationToken;
        string[] groups = ["", "artist", "character", "series", "meta"];
        for (var i = 0; i < 100; i++)
        {
            await f.Host.Tags.AddAsync([.. f.Files.Skip(i * 50).Take(50)],
                [.. Enumerable.Range(0, 30).Select(t => TagFixture.Tag($"tag{i:00}{t:00}", groups[t % groups.Length]))], null, ct);
        }

        // The panel alone, at the column's width, as GridPerformanceTests shows the grid alone. What it posts is run here
        // one at a time, so that each step of the filling can be timed.
        var queue = new QueuedUiDispatcher();
        var panel = new TagPanelViewModel(f.Host, f.Ui with { Dispatcher = queue }, f.Edits);
        var view = new TagPanel { DataContext = panel };
        var window = new Window { Width = 284, Height = 900, Content = new ScrollViewer { Content = view } };
        window.Show();
        try
        {
            void Settle()
            {
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                Dispatcher.UIThread.RunJobs();
            }

            // The next thing posted, with the layout it causes. A collection of garbage that falls into a step is counted apart:
            // which step it falls into is chance, and in this process it has the whole library and the test runner to walk.
            var collections = new List<double>();
            double Step() => Timed(queue.RunOne);

            double Timed(Action work)
            {
                var paused = GC.GetTotalPauseDuration();
                var watch = Stopwatch.StartNew();
                work();
                Settle();
                var taken = watch.Elapsed.TotalMilliseconds;
                var pause = (GC.GetTotalPauseDuration() - paused).TotalMilliseconds;
                if (pause > 0) collections.Add(pause);
                return Math.Max(0, taken - pause);
            }

            // The reading itself runs on workers and posts its answer; nothing is run here until it has.
            void Read()
            {
                var start = Environment.TickCount64;
                while (!panel.Idle.IsCompleted || f.Edits.IsWorking)
                {
                    Assert.True(Environment.TickCount64 - start < 60_000, "timed out");
                    Dispatcher.UIThread.RunJobs();
                    Thread.Sleep(2);
                }
            }

            List<double> Rest()
            {
                var steps = new List<double>();
                while (queue.Count > 0) steps.Add(Step());
                return steps;
            }

            // Those on screen: a list that is being taken down is out of sight.
            int Made() => view.GetVisualDescendants().OfType<TagChip>().Count(c => c.IsEffectivelyVisible);

            var firsts = new List<double>();
            var longest = new List<double>();
            var shownFirst = 0;
            var filled = 0.0;
            for (var run = 0; run < 15; run++)
            {
                panel.Show([f.Files[0]], false);
                Read();
                Rest();
                panel.Show(f.Files, false);
                Read();
                firsts.Add(Step());
                shownFirst = Made();
                var steps = Rest();
                longest.Add(steps.Max());
                filled = firsts[^1] + steps.Sum();
            }

            static double Median(IEnumerable<double> runs)
            {
                var warm = runs.Skip(5).Order().ToList();   // past the first runs' compiling
                return warm[warm.Count / 2];
            }

            Assert.Equal(3_000, panel.Groups.Sum(g => g.Tags.Count));
            var chips = Made();
            output.WriteLine($"3,000 tags of 5,000 files: first {shownFirst} chips {Median(firsts):F1} ms, longest step "
                + $"{Median(longest):F1} ms, all {chips} chips after {filled:F0} ms of UI thread");
            output.WriteLine($"collections of garbage in the steps: {collections.Count}, worst {collections.DefaultIfEmpty().Max():F1} ms");
            Assert.Equal(60 * groups.Length, chips);
            Assert.True(Median(firsts) < 100, $"first chips {Median(firsts):F1} ms");
            Assert.True(Median(longest) < 50, $"longest step {Median(longest):F1} ms");

            var more = view.GetVisualDescendants().OfType<Button>().First(b => b.Name == "MoreTags" && b.IsEffectivelyVisible);
            var press = Timed(() => more.Command!.Execute(null));
            var after = Rest().Prepend(press).ToList();
            output.WriteLine($"Show 500 more: {Made()} chips, {after.Count} steps, longest {after.Max():F1} ms");

            var shown = Made();
            var group = panel.Groups[0];
            Assert.Equal(560, group.Shown.Count);
            await f.Edits.AddAsync(f.Files, [TagFixture.Tag("zz_new", group.Tags[0].Row.Ref.Group)]);
            var edit = new List<double>();
            var began = Environment.TickCount64;
            while (!group.Tags.Any(t => t.Row.Name == "zz_new"))
            {
                Assert.True(Environment.TickCount64 - began < 60_000, "timed out");
                Dispatcher.UIThread.RunJobs();   // the edit's end is told, and the panel starts to read
                Read();
                edit.AddRange(Rest());
            }

            output.WriteLine($"One edit with 560 chips in a group ({shown} shown): {edit.Count} steps, together "
                + $"{edit.Sum():F1} ms, longest {edit.Max():F1} ms");
            Assert.Equal(560, group.Shown.Count);

            // Another selection takes all those chips down in the step that shows its first ones.
            // The same 800 chips up again, a few times; a later run has nothing left to compile.
            var changes = new List<double>();
            var takingDown = new List<double>();
            for (var run = 0; run < 4; run++)
            {
                if (run > 0)
                {
                    panel.Show(f.Files, false);
                    Read();
                    Rest();
                    view.GetVisualDescendants().OfType<Button>().First(b => b.Name == "MoreTags" && b.IsEffectivelyVisible).Command!.Execute(null);
                    Settle();
                    Rest();
                }

                var up = Made();
                Assert.True(up >= 800, $"{up} chips up");
                panel.Show([f.Files[0]], false);
                Read();
                changes.Add(Step());
                takingDown.Add(Rest().DefaultIfEmpty().Max());
                output.WriteLine($"Another selection with {up} chips up: {changes[^1]:F1} ms, then longest {takingDown[^1]:F1} ms");
            }

            var change = changes.Order().ElementAt(changes.Count / 2);
            Assert.True(change < 100, $"another selection {change:F1} ms");
            Assert.True(takingDown.Order().ElementAt(takingDown.Count / 2) < 60, $"taking down {takingDown.Max():F1} ms");
        }
        finally
        {
            window.Close();
            await panel.CloseAsync();
        }
    }
}
