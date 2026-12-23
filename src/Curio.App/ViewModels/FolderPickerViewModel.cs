using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using Curio.App.Resources;
using Curio.Core.Folders;
using Curio.Core.Text;

namespace Curio.App.ViewModels;

/// <summary>A folder to add to (<see cref="Folder"/>), or one to make (<see cref="Create"/>: its path from the top).</summary>
public sealed record FolderPickerRow(string Label, long? Folder, IReadOnlyList<string>? Create = null);

/// <summary>
/// "Add to folder": the folders as paths, the last used first, filtered as typed by any part of the path; a path that no
/// folder has is offered to be made. UI thread only.
/// </summary>
public sealed partial class FolderPickerViewModel : ObservableObject
{
    private readonly FolderTree _tree;
    private readonly List<(FolderPickerRow Row, string Key)> _folders = [];

    /// <param name="recent">The folders used before, the last one first.</param>
    /// <param name="files">How many files are to be added.</param>
    public FolderPickerViewModel(Func<FolderTree> tree, IReadOnlyList<long> recent, int files)
    {
        ArgumentNullException.ThrowIfNull(tree);
        ArgumentNullException.ThrowIfNull(recent);
        _tree = tree();
        Prompt = string.Format(CultureInfo.CurrentCulture, Strings.FoldersPickerPrompt, GridViewModel.Count(files));
        var used = recent.Where(id => _tree.Get(id) is not null).Distinct().ToList();
        foreach (var id in used) Add(id);
        var skip = used.ToHashSet();
        var open = new Stack<FolderNode>(_tree.Children(null).Reverse());
        while (open.TryPop(out var node))
        {
            if (!skip.Contains(node.Id)) Add(node.Id);
            foreach (var child in _tree.Children(node.Id).Reverse()) open.Push(child);
        }

        Rows = [];
        Filter();

        void Add(long id)
        {
            var path = Path(_tree.PathOf(id));
            _folders.Add((new FolderPickerRow(path, id), FolderName.Key(path)));
        }
    }

    public string Prompt { get; }

    [ObservableProperty]
    public partial string Text { get; set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty), nameof(CanChoose))]
    public partial IReadOnlyList<FolderPickerRow> Rows { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanChoose))]
    public partial int SelectedIndex { get; set; }

    /// <summary>No folder to show and none to make: the library has none, or the text is no folder name.</summary>
    public bool IsEmpty => Rows.Count == 0;

    public bool CanChoose => !IsClosed && SelectedIndex >= 0 && SelectedIndex < Rows.Count;

    public FolderPickerRow? Chosen { get; private set; }

    public bool IsClosed { get; private set; }

    /// <summary>The window is to close: true when a row was chosen.</summary>
    public event Action<bool>? Closed;

    /// <summary>A folder's path as it is shown, such as <c>Fate/Saber</c>.</summary>
    internal static string Path(IReadOnlyList<string> names) => string.Join('/', names.Select(DisplayText.SanitizeName));

    /// <summary>Moves in the list; the keys stay in the box.</summary>
    public void Move(int by)
    {
        if (Rows.Count > 0) SelectedIndex = Math.Clamp(SelectedIndex + by, 0, Rows.Count - 1);
    }

    public void Choose()
    {
        if (!CanChoose) return;
        Chosen = Rows[SelectedIndex];
        Close(true);
    }

    public void Cancel() => Close(false);

    private void Close(bool chosen)
    {
        if (IsClosed) return;
        IsClosed = true;
        Closed?.Invoke(chosen);
    }

    partial void OnTextChanged(string value) => Filter();

    private void Filter()
    {
        var typed = (Text ?? "").Trim();
        var names = typed.Trim('/').Split('/', StringSplitOptions.TrimEntries);
        var key = FolderName.Key(string.Join('/', names));
        var rows = typed.Length == 0
            ? [.. _folders.Select(f => f.Row)]
            : _folders.Where(f => f.Key.Contains(key, StringComparison.Ordinal)).Select(f => f.Row).ToList();
        var clean = names.Select(FolderName.Clean).ToList();
        if (typed.Length > 0 && clean.All(n => n is not null))
        {
            string[] path = [.. clean.OfType<string>()];
            if (_tree.Find(path) is not { } there)
            {
                rows.Add(new FolderPickerRow(string.Format(CultureInfo.CurrentCulture, Strings.FoldersPickerCreate, Path(path)), null, path));
            }
            else if (_folders.Find(f => f.Row.Folder == there.Id).Row is { } exact)
            {
                // The folder that was typed is the one Enter takes, whatever else holds the text or was used last.
                rows.Remove(exact);
                rows.Insert(0, exact);
            }
        }

        Rows = rows;
        SelectedIndex = rows.Count > 0 ? 0 : -1;
    }
}
