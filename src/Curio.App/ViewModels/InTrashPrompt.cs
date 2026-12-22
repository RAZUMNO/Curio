using System.Globalization;
using Curio.App.Resources;
using Curio.App.Services;

namespace Curio.App.ViewModels;

/// <summary>
/// What a finished batch asks about newcomers that are in the Trash (user decision 2026-12-11): one is offered on a toast
/// (Restore now, Discard, Later), several open the Review tab filtered to them and selected.
/// </summary>
internal static class InTrashPrompt
{
    public static Task ShowAsync(ImportReviewViewModel review, IReadOnlyList<long> heldReviewIds, UiContext ui)
    {
        ArgumentNullException.ThrowIfNull(review);
        ArgumentNullException.ThrowIfNull(heldReviewIds);
        ArgumentNullException.ThrowIfNull(ui);
        if (heldReviewIds.Count == 0) return Task.CompletedTask;
        if (heldReviewIds.Count > 1)
        {
            review.ShowInTrash(heldReviewIds);
            return Task.CompletedTask;
        }

        if (review.Find(heldReviewIds[0]) is not { } item) return Task.CompletedTask;
        long[] ids = [item.Id];
        var toast = new ToastMessage(string.Format(CultureInfo.CurrentCulture, Strings.ReviewToastInTrash, item.Name),
        [
            new ToastAction(Strings.ReviewRestore, () => review.RestoreAsync(ids, tellByToast: true)),
            new ToastAction(Strings.ReviewDiscardShort, () => review.DiscardAsync(ids, tellByToast: true)),
            new ToastAction(Strings.ReviewLater, () => Task.CompletedTask),
        ]);
        review.Offer(toast, ids);
        ui.Toasts.Show(toast);
        return Task.CompletedTask;
    }
}
