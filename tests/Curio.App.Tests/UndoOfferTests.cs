using Avalonia.Headless.XUnit;
using Curio.App.Services;
using Curio.App.ViewModels;
using Curio.Core.Undo;
using static Curio.App.Tests.TagFixture;

namespace Curio.App.Tests;

/// <summary>One "Undo" offer of a library at a time, with the real toast queue: it is seen, and it never outlives its step.</summary>
public class UndoOfferTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // Every offer that is still to be seen, on screen or in line.
    private sealed class Recorder(ToastService inner) : IToastService, IToastTracker
    {
        public List<ToastMessage> Shown { get; } = [];

        public void Show(ToastMessage toast)
        {
            lock (Shown) Shown.Add(toast);
            inner.Show(toast);
        }

        public bool IsPending(ToastMessage toast) => inner.IsPending(toast);

        public void Withdraw(ToastMessage toast) => inner.Withdraw(toast);

        public string[] Pending()
        {
            lock (Shown) return [.. Shown.Where(inner.IsPending).Select(t => t.Text)];
        }
    }

    [AvaloniaFact]
    public async Task A_new_offer_replaces_the_one_on_screen_whatever_made_it_and_an_undo_leaves_none()
    {
        using var service = new ToastService(AvaloniaUiDispatcher.Instance, (_, ct) => Task.Delay(Timeout.Infinite, ct));
        var toasts = new Recorder(service);
        await using var f = await TagFixture.OpenAsync(2, toasts: toasts);
        var actions = new TagActions(f.Host, f.Ui, f.Undo);
        var groups = new TagGroupsViewModel(f.Host.Tags, f.Ui, f.Undo, _ => Task.CompletedTask);
        var a = await f.EnsureAsync("a");
        var b = await f.EnsureAsync("b");

        await f.Edits.ArchiveAsync(f.Files, true);
        await f.SettleAsync();
        Assert.Equal(["Archived 2 files."], toasts.Pending());

        f.Dialogs.ConfirmAnswer = true;
        var delete = actions.DeleteAsync([a]);
        await f.PumpAsync(() => delete.IsCompleted, "the first delete");
        Assert.Equal(["Deleted the tag “a”."], toasts.Pending());

        groups.BeginAdd();
        groups.EditName = "place";
        var add = groups.SaveAsync();
        await f.PumpAsync(() => add.IsCompleted, "the group");
        Assert.Equal(["Group “place” added."], toasts.Pending());
        Assert.Equal("Group “place” added.", service.Current!.Text);

        delete = actions.DeleteAsync([b]);
        await f.PumpAsync(() => delete.IsCompleted, "the second delete");
        Assert.Equal(["Deleted the tag “b”."], toasts.Pending());

        var undo = f.Undo.UndoAsync(Ct);   // Ctrl+Z
        await f.PumpAsync(() => undo.IsCompleted, "the undo");

        Assert.Empty(toasts.Pending());
        Assert.Null(service.Current);
        await groups.CloseAsync();
        await actions.CloseAsync();
    }

    [AvaloniaFact]
    public async Task A_del_replaces_the_offer_of_an_edit_and_an_edit_the_offer_of_a_del()
    {
        await using var p = await GridRefreshTests.Page.OpenAsync(3);
        await p.Library.Edits!.ArchiveAsync([p.Grid.Items.IdAt(2)], false);
        await p.Library.Edits.AddAsync([p.Grid.Items.IdAt(0), p.Grid.Items.IdAt(1)], [Tag("sky")]);
        await p.PumpAsync(() => p.Toasts.Shown.Count > 0, "the tagging");
        var tagged = p.Toasts.Shown[^1];

        p.ClickTile(0);
        await p.Grid.Commands.TrashSelectedAsync();
        await p.PumpAsync(() => p.Toasts.Shown[^1] != tagged, "the Del");
        var trashed = p.Toasts.Shown[^1];
        Assert.False(p.Toasts.IsPending(tagged));
        Assert.True(p.Toasts.IsPending(trashed));

        await p.Library.Edits.ArchiveAsync([p.Grid.Items.IdAt(0)], true);
        await p.PumpAsync(() => p.Toasts.Shown[^1] != trashed, "the archiving");
        Assert.False(p.Toasts.IsPending(trashed));
        Assert.True(p.Toasts.IsPending(p.Toasts.Shown[^1]));
    }
}
