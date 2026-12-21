using Avalonia.Controls;
using Curio.App.ViewModels;

namespace Curio.App.Views;

/// <summary>
/// The confirmation window <see cref="Services.DialogService"/> opens. It shows the question and the confirm button's label,
/// and closes with the answer.
/// </summary>
public partial class ConfirmDialog : Window
{
    public ConfirmDialog()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (DataContext is ConfirmDialogViewModel vm) Title = vm.Message;
        };
    }

    /// <summary>
    /// Asks <paramref name="message"/> with a <paramref name="confirmText"/> button and cancels, on the UI thread. Returns
    /// true only when the user pressed the confirm button.
    /// </summary>
    public static Task<bool> AskAsync(Window owner, string title, string message, string confirmText)
    {
        ArgumentNullException.ThrowIfNull(owner);
        var vm = new ConfirmDialogViewModel(message, confirmText);
        var dialog = new ConfirmDialog { Title = title, DataContext = vm };
        var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        dialog.Closed += (_, _) => done.TrySetResult(vm.Result);
        _ = dialog.ShowDialog(owner);
        return done.Task;
    }
}