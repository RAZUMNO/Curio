using Avalonia.Controls;
using Avalonia.Input;
using Curio.App.ViewModels;

namespace Curio.App.Views;

/// <summary>The Check tab. Enter on a finding shows its file in its folder.</summary>
public partial class LibraryCheckPanel : UserControl
{
    public LibraryCheckPanel()
    {
        InitializeComponent();
        FindingList.KeyDown += (_, e) =>
        {
            // Enter on the row itself; on the row's button the button handles it.
            if (e.Key != Key.Enter || e.KeyModifiers != KeyModifiers.None || e.Source is not ListBoxItem) return;
            if (DataContext is not LibraryCheckViewModel vm || FindingList.SelectedItem is not FindingViewModel item) return;
            e.Handled = true;
            vm.ShowInFolderCommand.Execute(item);
        };
    }
}
