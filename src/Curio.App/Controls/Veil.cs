using Avalonia;
using Avalonia.Controls;

namespace Curio.App.Controls;

/// <summary>
/// Dims a window while a dialog of its own is open: the class <c>dimmed</c> shows the window's <c>Border.veil</c>. A window
/// counts its dialogs, so it clears when the last one goes.
/// </summary>
public static class Veil
{
    private static readonly AttachedProperty<int> DialogsProperty =
        AvaloniaProperty.RegisterAttached<Window, int>("Dialogs", typeof(Veil));

    private static readonly AttachedProperty<Window?> DimmedProperty =
        AvaloniaProperty.RegisterAttached<Window, Window?>("Dimmed", typeof(Veil));

    /// <summary>
    /// Dims the owner of <paramref name="dialog"/>. To be called once the dialog is open: one that failed or closed while
    /// it opened dims nothing.
    /// </summary>
    public static void Cast(Window dialog)
    {
        ArgumentNullException.ThrowIfNull(dialog);
        if (!dialog.IsVisible || dialog.Owner is not Window owner || dialog.GetValue(DimmedProperty) is not null) return;
        dialog.SetValue(DimmedProperty, owner);
        Count(owner, 1);
    }

    /// <summary>Clears what <paramref name="dialog"/> dimmed. To be called when it has closed.</summary>
    public static void Lift(Window dialog)
    {
        ArgumentNullException.ThrowIfNull(dialog);
        if (dialog.GetValue(DimmedProperty) is not { } owner) return;
        dialog.ClearValue(DimmedProperty);
        Count(owner, -1);
    }

    private static void Count(Window owner, int by)
    {
        var dialogs = owner.GetValue(DialogsProperty) + by;
        owner.SetValue(DialogsProperty, dialogs);
        owner.Classes.Set("dimmed", dialogs > 0);
    }
}
