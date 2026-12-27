using System.Diagnostics;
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

    /// <summary>The line about updates under the buttons; null where there are none to show.</summary>
    public UpdatesViewModel? Updates { get; init; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial string? ErrorText { get; private set; }

    public bool HasError => ErrorText is not null;

    private Func<Task>? _restore;
    // One for the page's three buttons.
    private readonly OneAtATime _one = new();

    /// <summary>The restore button of a library that is damaged or too new: its text, or null when there is none.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanRestore))]
    public partial string? RestoreText { get; private set; }

    public bool CanRestore => RestoreText is not null;

    /// <summary>Shows why a library did not open (<see cref="OpenFailure"/>).</summary>
    /// <param name="opening">An existing library was opened: "choose another folder" would not help with it.</param>
    public void ShowFailure(OpenFailure failure, string? detail, bool opening = false) =>
        ErrorText = opening && failure == OpenFailure.InProgramFolder ? Strings.StartErrorOpenInProgramFolder : Text(failure, detail);

    /// <summary>Offers to restore a backup over the library; <paramref name="older"/> when one was tried already.</summary>
    internal void OfferRestore(Func<Task> restore, bool older)
    {
        _restore = restore;
        RestoreText = older ? Strings.StartRestoreOlder : Strings.BannerRestoreBackup;
    }

    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task RestoreAsync() => _one.RunAsync(() => _restore?.Invoke() ?? Task.CompletedTask);

    /// <summary>The sentence for a failure: one per kind, with the detail for an unreadable library.</summary>
    public static string Text(OpenFailure failure, string? detail) => failure switch
    {
        OpenFailure.Locked => Strings.StartErrorLocked,
        OpenFailure.TooNew => Strings.StartErrorTooNew,
        OpenFailure.TooOld => Strings.StartErrorTooOld,
        OpenFailure.InProgramFolder => Strings.StartErrorInProgramFolder,
        OpenFailure.NotALibrary => Strings.StartErrorNotALibrary,
        OpenFailure.AlreadyExists => Strings.StartErrorAlreadyExists,
        OpenFailure.Unreadable => string.Format(CultureInfo.CurrentCulture, Strings.StartErrorUnreadable, detail ?? ""),
        _ => string.Format(CultureInfo.CurrentCulture, Strings.StartErrorUnknown, detail ?? ""),
    };

    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task CreateAsync() => _one.RunAsync(() => PickAndOpenAsync(Strings.StartCreateTitle, create: true));

    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task OpenAsync() => _one.RunAsync(() => PickAndOpenAsync(Strings.StartOpenTitle, create: false));

    // The platform's folder picker can fail (no portal, a shell error): the page says so instead of the app ending.
    private async Task PickAndOpenAsync(string title, bool create)
    {
        string? folder;
        try
        {
            folder = await _dialogs.PickFolderAsync(title);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Trace.TraceWarning($"Start page: the folder picker failed: {e}");
            ErrorText = string.Format(CultureInfo.CurrentCulture, Strings.StartErrorPick, e.Message);
            return;
        }

        if (folder is not null)
        {
            await _open(new HostOpenRequest(folder, create));
        }
    }
}
