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
    private bool _closeRequested;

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
    /// The window's close request. With a library open the first request is cancelled and the host is disposed in the
    /// background; the second one closes. A request that arrives while that dispose runs is ignored.
    /// </summary>
    protected override async void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        var shell = _shell;
        if (shell is null || _closeRequested || shell.Host is null) return;

        e.Cancel = true;
        _closeRequested = true;
        if (await shell.RequestCloseAsync()) Close();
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