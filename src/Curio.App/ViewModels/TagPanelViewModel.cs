using System.Diagnostics;
using System.Globalization;
using System.Windows.Input;
using Avalonia.Collections;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Curio.App.Resources;
using Curio.App.Services;
using Curio.Core.Tags;
using Curio.Core.Text;
using Curio.Data.Tags;

namespace Curio.App.ViewModels;

/// <summary>What a click on a tag does to the search.</summary>
public enum TagClick { Search, AddToSearch, Exclude }

/// <summary>What the tag's context menu asks for.</summary>
public enum TagAction { Rename, AddSynonym, AddParent }

/// <summary>A choice of the rating picker; null is "Not rated".</summary>
public sealed record RatingChoice(FileRating? Value, string Text);

/// <summary>One of the four rating buttons.</summary>
public sealed class RatingButton(FileRating value, string text, Action<RatingButton> press) : ObservableObject
{
    private bool _chosen;
    private ICommand? _press;

    public FileRating Value { get; } = value;

    public string Text { get; } = text;

    /// <summary>What a screen reader calls it.</summary>
    public string Name { get; } = string.Format(CultureInfo.CurrentCulture, Strings.RatingButtonName, text);

    public bool IsChosen
    {
        get => _chosen;
        set => SetProperty(ref _chosen, value);
    }

    public ICommand Press => _press ??= new RelayCommand(() => press(this));

    /// <summary>The button pressed itself; this puts it back to what is true.</summary>
    internal void Refresh() => OnPropertyChanged(nameof(IsChosen));
}

/// <summary>A group's heading in the tag list.</summary>
public sealed record TagPanelHeader(string Title, string ColorKey);

/// <summary>What a row shows: two readings with equal rows change nothing on screen.</summary>
public sealed record TagPanelRow(
    long Tag, TagRef Ref, string Name, string CountText, string? Note, bool IsDimmed, bool CanRemove, bool CanAddToAll,
    bool CanEdit, string AccessibleName, string ColorKey)
{
    public string Tooltip => Note is null ? Name : $"{Name}\n{Note}";

    public string RemoveName => string.Format(CultureInfo.CurrentCulture, Strings.TagsPanelRemove, Name);

    public string AddAllName => string.Format(CultureInfo.CurrentCulture, Strings.TagsPanelAddAllName, Name);

    public string SearchName => string.Format(CultureInfo.CurrentCulture, Strings.TagsPanelSearch, Name);
}

/// <summary>A tag of the selection with what can be done with it.</summary>
public sealed class TagPanelItem(TagPanelRow row, ICommand remove, ICommand addToAll, ICommand search, ICommand addToSearch, ICommand exclude,
    ICommand rename, ICommand addSynonym, ICommand addParent)
{
    public TagPanelRow Row { get; } = row;
    public ICommand Remove { get; } = remove;
    public ICommand AddToAll { get; } = addToAll;
    public ICommand Search { get; } = search;
    public ICommand AddToSearch { get; } = addToSearch;
    public ICommand Exclude { get; } = exclude;
    public ICommand Rename { get; } = rename;
    public ICommand AddSynonym { get; } = addSynonym;
    public ICommand AddParent { get; } = addParent;

    /// <summary>The chip's ✕ and +: none where there is nothing to do, so that the button is not shown.</summary>
    public ICommand? RemoveShown => Row.CanRemove ? Remove : null;

    public ICommand? AddShown => Row.CanAddToAll ? AddToAll : null;
}

/// <summary>A group and its tags: <see cref="Folded"/> of them are shown until more are asked for.</summary>
public sealed class TagPanelGroup : ObservableObject
{
    internal const int Folded = 60;
    private const int Step = 500;

    public TagPanelGroup(TagPanelHeader header, IReadOnlyList<TagPanelItem> tags)
    {
        Header = header;
        Tags = tags;
        Shown = [.. tags.Take(Folded)];
        ShowMore = new RelayCommand(() => ShowUpTo(Shown.Count + Step));
    }

    public TagPanelHeader Header { get; }

