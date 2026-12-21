using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Curio.App.Resources;
using Curio.App.Services;

namespace Curio.App.ViewModels;

/// <summary>Opens a library the way the shell does; the start page goes through it so the tests can watch it.</summary>
public interface ILibraryOpener
{
    Task OpenAsync(HostOpenRequest request);
}

/// <summary>
/// The page shown when no library is open: "Create library…" and "Open library…", each picking a folder and opening it
/// through the shell, and the sentence for a failed open.
/// </summary>
public sealed partial class StartPageViewModel : ObservableObject, ILibraryOpener
{
    private readonly UiContext _ui;
    private readonly ILibraryOpener _opener;

    [ObservableProperty]
    private string? _error;

    /// <summary>True while a picker is up or a library is opening: the buttons are disabled so nothing starts twice.</summary>
    [ObservableProperty]
    private bool _busy;

    public StartPageViewModel(UiContext ui, ILibraryOpener opener)
    {
        ArgumentNullException.ThrowIfNull(ui);
        ArgumentNullException.ThrowIfNull(opener);
        _ui = ui;
        _opener = opener;
    }

    /// <summary>
    /// The settings store whose last-library path this page reads and clears: a folder that turns out not to be a library is
    /// forgotten, every other failure keeps it remembered. Null in a test that has no settings to clear.
    /// </summary>
    public IAppSettingsStore? RememberedPath { get; set; }

    /// <summary>The sentence for a failed open, or null while nothing failed.</summary>
    public string? ErrorText => Error;

    /// <summary>The sentence <see cref="OpenFailure"/> gets on this page (one per failure; the unreadable one carries the detail).</summary>
    public static string FailureText(OpenFailure failure, string? detail) => HostNoticeText.For(failure, detail) ?? "";

    /// <summary>Shows <paramref name="failure"/> as the page's error (the shell calls this when an open fails).</summary>
    public void ShowError(OpenFailure failure, string? detail) => Error = HostNoticeText.For(failure, detail);

    /// <summary>
    /// Shows <paramref name="failure"/> as the page's error. The remembered path is cleared only for
    /// <see cref="OpenFailure.NotALibrary"/>: every other failure keeps it, so the next launch tries again.
    /// </summary>
    public void Fail(OpenFailure failure, string? detail)
    {
        if (failure == OpenFailure.NotALibrary && RememberedPath is { } settings)
        {
            settings.Save(settings.Load() with { LastLibraryPath = null });
        }

        ShowError(failure, detail);
    }

    /// <summary>"Create library…": picks a folder and opens a new library there.</summary>
    [RelayCommand]
    private Task CreateAsync() => PickAsync(create: true);

    /// <summary>"Open library…": picks a folder and opens the library in it.</summary>
    [RelayCommand]
    private Task OpenAsync() => PickAsync(create: false);

    Task ILibraryOpener.OpenAsync(HostOpenRequest request) => OpenAsync(request);

    /// <summary>
    /// Opens <paramref name="request"/>: a successful open clears the page's error, and a folder that turns out not to be a
    /// library is forgotten so the next launch does not fail the same way.
    /// </summary>
    public async Task OpenAsync(HostOpenRequest request)
    {
        Error = null;
        try
        {
            await _opener.OpenAsync(request);
        }
        catch (LibraryOpenException e)
        {
            Fail(e.Failure, e.Detail);
            throw;
        }
    }

    private async Task PickAsync(bool create)
    {
        if (Busy) return;
        Busy = true;
        Error = null;
        try
        {
            var folder = await _ui.Dialogs.PickFolderAsync(create ? Strings.StartPickNewFolder : Strings.StartPickLibraryFolder);
            if (folder is null) return;   // cancelled: nothing happens
            await OpenAsync(new HostOpenRequest(folder, create));
        }
        finally
        {
            Busy = false;
        }
    }
}