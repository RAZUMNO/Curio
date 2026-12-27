using Avalonia;
using Avalonia.Controls;

namespace Curio.App.Views;

/// <summary>A folder or smart folder of the sidebar.</summary>
public partial class SidebarRow : UserControl
{
    public static readonly StyledProperty<bool> IsSmartProperty = AvaloniaProperty.Register<SidebarRow, bool>(nameof(IsSmart));

    public SidebarRow() => InitializeComponent();

    /// <summary>A smart folder's icon.</summary>
    public bool IsSmart
    {
        get => GetValue(IsSmartProperty);
        set => SetValue(IsSmartProperty, value);
    }
}
