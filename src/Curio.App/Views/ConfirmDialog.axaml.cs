using Avalonia.Controls;
using Avalonia.Interactivity;
using Curio.App.Controls;

namespace Curio.App.Views;

/// <summary>A small yes/no window (<c>ShowDialog&lt;bool&gt;</c>): the message, Cancel and the confirm button.</summary>
public partial class ConfirmDialog : Window
{
    public ConfirmDialog()
    {
        InitializeComponent();
        Enter.Attach(this, CancelButton);
        EnterMark.Attach(this);
    }

    internal EnterGuard Enter { get; } = new();

    public ConfirmDialog(string title, string message, string confirmText, bool cancelByDefault = false) : this()
    {
        if (cancelByDefault)
        {
            ConfirmButton.IsDefault = false;
            CancelButton.IsDefault = true;
            Opened += (_, _) => CancelButton.Focus();
        }

        Title = title;
        MessageText.Text = message;
        ConfirmButton.Content = confirmText;
    }

    private void OnConfirm(object? sender, RoutedEventArgs e) => Close(true);

    private void OnCancel(object? sender, RoutedEventArgs e) => Close(false);
}
