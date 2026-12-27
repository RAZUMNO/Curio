using Curio.App.Services;

namespace Curio.App.ViewModels;

/// <summary>
/// Gives the sidebar's rows their covers: only the rows on screen have one, and only theirs are asked of the counts and
/// read. A row that leaves the screen gives up its request and its picture. UI thread only.
/// </summary>
public sealed class SidebarCovers
{
    private readonly SidebarCounts _counts;
    private readonly IUiDispatcher _ui;
    private readonly Dictionary<SidebarRowViewModel, CancellationTokenSource?> _shown = [];
    private bool _closed;

    public SidebarCovers(SidebarCounts counts, CoverLoader loader, IUiDispatcher ui)
    {
        ArgumentNullException.ThrowIfNull(counts);
        ArgumentNullException.ThrowIfNull(loader);
        ArgumentNullException.ThrowIfNull(ui);
        (_counts, Loader, _ui) = (counts, loader, ui);
    }

    internal CoverLoader Loader { get; }

    /// <summary>The rows on screen now, folders and smart folders.</summary>
    public void Show(IReadOnlyList<FolderRowViewModel> folders, IReadOnlyList<SmartRowViewModel> smart)
    {
        ArgumentNullException.ThrowIfNull(folders);
        ArgumentNullException.ThrowIfNull(smart);
        if (_closed) return;
        HashSet<SidebarRowViewModel> now = [.. folders, .. smart];
        foreach (var row in _shown.Keys.Where(r => !now.Contains(r)).ToList())
        {
            Drop(row);
            _shown.Remove(row);
        }

        foreach (var row in now) _shown.TryAdd(row, null);
        _counts.Want([.. folders.Select(r => r.Id)], [.. smart.Select(r => r.Id)]);
        Apply(_counts.Current);
    }

    /// <summary>The numbers changed, and with them perhaps which file covers a row.</summary>
    public void Apply(SidebarNumbers? numbers)
    {
        if (_closed || numbers is null) return;
        foreach (var row in _shown.Keys.ToList())
        {
            long? file = numbers.Covers.TryGetValue(row.Id, out var id) ? id : null;
            if (file == row.CoverFile) continue;
            if (file is not { } wanted)
            {
                Drop(row);
                continue;
            }

            // The old picture stays until the new one is there.
            _shown[row]?.Cancel();
            var cancel = _shown[row] = new CancellationTokenSource();
            row.CoverFile = wanted;
            _ = LoadAsync(row, wanted, cancel.Token);
        }
    }

    /// <summary>The file has a new thumbnail.</summary>
    public void Refresh(long fileId)
    {
        Loader.Forget(fileId);
        foreach (var row in _shown.Keys.Where(r => r.CoverFile == fileId)) row.CoverFile = null;
        Apply(_counts.Current);
    }

    /// <summary>What could not be read can be now: the rows left without a picture ask again.</summary>
    public void Reload()
    {
        foreach (var row in _shown.Keys.Where(r => r.Cover is null)) row.CoverFile = null;
        Apply(_counts.Current);
    }

    /// <summary>The library is closing: nothing loads any more; completes when the running readings ended.</summary>
    public Task CloseAsync()
    {
        if (!_closed)
        {
            _closed = true;
            foreach (var cancel in _shown.Values) cancel?.Cancel();
            _shown.Clear();
        }

        return Loader.CloseAsync();
    }

    private void Drop(SidebarRowViewModel row)
    {
        _shown[row]?.Cancel();
        _shown[row] = null;
        row.CoverFile = null;
        row.Cover = null;
    }

    private async Task LoadAsync(SidebarRowViewModel row, long file, CancellationToken ct)
    {
        var cover = await Loader.GetAsync(file, ct).ConfigureAwait(false);
        _ui.Post(() =>
        {
            // Given up, or the row shows another file by now.
            if (!_closed && !ct.IsCancellationRequested && row.CoverFile == file) row.Cover = cover;
        });
    }
}
