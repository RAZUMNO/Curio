using Avalonia.Input;
using Avalonia.Interactivity;
using Curio.App.Controls;
using Curio.App.ViewModels;

namespace Curio.App.Views;

/// <summary>
/// The "Restore a backup" window (<c>ShowDialog&lt;BackupFile?&gt;</c>, null when cancelled). Restoring is never the default:
/// Enter cancels unless the Restore button has the focus.
/// </summary>
public partial class RestoreBackupDialog : DialogWindow
{
    public RestoreBackupDialog()
    {
        InitializeComponent();
        Enter.Attach(this, CancelButton);
        // The list takes Enter for its selection; here it answers no, like everywhere else in the window.
        EnterMark.SetPassesEnter(this, true);
        BackupList.AddHandler(KeyDownEvent, OnListKey, RoutingStrategies.Tunnel);
        Opened += (_, _) => CancelButton.Focus();
    }

    internal EnterGuard Enter { get; } = new();

    private void OnListKey(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        Close(null);
    }

    private void OnRestore(object? sender, RoutedEventArgs e)
    {
        if (DataContext is RestoreBackupViewModel { Selected: { } row }) Close(row.File);
    }

    private void OnCancel(object? sender, RoutedEventArgs e) => Close(null);
}
