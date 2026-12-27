using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Curio.App.Controls;
using Curio.App.Views;
using static Curio.App.Tests.TagsPageFixture;

namespace Curio.App.Tests;

/// <summary>The strip under the Tags page's table: its rules while groups and the selection change.</summary>
public class TagsStripTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class Open(TagsPageFixture f, Window window) : IAsyncDisposable
    {
        public TagsPageFixture Fixture => f;
        public Window Window => window;

        /// <summary>"saber" and "rin", each with one parent, and "sky" with none.</summary>
        public static async Task<Open> CreateAsync()
        {
            var f = await TagsPageFixture.OpenAsync();
            var saber = await f.TagAsync("saber", "character");
            var rin = await f.TagAsync("rin", "character");
            await f.Host.Tags.AddParentAsync(saber, await f.TagAsync("fate", "series"), Ct);
            await f.Host.Tags.AddParentAsync(rin, await f.TagAsync("moon", "series"), Ct);
            await f.TagAsync("sky");
            await f.ShowAsync();
            var window = new Window { Width = 1200, Height = 720, Content = new LibraryPage { DataContext = f.Page } };
            window.Show();
            var open = new Open(f, window);
            await open.Fixture.RowsAsync();
            await UntilAsync(() => open.List.GetVisualDescendants().OfType<ListBoxItem>().Any(), "the list");
            return open;
        }

        public T Named<T>(string name) where T : Control => Window.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);

        public ListBox List => Named<ListBox>("TagList");

        public int Row(string name) => Enumerable.Range(0, f.Tags.Rows.Count).Single(i => f.Tags.Rows[i].Name == name);

        public void Select(string name)
        {
            using (f.Tags.Selection.BatchUpdate())
            {
                f.Tags.Selection.Clear();
                f.Tags.Selection.Select(Row(name));
            }
        }

        public async Task SelectedAsync(string name, int rules)
        {
            Select(name);
            await UntilAsync(() => f.Tags.Detail.Title.EndsWith(name, StringComparison.OrdinalIgnoreCase)
                && f.Tags.Detail.Rules.Count == rules, "the rules of " + name);
            await f.Tags.Detail.Idle;
            Dispatcher.UIThread.RunJobs();
            Window.UpdateLayout();
        }

        public async ValueTask DisposeAsync()
        {
            Window.Close();
            await f.DisposeAsync();
        }
    }

    [AvaloniaFact]
    public async Task A_recoloured_group_recolours_the_rule_chips()
    {
        await using var s = await Open.CreateAsync();
        await s.SelectedAsync("saber", 1);
        List<TagChip> Chips() => [.. s.Named<ItemsControl>("RuleList").GetVisualDescendants().OfType<TagChip>()];
        var group = s.Fixture.Host.Tags.Groups.Single(g => g.Name == "series");
        var color = group.Color == "green" ? "red" : "green";
        Assert.Equal(group.Color, Assert.Single(Chips()).ColorKey);

        await s.Fixture.Host.Tags.ChangeGroupAsync(group.Id, group.Display, color, Ct);

        await UntilAsync(() => Chips() is [var chip] && chip.ColorKey == color, "the new colour");
    }

    [AvaloniaFact]
    public async Task The_list_keeps_its_height_between_tags_with_as_many_lines()
    {
        await using var s = await Open.CreateAsync();
        await s.SelectedAsync("saber", 1);
        var strip = s.Named<Border>("TagDetail");
        var (list, height) = (s.List.Bounds.Height, strip.Bounds.Height);
        var seen = new List<(double List, double Strip)>();
        void Note(object? sender, EventArgs e) => seen.Add((s.List.Bounds.Height, strip.Bounds.Height));
        s.Window.LayoutUpdated += Note;

        await s.SelectedAsync("rin", 1);
        await s.SelectedAsync("saber", 1);

        s.Window.LayoutUpdated -= Note;
        Assert.NotEmpty(seen);
        Assert.All(seen, at => Assert.Equal((list, height), at));
    }

    [AvaloniaFact]
    public async Task A_rule_of_the_tag_before_cannot_be_removed_while_the_next_is_read()
    {
        await using var s = await Open.CreateAsync();
        await s.SelectedAsync("saber", 1);
        var detail = s.Fixture.Tags.Detail;
        var old = detail.Rules.Single();
        var (saber, rin) = (s.Fixture.Tags.Rows.IdAt(s.Row("saber")), s.Fixture.Tags.Rows.IdAt(s.Row("rin")));

        detail.Show([rin]);
        Assert.Same(old, detail.Rules.Single());   // still there, so that the strip does not jump
        old.Remove.Execute(null);

        await s.Fixture.Tags.Actions.Running;
        detail.Show([saber]);
        await detail.Idle;
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(old.Rule, Assert.Single(detail.Rules).Rule);
    }

    [AvaloniaFact]
    public async Task The_strip_of_a_tag_without_rules_after_one_with_them_says_so_and_has_no_chip()
    {
        await using var s = await Open.CreateAsync();
        await s.SelectedAsync("saber", 1);

        await s.SelectedAsync("sky", 0);

        Assert.True(s.Fixture.Tags.Detail.HasNoRules);
        Assert.Empty(s.Named<ItemsControl>("RuleList").GetVisualDescendants().OfType<TagChip>());
    }
}
