using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;

namespace Curio.App.Controls;

/// <summary>A uniform grid of a list's choices that the arrow keys walk, as they are laid out.</summary>
public sealed class ChoiceGrid : UniformGrid, INavigableContainer
{
    public IInputElement? GetControl(NavigationDirection direction, IInputElement? from, bool wrap)
    {
        var at = from is Control control ? Children.IndexOf(control) : -1;
        var to = direction switch
        {
            NavigationDirection.First => 0,
            NavigationDirection.Last => Children.Count - 1,
            NavigationDirection.Left or NavigationDirection.Previous => at - 1,
            NavigationDirection.Right or NavigationDirection.Next => at + 1,
            NavigationDirection.Up => at - Columns,
            NavigationDirection.Down => at + Columns,
            _ => -1,
        };
        return to >= 0 && to < Children.Count ? Children[to] : null;
    }
}
