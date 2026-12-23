using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Curio.App.Resources;
using Curio.App.Services;
using Curio.App.ViewModels;
using Curio.App.Views;
using Curio.Core.Folders;
using Curio.Core.Import;
using Curio.Data.Import;
using Curio.Data.Tests;
using Xunit;

namespace Curio.App.Tests;

/// <summary>The folder choices of an import: "Recreate folders in Curio" and "Put into &lt;folder&gt;".</summary>
public class ImportOptionsTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static AppSettingsStore Settings(TempDir tmp) => new(Path.Combine(tmp.Path, "settings.json"));

    private static ImportScan Found(bool folders) => new(["/a.png"], 0, 0, new Dictionary<Core.Files.RecycleVolumeState, int>())
    {
        HasFolders = folders,
        Places = [null],
    };

    [Fact]
    public void Recreate_is_offered_for_folders_on_by_default_and_remembered_when_confirmed()
    {
        using var tmp = new TempDir();
        var store = Settings(tmp);
        var files = new ImportOptionsViewModel(store);
        files.Complete(Found(folders: false));
        Assert.False(files.OffersRecreate);

        var vm = new ImportOptionsViewModel(store);
        Assert.False(vm.OffersRecreate);   // not before the scan knows
        vm.Complete(Found(folders: true));
        Assert.True(vm.OffersRecreate);
        Assert.True(vm.RecreateFolders);

        vm.RecreateFolders = false;
        Assert.True(store.Load().RecreateFolders);   // nothing is saved before the dialog is accepted
        vm.Remember();
        Assert.False(store.Load().RecreateFolders);
        Assert.False(new ImportOptionsViewModel(store).RecreateFolders);
    }

    [Fact]
    public void Settings_without_the_entry_recreate_folders()
    {
        using var tmp = new TempDir();
        File.WriteAllText(Path.Combine(tmp.Path, "settings.json"), "{}");
        Assert.True(Settings(tmp).Load().RecreateFolders);
    }

    [Fact]
    public void Put_into_is_offered_ticked_only_while_a_folder_is_open()
    {
        using var tmp = new TempDir();
        var none = new ImportOptionsViewModel(Settings(tmp));
        Assert.False(none.OffersPutInto);
        Assert.False(none.PutInto);

        var vm = new ImportOptionsViewModel(Settings(tmp), new FolderNode(7, null, "My_art", "my_art", 0));
        Assert.True(vm.OffersPutInto);
        Assert.True(vm.PutInto);
        Assert.Equal("Put into My_art", vm.PutIntoText);
        Assert.Equal(7, vm.Into);
        vm.PutInto = false;
        Assert.Null(vm.Into);
        vm.Complete(Found(folders: false));
        vm.Remember();
        Assert.True(new ImportOptionsViewModel(Settings(tmp), new FolderNode(7, null, "a", "a", 0)).PutInto);   // not remembered
    }

    [AvaloniaTheory]
    [InlineData("dark")]
    [InlineData("light")]
    public async Task The_dialog_shows_both_choices(string variant)
    {
        using var tmp = new TempDir();
        var vm = new ImportOptionsViewModel(Settings(tmp), new FolderNode(1, null, "My_Fate", "my_fate", 0));
        var owner = new Window();
        owner.Show();
        var dialog = new ImportOptionsDialog
        {
            DataContext = vm,
            RequestedThemeVariant = variant == "dark" ? Avalonia.Styling.ThemeVariant.Dark : Avalonia.Styling.ThemeVariant.Light,
        };
        var result = dialog.ShowDialog<bool>(owner);
        Dispatcher.UIThread.RunJobs();
        var recreate = dialog.FindControl<CheckBox>("RecreateFoldersBox")!;
        var into = dialog.FindControl<CheckBox>("PutIntoBox")!;
        Assert.False(recreate.IsVisible);
        Assert.True(into.IsVisible);
        Assert.True(into.IsChecked);
        // A text block, so that an underscore in a name is not taken as an access key.
        Assert.Equal("Put into My_Fate", Assert.IsType<TextBlock>(into.Content).Text);

        vm.Complete(Found(folders: true));
        Dispatcher.UIThread.RunJobs();
        Assert.True(recreate.IsVisible);
        Assert.True(recreate.IsChecked);
        recreate.IsChecked = false;
        Assert.False(vm.RecreateFolders);
        recreate.IsChecked = true;
        Snapshots.Capture(dialog, variant == "dark" ? "import-options-folders" : "import-options-folders-light");
        dialog.Close();
        await result;
        owner.Close();
    }

    private sealed class Opened : IAsyncDisposable
    {
        public ImportFixture F { get; } = new(AvaloniaUiDispatcher.Instance);

        public async ValueTask DisposeAsync()
        {
            var closing = F.DisposeAsync().AsTask();
            await SearchTestSupport.UntilAsync(() =>
            {
                Dispatcher.UIThread.RunJobs();
                return closing.IsCompleted;
            });
            await closing;
        }
    }

    private static async Task<T> PumpAsync<T>(Task<T> task)
    {
        await PumpAsync((Task)task);
        return await task;
    }

    private static async Task PumpAsync(Task task)
    {
        await SearchTestSupport.UntilAsync(() =>
        {
            Dispatcher.UIThread.RunJobs();
            return task.IsCompleted;
        });
        await task;
    }

    private static async Task<Opened> OpenAsync()
    {
        var opened = new Opened();
        await PumpAsync(opened.F.OpenAsync());
        return opened;
    }

    // src/Art/Fate/a.png, src/Art/top.png and src/loose.png
    private static (string Art, string Loose) Sources(ImportFixture f)
    {
        f.Write("Art/Fate/a.png");
        f.Write("Art/top.png");
        return (Path.Combine(f.Source, "Art"), f.Write("loose.png"));
    }

    private static async Task<Dictionary<string, FolderTarget?>> TargetsAsync(ImportFixture f) =>
        Assert.Single(await PumpAsync(f.BatchesAsync())).ToDictionary(p => p.ArrivalName, p => p.Folder);

    private static void Accept(ImportFixture f, Action<ImportOptionsViewModel>? change = null) => f.Dialogs.ImportDialog = async vm =>
    {
        await vm.ScanFinished;
        change?.Invoke(vm);
        return true;
    };

    private static FolderTarget Below(long? parent, params string[] path) => new(parent, path);

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Recreate_decides_whether_folders_are_made(bool recreate)
    {
        await using var o = await OpenAsync();
        var (art, loose) = Sources(o.F);
        Accept(o.F, vm => vm.RecreateFolders = recreate);

        await PumpAsync(o.F.Import.ImportPathsAsync([art, loose]));

        var targets = await TargetsAsync(o.F);
        Assert.Equal(recreate ? Below(null, "Art", "Fate") : null, targets["a.png"]);
        Assert.Equal(recreate ? Below(null, "Art") : null, targets["top.png"]);
        Assert.Null(targets["loose.png"]);
        Assert.Equal(recreate, o.F.Settings.Load().RecreateFolders);
    }

    private static async Task<long> OpenFolderAsync(ImportFixture f, string name)
    {
        var folder = (await PumpAsync(f.Page.Host!.Folders.CreateAsync(null, name, Ct))).Folder!.Value;
        await SearchTestSupport.UntilAsync(() =>
        {
            Dispatcher.UIThread.RunJobs();
            return f.Page.Folders!.Rows.Any(r => r.Id == folder);
        });
        f.Page.Folders!.Open(f.Page.Folders.Rows.Single(r => r.Id == folder));
        Assert.Equal(folder, f.Page.Search!.Folder!.Folder);
        return folder;
    }

    [AvaloniaTheory]
    [InlineData("paste", true, true)]
    [InlineData("drop", true, false)]
    [InlineData("add folder", false, true)]
    [InlineData("drop", false, false)]
    public async Task Put_into_the_open_folder(string way, bool putInto, bool recreate)
    {
        await using var o = await OpenAsync();
        var (art, loose) = Sources(o.F);
        var fate = await OpenFolderAsync(o.F, "Saber");
        var offered = "";
        Accept(o.F, vm =>
        {
            offered = vm.PutIntoText;
            (vm.PutInto, vm.RecreateFolders) = (putInto, recreate);
        });

        if (way == "paste")
        {
            o.F.Clipboard.Files = [art, loose];
            await PumpAsync(o.F.Import.PasteCommand.ExecuteAsync(null));
        }
        else if (way == "drop")
        {
            await PumpAsync(o.F.Import.ImportPathsAsync([art, loose]));
        }
        else
        {
            o.F.Dialogs.FolderAnswers.Enqueue(art);
            await PumpAsync(o.F.Import.AddFolderCommand.ExecuteAsync(null));
        }

        Assert.Equal("Put into Saber", offered);
        var targets = await TargetsAsync(o.F);
        long? into = putInto ? fate : null;
        FolderTarget? Expected(params string[] path) => recreate ? Below(into, path) : into is null ? null : Below(into);
        Assert.Equal(Expected("Art", "Fate"), targets["a.png"]);
        Assert.Equal(Expected("Art"), targets["top.png"]);
        if (way != "add folder") Assert.Equal(into is null ? null : Below(into), targets["loose.png"]);
    }

    [AvaloniaFact]
    public async Task A_folder_deleted_while_the_dialog_is_open_is_left_to_the_import()
    {
        await using var o = await OpenAsync();
        var (art, _) = Sources(o.F);
        var folder = await OpenFolderAsync(o.F, "Gone");
        o.F.Dialogs.ImportDialog = async vm =>
        {
            await vm.ScanFinished;
            await o.F.Page.Host!.Folders.DeleteAsync(folder, Ct);
            return true;
        };

        await PumpAsync(o.F.Import.ImportPathsAsync([art]));

        // The job keeps the parent's id: the import makes the path at the top when it is gone (Task 9).
        Assert.Equal(Below(folder, "Art", "Fate"), (await TargetsAsync(o.F))["a.png"]);
        Assert.Empty(o.F.Toasts.Shown);
    }

    [AvaloniaFact]
    public async Task Import_review_says_where_a_held_file_goes()
    {
        await using var f = await ReviewFixture.CreateAsync();
        var art = (await f.Host.Folders.CreateAsync(null, "Art", Ct)).Folder!.Value;
        using (var img = ReviewFixture.Photo(400, 300, 5))
        {
            img.WriteToFile(f.Src("orig.png"));
            using var half = img.Resize(0.5);
            half.WriteToFile(f.Src("small.jpg"));
            using var third = img.Resize(0.4);
            third.WriteToFile(f.Src("smaller.jpg"));
        }

        Assert.Equal(ImportOutcomeKind.Imported, (await f.ImportAsync(f.Src("orig.png"))).Kind);
        foreach (var (name, target) in new[] { ("small.jpg", Below(art, "Fate")), ("smaller.jpg", (FolderTarget?)null) })
        {
            var held = await f.Host.Pipeline.ImportAsync(new ImportRequest(f.Src(name), name, false, Folder: target), Ct);
            Assert.Equal(ImportOutcomeKind.HeldForReview, held.Kind);
        }

        var panel = new ImportReviewViewModel(f.Host, f.Ui);
        await PumpAsync(panel.RefreshAsync());

        var item = panel.Items.Single(i => i.Name == "small.jpg");
        Assert.Equal("Goes to Art/Fate", item.Place);
        Assert.Contains("Goes to Art/Fate", item.AccessibleName, StringComparison.Ordinal);
        var other = panel.Items.Single(i => i.Name == "smaller.jpg");
        Assert.Null(other.Place);
        Assert.False(other.HasPlace);
        await PumpAsync(panel.CloseAsync());
    }

    [AvaloniaFact]
    public async Task Import_review_names_a_renamed_folder_by_its_present_name()
    {
        await using var f = await ReviewFixture.CreateAsync();
        var art = (await f.Host.Folders.CreateAsync(null, "Art", Ct)).Folder!.Value;
        using (var img = ReviewFixture.Photo(400, 300, 5))
        {
            img.WriteToFile(f.Src("orig.png"));
            using var half = img.Resize(0.5);
            half.WriteToFile(f.Src("small.jpg"));
        }

        Assert.Equal(ImportOutcomeKind.Imported, (await f.ImportAsync(f.Src("orig.png"))).Kind);
        var held = await f.Host.Pipeline.ImportAsync(
            new ImportRequest(f.Src("small.jpg"), "small.jpg", false, Folder: Below(null, "Art", "Fate")), Ct);
        Assert.Equal(ImportOutcomeKind.HeldForReview, held.Kind);
        Assert.Null((await f.Host.Folders.RenameAsync(art, "Pictures", Ct)).Refusal);

        var panel = new ImportReviewViewModel(f.Host, f.Ui);
        await PumpAsync(panel.RefreshAsync());

        Assert.Equal("Goes to Pictures/Fate", Assert.Single(panel.Items).Place);
        await PumpAsync(panel.CloseAsync());
    }

    [Fact]
    public void Places_of_a_held_file_are_named_from_the_tree()
    {
        var tree = new Core.Folders.FolderTree([new FolderNode(1, null, "Art", "art", 0), new FolderNode(2, 1, "Fate", "fate", 0)]);
        Assert.Equal("Art/Fate/Saber", ReviewItemViewModel.PlaceOf([Below(2, "Saber")], tree));
        Assert.Equal("Art/Fate, Photos", ReviewItemViewModel.PlaceOf([Below(2), Below(null, "Photos")], tree));
        Assert.Equal("Saber", ReviewItemViewModel.PlaceOf([Below(9, "Saber")], tree));   // its parent is gone: at the top
        Assert.Null(ReviewItemViewModel.PlaceOf([Below(9)], tree));
        Assert.Null(ReviewItemViewModel.PlaceOf([], tree));
    }
}
