using Avalonia.Controls;
using Avalonia.Input;

namespace Curio.App.Views;

public partial class InspectorPanel : UserControl
{
    public InspectorPanel()
    {
        InitializeComponent();
        TagsSlot.LastChipGone += () => TagEditor.FindControl<TextBox>("TagText")?.Focus(NavigationMethod.Directional);
    }
}
