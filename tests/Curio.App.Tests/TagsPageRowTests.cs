using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Curio.App.ViewModels;
using Curio.App.Views;
using Xunit;

namespace Curio.App.Tests;

/// <summary>The rows of the Tags list are used again as it scrolls: they keep what they built and show the new tag.</summary>
public class TagsPageRowTests
{
    [AvaloniaFact]
    public async Task A_row_used_again_shows_its_own_tag_and_selection()
    {
        await using var f = await TagsPageFixture.OpenAsync();
        for (var i = 0; i < 200; i++) await f.TagAsync($"tag{i:000}");
        await f.ShowAsync();
        var view = new TagsPage { DataContext = f.Tags };
        var window = new Window { Width = 1000, Height = 600, Content = view };
        window.Show();
        await f.SettledAsync();
        var list = view.FindControl<ListBox>("TagList")!;
        var scroll = (ScrollViewer)list.Scroll!;
        f.Tags.Selection.Select(1);
        var built = new HashSet<TextBlock>();

        async Task ScrollAsync(double y)
        {
            scroll.Offset = new Vector(0, y);
            await f.SettledAsync();
            window.UpdateLayout();
            foreach (var c in list.GetRealizedContainers().Where(c => c.IsVisible))
            {
                var row = (TagRowViewModel)c.DataContext!;
                var name = c.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Classes.Contains("cellName"));
                built.Add(name);
                Assert.Equal(row.Name, name.Text);
                Assert.Equal(list.IndexFromContainer(c) == 1, ((ListBoxItem)c).IsSelected);
            }
        }

        foreach (var y in new[] { 0.0, 1600, 3200, 4800, 3200, 0 }) await ScrollAsync(y);

        Assert.True(built.Count < 80, $"{built.Count} rows built");
        window.Close();
    }

    [AvaloniaFact]
    public async Task Left_and_right_do_not_move_in_the_list()
    {
        await using var f = await TagsPageFixture.OpenAsync();
        for (var i = 0; i < 5; i++) await f.TagAsync($"tag{i}");
        await f.ShowAsync();
        var view = new TagsPage { DataContext = f.Tags };
        var window = new Window { Width = 1000, Height = 600, Content = view };
        window.Show();
        await f.SettledAsync();
        var list = view.FindControl<ListBox>("TagList")!;
        list.ContainerFromIndex(2)!.Focus(NavigationMethod.Tab);
        f.Tags.Selection.Select(2);

        foreach (var held in new[] { RawInputModifiers.None, RawInputModifiers.Control, RawInputModifiers.Shift })
        foreach (var key in new[] { PhysicalKey.ArrowLeft, PhysicalKey.ArrowRight })
        {
            window.KeyPressQwerty(key, held);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal([2], f.Tags.Selection.SelectedIndexes);
        }

        window.Close();
    }
}
