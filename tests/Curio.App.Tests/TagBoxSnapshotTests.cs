using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Curio.App.Services;
using Curio.App.ViewModels;
using Curio.App.Views;
using Curio.Core.Tags;
using Xunit;

namespace Curio.App.Tests;

public class TagBoxSnapshotTests
{
    [AvaloniaTheory]
    [InlineData("dark")]
    [InlineData("light")]
    public void Tag_suggestions(string variant)
    {
        var folder = Directory.CreateTempSubdirectory("curio-tagbox").FullName;
        var source = new FakeTagSource()
            .Add("sab", "character", 1204)
            .Add("saber_alter_with_a_very_long_tag_name_that_cannot_fit", "character", 87)
            .Add("sabaku_no_gaara", "series", 12)
            .Add("sab_セイバー・オルタ", "artist", 3)
            .Add("sabbath", files: 1);
        source.Closest["saber"] = new TagRef("character", "sab");
        var vm = new TagBoxViewModel(source, SearchTestSupport.Ui(AvaloniaUiDispatcher.Instance, folder), (_, _) => Task.CompletedTask);
        var view = new TagBox { DataContext = vm };
        var window = new Window
        {
            Width = 300, Height = 260, Content = view,
            RequestedThemeVariant = variant == "dark" ? ThemeVariant.Dark : ThemeVariant.Light,
        };
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            view.FindControl<TextBox>("TagText")!.Focus();
            window.KeyTextInput("sab");
            Dispatcher.UIThread.RunJobs();
            vm.Next();
            vm.Next();
            Dispatcher.UIThread.RunJobs();

            var items = window.GetVisualDescendants().OfType<ListBoxItem>().ToList();
            Assert.Equal(5, items.Count);
            Assert.All(items, i => Assert.InRange(i.Bounds.Width, 1, 300));
            Snapshots.Capture(window, $"tag-suggestions-{variant}");

            window.KeyTextInput("er");
            Dispatcher.UIThread.RunJobs();
            Snapshots.Capture(window, $"tag-suggestions-new-{variant}");
        }
        finally
        {
            window.Close();
            Directory.Delete(folder, true);
        }
    }
}
