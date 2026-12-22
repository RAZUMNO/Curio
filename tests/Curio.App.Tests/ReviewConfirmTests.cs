using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Curio.App.Resources;
using Curio.App.Services;
using Curio.App.ViewModels;
using Curio.App.Views;
using Curio.Core.Import;

namespace Curio.App.Tests;

/// <summary>Skip and Discard ask before they delete a copy that may be the only one (T18-a).</summary>
public class ReviewConfirmTests
{
    private static string F(string format, params object[] args) => string.Format(System.Globalization.CultureInfo.CurrentCulture, format, args);

    private static FakeDialogService Dialogs(ReviewFixture f) => (FakeDialogService)f.Ui.Dialogs;

    private static void SelectAll(ImportReviewViewModel vm)
    {
        for (var i = 0; i < vm.Items.Count; i++) vm.Selection.Select(i);
    }

    [AvaloniaFact]
    public async Task Skip_with_every_original_in_place_asks_nothing()
    {
        await using var f = await ReviewFixture.CreateAsync();
        await f.NearMatchAsync();
        await f.PreviouslyDeletedAsync();
        var vm = await f.PanelAsync();
        SelectAll(vm);

        await vm.SkipCommand.ExecuteAsync(null);

        Assert.Empty(Dialogs(f).Confirms);
        Assert.Empty(vm.Items);
    }

    [AvaloniaTheory]
    [InlineData("gone")]
    [InlineData("changed")]
    public async Task Skip_of_the_last_copy_asks_and_cancel_keeps_it(string how)
    {
        await using var f = await ReviewFixture.CreateAsync();
        await f.NearMatchAsync();
        var vm = await f.PanelAsync();
        if (how == "gone") File.Delete(f.Src("small.jpg"));
        else File.AppendAllText(f.Src("small.jpg"), "edited");
        var dialogs = Dialogs(f);
        dialogs.ConfirmAnswer = false;
        SelectAll(vm);

        await vm.SkipCommand.ExecuteAsync(null);

        var asked = Assert.Single(dialogs.Confirms);
        Assert.Equal((Strings.ReviewConfirmDeleteTitle, Strings.ReviewConfirmDeleteOne, Strings.ReviewConfirmDeleteButton),
            (asked.Title, asked.Message, asked.ConfirmText));
        Assert.True(dialogs.LastCancelByDefault);
        Assert.Single(vm.Items);
        Assert.Equal(1, f.StagedFiles);
        Assert.Equal(["0"], f.Rows("SELECT count(*) FROM known_hashes WHERE status='ignored'"));

        dialogs.ConfirmAnswer = true;
        await vm.SkipCommand.ExecuteAsync(null);

        Assert.Equal(2, dialogs.Confirms.Count);
        Assert.Empty(vm.Items);
        Assert.Equal(0, f.StagedFiles);
    }

    [AvaloniaFact]
    public async Task One_question_counts_the_last_copies_of_the_whole_selection()
    {
        await using var f = await ReviewFixture.CreateAsync();
        await f.NearMatchAsync();
        await f.PreviouslyDeletedAsync();
        await f.NearMatchAsync("other.jpg", 55);
        var vm = await f.PanelAsync();
        File.Delete(f.Src("small.jpg"));
        File.Delete(f.Src("gone.png"));
        SelectAll(vm);

        await vm.SkipCommand.ExecuteAsync(null);

        Assert.Equal(F(Strings.ReviewConfirmDeleteMany, 2), Assert.Single(Dialogs(f).Confirms).Message);
        Assert.Empty(vm.Items);
    }

    [AvaloniaFact]
    public async Task A_library_check_hold_is_always_asked_about()
    {
        await using var f = await ReviewFixture.CreateAsync();
        var path = f.Write("x.png", 41);
        var sha = Curio.Core.Hashing.Hash256.FromBytes(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(path)));
        await f.Host.Session.Db.Writer.RunAsync((c, tx) =>
        {
            Curio.Data.Repositories.KnownHashesRepository.Upsert(c, tx, new Curio.Core.Import.KnownHash(Curio.Core.Import.HashAlgo.Sha256,
                sha.ToArray(), KnownHashStatus.Deleted, null, null, null, false), 1);
            return 0;
        }, TestContext.Current.CancellationToken);
        var stored = f.Host.Session.Layout.StoredPath(sha, "png");
        Directory.CreateDirectory(Path.GetDirectoryName(stored)!);
        File.Copy(path, stored);
        await f.Host.Pipeline.AdoptStoredAsync(stored, TestContext.Current.CancellationToken);
        var vm = await f.PanelAsync();
        Dialogs(f).ConfirmAnswer = false;
        SelectAll(vm);

        await vm.SkipCommand.ExecuteAsync(null);

        Assert.Single(Dialogs(f).Confirms);
        Assert.Equal(1, f.StagedFiles);
    }

    [AvaloniaFact]
    public async Task Discarding_bytes_the_Trash_still_holds_asks_nothing()
    {
        await using var f = await ReviewFixture.CreateAsync();
        await f.InTrashAsync();
        var vm = await f.PanelAsync();
        File.Delete(f.Src("binned.png"));
        SelectAll(vm);

        await vm.DiscardCommand.ExecuteAsync(null);

        Assert.Empty(Dialogs(f).Confirms);
        Assert.Empty(vm.Items);
    }

    [AvaloniaFact]
    public async Task Discard_from_the_toast_asks_too_once_the_Trash_has_deleted_its_copy()
    {
        await using var f = await ReviewFixture.CreateAsync();
        var id = await f.InTrashAsync();
        var vm = await f.PanelAsync();
        await InTrashPrompt.ShowAsync(vm, [vm.Items[0].Id], f.Ui);
        f.Rows($"UPDATE files SET trashed_at=0 WHERE id={id}");
        await f.Host.Trash.PurgeAsync(TestContext.Current.CancellationToken);
        File.Delete(f.Src("binned.png"));
        Dialogs(f).ConfirmAnswer = false;

        await f.Toasts.Shown[0].Actions[1].Run();

        Assert.Single(Dialogs(f).Confirms);
        Assert.Equal(1, f.StagedFiles);
        Assert.Single(vm.Items);
    }

    [AvaloniaFact]
    public async Task Closing_the_library_does_not_wait_for_an_unanswered_question()
    {
        await using var f = await ReviewFixture.CreateAsync();
        await f.NearMatchAsync();
        var vm = await f.PanelAsync();
        File.Delete(f.Src("small.jpg"));
        var answer = new TaskCompletionSource<bool>();
        Dialogs(f).Confirm = () => answer.Task;
        SelectAll(vm);
        var action = vm.SkipCommand.ExecuteAsync(null);
        await JobsFixture.WaitAsync(() => Dialogs(f).Confirms.Count == 1, "the question");

        await vm.CloseAsync().WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        answer.SetResult(true);
        await action;

        Assert.Equal(1, f.StagedFiles);
    }

    [AvaloniaFact]
    public async Task Cancel_is_the_default_button_of_the_question()
    {
        var owner = new Window();
        owner.Show();
        var dialog = new ConfirmDialog("Delete", "Delete it?", "Delete", cancelByDefault: true);
        try
        {
            var answer = dialog.ShowDialog<bool?>(owner);
            Dispatcher.UIThread.RunJobs();
            dialog.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            dialog.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            Dispatcher.UIThread.RunJobs();

            Assert.False(await answer);
        }
        finally
        {
            owner.Close();
        }
    }
}
