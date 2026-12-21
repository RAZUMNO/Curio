using Curio.App.Services;

namespace Curio.App.Tests;

public class ToastWithdrawTests
{
    private static ToastMessage Sticky(string text) => new(text, [new ToastAction("x", () => Task.CompletedTask)]);

    [Fact]
    public void A_withdrawn_toast_leaves_the_screen_or_the_queue()
    {
        using var toasts = new ToastService(ImmediateUiDispatcher.Instance);
        ToastMessage first = Sticky("1"), second = Sticky("2"), third = Sticky("3");
        toasts.Show(first);
        toasts.Show(second);
        toasts.Show(third);
        Assert.True(toasts.IsPending(second));

        toasts.Withdraw(second);
        Assert.False(toasts.IsPending(second));
        Assert.Same(first, toasts.Current);
        toasts.Withdraw(first);

        Assert.Same(third, toasts.Current);
        Assert.False(toasts.IsPending(first));
    }
}
