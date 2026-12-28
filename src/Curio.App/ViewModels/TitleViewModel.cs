using System.ComponentModel;
using System.Globalization;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using Curio.App.Resources;
using Curio.Data.Tags;
using Curio.Core.Text;
using SortKey = Curio.Core.Search.SortKey;

namespace Curio.App.ViewModels;

/// <summary>One entry of the sort button's menu.</summary>
public sealed record SortChoice(string Text, bool IsChecked, bool IsEnabled, Action Choose);

/// <summary>Which of the title row's buttons show, besides the sort. <see cref="Update"/> also offers "Save as new".</summary>
public sealed record PageButtons(bool Trash, bool ClearUnused, bool Save, bool Update);

/// <summary>
/// What the title row says about the page: the place, folder or smart folder shown, its number, the folder's controls,
/// the page's own buttons and the order. It follows the page, and lives as long. UI thread only.
/// </summary>
public sealed class TitleViewModel : ObservableObject
{
    private readonly LibraryPageViewModel _page;
    private string _countText = "";
    private int _count;   // the number in _countText
    private (string? Place, long? Folder, long? Smart) _countOf;   // what the number is of
    private int _held;

    public TitleViewModel(LibraryPageViewModel page)
    {
        ArgumentNullException.ThrowIfNull(page);
        _page = page;
        page.PropertyChanged += OnChanged;
        if (page.Search is { } search) search.PropertyChanged += OnChanged;
        if (page.Grid is { } grid) grid.PropertyChanged += OnChanged;
        if (page.TagsPage is { } tags) tags.PropertyChanged += OnChanged;
        if (page.Folders is { } folders) folders.PropertyChanged += OnChanged;
        if (page.SmartFolders is { } smart) smart.PropertyChanged += OnChanged;
        Refresh();
    }

    public string Title { get; private set; } = "";

    /// <summary>"Art / Series /" before the name of a subfolder; empty elsewhere.</summary>
    public string Parents { get; private set; } = "";

    public bool HasParents => Parents.Length > 0;

    /// <summary>
    /// The number of what shows. While the list of another text comes in, still the one before; under another title the
    /// number known for it, or nothing until the answer.
    /// </summary>
    public string CountText => _countText;

    /// <summary>The number in <see cref="CountText"/>; null where that is empty.</summary>
    public int? Count => _countText.Length > 0 ? _count : null;

    /// <summary>What <see cref="Count"/> counts, as one word; empty without it.</summary>
    public string CountUnit => Count switch
    {
        null => "",
        1 => _page.IsTagsView ? Strings.UnitTag : Strings.UnitFile,
        _ => _page.IsTagsView ? Strings.UnitTags : Strings.UnitFiles,
    };

    /// <summary>A folder is open: it can be left.</summary>
    public bool IsFolder => Folder is not null;

    public bool HasSubfoldersSwitch => Folder is { HasSubfolders: true };

    public bool IncludeSubfolders
    {
        get => Folder?.IncludeSubfolders ?? false;
        set
        {
            if (Folder is { } folder) folder.IncludeSubfolders = value;
        }
    }

    public ICommand? CloseCommand => Folder?.CloseCommand;

    public string CloseName => Folder?.CloseName ?? "";

    /// <summary>False where there is nothing to sort (the demo library).</summary>
    public bool HasSort => _page.Search is not null;

    /// <summary>The order that is on, as the sort button says it.</summary>
    public string SortText { get; private set; } = "";

    /// <summary>The sort button's name for a screen reader.</summary>
    public string SortName => string.Format(CultureInfo.CurrentCulture, Strings.TitleSortName, SortText);

    public PageButtons Buttons { get; private set; } = new(false, false, false, false);

    private FolderScopeViewModel? Folder => _page.IsTagsView ? null : _page.Search?.Folder;

    /// <summary>The menu's keys, as they are now.</summary>
    public IReadOnlyList<SortChoice> SortKeys()
    {
        if (_page.IsTagsView && _page.TagsPage is { } tags)
        {
            return
            [
                .. new (TagSort Key, string Text)[]
                {
                    (TagSort.Name, Strings.TagsPageSortName), (TagSort.Files, Strings.TagsPageSortFiles),
                    (TagSort.Created, Strings.TagsPageSortCreated), (TagSort.LastUsed, Strings.TagsPageSortUsed),
                }.Select(k => new SortChoice(k.Text, tags.Sort == k.Key, true, () => tags.SortIndex = (int)k.Key)),
            ];
        }

        if (_page.Search is not { } search) return [];
        List<(SortKey Key, string Text)> keys =
        [
            (SortKey.Imported, Strings.SearchSortImported), (SortKey.Size, Strings.SearchSortSize),
            (SortKey.Resolution, Strings.SearchSortResolution), (SortKey.Duration, Strings.SearchSortDuration),
        ];
        if (search.OffersMyOrder) keys.Add((SortKey.FolderOrder, Strings.SearchSortMyOrder));
        return [.. keys.Select(k => new SortChoice(k.Text, search.Sort == k.Key, true, () => search.SortIndex = (int)k.Key))];
    }

