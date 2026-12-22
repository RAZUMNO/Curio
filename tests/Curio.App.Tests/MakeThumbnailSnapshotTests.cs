using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Curio.App.Services;
using Curio.App.ViewModels;
using Curio.App.Views;
using Curio.Core.Import;

namespace Curio.App.Tests;

public class MakeThumbnailSnapshotTests
{
    [AvaloniaFact]
    public async Task Make_thumbnail()
    {
        await using var f = await CheckFixture.CreateAsync();
        var path = Path.Combine(f.Tmp, "in", "rgb.gif");
        await File.WriteAllBytesAsync(path, MakeThumbnailViewModelTests.Gif(), TestContext.Current.CancellationToken);
        var outcome = await f.Host.Pipeline.ImportAsync(new ImportRequest(path, "rgb.gif", false), TestContext.Current.CancellationToken);
        var ui = f.Ui with { Dispatcher = AvaloniaUiDispatcher.Instance };
        var vm = new MakeThumbnailViewModel(f.Host, ui, outcome.FileId!.Value);
        var window = new MakeThumbnailWindow { DataContext = vm };
        window.Show();
        try
        {
            await SearchTestSupport.UntilAsync(() => { Dispatcher.UIThread.RunJobs(); return vm.Preview is not null; }, "the preview");
            vm.Position = 1;
            await SearchTestSupport.UntilAsync(() => { Dispatcher.UIThread.RunJobs(); return vm.UseCommand.CanExecute(null); }, "the second frame");
            Dispatcher.UIThread.RunJobs();

            var rendered = Snapshots.Capture(window, "make-thumbnail");

            Assert.True(Snapshots.DistinctColors(rendered) >= 4);
        }
        finally
        {
            window.Close();
            await vm.CloseAsync();
        }
    }
}
