using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;

namespace Curio.App.Views;

/// <summary>
/// Two buttons of which one can take the other's place. When the focused one hides or is disabled, the focus goes to
/// the other: left nowhere, the next Enter would press the page's default button.
/// </summary>
internal static class FocusPair
{
    public static void Keep(Button first, Button second)
    {
        HandOver(first, second);
        HandOver(second, first);
    }

    // Avalonia takes the focus away as the button hides or is disabled, before anything can ask whether it had it: so
    // the loss is what is listened to.
    private static void HandOver(Button from, Button to) => from.LostFocus += (_, _) =>
    {
        if (from.IsVisible && from.IsEffectivelyEnabled) return;
        var method = from.Classes.Contains(":focus-visible") ? NavigationMethod.Tab : NavigationMethod.Unspecified;
        // Posted: the other one may not show yet.
        Dispatcher.UIThread.Post(() => to.Focus(method));
    };
}
