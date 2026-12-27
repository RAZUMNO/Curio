using Avalonia.Controls;

namespace Curio.App.Controls;

/// <summary>
/// A list whose rows keep their built content while they are used again. A plain <see cref="ListBox"/> empties a row that
/// leaves the view and builds its content anew for the next one.
/// </summary>
public sealed class RowListBox : ListBox
{
    protected override Type StyleKeyOverride => typeof(ListBox);

    // The base gives a row content and a selection state only when it has none, so a row that kept them is given both here.
    protected override void PrepareContainerForItemOverride(Control container, object? item, int index)
    {
        base.PrepareContainerForItemOverride(container, item, index);
        if (container is not ListBoxItem row) return;
        if (!ReferenceEquals(row.Content, item)) row.SetCurrentValue(ContentControl.ContentProperty, item);
        row.SetCurrentValue(ListBoxItem.IsSelectedProperty, Selection.IsSelected(index));
    }

    // Not the base's clearing, which takes the content, and with it everything built for it.
    protected override void ClearContainerForItemOverride(Control container)
    {
    }
}
