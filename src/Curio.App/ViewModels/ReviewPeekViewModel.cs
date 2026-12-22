using System.Diagnostics;
using Avalonia.Media.Imaging;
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
            LoadAsync(newcomer, ct, (t, b) => (NewImage, NewNote, NewBitmap) = (t, b is null ? Strings.ReviewNoPreview : null, b)),
            match is null ? Task.CompletedTask
                : LoadAsync(match, ct, (t, b) => (MatchImage, MatchNote, MatchBitmap) = (t, b is null ? Strings.ReviewNoPreview : null, b)));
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

    /// <summary><see cref="NewImage"/> decoded; null when it cannot be.</summary>
    [ObservableProperty]
    public partial Bitmap? NewBitmap { get; private set; }

    [ObservableProperty]
    public partial Bitmap? MatchBitmap { get; private set; }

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
        Closed?.Invoke();   // the window lets go of the pictures first
        NewBitmap?.Dispose();
        MatchBitmap?.Dispose();
    }

    // Never throws.
    private async Task LoadAsync(Func<CancellationToken, Task<EncodedThumb?>> make, CancellationToken ct, Action<EncodedThumb?, Bitmap?> show)
    {
        EncodedThumb? thumb = null;
        Bitmap? bitmap = null;
        try
        {
            (thumb, bitmap) = await Task.Run(async () =>
            {
                var made = await make(ct).ConfigureAwait(false);
                return (made, made is null ? null : Decode(made));
            }, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Trace.TraceWarning($"Review: a preview could not be made: {e.Message}");
        }

        if (ct.IsCancellationRequested)
        {
            bitmap?.Dispose();
            return;
        }

        var shown = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _ui.Post(() =>
        {
            try
            {
                if (_closed) bitmap?.Dispose();
                else show(thumb, bitmap);
            }
            finally
            {
                shown.SetResult();
            }
        });
        await shown.Task.ConfigureAwait(false);
    }

    // A damaged cached thumbnail shows as no preview, never as a crash.
    private static Bitmap? Decode(EncodedThumb thumb)
    {
        try
        {
            using var bytes = new MemoryStream(thumb.Data, writable: false);
            return new Bitmap(bytes);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Trace.TraceWarning($"Review: a preview could not be decoded: {e.Message}");
            return null;
        }
    }
}
