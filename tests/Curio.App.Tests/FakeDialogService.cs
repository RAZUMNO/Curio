using Curio.App.Services;
using Curio.App.ViewModels;
using Curio.Data.Library;

namespace Curio.App.Tests;

/// <summary>Answers dialogs from queues the test fills; records what was asked.</summary>
public sealed class FakeDialogService : IDialogService
{
    private readonly List<string> _folderTitles = [];
    private readonly List<(string Title, string Message, string ConfirmText)> _confirms = [];

    public Queue<string?> FolderAnswers { get; } = new();

    public Queue<IReadOnlyList<string>> FileAnswers { get; } = new();

    public bool ConfirmAnswer { get; set; } = true;

    /// <summary>Whether the user asks for the download in the question about a font.</summary>
    public bool FontAnswer { get; set; }

    /// <summary>Runs while the question about a font is up.</summary>
    public Action? OnFontQuestion { get; set; }

    public List<FontQuestion> FontQuestions { get; } = [];

    public Task<bool> AskFontAsync(FontQuestion question)
    {
        FontQuestions.Add(question);
        OnFontQuestion?.Invoke();
        return Task.FromResult(FontAnswer);
    }

    /// <summary>What the user does in the folder name dialog; null cancels it.</summary>
    public Func<FolderNameViewModel, Task>? OnFolderName { get; set; }

    public List<FolderNameViewModel> FolderNames { get; } = [];

    public async Task<bool> ShowFolderNameAsync(FolderNameViewModel vm)
    {
        FolderNames.Add(vm);
        var done = false;
        vm.Closed += d => done = d;
        if (OnFolderName is { } act) await act(vm);
        if (!vm.IsClosed) vm.Cancel();
        return done;
    }

    /// <summary>What the user does in the "Add to folder" picker; null cancels it.</summary>
    public Func<FolderPickerViewModel, Task>? OnFolderPicker { get; set; }

    public List<FolderPickerViewModel> FolderPickers { get; } = [];

    public async Task<bool> ShowFolderPickerAsync(FolderPickerViewModel vm)
    {
        FolderPickers.Add(vm);
        if (OnFolderPicker is { } act) await act(vm);
        if (!vm.IsClosed) vm.Cancel();
        return vm.Chosen is not null;
    }

    /// <summary>Stands for the user in the export dialog; null closes it at once.</summary>
    public Func<ExportViewModel, Task>? ExportDialog { get; set; }

    public List<ExportViewModel> ExportDialogs { get; } = [];

    public Task ShowExportAsync(ExportViewModel vm)
    {
        ExportDialogs.Add(vm);
        return ExportDialog?.Invoke(vm) ?? Task.CompletedTask;
    }

    /// <summary>The folder picker that stays open until the test answers it.</summary>
    public TaskCompletionSource<string?>? PendingFolder { get; set; }

    /// <summary>What a folder picker throws, or null.</summary>
    public Exception? PickError { get; set; }

    public IReadOnlyList<string> FolderTitles => _folderTitles;

    public IReadOnlyList<(string Title, string Message, string ConfirmText)> Confirms => _confirms;

    public int FilePicks { get; private set; }

    /// <summary>What the import options dialog answers once the scan finished (false: cancelled).</summary>
    public bool ImportAnswer { get; set; }

    /// <summary>Runs instead of the default "wait for the scan, answer <see cref="ImportAnswer"/>".</summary>
    public Func<ImportOptionsViewModel, Task<bool>>? ImportDialog { get; set; }

    public List<ImportOptionsViewModel> ImportDialogs { get; } = [];

    public async Task<bool> ShowImportOptionsAsync(ImportOptionsViewModel vm)
    {
        ImportDialogs.Add(vm);
        if (ImportDialog is { } dialog) return await dialog(vm);
        await vm.ScanFinished;
        return ImportAnswer;
    }

    /// <summary>Runs while the settings window "is open"; null closes it at once.</summary>
    public Func<SettingsViewModel, Task>? SettingsDialog { get; set; }

    public List<SettingsViewModel> SettingsDialogs { get; } = [];

    /// <summary>Runs while the move progress window "is open"; null waits for the move.</summary>
    public Func<MoveFilesRootViewModel, Task>? MoveDialog { get; set; }

    public List<MoveFilesRootViewModel> MoveDialogs { get; } = [];

    /// <summary>Runs while the "Make a thumbnail" window "is open"; null closes it at once.</summary>
    public Func<MakeThumbnailViewModel, Task>? MakeThumbnailDialog { get; set; }

    public List<MakeThumbnailViewModel> MakeThumbnailDialogs { get; } = [];

