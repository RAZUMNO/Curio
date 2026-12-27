using Avalonia.Controls;
using Avalonia.Interactivity;
using Curio.App.ViewModels;

namespace Curio.App.Views;

/// <summary>
/// The progress of a files-root move. While it runs, closing the window cancels the move and the window stays to say how it
/// ended; when the library or the app closes, it goes at once (the shell cancels and awaits the move).
/// </summary>
public partial class MoveFilesRootDialog : DialogWindow
{
    private MoveFilesRootViewModel? _watched;
    private bool _approved;

    public MoveFilesRootDialog() => InitializeComponent();

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        _watched = DataContext as MoveFilesRootViewModel;
        if (_watched is not null) _watched.CloseRequested += OnCloseRequested;
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        if (e.Cancel || _approved || e.CloseReason != WindowCloseReason.WindowClosing) return;
        if (_watched is not { IsRunning: true }) return;
        e.Cancel = true;
        _watched.CancelCommand.Execute(null);
    }

    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        if (_watched is not null) _watched.CloseRequested -= OnCloseRequested;
    }

    private void OnCloseRequested()
    {
        _approved = true;
        Close();
    }

    private void OnClose(object? sender, RoutedEventArgs e) => Close();
}
