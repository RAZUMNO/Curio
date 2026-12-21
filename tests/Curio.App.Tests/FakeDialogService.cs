using System.Collections.Concurrent;
using Curio.App.Services;

namespace Curio.App.Tests;

/// <summary>
/// An <see cref="IDialogService"/> that answers from a script and records every question. The pickers hand out the folders and
/// files a test queued and are empty when nothing is queued (the user cancelled).
/// </summary>
public sealed class FakeDialogService : IDialogService
{
    private readonly ConcurrentQueue<bool> _confirms = new();
    private readonly ConcurrentQueue<IReadOnlyList<string>> _files = new();
    private readonly ConcurrentQueue<string?> _folders = new();

    /// <summary>The title of every question that was asked, in order.</summary>
    public ConcurrentQueue<string> ConfirmTitles { get; } = new();

    /// <summary>The message of every question that was asked, in order.</summary>
    public ConcurrentQueue<string> ConfirmMessages { get; } = new();

    /// <summary>The label of the confirm button of every question that was asked, in order.</summary>
    public ConcurrentQueue<string> ConfirmTexts { get; } = new();

    /// <summary>The title of every folder picker that was opened, in order.</summary>
    public ConcurrentQueue<string> FolderTitles { get; } = new();

    /// <summary>Queues the answer to the next question.</summary>
    public FakeDialogService Confirm(bool answer)
    {
        _confirms.Enqueue(answer);
        return this;
    }

    /// <summary>The answers to the questions, in order; a question past the end of the queue gets <c>false</c>.</summary>
    public ConcurrentQueue<bool> ConfirmAnswers => _confirms;

    /// <summary>Queues the paths the next file picker returns.</summary>
    public FakeDialogService PickFiles(params string[] paths)
    {
        _files.Enqueue(paths);
        return this;
    }

    /// <summary>Queues the path the next folder picker returns; <c>null</c> means the user cancelled.</summary>
    public FakeDialogService PickFolder(string? path)
    {
        _folders.Enqueue(path);
        return this;
    }

    public Task<bool> ConfirmAsync(string title, string message, string confirmText)
    {
        ArgumentNullException.ThrowIfNull(title);
        ArgumentNullException.ThrowIfNull(message);
        ArgumentNullException.ThrowIfNull(confirmText);
        ConfirmTitles.Enqueue(title);
        ConfirmMessages.Enqueue(message);
        ConfirmTexts.Enqueue(confirmText);
        return Task.FromResult(_confirms.TryDequeue(out var answer) && answer);
    }

    public Task<IReadOnlyList<string>> PickFilesAsync() =>
        Task.FromResult<IReadOnlyList<string>>(_files.TryDequeue(out var paths) ? paths : []);

    public Task<string?> PickFolderAsync(string title)
    {
        ArgumentNullException.ThrowIfNull(title);
        FolderTitles.Enqueue(title);
        return Task.FromResult(_folders.TryDequeue(out var folder) ? folder : null);
    }
}

/// <summary>An <see cref="IToastService"/> that keeps what it was shown.</summary>
public sealed class RecordingToastService : IToastService
{
    private readonly ConcurrentQueue<ToastMessage> _shown = new();

    /// <summary>Everything shown so far, in order.</summary>
    public IReadOnlyList<ToastMessage> Shown => [.. _shown];

    /// <summary>The last toast shown, or null.</summary>
    public ToastMessage? Last => _shown.LastOrDefault();

    /// <summary>Raised on the UI thread for every toast shown.</summary>
    public event Action<ToastMessage>? ToastShown;

    public void Show(ToastMessage toast)
    {
        ArgumentNullException.ThrowIfNull(toast);
        _shown.Enqueue(toast);
        ToastShown?.Invoke(toast);
    }
}

/// <summary>An <see cref="IAppSettingsStore"/> that keeps the settings in memory.</summary>
public sealed class InMemorySettingsStore : IAppSettingsStore
{
    private AppSettings _settings = new();

    public AppSettings Load() => _settings;

    public void Save(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _settings = settings;
    }
}