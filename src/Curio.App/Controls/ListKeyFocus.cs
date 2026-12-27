using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace Curio.App.Controls;

/// <summary>
/// The arrows of a list move the focus without saying that the keyboard did, so the row reached has no outline (Avalonia
/// shows it only after Tab or a directional move). This focuses that row again, as reached by the keyboard.
/// </summary>
internal static class ListKeyFocus
{
    static ListKeyFocus() =>
        InputElement.KeyDownEvent.AddClassHandler<ListBox>(Mark, RoutingStrategies.Bubble, handledEventsToo: true);

    /// <summary>Once, for every list there will be.</summary>
    public static void Register()
    {
        // The static constructor does it.
    }

    private static void Mark(ListBox list, KeyEventArgs e)
    {
        if (e.Key is not (Key.Up or Key.Down or Key.Left or Key.Right or Key.Home or Key.End or Key.PageUp or Key.PageDown)) return;
        if (TopLevel.GetTopLevel(list)?.FocusManager is not { } focus) return;
        if (focus.GetFocusedElement() is not ListBoxItem item || item.Classes.Contains(":focus-visible")) return;
        if (list.IndexFromContainer(item) < 0) return;
        focus.Focus(null);
        // As by Tab: a directional focus would select the row again, and so undo a selection of several.
        item.Focus(NavigationMethod.Tab);
    }
}
