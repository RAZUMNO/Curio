using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Curio.App.Resources;
using Curio.App.Services;
using Curio.App.Themes;
using Curio.Core.Files;
using Curio.Core.Jobs;
using Curio.Core.Library;
using Curio.Data.Library;
using Curio.Data.Maintenance;
using Curio.Data.Thumbs;

namespace Curio.App.ViewModels;

/// <summary>One choice of "Play in grid"; a null value follows the Windows animation effects setting.</summary>
public sealed record PlayOption(PlayInGrid? Value, string Text);

/// <summary>Starts a files-root move; null when another one runs already. The shell's tracks it (<c>ShellViewModel.StartMove</c>).</summary>
public delegate Task<MoveResult>? MoveStarter(LibraryHost host, string target, IProgress<double> progress, CancellationToken ct);

/// <summary>
/// The settings window: a copy of the values, written only when the user saves and only for the fields they changed (so a
/// value the window cannot show exactly, or one saved meanwhile, stays as it is). Light or dark is the exception: it
/// shows at once (<see cref="Appearance"/>) and counts as no change to ask about. Number fields are text, parsed with the
/// current culture. The files root changes only by "Move files root…". <see cref="CloseAsync"/> (the window or the library
/// is closing) cancels what runs and completes when the library is let go. Public members are for the UI thread.
/// </summary>
public sealed partial class SettingsViewModel : ObservableObject
{
    private const decimal BytesPerGb = 1L << 30;
    private const decimal MinCacheCapGb = 0.25m;
    private const decimal MaxCacheCapGb = SettingsRepository.MaxThumbCacheCapBytes / BytesPerGb;
    private const decimal PixelsPerMegapixel = 1_000_000;
    private static readonly TimeSpan RebuildPollEvery = TimeSpan.FromSeconds(1);
    private static readonly string[] Edited =
        [nameof(BackupFolder), nameof(TrashDays), nameof(RememberDeleted), nameof(NearMatchThreshold), nameof(PixelLimitMegapixels), nameof(ThumbCacheCapGb), nameof(PlayInGrid), nameof(PlayWhileScrolling)];
    private static readonly string[] AppLevel = [nameof(PlayInGrid), nameof(PlayWhileScrolling)];   // kept in the app's own file

    private readonly LibraryHost _host;
    private readonly UiContext _ui;
    private readonly CancellationTokenSource _closing = new();
    private readonly List<Task> _work = [];
    private readonly Dictionary<string, string> _errors = [];
    private readonly Dictionary<string, object?> _loaded;
    private Task _watch = Task.CompletedTask;       // waiting for a queued rebuild to end
    private MoveFilesRootViewModel? _move;          // while its progress window is open
    private AppearanceViewModel? _appearance;       // made when the window asks for it, which is on the UI thread
    private int _backupVersion;
    private bool _closed;
    private bool _saved;

    public SettingsViewModel(LibraryHost host, UiContext ui)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(ui);
        _host = host;
        _ui = ui;
        var s = host.Session.Settings;
        var culture = CultureInfo.CurrentCulture;
        PlayOptions =
        [
            new PlayOption(null, Strings.SettingsPlayFollowWindows),
            new PlayOption(Services.PlayInGrid.Off, Strings.SettingsPlayOff),
            new PlayOption(Services.PlayInGrid.GifsOnly, Strings.SettingsPlayGifsOnly),
            new PlayOption(Services.PlayInGrid.GifsAndVideos, Strings.SettingsPlayGifsAndVideos),
        ];
        BackupFolder = s.BackupFolder ?? "";
        TrashDays = s.TrashDays.ToString(culture);
        RememberDeleted = s.RememberDeleted;
        NearMatchThreshold = s.NearMatchDistance.ToString(culture);
        PixelLimitMegapixels = (s.PixelLimit / PixelsPerMegapixel).ToString("0.######", culture);
        ThumbCacheCapGb = (s.ThumbCacheCapBytes / BytesPerGb).ToString("0.############", culture);
        var app = ui.AppSettings.Load();
        PlayInGrid = app.PlayInGrid;
        PlayWhileScrolling = app.PlayWhileScrolling;
        FilesRoot = host.Session.Layout.FilesRoot;
        DefaultBackupText = string.Format(culture, Strings.SettingsBackupDefault, LibraryPaths.DefaultLayout(host.Session.Layout.LibraryRoot).BackupFolder);
        _loaded = Edited.ToDictionary(n => n, Value);