    public Task ShowMakeThumbnailAsync(MakeThumbnailViewModel vm)
    {
        MakeThumbnailDialogs.Add(vm);
        return MakeThumbnailDialog?.Invoke(vm) ?? Task.CompletedTask;
    }

    public Task ShowSettingsAsync(SettingsViewModel vm)
    {
        SettingsDialogs.Add(vm);
        return SettingsDialog?.Invoke(vm) ?? Task.CompletedTask;
    }

    /// <summary>Runs while the "Locate folder" window "is open"; null closes it at once.</summary>
    public Func<RelocateViewModel, Task>? RelocateDialog { get; set; }

    public List<RelocateViewModel> RelocateDialogs { get; } = [];

    public Task ShowRelocateAsync(RelocateViewModel vm)
    {
        RelocateDialogs.Add(vm);
        return RelocateDialog?.Invoke(vm) ?? Task.CompletedTask;
    }

    public Task ShowMoveProgressAsync(MoveFilesRootViewModel vm)
    {
        MoveDialogs.Add(vm);
        return MoveDialog?.Invoke(vm) ?? vm.Done;
    }

    /// <summary>Runs instead of answering <see cref="ConfirmAnswer"/> at once.</summary>
    public Func<Task<bool>>? Confirm { get; set; }

    public bool LastCancelByDefault { get; private set; }

    /// <summary>Stands for the user in the rename, synonym or parent window; null closes it at once.</summary>
    public Func<TagNameDialogViewModel, Task>? TagNameDialog { get; set; }

    public List<TagNameDialogViewModel> TagNameDialogs { get; } = [];

    public async Task<bool> ShowTagNameAsync(TagNameDialogViewModel vm)
    {
        TagNameDialogs.Add(vm);
        var done = false;
        vm.Closed += closed => done = closed;
        if (TagNameDialog is { } dialog) await dialog(vm);
        return done;
    }

    /// <summary>Stands for the user in "Clear unused tags": true presses Delete. Null cancels.</summary>
    public Func<UnusedTagsViewModel, Task<bool>>? UnusedDialog { get; set; }

    public List<UnusedTagsViewModel> UnusedDialogs { get; } = [];

    public Task<bool> ShowUnusedTagsAsync(UnusedTagsViewModel vm)
    {
        UnusedDialogs.Add(vm);
        return UnusedDialog?.Invoke(vm) ?? Task.FromResult(false);
    }

    /// <summary>The "Restore a backup" window; null cancels it.</summary>
    public Func<RestoreBackupViewModel, Task<BackupFile?>>? BackupDialog { get; set; }

    public List<RestoreBackupViewModel> BackupDialogs { get; } = [];

    public Task<BackupFile?> PickBackupAsync(RestoreBackupViewModel vm)
    {
        BackupDialogs.Add(vm);
        return BackupDialog?.Invoke(vm) ?? Task.FromResult<BackupFile?>(null);
    }

    public bool LastDanger { get; private set; }

    public Task<bool> ConfirmAsync(string title, string message, string confirmText, bool cancelByDefault = false, bool danger = false)
    {
        LastCancelByDefault = cancelByDefault;
        LastDanger = danger;
        _confirms.Add((title, message, confirmText));
        return Confirm?.Invoke() ?? Task.FromResult(ConfirmAnswer);
    }

    public Task<IReadOnlyList<string>> PickFilesAsync()
    {
        FilePicks++;
        return Task.FromResult(FileAnswers.Count > 0 ? FileAnswers.Dequeue() : (IReadOnlyList<string>)[]);
    }

    public Task<string?> PickFolderAsync(string title)
    {
        _folderTitles.Add(title);
        if (PickError is { } error) throw error;
        if (PendingFolder is { } open) return open.Task;
        return Task.FromResult(FolderAnswers.Count > 0 ? FolderAnswers.Dequeue() : null);
    }
}

/// <summary>Records every toast the app shows (the real host is a view-model the shell owns).</summary>
public sealed class FakeToastService : IToastService, IToastTracker
{
    private readonly HashSet<ToastMessage> _withdrawn = new(ReferenceEqualityComparer.Instance);

    public bool IsPending(ToastMessage toast)
    {
        lock (_lock) return _shown.Any(t => ReferenceEquals(t, toast)) && !_withdrawn.Contains(toast);
    }

    public void Withdraw(ToastMessage toast)
    {
        lock (_lock) _withdrawn.Add(toast);
    }

    private readonly List<ToastMessage> _shown = [];
    private readonly object _lock = new();

    public IReadOnlyList<ToastMessage> Shown
    {
        get
        {
            lock (_lock) return [.. _shown];
        }
    }

    public void Show(ToastMessage toast)
    {
        ArgumentNullException.ThrowIfNull(toast);
        lock (_lock) _shown.Add(toast);
    }
}
