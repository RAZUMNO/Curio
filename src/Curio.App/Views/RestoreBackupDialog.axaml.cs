using Avalonia.Controls;
using Avalonia.Interactivity;
using Curio.App.ViewModels;

namespace Curio.App.Views;

/// <summary>
/// The "Restore a backup" window (<c>ShowDialog&lt;BackupFile?&gt;</c>, null when cancelled). Restoring is never the default:
/// Enter cancels unless the Restore button has the focus.
/// </summary>
public partial class RestoreBackupDialog : Window
{
    public RestoreBackupDialog()
    {
        InitializeComponent();
        Enter.Attach(this, CancelButton);
        Opened += (_, _) => CancelButton.Focus();
    }

    internal EnterGuard Enter { get; } = new();

    private void OnRestore(object? sender, RoutedEventArgs e)
    {
        if (DataContext is RestoreBackupViewModel { Selected: { } row }) Close(row.File);
    }

    private void OnCancel(object? sender, RoutedEventArgs e) => Close(null);
}
