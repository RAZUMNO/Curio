using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Curio.App.Resources;
using Curio.App.ViewModels;
using Curio.App.Views;

namespace Curio.App.Tests;

public class SearchSnapshotTests
{
    [AvaloniaFact]
    public void Search_bar_chips()
    {
        var bar = new SearchBarViewModel(ImmediateUiDispatcher.Instance) { Text = "type:image widht:>100 cat" };
        var window = new Window { Width = 720, Height = 180, Content = new SearchBar { DataContext = bar } };
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();

            var texts = window.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text).ToList();
            Assert.Contains("type:image", texts);
            Assert.Contains("widht:>100", texts);
            Assert.Contains(Strings.SearchErrorUnknownPredicate + Environment.NewLine + Strings.SearchBareWordHint, texts);
            Assert.Contains(window.GetVisualDescendants().OfType<Control>(), c => ToolTip.GetTip(c) as string == Strings.SearchErrorUnknownPredicate);
            var frame = Snapshots.Capture(window, "search-bar-chips");
            Assert.True(Snapshots.DistinctColors(frame) >= 4);
        }
        finally
        {
            bar.Close();
            window.Close();
        }
    }

    [AvaloniaFact]
    public void Enter_in_the_search_box_searches_at_once()
    {
        var delay = new ManualDelay();
        var requests = new List<Curio.Core.Search.SearchRequest>();
        var bar = new SearchBarViewModel(ImmediateUiDispatcher.Instance, delay.Delay);
        bar.SearchRequested += requests.Add;
        var view = new SearchBar { DataContext = bar };
        var window = new Window { Width = 720, Height = 180, Content = view };
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            view.FindControl<TextBox>("SearchText")!.Focus();
            window.KeyTextInput("type:video");
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("type:video", bar.Text);
            Assert.Empty(requests);

            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            Dispatcher.UIThread.RunJobs();

            Assert.Single(requests);
        }
        finally
        {
            bar.Close();
            window.Close();
        }
    }
}