    /// <summary>The menu's two directions.</summary>
    public IReadOnlyList<SortChoice> Directions()
    {
        if (_page.IsTagsView && _page.TagsPage is { } tags)
            return Two(tags.DirectionIndex, true, i => tags.DirectionIndex = i);
        if (_page.Search is not { } search) return [];
        return Two(search.DirectionIndex, search.CanPickDirection, i => search.DirectionIndex = i);

        static IReadOnlyList<SortChoice> Two(int chosen, bool enabled, Action<int> choose) =>
        [
            new(Strings.SearchDescending, chosen == 0, enabled, () => choose(0)),
            new(Strings.SearchAscending, chosen == 1, enabled, () => choose(1)),
        ];
    }

    /// <summary>Reads everything again (also after the folders changed, which moves names and parents).</summary>
    public void Refresh()
    {
        if (_held > 0) return;
        ReadName();
        ReadCount();
        SortText = Order();
        var trash = !_page.IsTagsView && _page.Grid is { IsTrashView: true };
        var saved = _page.IsTagsView ? null : _page.SmartFolders;
        Buttons = new PageButtons(trash, _page.IsTagsView, saved is { CanSave: true }, saved is { CanUpdate: true });
        OnPropertyChanged(string.Empty);
    }

    /// <summary>
    /// Nothing is read until the result is disposed: a change of what shows takes several steps, and between them the old
    /// number would pass for the new title's.
    /// </summary>
    internal IDisposable Hold()
    {
        _held++;
        return new Held(this);
    }

    private sealed class Held(TitleViewModel title) : IDisposable
    {
        public void Dispose()
        {
            if (--title._held == 0) title.Refresh();
        }
    }

    private void OnChanged(object? sender, PropertyChangedEventArgs e) => Refresh();

    private void ReadName()
    {
        Parents = "";
        if (Folder is { } folder)
        {
            Title = DisplayText.SanitizeName(folder.Name);
            if (_page.Host?.Folders.Tree.PathOf(folder.Folder) is { Count: > 1 } path)
                Parents = string.Join(" / ", path.Take(path.Count - 1).Select(DisplayText.SanitizeName)) + " /";
        }
        else if (_page is { SelectedView: null, SmartFolders.OpenName: { } smart })
        {
            Title = smart;
        }
        else
        {
            Title = _page.ShownPlace.Title;
        }
    }

    private void ReadCount()
    {
        var of = CountOf();
        if (_page.IsTagsView)
        {
            // Empty until the tags were read once: a number of files would say something else here.
            _countText = _page.TagsPage?.CountText ?? "";
            _count = _page.TagsPage?.Counted ?? 0;
        }
        else if (_page.Grid is not { IsStreaming: true })
        {
            _countText = _page.StatusText;
            _count = _page.Grid?.Counted ?? _page.Items.Count;
        }
        else if (of != _countOf)
        {
            var known = KnownCount();
            _countText = known is { } number ? GridViewModel.Count(number) : "";
            _count = known ?? 0;
        }

        _countOf = of;
    }

    // What the title names, so far as its number goes: a rename is the same, another text too.
    private (string? Place, long? Folder, long? Smart) CountOf()
    {
        if (_page.IsTagsView) return ("tags", null, null);
        if (_page.Search?.Folder is { } folder) return (null, folder.Folder, null);
        return _page is { SelectedView: null, SmartFolders.OpenId: { } smart } ? (null, null, smart) : (_page.ShownPlace.Key, null, null);
    }

    // The sidebar's number of what shows: none with a search on, but a smart folder's own.
    private int? KnownCount()
    {
        if (_page.Counts?.Current is not { } numbers || _page.Search is not { } search) return null;
        if (_page is { SelectedView: null, SmartFolders: { OpenId: { } smart } open } && search.Folder is null)
            return open.ShowsOpenAsSaved && numbers.Smart.TryGetValue(smart, out var found) ? found : null;
        if (!string.IsNullOrWhiteSpace(search.Text)) return null;
        if (search.Folder is { } folder) return numbers.Folders.TryGetValue(folder.Folder, out var files) ? files : null;
        return _page.ShownPlace.Key switch
        {
            "inbox" => numbers.Places?.Inbox,
            "all" => numbers.Places?.All,
            "trash" => numbers.Places?.Trash,
            _ => null,
        };
    }

    private string Order()
    {
        if (_page.IsTagsView && _page.TagsPage is { } tags)
        {
            var down = tags.Descending;
            return tags.Sort switch
            {
                TagSort.Files => down ? Strings.TitleTagsMostFiles : Strings.TitleTagsFewestFiles,
                TagSort.Created => down ? Strings.TitleTagsNewest : Strings.TitleTagsOldest,
                TagSort.LastUsed => down ? Strings.TitleTagsUsedLast : Strings.TitleTagsUnusedLongest,
                _ => down ? Strings.TitleTagsNameReversed : Strings.TitleTagsName,
            };
        }

        if (_page.Search is not { } search) return "";
        var descending = search.Descending;
        return search.Sort switch
        {
            SortKey.Size => descending ? Strings.TitleSortLargest : Strings.TitleSortSmallest,
            SortKey.Resolution => descending ? Strings.TitleSortMostPixels : Strings.TitleSortFewestPixels,
            SortKey.Duration => descending ? Strings.TitleSortLongest : Strings.TitleSortShortest,
            SortKey.FolderOrder => Strings.SearchSortMyOrder,
            _ => descending ? Strings.TitleSortNewest : Strings.TitleSortOldest,
        };
    }
}
