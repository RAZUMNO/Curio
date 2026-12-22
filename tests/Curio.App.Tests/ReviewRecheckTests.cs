using Avalonia.Headless.XUnit;
using Curio.App.Resources;
using Curio.App.ViewModels;

namespace Curio.App.Tests;

/// <summary>What Skip and Discard look at right before they delete a held copy (ts-ahp.13).</summary>
public class ReviewRecheckTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static FakeDialogService Dialogs(ReviewFixture f) => (FakeDialogService)f.Ui.Dialogs;

    // Same size, other bytes: flips the last byte.
    private static void Alter(string path)
    {
        var bytes = File.ReadAllBytes(path);
        bytes[^1] ^= 0xFF;
        File.WriteAllBytes(path, bytes);
    }

    [AvaloniaFact]
    public async Task An_original_of_the_same_size_but_other_bytes_is_not_in_place()
    {
        await using var f = await ReviewFixture.CreateAsync();
        await f.NearMatchAsync();
        var vm = await f.PanelAsync();
        Alter(f.Src("small.jpg"));
        Dialogs(f).ConfirmAnswer = false;
        vm.Selection.Select(0);

        await vm.SkipCommand.ExecuteAsync(null);

        Assert.Single(Dialogs(f).Confirms);
        Assert.Equal(1, f.StagedFiles);
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_original_that_changes_after_the_check_keeps_the_copy_with_a_message(bool deleted)
    {
        await using var f = await ReviewFixture.CreateAsync();
        await f.NearMatchAsync();
        var vm = await f.PanelAsync();
        vm.Acting = _ =>
        {
            if (deleted) File.Delete(f.Src("small.jpg"));
            else Alter(f.Src("small.jpg"));
        };
        vm.Selection.Select(0);

        await vm.SkipCommand.ExecuteAsync(null);

        Assert.Empty(Dialogs(f).Confirms);
        Assert.Equal(1, f.StagedFiles);
        Assert.Equal(Strings.ReviewOriginalChanged, Assert.Single(vm.Items).Problem);
    }

    [AvaloniaFact]
    public async Task A_second_action_looks_only_after_the_first_has_finished()
    {
        await using var f = await ReviewFixture.CreateAsync();
        await f.NearMatchAsync();
        await f.PreviouslyDeletedAsync();
        var vm = await f.PanelAsync();
        File.Delete(f.Src("small.jpg"));
        File.Delete(f.Src("gone.png"));
        using var release = new ManualResetEventSlim();
        var acting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        vm.Acting = _ =>
        {
            acting.TrySetResult();
            Assert.True(release.Wait(TimeSpan.FromSeconds(30)));
        };
        Dialogs(f).ConfirmAnswer = true;
        vm.Selection.Select(0);
        var first = vm.SkipCommand.ExecuteAsync(null);
        await acting.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        vm.Selection.Clear();
        vm.Selection.Select(1);
        var second = vm.SkipCommand.ExecuteAsync(null);
        for (var i = 0; i < 20; i++)
        {
            await Task.Delay(20, Ct);
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        }

        Assert.Single(Dialogs(f).Confirms);

        release.Set();
        await Task.WhenAll(first, second);
        Assert.Equal(2, Dialogs(f).Confirms.Count);
        Assert.Empty(vm.Items);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Discard_beside_a_damaged_library_copy_says_what_it_did(bool heldDamagedToo)
    {
        await using var f = await ReviewFixture.CreateAsync();
        await f.InTrashAsync();
        var vm = await f.PanelAsync();
        Alter(Assert.Single(Directory.GetFiles(f.Host.Session.Layout.TrashDir)));
        if (heldDamagedToo) Alter(Assert.Single(Directory.GetFiles(f.Host.Session.Layout.StagingDir)));
        vm.Selection.Select(0);

        await vm.DiscardCommand.ExecuteAsync(null);

        var name = string.Format(System.Globalization.CultureInfo.CurrentCulture, Strings.ReviewLibraryCopyRepaired, "binned.png");
        if (heldDamagedToo)
        {
            Assert.Equal(Strings.ReviewLibraryCopyKept, Assert.Single(vm.Items).Problem);
            Assert.Equal(1, f.StagedFiles);
        }
        else
        {
            Assert.Empty(vm.Items);
            Assert.Contains(f.Toasts.Shown, t => t.Text == name);
        }
    }

    [AvaloniaFact]
    public async Task Skip_with_the_drive_away_keeps_the_item_and_says_so()
    {
        await using var f = await ReviewFixture.CreateAsync();
        await f.NearMatchAsync();
        var vm = await f.PanelAsync();
        var root = f.Host.Session.Layout.FilesRoot;
        Directory.Move(root, root + "-unplugged");
        vm.Selection.Select(0);

        await vm.SkipCommand.ExecuteAsync(null);

        Assert.Single(vm.Items);
        Assert.Equal(["1"], f.Rows("SELECT count(*) FROM import_review"));
        Assert.Contains(f.Toasts.Shown, t => t.Text == Strings.ToastFilesUnavailable);
    }
}
