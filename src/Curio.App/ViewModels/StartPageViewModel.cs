using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Curio.App.Resources;
using Curio.App.Services;

namespace Curio.App.ViewModels;

/// <summary>The first page: create a library or open one, and the sentence that says why an open failed.</summary>
public sealed partial class StartPageViewModel : ObservableObject
{
    private readonly IDialogService _dialogs;
    private readonly Func<HostOpenRequest, Task> _open;

    public StartPageViewModel(IDialogService dialogs, Func<HostOpenRequest, Task> open)
    {
        ArgumentNullException.ThrowIfNull(dialogs);
        ArgumentNullException.ThrowIfNull(open);
        _dialogs = dialogs;
        _open = open;
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial string? ErrorText { get; private set; }

    public bool HasError => ErrorText is not null;

    private Func<Task>? _restore;

    /// <summary>The restore button of a damaged library: its text, or null when there is none.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanRestore))]
    public partial string? RestoreText { get; private set; }

    public bool CanRestore => RestoreText is not null;

    /// <summary>Shows why a library did not open (<see cref="OpenFailure"/>).</summary>
    public void ShowFailure(OpenFailure failure, string? detail) => ErrorText = Text(failure, detail);

    /// <summary>Offers to restore a backup over the damaged library; <paramref name="older"/> when one was tried already.</summary>
    internal void OfferRestore(Func<Task> restore, bool older)
    {
        _restore = restore;
        RestoreText = older ? Strings.StartRestoreOlder : Strings.BannerRestoreBackup;
    }

    [RelayCommand]
    private Task RestoreAsync() => _restore?.Invoke() ?? Task.CompletedTask;

    /// <summary>The sentence for a failure: one per kind, with the detail for an unreadable library.</summary>
    public static string Text(OpenFailure failure, string? detail) => failure switch
    {
        OpenFailure.Locked => Strings.StartErrorLocked,
        OpenFailure.TooNew => Strings.StartErrorTooNew,
        OpenFailure.NotALibrary => Strings.StartErrorNotALibrary,
        OpenFailure.AlreadyExists => Strings.StartErrorAlreadyExists,
        OpenFailure.Unreadable => string.Format(CultureInfo.CurrentCulture, Strings.StartErrorUnreadable, detail ?? ""),
        _ => string.Format(CultureInfo.CurrentCulture, Strings.StartErrorUnknown, detail ?? ""),
    };

    [RelayCommand]
    private async Task CreateAsync()
    {
        if (await _dialogs.PickFolderAsync(Strings.StartCreateTitle) is { } folder)
        {
            await _open(new HostOpenRequest(folder, Create: true));
        }
    }

    [RelayCommand]
    private async Task OpenAsync()
    {
        if (await _dialogs.PickFolderAsync(Strings.StartOpenTitle) is { } folder)
        {
            await _open(new HostOpenRequest(folder, Create: false));
        }
    }
}
