using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Curio.App.Controls;
using Curio.App.ViewModels;
using Curio.App.Views;

namespace Curio.App.Tests;

/// <summary>No step of putting chips up or taking them down holds the UI thread long.</summary>
public class TagPanelStepsTests
{
    /// <summary>The panel alone; what its view model posts runs only when the test says.</summary>
    private sealed class Stepped : IAsyncDisposable
    {
        public required TagFixture Fixture { get; init; }
        public required TagPanelViewModel Panel { get; init; }
        public required TagPanel View { get; init; }
        public required Window Window { get; init; }
        public QueuedUiDispatcher Queue { get; init; } = null!;

        public static async Task<Stepped> CreateAsync()
        {
            var f = await TagFixture.OpenAsync(2);
            await f.GiveAsync([f.Files[0]], [.. Enumerable.Range(0, 200).Select(i => TagFixture.Tag($"tag{i:0000}"))]);
            await f.GiveAsync([f.Files[1]], TagFixture.Tag("other"));
            var queue = new QueuedUiDispatcher();
            var panel = new TagPanelViewModel(f.Host, f.Ui with { Dispatcher = queue }, f.Edits);
            var view = new TagPanel { DataContext = panel };
            var window = new Window { Width = 284, Height = 900, Content = new ScrollViewer { Content = view } };
            window.Show();
            return new Stepped { Fixture = f, Panel = panel, View = view, Window = window, Queue = queue };
        }

        public void Settle()
        {
            Dispatcher.UIThread.RunJobs();
            Window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
        }

        /// <summary>Shows a file and waits for the reading's answer, which stays in the queue.</summary>
        public async Task ReadAsync(int file)
        {
            Panel.Show([Fixture.Files[file]], false);
            await Panel.Idle;
        }

        public void RunOne()
        {
            Queue.RunOne();
            Settle();
        }

        public void RunAll()
        {
            while (Queue.Count > 0) RunOne();
        }

        public List<TagChip> Made => [.. View.GetVisualDescendants().OfType<TagChip>()];

        public List<TagChip> Visible => [.. Made.Where(c => c.IsEffectivelyVisible)];

        public async ValueTask DisposeAsync()
        {
            Window.Close();
            await Panel.CloseAsync();
            await Fixture.DisposeAsync();
        }
    }

    [AvaloniaFact]
    public async Task Another_selection_hides_the_old_chips_at_once_and_takes_them_down_after()
    {
        await using var s = await Stepped.CreateAsync();
        await s.ReadAsync(0);
        s.RunAll();
        s.Panel.Groups[0].ShowMore.Execute(null);
        s.RunAll();
        Assert.Equal(200, s.Visible.Count);
        var name = s.Visible[0].GetVisualDescendants().OfType<Button>().Single(b => b.Name == "PART_Name");
        Assert.True(name.Focus(NavigationMethod.Directional));

        await s.ReadAsync(1);
        s.RunOne();   // the answer

        Assert.Equal(["other"], s.Visible.Select(c => c.Text));
        Assert.True(s.Made.Count > 1, "the old chips were all taken down in the step that showed the new one");
        var focused = s.Window.FocusManager!.GetFocusedElement() as Visual;
        Assert.False(focused is not null && s.View.IsVisualAncestorOf(focused), "the focus stayed on a chip that is gone");
        s.RunAll();
        Assert.Single(s.Made);
        Assert.Single(s.Panel.Lists);
    }

    [AvaloniaFact]
    public async Task A_step_ends_when_its_time_is_up()
    {
        await using var s = await Stepped.CreateAsync();
        var now = 0L;
        // Every look at the clock finds 10 ms gone.
        s.Panel.Clock = () => now += Stopwatch.Frequency / 100;
        await s.ReadAsync(0);
        s.RunOne();
        var first = s.Made.Count;
        Assert.Equal(39, first);   // what is seen at once comes whole: 40, the heading one of them

        s.RunOne();

        Assert.InRange(s.Made.Count - first, 1, 5);
        s.Panel.Groups[0].ShowMore.Execute(null);
        s.RunAll();
        Assert.Equal(200, s.Made.Count);
        await s.ReadAsync(1);
        s.RunOne();
        var up = s.Made.Count;
        s.RunOne();   // one step of taking down
        Assert.InRange(up - s.Made.Count, 1, 5);
        s.RunAll();
        Assert.Single(s.Made);
    }
}
