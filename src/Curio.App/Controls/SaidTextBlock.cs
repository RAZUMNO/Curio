using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;

namespace Curio.App.Controls;

/// <summary>
/// A text that screen readers are told more about than it shows: they hear its <see cref="AutomationProperties.NameProperty"/>,
/// which a <see cref="TextBlock"/>'s own peer passes over for the text.
/// </summary>
public sealed class SaidTextBlock : TextBlock
{
    protected override Type StyleKeyOverride => typeof(TextBlock);

    protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

    private sealed class Peer(SaidTextBlock owner) : TextBlockAutomationPeer(owner)
    {
        protected override string? GetNameCore() => AutomationProperties.GetName(Owner) is { Length: > 0 } said ? said : base.GetNameCore();
    }
}
