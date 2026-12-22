using Avalonia.Controls;
using Avalonia.Interactivity;

namespace Curio.App.Views;

/// <summary>A small yes/no window (<c>ShowDialog&lt;bool&gt;</c>): the message, Cancel and the confirm button.</summary>
public partial class ConfirmDialog : Window
{
    public ConfirmDialog()
    {
        InitializeComponent();
        Enter.Attach(this, CancelButton);
    }

    internal EnterGuard Enter { get; } = new();

    public ConfirmDialog(string title, string message, string confirmText) : this()
    {
        Title = title;
        MessageText.Text = message;
        ConfirmButton.Content = confirmText;
    }

    private void OnConfirm(object? sender, RoutedEventArgs e) => Close(true);

    private void OnCancel(object? sender, RoutedEventArgs e) => Close(false);
}
