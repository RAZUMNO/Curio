using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Curio.App.ViewModels;

namespace Curio.App.Views;

public partial class MainWindow : Window
{
    private bool _closeApproved;

    public MainWindow()
    {
        InitializeComponent();
        UpdateBackdropClass();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ActualTransparencyLevelProperty)
        {
            UpdateBackdropClass();
        }
    }

    // Closing with a library open lets the library go first (a running import commits what it holds, the lock is released):
    // the close is cancelled, the shell disposes the host, and the window closes once that finished. Nothing waits here.
    protected override void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        if (e.Cancel || _closeApproved) return;
        if (DataContext is not ShellViewModel shell || !shell.NeedsCloseConfirmation) return;
        e.Cancel = true;
        _ = CloseShellAsync(shell);
    }

    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        (DataContext as ShellViewModel)?.Dispose();
    }

    private async Task CloseShellAsync(ShellViewModel shell)
    {
        try
        {
            if (!await shell.RequestCloseAsync()) return;   // a second request while disposing is ignored
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Trace.TraceWarning($"Closing the library failed: {e.Message}");
        }

        _closeApproved = true;
        Close();
    }

    // Mica exists only on Windows 11; everywhere else the solid token brushes stay.
    private void UpdateBackdropClass() =>
        Classes.Set("mica", ActualTransparencyLevel == WindowTransparencyLevel.Mica);
}
