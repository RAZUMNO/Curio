using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Curio.App.ViewModels;

/// <summary>
/// The small window <see cref="Services.DialogService"/> opens to ask "are you sure". It answers once and closes; the
/// service awaits its result.
/// </summary>
public sealed partial class ConfirmDialogViewModel : ObservableObject
{
    public ConfirmDialogViewModel(string message, string confirmText)
    {
        Message = message;
        ConfirmText = confirmText;
    }

    public string Message { get; }

    public string ConfirmText { get; }

    /// <summary>Set when the user answered; the service reads it after the window closes.</summary>
    public bool Result { get; private set; }

    [RelayCommand]
    private void Confirm() => Result = true;

    [RelayCommand]
    private void Cancel() => Result = false;
}