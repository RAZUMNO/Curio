using System.Diagnostics;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using Curio.App.Resources;
using Curio.App.Services;
using Curio.Core.Search;

namespace Curio.App.ViewModels;

/// <summary>
/// The grid of one library: runs a search and streams its ids into <see cref="Items"/>. One search streams at a time: a new
/// one cancels the one before and waits for it. Everything a search posts to the UI carries its number and is dropped there
/// when a newer search (or <see cref="CloseAsync"/>) has taken over. Public members are for the UI thread.
/// </summary>
public sealed partial class GridViewModel : ObservableObject
{
    private readonly LibraryHost _host;
    private readonly UiContext _ui;
    private readonly ISearchEngine _search;
    private CancellationTokenSource? _cts;
    private Task _run = Task.CompletedTask;
    private int _current;   // the number of the latest search; written on the UI thread
    private bool _painted;
    private bool _closed;

    public GridViewModel(LibraryHost host, UiContext ui)
        : this(host, ui, host.Search)
    {
    }

    internal GridViewModel(LibraryHost host, UiContext ui, ISearchEngine search)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(ui);
        ArgumentNullException.ThrowIfNull(search);
        _host = host;
        _ui = ui;
        _search = search;
        CountText = Count(Strings.StatusItemCount, 0);
    }

    public ResultList Items { get; } = new();

    /// <summary>"1,234 files…" while ids stream in, "1,234 files" when they are all there.</summary>
    [ObservableProperty]
    public partial string CountText { get; private set; }

    /// <summary>True when the last search finished without finding anything.</summary>
    [ObservableProperty]
    public partial bool FoundNothing { get; private set; }

    /// <summary>Raised once, after the grid was first laid out.</summary>
    public event Action? FirstPaint;

    /// <summary>The search failed, with the message; the grid is empty.</summary>
    public event Action<string>? Failed;

    public event Action<IReadOnlyList<DeletedHashNotice>>? DeletedFound;

    /// <summary>Replaces the grid's content with the result of <paramref name="request"/>; completes when the stream ended.</summary>
    public Task RunAsync(SearchRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (_closed) return Task.CompletedTask;
        var previous = (Task: _run, Cts: _cts);
        previous.Cts?.Cancel();
        var cts = _cts = new CancellationTokenSource();
        var number = ++_current;
        Items.Reset();
        FoundNothing = false;
        CountText = Count(Strings.StatusItemCountStreaming, 0);
        return _run = RunCoreAsync(request, number, previous.Task, previous.Cts, cts.Token);
    }

    public void Painted()
    {
        if (_painted || _closed) return;
        _painted = true;
        FirstPaint?.Invoke();
    }

    /// <summary>The library is closing: cancels the running search and completes when it let go of the library.</summary>
    public Task CloseAsync()
    {
        _closed = true;
        _current++;
        _cts?.Cancel();
        return _run;
    }

    // Never throws: a failure is posted to the UI, a cancellation ends quietly.
    private async Task RunCoreAsync(SearchRequest request, int number, Task previous, CancellationTokenSource? previousCts,
        CancellationToken ct)
    {
        await previous.ConfigureAwait(false);
        previousCts?.Dispose();
        if (ct.IsCancellationRequested) return;
        _host.Maintenance.SearchStarted();
        try
        {
            var notices = NotifyDeletedAsync(request, number, ct);
            try
            {
                await Task.Run(async () =>
                {
                    await foreach (var chunk in _search.StreamIdsAsync(request, ct).WithCancellation(ct).ConfigureAwait(false))
                    {
                        Post(number, () =>
                        {
                            Items.Append(chunk);
                            CountText = Count(Strings.StatusItemCountStreaming, Items.Count);
                        });
                    }
                }, ct).ConfigureAwait(false);
                Post(number, () =>
                {
                    CountText = Count(Strings.StatusItemCount, Items.Count);
                    FoundNothing = Items.Count == 0;
                });
            }
            finally
            {
                await notices.ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // A newer search, or the library closing.
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Trace.TraceWarning($"Search failed: {e}");
            Post(number, () =>
            {
                Items.Reset();
                CountText = Count(Strings.StatusItemCount, 0);
                Failed?.Invoke(e.Message);
            });
        }
        finally
        {
            _host.Maintenance.SearchEnded();
        }
    }

    // The "you deleted this file" lines are extra: their failure does not fail the search.
    private async Task NotifyDeletedAsync(SearchRequest request, int number, CancellationToken ct)
    {
        try
        {
            var found = await _search.DeletedHashesAsync(request.Query, ct).ConfigureAwait(false);
            if (found.Count > 0) Post(number, () => DeletedFound?.Invoke(found));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Trace.TraceWarning($"The deleted hashes could not be looked up: {e.Message}");
        }
    }

    private void Post(int number, Action action) => _ui.Dispatcher.Post(() =>
    {
        if (number == Volatile.Read(ref _current)) action();
    });

    private static string Count(string format, int count) => string.Format(CultureInfo.CurrentCulture, format, count);
}
