using Avalonia.Controls;
using Avalonia.VisualTree;

namespace Curio.App.Tests;

/// <summary>
/// Looks a control up by its <c>x:Name</c> anywhere in the visual tree. The shell's pages live inside a
/// <see cref="ContentControl"/>'s <see cref="DataTemplate"/>, and <c>FindControl</c> does not reach into that content, so the
/// tests walk the tree themselves.
/// </summary>
public static class TestTree
{
    /// <summary>The one control of type <typeparamref name="T"/> named <paramref name="name"/> under <paramref name="parent"/>.</summary>
    public static T Named<T>(Control parent, string name)
        where T : Control =>
        parent.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);
}
