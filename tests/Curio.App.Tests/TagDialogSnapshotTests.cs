using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Curio.App.Resources;
using Curio.App.ViewModels;
using Curio.App.Views;
using Curio.Core.Tags;
using Curio.Data.Tags;
using Curio.Data.Tests;
using Xunit;
using static Curio.App.Tests.TagsPageFixture;

namespace Curio.App.Tests;

/// <summary>The Tags page's windows as drawn, and their keys.</summary>
public class TagDialogSnapshotTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const string Japanese = "セイバー・オルタ（衛宮さんちの今日のごはん）とても長い名前のキャラクター";

    private static T Named<T>(Window window, string name) where T : Control =>
        window.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);

    private static async Task<TagsPageFixture> SeededAsync()
    {
        var f = await OpenAsync();
        await SearchTestSupport.SeedAsync(f.Host, 6);
        await f.Host.Tags.AddAsync([1, 2, 3, 4], [new TagRequest(new TagRef("character", "saber"), "Saber")], null, Ct);
        await f.Host.Tags.AddAsync([5, 6], [new TagRequest(new TagRef("character", "saber_alter"), Japanese)], null, Ct);
        await f.Host.Tags.AddAsync([1], [new TagRequest(new TagRef("series", "fate"), "a very long series name that goes on and on and cannot fit anywhere")], null, Ct);
        return f;
    }

    private static async Task<long> IdAsync(TagsPageFixture f, string group, string name) =>
        (await f.Host.Suggest.FindAsync(group, name, Ct))!.Id;

    private static Window Open(Window window, string variant)
    {
        window.RequestedThemeVariant = variant == "dark" ? ThemeVariant.Dark : ThemeVariant.Light;
        window.Show();
        Dispatcher.UIThread.RunJobs();
        return window;
    }

    // Runs `look` on the real window while the action has its dialog open.
    private static async Task WithNameDialogAsync(TagsPageFixture f, Func<long> tag, Func<long, Task> action, string variant,
        Func<TagNameDialogViewModel, TagNameDialog, Task> look)
    {
        f.Dialogs.TagNameDialog = async vm =>
        {
            var window = new TagNameDialog { DataContext = vm };
            Open(window, variant);
            try
            {
                await ReadAsync(vm);
                await look(vm, window);
            }
            finally
            {
                vm.Cancel();
                window.Close();
            }
        };
        var running = action(tag());
        await UntilAsync(() => running.IsCompleted, "the dialog");
        await running;
        Assert.Single(f.Dialogs.TagNameDialogs);
    }

    private static async Task ReadAsync(TagNameDialogViewModel vm)
    {
        await UntilAsync(() => vm.Idle.IsCompleted, "the reads");
        await vm.Idle;
        Dispatcher.UIThread.RunJobs();
    }

    private static void FitsInside(Window window) => Assert.All(
        window.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible && t.Bounds.Width > 0),
        t => Assert.InRange(t.TranslatePoint(new Point(t.Bounds.Width, 0), window)!.Value.X, 0, window.Bounds.Width + 0.5));

    [AvaloniaTheory]
    [InlineData("dark")]
    [InlineData("light")]
    public async Task Rename_and_merge(string variant)
    {
        await using var f = await SeededAsync();
        var alter = await IdAsync(f, "character", "saber_alter");
        await WithNameDialogAsync(f, () => alter, f.Tags.Actions.RenameAsync, variant, async (vm, window) =>
        {
            var box = Named<TextBox>(window, "TagNameBox");
            Assert.True(box.IsFocused);
            Assert.Equal(Japanese, box.SelectedText);   // the name, not its group
            Assert.Equal(Strings.TagsDialogRename, Named<Button>(window, "ConfirmButton").Content);
            Assert.False(Named<Button>(window, "ConfirmButton").IsDefault);
            window.KeyTextInput("sabe");
            await ReadAsync(vm);
            Assert.True(Named<TagSuggestionList>(window, "NameSuggestions").IsEffectivelyVisible);
            FitsInside(window);
            Snapshots.Capture(window, $"tag-rename-{variant}");

            // Down picks, Enter writes the pick into the box and confirms nothing.
            window.KeyPressQwerty(PhysicalKey.ArrowDown, RawInputModifiers.None);
            window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            await ReadAsync(vm);
            Assert.Equal("character:Saber", box.Text);
            Assert.False(vm.IsClosed);
            Assert.Equal(Strings.TagsDialogMerge, Named<Button>(window, "ConfirmButton").Content);

            // Enter does not merge.
            window.KeyReleaseQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            await ReadAsync(vm);
            await UntilAsync(() => vm.HasError, "why not");
            Assert.False(vm.IsClosed);
            Assert.Equal(2, (await TagPageQueries.IdsAsync(f.Host.Session.Db, "saber", null, TagSort.Name, false, Ct)).Length);
            FitsInside(window);
            Snapshots.Capture(window, $"tag-merge-{variant}");

            // By keys alone: Tab to the button, Enter.
            for (var i = 0; i < 3; i++) window.KeyPressQwerty(PhysicalKey.Tab, RawInputModifiers.None);
            Assert.True(Named<Button>(window, "ConfirmButton").IsFocused);
            window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            await UntilAsync(() => vm.IsClosed, "the merge");
            Assert.Single(await TagPageQueries.IdsAsync(f.Host.Session.Db, "saber", null, TagSort.Name, false, Ct));
        });
    }

    [AvaloniaTheory]
    [InlineData("dark")]
    [InlineData("light")]
    public async Task A_refused_parent(string variant)
    {
        await using var f = await SeededAsync();
        var saber = await IdAsync(f, "character", "saber");
        var fate = await IdAsync(f, "series", "fate");
        await f.Host.Tags.AddParentAsync(saber, fate, Ct);
        await WithNameDialogAsync(f, () => fate, f.Tags.Actions.AddParentAsync, variant, async (vm, window) =>
        {
            window.KeyTextInput("character:saber");
            await ReadAsync(vm);
            window.KeyPressQwerty(PhysicalKey.End, RawInputModifiers.None);   // a key of the user's, as typing is
            window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            await UntilAsync(() => vm.HasError, "the loop");
            await ReadAsync(vm);
            FitsInside(window);
            Snapshots.Capture(window, $"tag-loop-{variant}");
        });
    }

    [AvaloniaTheory]
    [InlineData("dark")]
    [InlineData("light")]
    public async Task Unused_tags(string variant)
    {
        await using var f = await SeededAsync();
        await f.TagAsync("abandoned");
        await f.TagAsync("old_character", "character", Japanese);
        for (var i = 0; i < 30; i++) await f.TagAsync($"unused_{i:D2}");
        f.Dialogs.UnusedDialog = vm =>
        {
            var window = new UnusedTagsDialog { DataContext = vm };
            Open(window, variant);
            var list = Named<ListBox>(window, "UnusedList");
            Assert.True(Named<Button>(window, "CancelButton").IsFocused);
            Assert.InRange(list.GetVisualDescendants().OfType<CheckBox>().Count(), 3, 30);   // virtualized
            FitsInside(window);
            Snapshots.Capture(window, $"tags-unused-{variant}");

            // Space unticks the row in the list; Enter from there answers no.
            list.SelectedIndex = 0;
            list.ContainerFromIndex(0)!.Focus();
            string? Spoken() => Avalonia.Automation.AutomationProperties.GetName(list.ContainerFromIndex(0)!);
            Assert.Equal(string.Format(Strings.TagsUnusedName, vm.Items[0].Name), Spoken());
            window.KeyPressQwerty(PhysicalKey.Space, RawInputModifiers.None);
            Assert.False(vm.Items[0].IsTicked);
            Assert.Equal(string.Format(Strings.TagsUnusedNameUnticked, vm.Items[0].Name), Spoken());
            var delete = false;
            vm.Closed += answer => delete = answer;
            window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
            Assert.True(vm.IsClosed);
            Assert.False(delete);
            return Task.FromResult(delete);
        };

        var running = f.Tags.Actions.ClearUnusedAsync();
        await UntilAsync(() => running.IsCompleted, "the dialog");
        await running;
        Assert.Single(f.Dialogs.UnusedDialogs);
        Assert.Empty(f.Toasts.Shown);   // an assertion that failed in the window would show as a failed action
        Assert.Equal(35, (await TagPageQueries.IdsAsync(f.Host.Session.Db, "", null, TagSort.Name, false, Ct)).Length);
    }

    [AvaloniaTheory]
    [InlineData("dark")]
    [InlineData("light")]
    public async Task The_page_with_a_selected_tag_its_rules_and_menu(string variant)
    {
        await using var f = await SeededAsync();
        var saber = await IdAsync(f, "character", "saber");
        await f.Host.Tags.AddParentAsync(saber, await IdAsync(f, "series", "fate"), Ct);
        await f.Host.Tags.AddSynonymAsync(await f.TagAsync("sabre", display: Japanese), saber, Ct);
        // A second tag whose strip has as many lines.
        var rin = await f.TagAsync("rin_tohsaka", "character", "Rin");
        await f.Host.Tags.AddParentAsync(rin, await IdAsync(f, "series", "fate"), Ct);
        await f.Host.Tags.AddSynonymAsync(await f.TagAsync("tosaka"), rin, Ct);
        await f.ShowAsync();
        var window = new Window { Width = 1200, Height = 720, Content = new LibraryPage { DataContext = f.Page } };
        Open(window, variant);
        try
        {
            await f.SettledAsync();
            var list = Named<ListBox>(window, "TagList");
            await UntilAsync(() => list.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == "Saber"), "the rows");
            var row = Enumerable.Range(0, f.Tags.Rows.Count).Single(i => f.Tags.Rows[i].Name == "Saber");
            double Top() => list.ContainerFromIndex(row)!.TranslatePoint(default, window)!.Value.Y;
            var before = Top();
            f.Tags.Selection.Select(row);
            await UntilAsync(() => f.Tags.Detail.Rules.Count == 2, "the rules");
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(before, Top());   // selecting does not move the rows
            var rules = Named<ItemsControl>(window, "RuleList");
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(f.Tags.Detail.Rules.Select(r => r.Text),
                rules.GetVisualDescendants().OfType<Curio.App.Controls.TagChip>().Select(c => c.NameText));
            Assert.True(Named<Button>(window, "TagRename").IsEffectivelyVisible);
            Assert.True(Named<Button>(window, "ClearUnused").IsEffectivelyVisible);
            Snapshots.Capture(window, $"tags-page-selected-{variant}");

            // Stepping to that one and back does not change the list's height at any layout on the way.
            var height = list.Bounds.Height;
            var heights = new List<double>();
            void Note(object? sender, EventArgs e) => heights.Add(list.Bounds.Height);
            window.LayoutUpdated += Note;
            foreach (var name in (string[])["Rin", "Saber"])
            {
                using (f.Tags.Selection.BatchUpdate())
                {
                    f.Tags.Selection.Clear();
                    f.Tags.Selection.Select(Enumerable.Range(0, f.Tags.Rows.Count).Single(i => f.Tags.Rows[i].Name == name));
                }

                await UntilAsync(() => f.Tags.Detail.Title.EndsWith(name, StringComparison.Ordinal), "the rules of " + name);
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
            }

            window.LayoutUpdated -= Note;
            Assert.All(heights, at => Assert.Equal(height, at));

            // F2 renames, Del asks to delete: both from the list.
            list.ContainerFromIndex(row)!.Focus();
            window.KeyPressQwerty(PhysicalKey.F2, RawInputModifiers.None);
            await UntilAsync(() => f.Tags.Actions.Running.IsCompleted, "rename");
            Assert.Equal(Strings.TagsDialogRenameTitle, Assert.Single(f.Dialogs.TagNameDialogs).Title);
            f.Dialogs.ConfirmAnswer = false;
            list.ContainerFromIndex(row)!.Focus();
            window.KeyPressQwerty(PhysicalKey.Delete, RawInputModifiers.None);
            await UntilAsync(() => f.Tags.Actions.Running.IsCompleted, "delete");
            Assert.StartsWith("Delete “character:Saber”?", Assert.Single(f.Dialogs.Confirms).Message, StringComparison.Ordinal);

            // A right click selects the row it is on and opens the menu.
            var other = Enumerable.Range(0, f.Tags.Rows.Count).First(i => i != row);
            var target = (Control)list.ContainerFromIndex(other)!;
            var at = target.TranslatePoint(new Point(30, target.Bounds.Height / 2), window)!.Value;
            window.MouseDown(at, MouseButton.Right);
            window.MouseUp(at, MouseButton.Right);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal([other], f.Tags.Selection.SelectedIndexes);
            Assert.True(list.ContextMenu!.IsOpen);
            list.ContextMenu.Close();
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task The_picked_suggestion_is_announced()
    {
        await using var f = await SeededAsync();
        var fate = await IdAsync(f, "series", "fate");

        await WithNameDialogAsync(f, () => fate, id => f.Tags.Actions.AddSynonymAsync(id), "dark", async (vm, window) =>
        {
            vm.Text = "saber";
            await ReadAsync(vm);
            var announcer = Named<TextBlock>(window, "Announcer");
            Assert.True(string.IsNullOrEmpty(announcer.Text));

            vm.Next();
            Dispatcher.UIThread.RunJobs();

            Assert.Equal(vm.Suggestions[0].AccessibleName, announcer.Text);
        });

        Assert.Empty(f.Toasts.Shown);   // a failure in the window would show as a failed action
    }
}