        SaveCommand = new AsyncRelayCommand(() => Guarded.RunAsync(SaveAsync, Tell), () => !_closed);
        BrowseBackupCommand = OpensADialog(BrowseBackupAsync);
        MoveFilesRootCommand = OpensADialog(MoveFilesRootAsync);
        RebuildThumbnailsCommand = new AsyncRelayCommand(() => Guarded.RunAsync(RebuildAsync, Tell), () => !_closed && !RebuildQueued);
        ForgetOldFolderCommand = OpensADialog(ForgetOldFolderAsync);
        StartMove = static (h, target, progress, ct) => Task.Run(() => h.Move.RunAsync(target, progress, ct), CancellationToken.None);

        RebuildQueued = true;   // until the store said otherwise
        Track(CheckCleanupAsync());
        Track(CheckRebuildAsync());
        Track(ReadSizesAsync());
        Track(CheckBackupSyncAsync(BackupFolder));
    }

    private AsyncRelayCommand OpensADialog(Func<Task> run)
    {
        var one = new OneAtATime();
        return new AsyncRelayCommand(() => one.RunAsync(() => Guarded.RunAsync(run, Tell)), () => !_closed,
            AsyncRelayCommandOptions.AllowConcurrentExecutions);
    }

    /// <summary>The window is to close: saved, or the library is closing.</summary>
    public event Action? CloseRequested;

    /// <summary>A save found this field wrong: the window shows it.</summary>
    public event Action<string>? FieldRefused;

    public AppearanceViewModel Appearance => _appearance ??= new AppearanceViewModel(_ui.Themes, _ui.Pages, _ui.Toasts);

    /// <summary>The Updates section. Its switches act at once and are no part of Save.</summary>
    public UpdatesViewModel? Updates => _ui.Updates;

    public IAsyncRelayCommand SaveCommand { get; }

    /// <summary>While true the window takes no change: what Save writes is already read, and a later one would be lost.</summary>
    [ObservableProperty]
    public partial bool IsSaving { get; private set; }

    public IAsyncRelayCommand BrowseBackupCommand { get; }

    public IAsyncRelayCommand MoveFilesRootCommand { get; }

    public IAsyncRelayCommand RebuildThumbnailsCommand { get; }

    public IAsyncRelayCommand ForgetOldFolderCommand { get; }

    /// <summary>True while an earlier move's old copies are still recorded.</summary>
    [ObservableProperty]
    public partial bool CanForgetOldFolder { get; private set; }

    /// <summary>How "Move files root…" runs the move.</summary>
    public MoveStarter StartMove { get; init; }

    public IReadOnlyList<PlayOption> PlayOptions { get; }

    public string DefaultBackupText { get; }

    [ObservableProperty]
    public partial string FilesRoot { get; private set; }

    [ObservableProperty]
    public partial string BackupFolder { get; set; }

    [ObservableProperty]
    public partial string TrashDays { get; set; }

    [ObservableProperty]
    public partial bool RememberDeleted { get; set; }

    [ObservableProperty]
    public partial string NearMatchThreshold { get; set; }

    [ObservableProperty]
    public partial string PixelLimitMegapixels { get; set; }

    [ObservableProperty]
    public partial string ThumbCacheCapGb { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedPlayOption), nameof(CanPlayWhileScrolling))]
    public partial PlayInGrid? PlayInGrid { get; set; }

    [ObservableProperty]
    public partial bool PlayWhileScrolling { get; set; }

    /// <summary>With "Play in grid" Off nothing plays, so there is nothing to choose.</summary>
    public bool CanPlayWhileScrolling => PlayInGrid != Services.PlayInGrid.Off;

    public PlayOption SelectedPlayOption
    {
        get => PlayOptions.First(o => o.Value == PlayInGrid);
        set
        {
            if (value is not null) PlayInGrid = value.Value;
        }
    }

    [ObservableProperty]
    public partial string? CacheSizesText { get; private set; }

    /// <summary>That the backup folder is synced or on a network drive: information, it stops nothing.</summary>
    [ObservableProperty]
    public partial string? BackupFolderInfo { get; private set; }

    /// <summary>Why a save or a rebuild did not happen.</summary>
    [ObservableProperty]
    public partial string? StatusText { get; private set; }

    [ObservableProperty]
    public partial bool RebuildQueued { get; private set; }

    /// <summary>The message per invalid field, by property name.</summary>
    public IReadOnlyDictionary<string, string> Errors => _errors;

    public string? BackupFolderError => _errors.GetValueOrDefault(nameof(BackupFolder));

    public string? TrashDaysError => _errors.GetValueOrDefault(nameof(TrashDays));

    public string? NearMatchError => _errors.GetValueOrDefault(nameof(NearMatchThreshold));

    public string? PixelLimitError => _errors.GetValueOrDefault(nameof(PixelLimitMegapixels));

    public string? CacheCapError => _errors.GetValueOrDefault(nameof(ThumbCacheCapGb));

    /// <summary>Set while a field of the section is wrong, for its entry in the list.</summary>
    public string? LibraryProblem => Problem(BackupFolderError);

    public string? ImportProblem => Problem(TrashDaysError ?? NearMatchError);

    public string? GridProblem => Problem(PixelLimitError ?? CacheCapError);

    /// <summary>The window is gone: a light or dark that was not saved is undone.</summary>
    internal void LeaveAppearance() => _appearance?.Leave();

    private static string? Problem(string? error) => error is null ? null : Strings.SettingsSectionError;

    public bool IsDirty => !_saved && Edited.Any(IsEdited);

    /// <summary>Completes when the reads and checks running in the background ended (not the wait for a queued rebuild).</summary>
    internal Task SettledAsync() => Task.WhenAll(_work.ToArray());

    /// <summary>False when there are changes and the user wants to keep editing.</summary>
    public async Task<bool> CanCloseAsync() =>
        _closed || !IsDirty
        || await _ui.Dialogs.ConfirmAsync(Strings.SettingsDiscardTitle, Strings.SettingsDiscardMessage, Strings.SettingsDiscardConfirm);

    /// <summary>Cancels what runs, asks the window to close and completes when the library is let go.</summary>
    internal Task CloseAsync()
    {
        if (!_closed)
        {
            _closed = true;
            _closing.Cancel();
            NotifyCommands();
            _move?.RequestClose();   // the window on top first
            CloseRequested?.Invoke();
            LeaveAppearance();
        }

        // A running command is not waited for when it only waits for the user (a picker, a question): it looks at _closed after.
        return Task.WhenAll(_work.Append(_watch).ToArray());
    }

    private object? Value(string name) => name switch
    {
        nameof(BackupFolder) => BackupFolder,
        nameof(TrashDays) => TrashDays,
        nameof(RememberDeleted) => RememberDeleted,
        nameof(NearMatchThreshold) => NearMatchThreshold,
        nameof(PixelLimitMegapixels) => PixelLimitMegapixels,
        nameof(ThumbCacheCapGb) => ThumbCacheCapGb,
        nameof(PlayInGrid) => PlayInGrid,
        _ => PlayWhileScrolling,
    };

    private bool IsEdited(string name) => !Equals(_loaded[name], Value(name));

    // Library work the close waits for; a failure is traced, never lost in an unobserved task.
    private void Track(Task task)
    {
        _work.RemoveAll(t => t.IsCompleted);
        _work.Add(Observed(task));
    }

    private static async Task Observed(Task task)
    {
        try
        {
            await task;
        }
        catch (OperationCanceledException)
        {
            // closing
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Trace.TraceWarning($"Settings: {e.Message}");
        }
    }

    partial void OnBackupFolderChanged(string value)
    {
        if (_loaded is null) return;
        Validate(nameof(BackupFolder));
        Track(CheckBackupSyncAsync(value));
    }

    partial void OnTrashDaysChanged(string value) => Validate(nameof(TrashDays));

    partial void OnNearMatchThresholdChanged(string value) => Validate(nameof(NearMatchThreshold));

    partial void OnPixelLimitMegapixelsChanged(string value) => Validate(nameof(PixelLimitMegapixels));

    partial void OnThumbCacheCapGbChanged(string value) => Validate(nameof(ThumbCacheCapGb));

    partial void OnRebuildQueuedChanged(bool value) => RebuildThumbnailsCommand?.NotifyCanExecuteChanged();

    // A value the user did not edit is what the library has: it is neither checked nor written.
    private void Validate(string name)
    {
        if (_loaded is null) return;
        SetError(name, !IsEdited(name) ? null : name switch
        {
            nameof(BackupFolder) => BackupError(),
            nameof(TrashDays) => Whole(TrashDays, 1, 3650) is null ? Strings.SettingsTrashDaysRange : null,
            nameof(NearMatchThreshold) => Whole(NearMatchThreshold, 0, 20) is null ? Strings.SettingsNearMatchRange : null,
            nameof(PixelLimitMegapixels) => Number(PixelLimitMegapixels, 1, 2000) is null ? Strings.SettingsPixelLimitRange : null,
            _ => Number(ThumbCacheCapGb, MinCacheCapGb, MaxCacheCapGb) is null
                ? string.Format(CultureInfo.CurrentCulture, Strings.SettingsCacheCapRange, MinCacheCapGb, MaxCacheCapGb)   // "0,25" where a comma must be typed
                : null,
        });
    }

    // As typed: asked at every letter, so nothing of the disk. Saving looks closer (LibraryHost.InProgramFolder).
    private string? BackupError() =>
        LibraryPaths.Normalize(BackupFolder) is { } typed && LibraryPaths.Normalize(_host.ProgramFolder) is { } program
        && LibraryPaths.IsSameOrInside(typed, program) ? Strings.SettingsFolderInProgram :
        SettingsRepository.ValidateBackupFolder(_host.Session.Layout.LibraryRoot, _host.Session.Layout.FilesRoot, BackupFolder) switch
        {
            null => null,
            SettingsRepository.BackupFolderReserved => Strings.SettingsBackupReserved,
            _ => Strings.SettingsBackupInvalid,
        };

    private void SetError(string name, string? error)
    {
        if (error == _errors.GetValueOrDefault(name)) return;
        if (error is null) _errors.Remove(name);
        else _errors[name] = error;
        OnPropertyChanged(nameof(Errors));
        OnPropertyChanged(name switch
        {
            nameof(BackupFolder) => nameof(BackupFolderError),
            nameof(TrashDays) => nameof(TrashDaysError),
            nameof(NearMatchThreshold) => nameof(NearMatchError),
            nameof(PixelLimitMegapixels) => nameof(PixelLimitError),
            _ => nameof(CacheCapError),
        });
        OnPropertyChanged(name switch
        {
            nameof(BackupFolder) => nameof(LibraryProblem),
            nameof(TrashDays) or nameof(NearMatchThreshold) => nameof(ImportProblem),
            _ => nameof(GridProblem),
        });
    }

    // No group separators: "1.5" must not read as 15 where the point groups thousands.
    private static int? Whole(string text, int min, int max) =>
        int.TryParse(text, NumberStyles.Integer, CultureInfo.CurrentCulture, out var v) && v >= min && v <= max ? v : null;

    private static decimal? Number(string text, decimal min, decimal max) =>
        decimal.TryParse(text, NumberStyles.AllowLeadingWhite | NumberStyles.AllowTrailingWhite | NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
            CultureInfo.CurrentCulture, out var v) && v >= min && v <= max ? v : null;

    private async Task CheckCleanupAsync()
    {
        var pending = await Task.Run(() => _host.Move.PendingCleanupRoot is not null, _closing.Token);
        if (!_closed) CanForgetOldFolder = pending;
    }

    private async Task ForgetOldFolderAsync()
    {
        if (_closed) return;
        var forget = ForgetOldFolder.RunAsync(_host, _ui, () => _closed);
        Track(forget);
        await forget;
        if (!_closed) await CheckCleanupAsync();
    }

    private async Task ReadSizesAsync()
    {
        var size = await Task.Run(_host.Session.Thumbs.Size, _closing.Token);
        if (_closed) return;
        CacheSizesText = string.Format(CultureInfo.CurrentCulture, Strings.SettingsCacheSizes,
            InspectorViewModel.Size(size.SmallBytes), InspectorViewModel.Size(size.CachedBytes), InspectorViewModel.Size(size.FileBytes));
    }

    // The detector looks at the disk, so off the UI thread; only the answer for the folder typed last is shown.
    private async Task CheckBackupSyncAsync(string folder)
    {
        var version = ++_backupVersion;
        BackupFolderInfo = null;
        if (LibraryPaths.Normalize(folder) is not { } path) return;
        var hit = await Task.Run(() => _host.SyncDetector.Detect(path), _closing.Token);
        if (_closed || version != _backupVersion || hit is null) return;
        BackupFolderInfo = hit.Kind == SyncHitKind.NetworkDrive ? Strings.SettingsBackupNetwork
            : HostNoticeText.Named(hit.Provider) is { } name ? string.Format(CultureInfo.CurrentCulture, Strings.SettingsBackupSynced, name)
            : Strings.SettingsBackupSyncedUnnamed;
    }

    private async Task BrowseBackupAsync()
    {
        var folder = await _ui.Dialogs.PickFolderAsync(Strings.SettingsBackupPickTitle);
        if (folder is not null && !_closed) BackupFolder = folder;
    }

    private void Tell(string problem)
    {
        if (!_closed) StatusText = problem;
    }

    private Task SaveAsync()
    {
        if (_closed || Refused()) return Task.CompletedTask;
        var save = SaveCoreAsync();
        Track(save);
        return CloseSavedAsync(save);
    }

    // The question comes once the settings are stored, and before the window goes, which it belongs to. It is no part of
    // the tracked work: it waits only for the user.
    private async Task CloseSavedAsync(Task save)
    {
        await save;
        if (!_saved || _closed) return;
        await AskAboutFontAsync();
        if (!_closed) CloseRequested?.Invoke();
    }

    // Once per font, when a theme that offers it was saved and it is not there. Nothing is fetched without a yes.
    private async Task AskAboutFontAsync()
    {
        var themes = _ui.Themes;
        if (themes.Fonts is not { } fonts || themes.Pack.OptionalFont is not { } font) return;
        var store = _ui.AppSettings;
        if (store.Load().WasAskedAbout(font.Key) || fonts.State(font) != FontState.Missing) return;
        var download = await _ui.Dialogs.AskFontAsync(Question(font, () => Appearance.FontLicenceCommand.ExecuteAsync(null)));
        // Closed with the library, not answered: it is asked again.
        if (_closed) return;
        try
        {
            await Task.Run(() => store.Update(s => s.WasAskedAbout(font.Key)
                ? s
                : s with { FontsAsked = $"{s.FontsAsked} {font.Key}".TrimStart() }));
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            // It is asked again the next time; the answer is followed all the same.
            Trace.TraceWarning($"The answer about the font could not be saved: {e.Message}");
        }

        // It goes on without the window.
        if (download) _ = DownloadAndTellAsync(fonts, font, _ui.Toasts);
    }

    // Settings is closed by the time this download can fail, so a toast says why.
    private static async Task DownloadAndTellAsync(ThemeFonts fonts, OptionalFont font, IToastService toasts)
    {
        await fonts.DownloadAsync(font);
        if (fonts.State(font) == FontState.Failed)
            toasts.Show(new ToastMessage(AppearanceViewModel.FontFailureText(fonts, font), []));
    }

    internal static FontQuestion Question(OptionalFont font, Func<Task> licence) => new(
        Strings.FontAskTitle,
        string.Format(CultureInfo.CurrentCulture, Strings.FontAskMessage, font.Files.Sum(file => file.Size) / 1e6),
        Strings.FontDownload, Strings.FontUseBuiltIn, Strings.FontLicenceRead, licence);

    private async Task SaveCoreAsync()
    {
        StatusText = null;
        // A move since the folder was typed (from this window or not) can have put it inside the files root, where the data
        // layer would silently use the default instead.
        Validate(nameof(BackupFolder));
        if (Refused()) return;
        IsSaving = true;
        try
        {
            await WriteAsync();
        }
        finally
        {
            IsSaving = false;
        }
    }

    private async Task WriteAsync()
    {
        // The current settings, not the ones the window opened with: only what the user edited here is replaced.
        var current = _host.Session.Settings;
        var next = current;
        if (IsEdited(nameof(BackupFolder))) next = next with { BackupFolder = string.IsNullOrWhiteSpace(BackupFolder) ? null : BackupFolder };
        if (IsEdited(nameof(TrashDays))) next = next with { TrashDays = Whole(TrashDays, 1, 3650)!.Value };
        if (IsEdited(nameof(RememberDeleted))) next = next with { RememberDeleted = RememberDeleted };
        if (IsEdited(nameof(NearMatchThreshold))) next = next with { NearMatchDistance = Whole(NearMatchThreshold, 0, 20)!.Value };
        if (IsEdited(nameof(PixelLimitMegapixels)))
            next = next with { PixelLimit = (long)decimal.Round(Number(PixelLimitMegapixels, 1, 2000)!.Value * PixelsPerMegapixel) };
        if (IsEdited(nameof(ThumbCacheCapGb)))
        {
            var gb = Number(ThumbCacheCapGb, MinCacheCapGb, MaxCacheCapGb)!.Value;
            next = next with { ThumbCacheCapBytes = (long)decimal.Round(gb * BytesPerGb) };
        }

        // Asked for before the first wait: the library can close while it saves, and the window then shows what is being
        // written and not what was stored before.
        if (_appearance is { } appearance && await appearance.KeepAsync() is { } unkept)
        {
            StatusText = string.Format(CultureInfo.CurrentCulture, Strings.SettingsSaveFailed, unkept);
            return;
        }

        try
        {
            if (next.BackupFolder is { } backups && IsEdited(nameof(BackupFolder)) && await Task.Run(() => _host.InProgramFolder(backups)))
            {
                SetError(nameof(BackupFolder), Strings.SettingsFolderInProgram);
                IsSaving = false;   // the window can then go to the field
                Refused();
                return;
            }

            if (next != current) await Task.Run(() => _host.Session.SaveSettingsAsync(next));
            if (next.ThumbCacheCapBytes < current.ThumbCacheCapBytes) await EvictAsync();
        }
        catch (LibraryBusyException)
        {
            StatusText = Strings.SettingsBusy;
            return;
        }
        catch (ArgumentException e) when (e.Message.StartsWith(SettingsRepository.BackupFolderInMove, StringComparison.Ordinal))
        {
            SetError(nameof(BackupFolder), Strings.SettingsBackupInMove);
            IsSaving = false;
            Refused();
            return;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Trace.TraceWarning($"Settings could not be saved: {e}");
            StatusText = string.Format(CultureInfo.CurrentCulture, Strings.SettingsSaveFailed, e.Message);
            return;
        }

        if (AppLevel.Any(IsEdited) && await SavePlaySettingsAsync() is { } failure)
        {
            // The library took its part: that is announced and no longer counts as a change. The window stays for the rest.
            foreach (var name in Edited)
            {
                if (!AppLevel.Contains(name)) _loaded[name] = Value(name);
            }

            if (next != current) _host.RaiseSettingsChanged();
            StatusText = string.Format(CultureInfo.CurrentCulture, Strings.SettingsPlaySaveFailed, failure);
            return;
        }

        _saved = true;
        _host.RaiseSettingsChanged();
    }

    // True, with the window told which field to show (the first in the window's order), while one is wrong.
    private bool Refused()
    {
        if (Edited.FirstOrDefault(_errors.ContainsKey) is not { } field) return false;
        FieldRefused?.Invoke(field);
        return true;
    }

    // The app's own settings file, apart from the library's: null when saved, else why not.
    private async Task<string?> SavePlaySettingsAsync()
    {
        var (store, play, scrolling) = (_ui.AppSettings, PlayInGrid, PlayWhileScrolling);
        var (playEdited, scrollingEdited) = (IsEdited(nameof(PlayInGrid)), IsEdited(nameof(PlayWhileScrolling)));
        try
        {
            await Task.Run(() => store.Update(saved =>
            {
                if (playEdited) saved = saved with { PlayInGrid = play };
                if (scrollingEdited) saved = saved with { PlayWhileScrolling = scrolling };
                return saved;
            }));
            return null;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Trace.TraceWarning($"App settings could not be saved: {e}");
            return e.Message;
        }
    }

    // A lowered cap applies now, not at the next cached thumbnail. Best effort: the settings are saved whatever happens.
    private async Task EvictAsync()
    {
        if (!_host.Session.FilesRootAvailable) return;   // what is evicted could not be made again
        try
        {
            await Task.Run(() => _host.Session.Thumbs.EvictToCapAsync(_host.Session.Settings.ThumbCacheCapBytes));
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Trace.TraceWarning($"The thumbnail cache could not be made smaller now: {e.Message}");
        }
    }

    private async Task MoveFilesRootAsync()
    {
        if (!_host.Session.FilesRootAvailable)
        {
            StatusText = Strings.ToastFilesUnavailable;
            return;
        }

        if (await _ui.Dialogs.PickFolderAsync(Strings.SettingsMovePickTitle) is not { } target || _closed) return;
        StatusText = null;
        if (await Task.Run(() => _host.InProgramFolder(target)))
        {
            Tell(Strings.SettingsFolderInProgram);
            return;
        }

        if (!await _ui.Dialogs.ConfirmAsync(Strings.SettingsMoveConfirmTitle, Strings.SettingsMoveConfirmMessage, Strings.SettingsMoveConfirmButton) || _closed)
            return;

        var move = new MoveFilesRootViewModel(_host, target, StartMove, _ui.Dispatcher);
        _move = move;
        try
        {
            var run = move.RunAsync(_closing.Token);
            Track(run);
            var shown = _ui.Dialogs.ShowMoveProgressAsync(move);
            await run;
            if (!_closed)
            {
                FilesRoot = _host.Session.Layout.FilesRoot;
                Validate(nameof(BackupFolder));   // a folder typed before can be inside the new root
            }

            await shown;
        }
        finally
        {
            _move = null;
        }
    }

    private async Task RebuildAsync()
    {
        if (_closed || RebuildQueued) return;
        // A rebuild would only queue and wait: said now instead.
        if (!_host.Session.FilesRootAvailable)
        {
            StatusText = Strings.ToastFilesUnavailable;
            return;
        }
        RebuildQueued = true;   // at once, so a second press adds no second job
        var rebuild = EnqueueRebuildAsync();
        Track(rebuild);
        await rebuild;
    }

    private async Task EnqueueRebuildAsync()
    {
        try
        {
            await Task.Run(async () =>
            {
                if (!await _host.Jobs.HasUnfinishedAsync(ThumbnailService.RebuildJobType))
                {
                    await _host.Scheduler.EnqueueAsync(ThumbnailService.RebuildJobType,
                        JsonSerializer.Serialize(new ThumbRebuildPayload(0), JobJson.Default.ThumbRebuildPayload));
                }
            });
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Trace.TraceWarning($"The thumbnail rebuild could not be queued: {e}");
            RebuildQueued = false;
            StatusText = string.Format(CultureInfo.CurrentCulture, Strings.ToastActionFailed, e.Message);
            return;
        }

        if (_closed) return;
        await ReadSizesAsync();
        await CheckRebuildAsync();
    }

    private Task<bool> RebuildUnfinishedAsync() => Task.Run(() => _host.Jobs.HasUnfinishedAsync(ThumbnailService.RebuildJobType));

    private async Task CheckRebuildAsync()
    {
        var queued = await RebuildUnfinishedAsync();
        if (_closed) return;
        RebuildQueued = queued;
        if (queued && _watch.IsCompleted) _watch = Observed(WaitForRebuildAsync());
    }

    // Looks until no rebuild is left, then reads the sizes again.
    private async Task WaitForRebuildAsync()
    {
        do
        {
            await _ui.Delay(RebuildPollEvery, _closing.Token);
        }
        while (await RebuildUnfinishedAsync() && !_closed);

        if (_closed) return;
        RebuildQueued = false;
        await ReadSizesAsync();
    }

    private void NotifyCommands()
    {
        SaveCommand.NotifyCanExecuteChanged();
        BrowseBackupCommand.NotifyCanExecuteChanged();
        MoveFilesRootCommand.NotifyCanExecuteChanged();
        ForgetOldFolderCommand.NotifyCanExecuteChanged();
        RebuildThumbnailsCommand.NotifyCanExecuteChanged();
    }
}
