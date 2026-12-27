using Avalonia.Controls.Primitives;

namespace Curio.App.Controls;

/// <summary>
/// A toggle button that only shows a state: pressing it runs its command and does not change <c>IsChecked</c>, which is
/// bound to what really is open.
/// </summary>
public sealed class StateButton : ToggleButton
{
    protected override Type StyleKeyOverride => typeof(ToggleButton);

    protected override void Toggle()
    {
    }
}
