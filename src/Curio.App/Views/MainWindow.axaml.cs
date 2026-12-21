using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Curio.App.Services;
using Curio.App.ViewModels;

namespace Curio.App.Views;

/// <summary>
/// The one window: it hosts <see cref="ShellViewModel.CurrentPage"/> through a <see cref="DataTemplate"/> per page
/// view-model, and the toast host on top of it. Closing while a library is open cancels the close, disposes the host on the
/// shell (the library page's status bar says "Closing…") and closes again — never blocking the UI thread.
/// </summary>
public partial class MainWindow : Window
{
    private ShellViewModel? _shell;

    /// <summary>Where the close flow is. See <see cref="OnClosing"/>.</summary>
    private CloseState _close = CloseState.Open;

    private enum CloseState
    {
        /// <summary>No close has been asked for yet.</summary>
        Open,

        /// <summary>The library's dispose is running: every close request is cancelled until it finishes.</summary>
        Disposing,

        /// <summary>The dispose finished: the next close goes through.</summary>
        Done,
    }

    public MainWindow()
    {
        InitializeComponent();
        UpdateBackdropClass();
    }

    /// <summary>Wires the shell (and the toast host it posts to) before the window is shown.</summary>
    public void Bind(ShellViewModel shell, ToastHostViewModel toasts)
    {
        ArgumentNullException.ThrowIfNull(shell);
        ArgumentNullException.ThrowIfNull(toasts);
        _shell = shell;
        DataContext = shell;
        Toasts.Toasts = toasts;
    }

    /// <summary>
    /// The window's close request, as a state machine.
    /// <list type="bullet">
    /// <item>No library open: the window closes on its own.</item>
    /// <item>First request with a library open: cancelled, and the host is disposed in the background.</item>
    /// <item>Any request while that dispose runs (the user clicked the X twice): cancelled — the window stays open until
    /// the library is really gone.</item>
    /// <item>Once the dispose finished: the window closes.</item>
    /// </list>
    /// This is <c>async void</c> because the close event cannot be awaited, so a failure of the dispose is caught here
    /// rather than tearing the process down: the window closes either way.
    /// </summary>
    protected override async void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        var shell = _shell;
        if (shell is null || _close == CloseState.Done) return;
        if (_close == CloseState.Disposing)
        {
            e.Cancel = true;   // the library is still being disposed: the window stays open
            return;
        }

        if (shell.Host is null) return;   // no library: nothing to dispose, the window closes

        e.Cancel = true;
        _close = CloseState.Disposing;
        try
        {
            await shell.RequestCloseAsync();
        }
        catch (Exception)
        {
            // A dispose that failed must not take the app down with it.
        }
        finally
        {
            _close = CloseState.Done;
            Close();
        }
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ActualTransparencyLevelProperty) UpdateBackdropClass();
    }

    // Mica exists only on Windows 11; everywhere else the solid token brushes stay.
    private void UpdateBackdropClass() =>
        Classes.Set("mica", ActualTransparencyLevel == WindowTransparencyLevel.Mica);
}