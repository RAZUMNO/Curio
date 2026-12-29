using System.Diagnostics;
using Avalonia.Interactivity;
using Curio.App.Services;

namespace Curio.App.Views;

/// <summary>
/// A small yes/no window (<c>ShowDialog&lt;bool&gt;</c>): the question as its title, the message, Cancel and the confirm
/// button. Where Cancel is the default it stands at the right end, where a dialog's default is looked for.
/// </summary>
public partial class ConfirmDialog : DialogWindow
{
    private readonly Func<Task>? _link;

    public ConfirmDialog()
    {
        InitializeComponent();
        Enter.Attach(this, CancelButton);
    }

    internal EnterGuard Enter { get; } = new();

    /// <param name="danger">The confirm button loses something for good.</param>
    public ConfirmDialog(string title, string message, string confirmText, bool cancelByDefault = false, bool danger = false)
        : this()
    {
        if (cancelByDefault)
        {
            ConfirmButton.IsDefault = false;
            CancelButton.IsDefault = true;
            Buttons.Children.Move(0, 1);
            Opened += (_, _) => CancelButton.Focus();
        }

        if (danger) ConfirmButton.Classes.Add("danger");
        Title = title;
        MessageText.Text = message;
        ConfirmButton.Content = confirmText;
    }

    public ConfirmDialog(FontQuestion question)
        : this(question?.Title ?? "", question?.Message ?? "", question?.ConfirmText ?? "")
    {
        ArgumentNullException.ThrowIfNull(question);
        CancelButton.Content = question.CancelText;
        LinkButton.Content = question.LinkText;
        LinkButton.IsVisible = true;
        _link = question.OpenLink;
    }

    private async void OnLink(object? sender, RoutedEventArgs e)
    {
        try
        {
            if (_link is not null) await _link();
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            // An event handler: a browser that cannot be started must not end the app.
            Trace.TraceWarning($"The page could not be opened: {error.Message}");
        }
    }

    private void OnConfirm(object? sender, RoutedEventArgs e) => Close(true);

    private void OnCancel(object? sender, RoutedEventArgs e) => Close(false);
}