    public IReadOnlyList<TagPanelItem> Tags { get; }

    /// <summary>The tags that have a chip.</summary>
    public AvaloniaList<TagPanelItem> Shown { get; }

    public ICommand ShowMore { get; }

    public bool HasMore => Shown.Count < Tags.Count;

    public string? MoreText => !HasMore ? null
        : Tags.Count - Shown.Count <= Step ? string.Format(CultureInfo.CurrentCulture, Strings.TagsPanelShowAll, Tags.Count)
        : string.Format(CultureInfo.CurrentCulture, Strings.TagsPanelShowMore, Step);

    internal void ShowUpTo(int count)
    {
        if (count <= Shown.Count || !HasMore) return;
        Shown.AddRange(Tags.Take(Math.Min(count, Tags.Count)).Skip(Shown.Count));
        OnPropertyChanged(nameof(HasMore));
        OnPropertyChanged(nameof(MoreText));
    }
}

/// <summary>
/// The tags and the rating of the selected files (spec §6.2, §6.3), and the tag box above them. The tags are read off the
/// UI thread; a newer <see cref="Show"/> or edit cancels the reading before, and a late answer is dropped where it would be
/// applied. The old list stays until the new one is there, except when more than <see cref="CountingAbove"/> files were
/// newly selected. A row's button acts only while the list is of the files that are selected. After
/// <see cref="CloseAsync"/> (the library is closing) it does nothing. Public members are for the UI thread.
/// </summary>
public sealed partial class TagPanelViewModel : ObservableObject
{
    /// <summary>Above this many selected files the panel says "Counting tags…" while it reads.</summary>
    internal const int CountingAbove = 5_000;

    private readonly LibraryHost _host;
    private readonly UiContext _ui;
    private readonly TagEdits _edits;
    private readonly List<Task> _running = [];
    private CancellationTokenSource? _reading;
    private long[] _files = [];
    private long[] _loadedFor = [];   // the files the list on screen is of
    private long[] _submitting = [];  // the files at the key press in the box
    private int _version;
    private bool _applying;           // the panel sets the rating itself
    private bool _closed;

