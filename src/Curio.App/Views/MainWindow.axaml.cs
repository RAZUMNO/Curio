using System.Diagnostics;
using Avalonia.Controls;
using Curio.App.ViewModels;

namespace Curio.App.Views;

public partial class MainWindow : Window
{
    private bool _closeApproved;
    private ShellViewModel? _shell;

    public MainWindow()
    {
        WindowFrame.Attach(this);
        InitializeComponent();
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_shell is not null) _shell.CloseWanted -= Close;
        _shell = DataContext as ShellViewModel;
        if (_shell is not null) _shell.CloseWanted += Close;
    }

    // Closing with a library open lets the library go first (a running import commits what it holds, the lock is released):
    // the close is cancelled, the shell disposes the host, and the window closes once that finished. Nothing waits here.
    // An update that is ready is started the same way, after the library; a second close meanwhile gives it up. When
    // Windows shuts down it is left for later.
    protected override void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        if (e.Cancel || _closeApproved) return;
        if (DataContext is not ShellViewModel shell) return;
        var install = e.CloseReason != WindowCloseReason.OSShutdown;
        if (!install && shell.GiveUpInstall()) return;
        if (!shell.NeedsCloseConfirmation && !(install && shell.HasUpdateToStart)) return;
        e.Cancel = true;
        _ = CloseShellAsync(shell, install);
    }

    private async Task CloseShellAsync(ShellViewModel shell, bool install)
    {
        try
        {
            if (!await shell.RequestCloseAsync(install)) return;   // a second request while disposing is ignored
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Trace.TraceWarning($"Closing the library failed: {e.Message}");
        }

        if (_closeApproved) return;
        _closeApproved = true;
        Close();
    }

    // A window that Windows already closed is not closed again.
    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        _closeApproved = true;
        (DataContext as ShellViewModel)?.Dispose();
    }
}
