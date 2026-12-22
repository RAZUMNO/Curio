using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using Curio.App.Resources;
using Curio.App.Services;
using Curio.Core.Thumbs;

namespace Curio.App.ViewModels;

/// <summary>
/// The newcomer beside what it matches, as pictures held in memory only. Both are made off the UI thread;
/// <see cref="Close"/> cancels what is still being made.
/// </summary>
public sealed partial class ReviewPeekViewModel : ObservableObject
{
    private readonly CancellationTokenSource _cts = new();
    private readonly IUiDispatcher _ui;
    private bool _closed;

    internal ReviewPeekViewModel(IUiDispatcher ui, string name, string matchTitle, string? matchHash,
        Func<CancellationToken, Task<EncodedThumb?>> newcomer, Func<CancellationToken, Task<EncodedThumb?>>? match)
    {
        _ui = ui;
        Name = name;
        MatchTitle = matchTitle;
        MatchHash = matchHash;
        NewNote = Strings.ReviewPeekLoading;
        MatchNote = match is null ? null : Strings.ReviewPeekLoading;
        var ct = _cts.Token;
        Loaded = Task.WhenAll(
            LoadAsync(newcomer, ct, t => (NewImage, NewNote) = (t, t is null ? Strings.ReviewNoPreview : null)),
            match is null ? Task.CompletedTask : LoadAsync(match, ct, t => (MatchImage, MatchNote) = (t, t is null ? Strings.ReviewNoPreview : null)));
    }

    public string Name { get; }

    public string MatchTitle { get; }

    /// <summary>The SHA-256 of a match that is gone.</summary>
    public string? MatchHash { get; }

    public bool HasMatchHash => MatchHash is not null;

    [ObservableProperty]
    public partial EncodedThumb? NewImage { get; private set; }

    [ObservableProperty]
    public partial EncodedThumb? MatchImage { get; private set; }

    [ObservableProperty]
    public partial string? NewNote { get; private set; }

    [ObservableProperty]
    public partial string? MatchNote { get; private set; }

    /// <summary>Completes when nothing is being made any more.</summary>
    internal Task Loaded { get; }

    /// <summary>Raised once, when the library closes or the window does.</summary>
    public event Action? Closed;

    public void Close()
    {
        if (_closed) return;
        _closed = true;
        _cts.Cancel();
        Closed?.Invoke();
    }

    // Never throws.
    private async Task LoadAsync(Func<CancellationToken, Task<EncodedThumb?>> make, CancellationToken ct, Action<EncodedThumb?> show)
    {
        EncodedThumb? thumb = null;
        try
        {
            thumb = await Task.Run(() => make(ct), ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Trace.TraceWarning($"Review: a preview could not be made: {e.Message}");
        }

        if (ct.IsCancellationRequested) return;
        var shown = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _ui.Post(() =>
        {
            if (!_closed) show(thumb);
            shown.SetResult();
        });
        await shown.Task.ConfigureAwait(false);
    }
}
