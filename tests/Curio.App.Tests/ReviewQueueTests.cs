using Avalonia.Headless.XUnit;
using Curio.App.Resources;
using Curio.App.Services;
using Curio.App.ViewModels;
using Curio.Core.Import;

namespace Curio.App.Tests;

/// <summary>Older holds, several offers, late readings and what a hold says of replaced or skipped bytes (T18-4, 6, 7, 8).</summary>
public class ReviewQueueTests
{
    [AvaloniaFact]
    public async Task The_in_Trash_prompt_selects_only_the_batchs_items()
    {
        await using var f = await ReviewFixture.CreateAsync();
        await f.InTrashAsync("older.png", 61);   // left for later
        await f.InTrashAsync("a.png", 31);
        await f.InTrashAsync("b.png", 32);
        var vm = await f.PanelAsync();
        long[] batch = [.. vm.Items.Where(i => i.Name != "older.png").Select(i => i.Id)];

        await InTrashPrompt.ShowAsync(vm, batch, f.Ui);

        Assert.Equal(3, vm.Items.Count);
        Assert.Equal(batch.Order(), vm.Selection.SelectedItems.Select(i => i!.Id).Order());
    }

    [AvaloniaFact]
    public async Task Every_offer_is_withdrawn_once_its_item_was_handled()
    {
        await using var f = await ReviewFixture.CreateAsync();
        await f.InTrashAsync("a.png", 31);
        await f.InTrashAsync("b.png", 32);
        var vm = await f.PanelAsync();
        var (first, second) = (vm.Items.Single(i => i.Name == "a.png").Id, vm.Items.Single(i => i.Name == "b.png").Id);
        await InTrashPrompt.ShowAsync(vm, [first], f.Ui);
        await InTrashPrompt.ShowAsync(vm, [second], f.Ui);

        await vm.DiscardAsync([first]);

        Assert.False(f.Toasts.IsPending(f.Toasts.Shown[0]));
        Assert.True(f.Toasts.IsPending(f.Toasts.Shown[1]));
        await vm.DiscardAsync([second]);
        Assert.False(f.Toasts.IsPending(f.Toasts.Shown[1]));
    }

    [AvaloniaFact]
    public async Task A_reading_overtaken_while_it_is_shown_completes_with_the_newer_one()
    {
        await using var f = await ReviewFixture.CreateAsync();
        var ui = new QueuedUiDispatcher();
        var vm = new ImportReviewViewModel(f.Host, f.Ui with { Dispatcher = ui });
        try
        {
            await JobsFixture.WaitAsync(() => ui.Count >= 1, "the constructor's reading");
            ui.RunAll();
            await f.NearMatchAsync();
            var older = vm.RefreshAsync();
            await JobsFixture.WaitAsync(() => ui.Count >= 1, "the older reading to be posted");
            var newer = vm.RefreshAsync();
            await JobsFixture.WaitAsync(() => ui.Count >= 2, "the newer reading to be posted");

            ui.RunOne();   // the older one, overtaken while it waited
            await Task.Delay(100, TestContext.Current.CancellationToken);

            Assert.False(newer.IsCompleted);
            Assert.False(older.IsCompleted, "it completed before the newer reading was shown");
            ui.RunAll();
            await older.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
            Assert.Single(vm.Items);
        }
        finally
        {
            var closing = vm.CloseAsync();
            ui.RunAll();
            await closing;
        }
    }

    [AvaloniaTheory]
    [InlineData(KnownHashStatus.Replaced)]
    [InlineData(KnownHashStatus.Ignored)]
    [InlineData(KnownHashStatus.Deleted)]
    public async Task A_library_check_hold_says_what_was_done_to_those_bytes(KnownHashStatus status)
    {
        await using var f = await ReviewFixture.CreateAsync();
        var path = f.Write("x.png", 41);
        var sha = Curio.Core.Hashing.Hash256.FromBytes(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(path)));
        await f.Host.Session.Db.Writer.RunAsync((c, tx) =>
        {
            Curio.Data.Repositories.KnownHashesRepository.Upsert(c, tx, new KnownHash(HashAlgo.Sha256, sha.ToArray(), status, null, null, null, false), 1);
            return 0;
        }, TestContext.Current.CancellationToken);
        var stored = f.Host.Session.Layout.StoredPath(sha, "png");
        Directory.CreateDirectory(Path.GetDirectoryName(stored)!);
        File.Copy(path, stored);
        await f.Host.Pipeline.AdoptStoredAsync(stored, TestContext.Current.CancellationToken);
        var vm = await f.PanelAsync();
        ReviewPeekViewModel? peek = null;
        vm.PeekRequested += p => peek = p;
        vm.Selection.Select(0);

        vm.PeekCommand.Execute(null);
        await peek!.Loaded;

        var (row, title) = status switch
        {
            KnownHashStatus.Replaced => (Strings.ReviewFoundReplaced, Strings.ReviewPeekReplaced),
            KnownHashStatus.Ignored => (Strings.ReviewFoundSkipped, Strings.ReviewPeekSkipped),
            _ => (Strings.ReviewFoundInStorage, Strings.ReviewPeekDeleted),
        };
        Assert.Equal(row, vm.Items.Single().Explanation);
        Assert.Equal(title, peek.MatchTitle);
    }
}