    public TagPanelViewModel(LibraryHost host, UiContext ui, TagEdits edits)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(ui);
        ArgumentNullException.ThrowIfNull(edits);
        _host = host;
        _ui = ui;
        _edits = edits;
        Box = new TagBoxViewModel(new LibraryTagSource(host.Suggest, host.Tags), ui);
        Box.Submitting += () => _submitting = _files;
        Box.Submitted += tags => _ = edits.AddAsync(_submitting, tags);
        Ratings =
        [
            new(null, Strings.RatingNone), new(FileRating.General, Strings.RatingGeneral), new(FileRating.Sensitive, Strings.RatingSensitive),
            new(FileRating.Questionable, Strings.RatingQuestionable), new(FileRating.Explicit, Strings.RatingExplicit),
        ];
        host.Tags.Changed += OnTagsChanged;
        host.Matches.Written += OnCountsWritten;
        edits.Done += OnEditDone;
        RatingButtons = [.. Ratings.Where(r => r.Value is not null).Select(r => new RatingButton(r.Value!.Value, r.Text, Press))];
    }

    public TagBoxViewModel Box { get; }

    public IReadOnlyList<RatingChoice> Ratings { get; }

    /// <summary>General to Explicit; the chosen one is <see cref="Rating"/>'s, and pressing it again takes it off.</summary>
    public IReadOnlyList<RatingButton> RatingButtons { get; }

    /// <summary>A click on a tag or its menu: search for it, add it to the search or exclude it.</summary>
    public event Action<TagRef, TagClick>? TagClicked;

    /// <summary>Rename, synonym or parent asked from a tag's menu (the Tags page's dialogs answer).</summary>
    public event Action<long, TagAction>? TagActionAsked;

    /// <summary>Test seam: called on a worker before the tags are counted.</summary>
    internal Func<CancellationToken, Task>? Counting { get; set; }

    [ObservableProperty]
    public partial IReadOnlyList<TagPanelGroup> Groups { get; private set; } = [];

    /// <summary>The same as <see cref="Groups"/>, flat: a heading, its tags, the next heading (the list is virtualized).</summary>
    [ObservableProperty]
    public partial IReadOnlyList<object> Entries { get; private set; } = [];

    /// <summary>The files' rating; null while the files differ ("mixed") or nothing is read.</summary>
    [ObservableProperty]
    public partial RatingChoice? Rating { get; set; }

    /// <summary>"mixed" only when the files are known to differ, else empty.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsMixed))]
    public partial string RatingPlaceholder { get; private set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanEdit))]
    [NotifyPropertyChangedFor(nameof(ShowTrashNote))]
    public partial bool HasFiles { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanEdit))]
    [NotifyPropertyChangedFor(nameof(ShowTrashNote))]
    public partial bool IsReadOnly { get; private set; }

    [ObservableProperty]
    public partial bool IsCounting { get; private set; }

    /// <summary>The files were read and have no tag.</summary>
    [ObservableProperty]
    public partial bool HasNoTags { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFailed))]
    public partial string? Failure { get; private set; }

    public bool HasFailed => Failure is not null;

    public bool IsMixed => RatingPlaceholder.Length > 0;

    public bool CanEdit => HasFiles && !IsReadOnly;

    public bool ShowTrashNote => HasFiles && IsReadOnly;

    /// <summary>Completes when nothing is being read any more.</summary>
    internal Task Idle => Task.WhenAll(_running.ToArray());

    /// <summary>Shows these files; <paramref name="readOnly"/> in the Trash view.</summary>
    public void Show(IReadOnlyList<long> files, bool readOnly)
    {
        ArgumentNullException.ThrowIfNull(files);
        if (_closed) return;
        var same = _files.AsSpan().SequenceEqual(files as long[] ?? [.. files]) && readOnly == IsReadOnly;
        // Counting many files again for nothing would only make the panel flicker; an edit reloads by itself.
        if (same && files.Count > CountingAbove) return;
        _files = [.. files];
        IsReadOnly = readOnly;
        HasFiles = _files.Length > 0;
        if (!HasFiles)
        {
            Stop();
            Clear();
            return;
        }

        if (!same && _files.Length > CountingAbove)
        {
            Clear();
            IsCounting = true;
        }

        Read();
    }

    /// <summary>The library is closing: cancels the reading and completes when it and the box let go of the library.</summary>
    internal Task CloseAsync()
    {
        if (!_closed)
        {
            _closed = true;
            _host.Tags.Changed -= OnTagsChanged;
            _host.Matches.Written -= OnCountsWritten;
            _edits.Done -= OnEditDone;
            Stop();
        }

        return Task.WhenAll(Idle, Box.CloseAsync());
    }

    private void Press(RatingButton button)
    {
        if (CanEdit) Rating = button.IsChosen ? Ratings[0] : Ratings.First(r => r.Value == button.Value);
        foreach (var each in RatingButtons) each.Refresh();
    }

    partial void OnRatingChanged(RatingChoice? value)
    {
        if (value is not null) RatingPlaceholder = "";
        foreach (var button in RatingButtons) button.IsChosen = button.Value == value?.Value;
        if (_applying || _closed || value is null || !CanEdit) return;
        _ = _edits.RateAsync(_files, value.Value);
    }

    private void OnTagsChanged(TagsChanged change) => _ui.Dispatcher.Post(() =>
    {
        if (!_closed && HasFiles) Read();
    });

    // Only one file's rows show counts that rules make; the list on screen changes only where a count did.
    private void OnCountsWritten() => _ui.Dispatcher.Post(() =>
    {
        if (!_closed && _files.Length == 1) Read();
    });

    private void OnEditDone(EditDone done)
    {
        if (!_closed && HasFiles) Read();   // also after a failure: the panel shows what is true
    }

    private void Stop()
    {
        _version++;
        _reading?.Cancel();
        _reading?.Dispose();
        _reading = null;
        IsCounting = false;
    }

    private void Clear()
    {
        _loadedFor = [];
        Groups = [];
        Entries = [];
        HasNoTags = false;
        Failure = null;
        RatingPlaceholder = "";
        SetRating(null);
    }

    private void Read()
    {
        var counting = IsCounting || _files.Length > CountingAbove && !_loadedFor.AsSpan().SequenceEqual(_files);
        Stop();
        IsCounting = counting;
        _reading = new CancellationTokenSource();
        _running.RemoveAll(t => t.IsCompleted);
        _running.Add(ReadAsync(_files, IsReadOnly, _version, _reading.Token));
    }

    // Never throws.
    private async Task ReadAsync(long[] files, bool readOnly, int version, CancellationToken ct)
    {
        try
        {
            var (groups, rating) = await Task.Run(() => LoadAsync(files, readOnly, ct), ct).ConfigureAwait(false);
            _ui.Dispatcher.Post(() =>
            {
                if (version == _version && !_closed) Apply(files, groups, rating);
            });
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Trace.TraceWarning($"The tags of {files.Length} files could not be read: {e}");
            _ui.Dispatcher.Post(() =>
            {
                if (version != _version || _closed) return;
                Clear();
                IsCounting = false;
                Failure = Strings.TagsPanelFailed;
            });
        }
    }

    private async Task<(IReadOnlyList<TagPanelGroup>, (FileRating?, bool Mixed))> LoadAsync(long[] files, bool readOnly, CancellationToken ct)
    {
        if (Counting is { } held) await held(ct).ConfigureAwait(false);
        var graph = _host.TagIndex.Graph;
        var given = await TagQueries.GivenAsync(_host.Session.Db, files, graph, ct).ConfigureAwait(false);
        var tags = await TagQueries.GetAsync(_host.Session.Db, [.. given.Shown.Keys], ct).ConfigureAwait(false);
        var groups = _host.Tags.Groups;

        // For one file: which given tags bring each tag that only a rule adds.
        var from = files.Length == 1
            ? graph.Shown(given.Given.Keys).ToDictionary(t => t.Tag, t => t.From)
            : [];

        var result = new List<TagPanelGroup>();
        // As the user's language orders words, with the numbers in them counted as numbers.
        var byName = CultureInfo.CurrentCulture.CompareInfo.GetStringComparer(CompareOptions.IgnoreCase | CompareOptions.NumericOrdering);
        var byGroup = tags.Values.GroupBy(t => t.Ref.Group, StringComparer.Ordinal).ToDictionary(g => g.Key, StringComparer.Ordinal);
        foreach (var group in groups)
        {
            if (!byGroup.TryGetValue(group.Name, out var members)) continue;
            var title = DisplayText.SanitizeName(group.Display);
            var items = members
                .OrderBy(t => t.Display, byName).ThenBy(t => t.Id)
                .Select(t => Item(t, title, group.Color, files, readOnly, given, graph, from, tags))
                .ToList();
            result.Add(new TagPanelGroup(new TagPanelHeader(title, group.Color), items));
        }

        ct.ThrowIfCancellationRequested();
        return (result, (given.Rating, given.MixedRating));
    }

    private TagPanelItem Item(TagInfo tag, string group, string color, long[] files, bool readOnly, GivenTags given, TagGraph graph,
        Dictionary<long, IReadOnlyList<long>> from, IReadOnlyDictionary<long, TagInfo> tags)
    {
        var culture = CultureInfo.CurrentCulture;
        var shown = given.Shown.GetValueOrDefault(tag.Id);
        var direct = given.Given.GetValueOrDefault(tag.Id);
        var one = files.Length == 1;
        var name = DisplayText.SanitizeName(tag.Display);

        // With synonyms or children, the files given the tag are not all its files: until they are counted, none is shown.
        long? total = !graph.HasRules(tag.Id) ? tag.FileCount
            : tag.MatchCount ?? (graph.Expand(tag.Id).Count > 1 ? null : tag.FileCount);
        var count = one ? total?.ToString("N0", culture) ?? ""
            : shown >= given.Files ? string.Format(culture, Strings.TagsPanelAll, shown)
            : string.Format(culture, Strings.TagsPanelSome, shown, given.Files);

        string? note = null;
        if (direct == 0)
        {
            note = one && from.TryGetValue(tag.Id, out var sources) && sources.Count > 0
                ? string.Format(culture, Strings.TagsPanelFrom,
                    string.Join(", ", sources.Select(s => tags.TryGetValue(s, out var source) ? DisplayText.SanitizeName(source.Display) : "")))
                : Strings.TagsPanelFromRules;
        }
        else if (direct < shown) note = Strings.TagsPanelPartlyFromRules;

        var countSaid = !one ? count
            : total is null ? null
            : string.Format(culture, total == 1 ? Strings.TagsFileCountOne : Strings.TagsFileCount, total);
        var accessible = string.Join(", ", new[] { name, group, countSaid, note }.Where(part => part is not null));

        var row = new TagPanelRow(tag.Id, tag.Ref, name, count, note, direct == 0,
            !readOnly && direct > 0, !readOnly && !one && shown < given.Files, !readOnly, accessible, color);
        var request = new TagRequest(tag.Ref, tag.Display);
        return new TagPanelItem(row,
            new RelayCommand(() => { if (Current(files)) _ = _edits.RemoveAsync(_files, [tag.Id]); }),
            new RelayCommand(() => { if (Current(files)) _ = _edits.AddAsync(_files, [request]); }),
            new RelayCommand(() => TagClicked?.Invoke(tag.Ref, TagClick.Search)),
            new RelayCommand(() => TagClicked?.Invoke(tag.Ref, TagClick.AddToSearch)),
            new RelayCommand(() => TagClicked?.Invoke(tag.Ref, TagClick.Exclude)),
            new RelayCommand(() => TagActionAsked?.Invoke(tag.Id, TagAction.Rename)),
            new RelayCommand(() => TagActionAsked?.Invoke(tag.Id, TagAction.AddSynonym)),
            new RelayCommand(() => TagActionAsked?.Invoke(tag.Id, TagAction.AddParent)));
    }

    // A button of a list that is no longer of the selected files does nothing: the user may mean the files now selected.
    private bool Current(long[] listOf) => !_closed && !IsReadOnly && listOf.AsSpan().SequenceEqual(_files);

    private void Apply(long[] files, IReadOnlyList<TagPanelGroup> groups, (FileRating? Value, bool Mixed) rating)
    {
        IsCounting = false;
        Failure = null;
        var same = _loadedFor.AsSpan().SequenceEqual(files)
                   && Entries.Select(Key).SequenceEqual(groups.SelectMany(Flat).Select(Key));
        var unchanged = _loadedFor.AsSpan().SequenceEqual(files);
        _loadedFor = files;
        if (!same)
        {
            // The same files read again (an edit) stay as unfolded as they were.
            if (unchanged)
            {
                foreach (var group in groups)
                {
                    if (Groups.FirstOrDefault(g => g.Header == group.Header) is { } before) group.ShowUpTo(before.Shown.Count);
                }
            }

            Groups = groups;
            Entries = [.. groups.SelectMany(Flat)];
        }

        HasNoTags = groups.Count == 0;
        RatingPlaceholder = rating.Mixed ? Strings.RatingMixed : "";
        SetRating(rating.Mixed ? null : Ratings.First(r => r.Value == rating.Value));

        static IEnumerable<object> Flat(TagPanelGroup g) => g.Tags.Cast<object>().Prepend(g.Header);

        static object Key(object entry) => entry is TagPanelItem item ? item.Row : entry;
    }

    // Raises the change even when the value is the same: the picker may show what the user chose and did not get.
    private void SetRating(RatingChoice? value)
    {
        _applying = true;
        try
        {
            if (Equals(Rating, value)) OnPropertyChanged(nameof(Rating));
            else Rating = value;
        }
        finally
        {
            _applying = false;
        }
    }
}
