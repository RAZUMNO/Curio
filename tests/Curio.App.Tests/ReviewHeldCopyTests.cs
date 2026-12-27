using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Curio.App.ViewModels;
using Curio.App.Views;
using Curio.Core.Thumbs;

namespace Curio.App.Tests;

/// <summary>
/// A held copy an action moves or deletes is not open for a picture: not for the newcomer it belongs to, nor for one that
/// looks like it. Nor is anything read for a Review tab that is out of sight.
/// </summary>
public class ReviewHeldCopyTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(30);

    /// <summary>A, B and C wait; C looks like B, which waits here too.</summary>
    private sealed class Held : IAsyncDisposable
    {
        private readonly List<string> _read = [];

        public required ReviewFixture Fixture { get; init; }
        public required ImportReviewViewModel Panel { get; init; }

        public ReviewItemViewModel A => Item("a.png");
        public ReviewItemViewModel B => Item("b.png");
        public ReviewItemViewModel C => Item("c.jpg");

        private ReviewItemViewModel Item(string name) => Panel.Items.Single(i => i.Name == name);

        public static async Task<Held> CreateAsync()
        {
            var f = await ReviewFixture.CreateAsync();
            await f.PreviouslyDeletedAsync("a.png", 41);
            await f.PreviouslyDeletedAsync("b.png", 21);
            await f.NearMatchAsync("c.jpg", 11);
            await f.Host.Session.Db.Writer.RunAsync((c, tx) =>
            {
                using var cmd = c.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = "UPDATE import_review SET match_file_id = NULL, "
                    + "match_hash = (SELECT sha256 FROM import_review WHERE arrival_name = 'b.png') WHERE arrival_name = 'c.jpg'";
                return cmd.ExecuteNonQuery();
            }, Ct);
            var held = new Held { Fixture = f, Panel = await f.PanelAsync() };
            held.Panel.RenderStaged = (path, _, _, _) =>
            {
                lock (held._read) held._read.Add(Path.GetFileName(path));
                return Task.FromResult<EncodedThumb?>(null);
            };
            held.Panel.MatchThumb = (_, _) => Task.FromResult<EncodedThumb?>(null);
            held.Panel.Comparing = true;
            Assert.Equal(ReviewMatchKind.Held, held.C.Entry.Match.Kind);
            Assert.Equal(held.B.Id, held.C.Entry.Match.Staged!.Id);
            return held;
        }

        public string[] Read()
        {
            lock (_read) return [.. _read];
        }

        public void Forget()
        {
            lock (_read) _read.Clear();
        }

        public void Select(ReviewItemViewModel item)
        {
            Panel.Selection.Clear();
            Panel.Selection.Select(Panel.Items.IndexOf(item));
        }

        public ValueTask DisposeAsync() => Fixture.DisposeAsync();
    }

    /// <summary>Holds the action of one item until the test lets it go.</summary>
    private sealed class Hold : IDisposable
    {
        private readonly ManualResetEventSlim _started = new();
        private readonly ManualResetEventSlim _release = new();

        public Hold(ImportReviewViewModel panel, long id) => panel.Acting = acting =>
        {
            if (acting != id) return;
            _started.Set();
            _release.Wait(Wait);
        };

        /// <summary>Runs the UI's jobs meanwhile: the action waits for pictures that are shown on it.</summary>
        public async Task StartedAsync()
        {
            var start = Environment.TickCount64;
            while (!_started.IsSet)
            {
                Dispatcher.UIThread.RunJobs();
                Assert.True(Environment.TickCount64 - start < 30_000, "the action did not start");
                await Task.Delay(5, Ct);
            }
        }

        public void Release() => _release.Set();

        public void Dispose() => _release.Set();
    }

    [AvaloniaFact]
    public async Task A_look_alike_of_an_item_being_worked_on_does_not_read_its_held_copy()
    {
        await using var held = await Held.CreateAsync();
        var (b, c) = (held.B, held.C);
        var staged = b.Entry.Item.StagedName;
        using var hold = new Hold(held.Panel, b.Id);
        held.Select(b);
        var action = held.Panel.SkipCommand.ExecuteAsync(null);
        await hold.StartedAsync();
        held.Forget();

        held.Select(c);

        Assert.Null(c.Comparison);
        Assert.False(held.Panel.PeekCommand.CanExecute(null));
        Assert.DoesNotContain(staged, held.Read());
        hold.Release();
        await action;
        Assert.NotNull(c.Comparison);
        Assert.Equal(ReviewMatchKind.Skipped, c.Entry.Match.Kind);
        await c.Comparison.Peek.Loaded;
        Assert.DoesNotContain(staged, held.Read());
    }

    [AvaloniaFact]
    public async Task The_same_while_that_item_waits_behind_another()
    {
        await using var held = await Held.CreateAsync();
        var (a, b, c) = (held.A, held.B, held.C);
        var staged = b.Entry.Item.StagedName;
        using var hold = new Hold(held.Panel, a.Id);
        held.Select(a);
        var first = held.Panel.SkipCommand.ExecuteAsync(null);
        await hold.StartedAsync();
        held.Select(c);
        Assert.NotNull(c.Comparison);   // nothing has B yet
        await c.Comparison.Peek.Loaded;

        held.Select(b);
        var second = held.Panel.ImportAnywayCommand.ExecuteAsync(null);
        held.Forget();
        held.Select(c);

        Assert.Null(c.Comparison);
        Assert.False(held.Panel.PeekCommand.CanExecute(null));
        Assert.Empty(held.Read());
        hold.Release();
        await first;
        await second;
        Assert.NotNull(c.Comparison);
        Assert.Equal(ReviewMatchKind.File, c.Entry.Match.Kind);
        Assert.DoesNotContain(staged, held.Read());
    }

    [AvaloniaFact]
    public async Task An_action_waits_for_a_replaced_peek_that_is_still_reading()
    {
        await using var held = await Held.CreateAsync();
        var (b, c) = (held.B, held.C);
        held.Panel.Comparing = false;
        var reading = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var opened = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        held.Panel.RenderStaged = async (path, _, _, _) =>
        {
            if (Path.GetFileName(path) != b.Entry.Item.StagedName) return null;
            opened.TrySetResult();
            await reading.Task;   // a read that does not stop at once
            return null;
        };
        var acted = false;
        held.Panel.Acting = _ => acted = true;
        ReviewPeekViewModel? peek = null;
        held.Panel.PeekRequested += p => peek = p;
        held.Select(c);
        held.Panel.PeekCommand.Execute(null);
        await opened.Task.WaitAsync(Wait, Ct);
        peek!.Close();

        held.Select(b);
        var action = held.Panel.SkipCommand.ExecuteAsync(null);
        for (var i = 0; i < 100; i++)
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(5, Ct);
        }

        var early = acted;
        reading.SetResult();   // before asserting: closing waits for the read
        Assert.False(early, "the held copy was still being read");
        await action;
        Assert.True(acted);
    }

    [AvaloniaFact]
    public async Task A_Review_tab_out_of_sight_lets_the_pictures_go_and_reads_none()
    {
        App.Themes.Apply("curio", Curio.App.Themes.ThemeMode.System);
        await using var f = await FolderFixture.OpenAsync(1);
        var review = f.Page.Review!;
        foreach (var (name, seed) in new[] { ("one.png", 11), ("two.png", 12) })
        {
            var path = PanelSnapshots.Picture(f, name, seed);
            await f.Host.Pipeline.ImportAsync(new(path, name, false), Ct);
            var half = PanelSnapshots.Picture(f, "half_" + name.Replace(".png", ".jpg", StringComparison.Ordinal), seed, 0.5);
            await f.Host.Pipeline.ImportAsync(new(half, Path.GetFileName(half), false), Ct);
        }

        var reads = 0;
        review.RenderStaged = (_, _, _, _) =>
        {
            Interlocked.Increment(ref reads);
            return Task.FromResult<EncodedThumb?>(null);
        };
        review.MatchThumb = (_, _) => Task.FromResult<EncodedThumb?>(null);
        f.Page.RightPane.Open(RightPaneTab.Review);
        await review.RefreshAsync();
        await f.UntilAsync(() => review.Items.Count >= 2, "the held files");
        review.Selection.Select(0);
        Dispatcher.UIThread.RunJobs();
        var shown = review.Items[0].Comparison;
        Assert.NotNull(shown);
        await shown.Peek.Loaded;
        var closed = false;
        shown.Peek.Closed += () => closed = true;

        f.Page.RightPane.ShowInfo();
        Dispatcher.UIThread.RunJobs();

        Assert.True(closed);
        Assert.Null(review.Items[0].Comparison);
        var before = reads;
        review.Selection.Clear();
        review.Selection.Select(1);
        Dispatcher.UIThread.RunJobs();
        Assert.Null(review.Items[1].Comparison);
        Assert.Equal(before, reads);

        f.Page.RightPane.Open(RightPaneTab.Review);
        Dispatcher.UIThread.RunJobs();
        Assert.NotNull(review.Items[1].Comparison);

        // A narrow window's right side, closed over the grid.
        f.Window.Width = 960;
        await f.UntilAsync(() => f.Page.RightPane.IsOverlay, "the narrow layout");
        await f.UntilAsync(() => review.Items[1].Comparison is null, "the pictures to go");
        f.Page.RightPane.Open(RightPaneTab.Review);
        Dispatcher.UIThread.RunJobs();
        Assert.NotNull(review.Items[1].Comparison);
    }

    [AvaloniaFact]
    public async Task A_screen_reader_hears_which_facts_differ()
    {
        await using var f = await ReviewFixture.CreateAsync();
        await f.NearMatchAsync();
        var vm = await f.PanelAsync();
        vm.RenderStaged = (_, _, _, _) => Task.FromResult<EncodedThumb?>(null);
        vm.MatchThumb = (_, _) => Task.FromResult<EncodedThumb?>(null);
        var panel = new ImportReviewPanel { DataContext = vm };
        var window = new Window { Width = 300, Height = 800, Content = panel };
        window.Show();
        try
        {
            vm.Selection.Select(0);
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            var comparison = vm.Items[0].Comparison!;
            var said = panel.GetVisualDescendants().OfType<Grid>().Single(g => g.Name == "Compare").Children.OfType<TextBlock>()
                .Where(t => Grid.GetRow(t) >= 2)
                .Select(t => ControlAutomationPeer.CreatePeerForElement(t).GetName()).ToList();

            Assert.Equal(
            [
                $"Name {comparison.NewName}, differs", $"Name {comparison.MatchName}, differs",
                $"Size {comparison.NewSize}, differs", $"Size {comparison.MatchSize}, differs",
                $"Dimensions {comparison.NewDimensions}, differs", $"Dimensions {comparison.MatchDimensions}, differs",
            ], said);
        }
        finally
        {
            window.Close();
        }
    }
}
