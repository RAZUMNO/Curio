using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Curio.App.Resources;
using Curio.App.Services;
using Curio.Core.Folders;
using Curio.Core.Search;
using Curio.Core.Tags;
using Curio.Core.Text;
using Curio.Data.Tags;
using SortKey = Curio.Core.Search.SortKey;

namespace Curio.App.ViewModels;

/// <summary>
/// The search box, its chips, the sort pickers and the lines under them. It parses at every change and asks for a search
/// (<see cref="SearchRequested"/>) 250 ms after the last keystroke, or at once for Enter, a sort change or a view change. A
/// text with an error chip is never searched; a sort or view change then re-runs the last text that had none.
/// <para>
/// The tag term at the caret gets a list of suggestions (spec §6.1), and a term whose tag does not exist a warning on its
/// chip, with the nearest name to put there instead. Both are read on worker threads and posted back. UI thread only.
/// </para>
/// </summary>
public sealed partial class SearchBarViewModel : ObservableObject, ITagSuggestionList
{
    private const int Limit = 10;
    private const int JoinedWords = 5;
    private static readonly TimeSpan Debounce = TimeSpan.FromMilliseconds(250);

    /// <summary>As in the tag box: the list is there well within 100 ms of the last key.</summary>
    private static readonly TimeSpan SuggestWait = TimeSpan.FromMilliseconds(50);

    private readonly IUiDispatcher _ui;
    private readonly ITagSource? _tags;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private readonly Func<DateTimeOffset> _now;
    private readonly TimeZoneInfo _zone;
    private CancellationTokenSource? _pending;
    private SearchNode? _lastQuery = new AndNode([]);
    private string? _queryHint;
    private string? _failure;
    private string _requestedText = "";   // the box as it was when the latest search was asked for
    private bool _closed;

    private readonly CancellationTokenSource _closing = new();
    private readonly List<Task> _running = [];
    private ParseResult _parsed = new(null, [], [], []);

    private CancellationTokenSource? _suggesting;
    private (string Text, int Start)? _listFor;   // the term the list is about, open or not
    private int _listVersion;
    private bool _stale = true;                   // the rows shown are not those of the text as it is now
    private bool _focused;
    private (int Start, int End)[] _ranges = [];  // what each row replaces

    // What is known about the names in the box: an unknown tag with its nearest name, or a known one (not listed); and
    // for words that could be one name, the tag of that name.
    private Dictionary<(string? Group, string Name), Answer> _answers = [];
    private Dictionary<string, TagRef?> _joined = [];
    private Dictionary<string, FolderAnswer> _folderAnswers = [];
    private CancellationTokenSource? _looking;
    private int _lookVersion;
    private bool _outdated;                       // the answers were given before the tags changed

    private readonly record struct Answer(bool Exists, TagRef? Close);

    // Fix: the whole term to write instead, when the folder does not exist; Name: what to call it.
    private readonly record struct FolderAnswer(bool Exists, string? Fix, string? Name);

    /// <param name="tags">The library's tags and groups; null (no library): the built-in groups and no suggestions.</param>
    /// <param name="delay">The debounce wait (tests end it by hand).</param>
    public SearchBarViewModel(IUiDispatcher ui, ITagSource? tags = null, Func<TimeSpan, CancellationToken, Task>? delay = null,
        Func<DateTimeOffset>? now = null, TimeZoneInfo? zone = null)
    {
        ArgumentNullException.ThrowIfNull(ui);
        _ui = ui;
        _tags = tags;
        _delay = delay ?? Task.Delay;
        _now = now ?? (() => DateTimeOffset.Now);
        _zone = zone ?? TimeZoneInfo.Local;
        SubmitCommand = new RelayCommand(SubmitNow);
        Chips.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasFeedback));
    }

    [ObservableProperty]
    public partial string Text { get; set; } = "";

    public ObservableCollection<ChipViewModel> Chips { get; } = [];

    /// <summary>The box's caret (bound both ways): the list is about the term there.</summary>
    [ObservableProperty]
    public partial int CaretIndex { get; set; }

    public ObservableCollection<TagSuggestionViewModel> Suggestions { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Announcement))]
    public partial int SelectedIndex { get; set; } = -1;

    [ObservableProperty]
    public partial bool IsOpen { get; private set; }

    /// <summary>The picked row for a screen reader: the focus stays in the text.</summary>
    public string? Announcement => SelectedIndex >= 0 && SelectedIndex < Suggestions.Count ? Suggestions[SelectedIndex].AccessibleName : null;

    /// <summary>The lines under the chips: a failed search, else the first error; null when there is nothing to say.</summary>
    public string? Hint => _failure ?? _queryHint;

    public bool HasHint => Hint is not null;

    /// <summary>The row under the title row has something to say: chips, a hint, or what was deleted.</summary>
    public bool HasFeedback => Chips.Count > 0 || HasHint || DeletedMessages.Count > 0;

    /// <summary>"You deleted this file on …" for hashes in the search that the library remembers.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFeedback))]
    public partial IReadOnlyList<string> DeletedMessages { get; private set; } = [];

    /// <summary>The sort picker's index, in the order of <see cref="SortKey"/>.</summary>
    [ObservableProperty]
    public partial int SortIndex { get; set; } = (int)SortOrder.Default.Key;

    /// <summary>The direction picker's index: 0 descending, 1 ascending.</summary>
    [ObservableProperty]
    public partial int DirectionIndex { get; set; } = SortOrder.Default.Descending ? 0 : 1;

    public SortKey Sort => (SortKey)SortIndex;

    public bool Descending => DirectionIndex == 0;

    /// <summary>The view the sidebar selected; setting it searches at once.</summary>
    [ObservableProperty]
    public partial LibraryView View { get; set; } = LibraryView.Inbox;

    /// <summary>The open folder, which the search is in; null: all of the view.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFolder), nameof(OffersMyOrder))]
    public partial FolderScopeViewModel? Folder { get; private set; }

    public bool HasFolder => Folder is not null;

    /// <summary>The sort list has "My order".</summary>
    public bool OffersMyOrder => Folder is { OffersMyOrder: true };

    /// <summary>"My order" has one direction.</summary>
    public bool CanPickDirection => Sort != SortKey.FolderOrder;

    /// <summary>The saved searches, for "Save this search" and "Update" at the box; null without a library.</summary>
    [ObservableProperty]
    public partial SmartFoldersViewModel? SmartFolders { get; internal set; }

    /// <summary>The text has an error chip.</summary>
    public bool HasError => _parsed.Chips.Any(c => c.ErrorCode is not null);

    /// <summary>Puts a saved search back: out of any folder, its view, text and sort, and searches once.</summary>
    internal void Restore(string text, LibraryView view, SortOrder sort)
    {
        if (Folder is { } old) old.PropertyChanged -= OnScopeChanged;
        _scoping = true;
        try
        {
            Folder = null;
            View = view;
            SortIndex = (int)sort.Key;
            DirectionIndex = sort.Descending ? 0 : 1;
            Text = text;
        }
        finally
        {
            _scoping = false;
        }

        Dismiss();
        SearchAgain();
    }

    /// <summary>The saved text on screen was rewritten: shows the new one and searches it at once.</summary>
    internal void ShowRewritten(string text)
    {
        Text = text;
        SearchAgain();
    }

    /// <summary>The library's folders, for the warnings of <c>folder:</c> terms.</summary>
    internal Func<FolderTree>? FolderTree { get; set; }

    private SortKey _sortBefore = SortOrder.Default.Key;   // what "My order" replaced
    private bool _scoping;                                  // several things change; one search follows

    /// <summary>Puts the search into a folder (or out of it) and into a view, and searches once.</summary>
    internal void SetScope(FolderScopeViewModel? scope, LibraryView? view)
    {
        if (Folder is { } old) old.PropertyChanged -= OnScopeChanged;
        _scoping = true;
        try
        {
            if (Folder?.Folder != scope?.Folder) LeaveMyOrder();
            Folder = scope;
            if (view is { } wanted) View = wanted;
        }
        finally
        {
            _scoping = false;
        }

        if (scope is not null) scope.PropertyChanged += OnScopeChanged;
        SearchAgain();
    }

    private void OnScopeChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is not (nameof(FolderScopeViewModel.IncludeSubfolders) or nameof(FolderScopeViewModel.HasSubfolders))) return;
        var left = false;
        _scoping = true;
        try
        {
            if (!OffersMyOrder) left = LeaveMyOrder();
        }
        finally
        {
            _scoping = false;
        }

        OnPropertyChanged(nameof(OffersMyOrder));
        if (left || e.PropertyName == nameof(FolderScopeViewModel.IncludeSubfolders)) SearchAgain();
    }

    private bool LeaveMyOrder()
    {
        if (Sort != SortKey.FolderOrder) return false;
        SortIndex = (int)_sortBefore;
        return true;
    }

    public ICommand SubmitCommand { get; }

    /// <summary>The caret is wanted back in the box, which may stand apart from the lines under it.</summary>
    internal event Action? TextFocusRequested;

    internal void RequestTextFocus() => TextFocusRequested?.Invoke();

    public event Action<SearchRequest>? SearchRequested;

    /// <summary>Enter or a picked suggestion, also when it changed nothing.</summary>
    internal event Action? Asked;

    /// <summary>Enter in the box: writes the picked suggestion, or searches what is there.</summary>
    public void Enter()
    {
        if (IsOpen && !_stale && SelectedIndex >= 0)
        {
            Pick(SelectedIndex);
            return;
        }

        Dismiss();
        SubmitNow();
        Asked?.Invoke();
    }

    public void Focus() => _focused = true;

    public void Blur()
    {
        _focused = false;
        Dismiss();
    }

    /// <summary>Down or Tab. Opens a closed list. False when there is nothing to move to.</summary>
    public bool Next()
    {
        if (!IsOpen)
        {
            _listFor = null;
            UpdateList();
            return _listFor is not null;
        }

        if (!_stale) SelectedIndex = Math.Min(SelectedIndex + 1, Suggestions.Count - 1);
        return true;
    }

    /// <summary>Up. False when the text itself is selected, so that the key moves the caret.</summary>
    public bool Previous()
    {
        if (!IsOpen || SelectedIndex < 0) return false;
        SelectedIndex--;
        return true;
    }

    /// <summary>Esc: closes the list. False when none is open.</summary>
    public bool Escape()
    {
        if (!IsOpen) return false;
        Dismiss();
        return true;
    }

    public void Pick(int index)
    {
        if (_closed || _stale || index < 0 || index >= Suggestions.Count) return;
        var (start, end) = _ranges[index];
        Replace(start, end, SearchText.QuoteTag(Suggestions[index].Request.Tag), spaceAfter: true);
        Asked?.Invoke();
    }

    /// <summary>
    /// Tags or groups changed: the box is read again, its warnings and its list too. It does not search: an edit of tags
    /// never moves what the grid shows.
    /// </summary>
    public void TagsChanged() => ReadAgain();

    /// <summary>Folders were made, renamed, moved or deleted: the warnings are read again.</summary>
    public void FoldersChanged() => ReadAgain();

    private void ReadAgain()
    {
        if (_closed) return;
        _outdated = true;
        Parse();
        LookUp();
        if (IsOpen) ReloadList();
    }

    /// <summary>Searches the text now, unless it has an error.</summary>
    public void SubmitNow()
    {
        if (_closed) return;
        CancelPending();
        if (Parse().Query is { } query) Request(query);
    }

    /// <summary>F5: reads the current search again.</summary>
    public void Refresh() => SearchAgain();

    /// <summary>Nothing is shown once the box's text changed since the search was asked for: it is about another text.</summary>
    public void ShowFailure(string message)
    {
        if (Text != _requestedText) return;
        _failure = string.Format(CultureInfo.CurrentCulture, Strings.SearchFailed, message);
        HintChanged();
    }

    public void ShowDeleted(IReadOnlyList<DeletedHashNotice> notices)
    {
        ArgumentNullException.ThrowIfNull(notices);
        if (Text != _requestedText) return;
        DeletedMessages = [.. notices.Select(Message)];
    }

    /// <summary>The library is closing: drops the pending search and asks for no more.</summary>
    public void Close()
    {
        if (_closed) return;
        _closed = true;
        CancelPending();
        Dismiss();
        _closing.Cancel();
    }

    /// <summary><see cref="Close"/>, and waits for the reads of suggestions and warnings.</summary>
    internal Task CloseAsync()
    {
        Close();
        return Task.WhenAll(_running.ToArray());
    }

    partial void OnTextChanged(string value)
    {
        Parse();
        _failure = null;
        DeletedMessages = [];
        HintChanged();
        if (_closed) return;
        CancelPending();
        var pending = _pending = new CancellationTokenSource();
        _ = SearchLaterAsync(pending);
        LookUp();
        UpdateList();
    }

    partial void OnCaretIndexChanged(int value) => UpdateList();

    partial void OnSortIndexChanged(int oldValue, int newValue)
    {
        if (!Enum.IsDefined((SortKey)newValue))
        {
            SortIndex = oldValue;   // a picker reports -1 while it is rebuilt
            return;
        }

        if ((SortKey)newValue == SortKey.FolderOrder) _sortBefore = (SortKey)oldValue;
        OnPropertyChanged(nameof(CanPickDirection));
        if (Enum.IsDefined((SortKey)oldValue) && !_scoping) SearchAgain();
    }

    partial void OnDirectionIndexChanged(int oldValue, int newValue)
    {
        if (newValue is not (0 or 1))
        {
            DirectionIndex = oldValue;
            return;
        }

        if (oldValue is 0 or 1 && !_scoping) SearchAgain();
    }

    partial void OnViewChanged(LibraryView value)
    {
        if (!_scoping) SearchAgain();
    }

    private async Task SearchLaterAsync(CancellationTokenSource pending)
    {
        try
        {
            await _delay(Debounce, pending.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        // Checked inside the posted action: a keystroke or Enter may have come in between.
        _ui.Post(() =>
        {
            if (ReferenceEquals(_pending, pending)) SubmitNow();
        });
    }

    private void CancelPending()
    {
        var pending = _pending;
        _pending = null;
        pending?.Cancel();
        pending?.Dispose();
    }

    private void SearchAgain()
    {
        if (_closed) return;
        CancelPending();
        Request(Parse().Query ?? _lastQuery);
    }

    private void Request(SearchNode? query)
    {
        _lastQuery = query;
        _requestedText = Text;
        _failure = null;
        DeletedMessages = [];
        HintChanged();
        SearchRequested?.Invoke(new SearchRequest(query, View, new SortOrder(Sort, Descending), Scope()));
    }

    // "My order" is of the folder's own files, also when it has no subfolders and "Include subfolders" is on.
    private FolderScope? Scope() =>
        Folder is not { Scope: var scope } ? null : Sort == SortKey.FolderOrder ? scope with { WithSubfolders = false } : scope;

    // Parses the box and brings the chips and the hint up to date.
    private ParseResult Parse()
    {
        _parsed = SearchParser.Parse(Text ?? "", _now(), _zone, Vocabulary());
        ShowChips();
        _queryHint = Chips.FirstOrDefault(c => c.HasError)?.ErrorText;
        HintChanged();
        OnPropertyChanged(nameof(HasError));
        return _parsed;
    }

    private void ShowChips()
    {
        var warnings = Warnings();
        ChipViewModel[] chips =
        [
            .. _parsed.Chips.Select((c, i) => c.ErrorCode is not null ? new ChipViewModel(c.Text, ErrorText(c.ErrorCode))
                : warnings.TryGetValue(i, out var warning) ? new ChipViewModel(c.Text, null, warning.Text, warning.Fix)
                : new ChipViewModel(c.Text, null)),
        ];
        if (chips.SequenceEqual(Chips)) return;   // a chip that stays keeps the keyboard focus
        Chips.Clear();
        foreach (var chip in chips) Chips.Add(chip);
    }

    // For each chip with an unknown tag, what to say about the first one.
    private Dictionary<int, (string Text, ICommand? Fix)> Warnings()
    {
        var fixes = new Dictionary<TagTerm, (int Start, int End, TagRef Tag)>();
        foreach (var run in Runs(Stretches(), _answers))
        {
            // Longest names first, so that a word belongs to the longest tag it is part of.
            foreach (var (from, count) in Parts(run.Count))
            {
                var words = run.GetRange(from, count);
                if (words.Any(fixes.ContainsKey) || _joined.GetValueOrDefault(Joined(words)) is not { } tag) continue;
                foreach (var word in words) fixes[word] = (words[0].Start, words[^1].Start + words[^1].Length, tag);
            }
        }

        var warnings = new Dictionary<int, (string, ICommand?)>();
        foreach (var term in _parsed.Folders.OrderBy(t => t.Start))
        {
            if (warnings.ContainsKey(term.Chip) || !_folderAnswers.TryGetValue(FolderKey(term), out var answer) || answer.Exists) continue;
            var typed = DisplayText.SanitizeName(string.Join('/', term.Path));
            warnings[term.Chip] = answer.Fix is { } written
                ? (string.Format(CultureInfo.CurrentCulture, Strings.SearchNoFolderDidYouMean, typed, DisplayText.SanitizeName(answer.Name!)),
                    new FixTerm(this, Text, term.Start, term.Start + term.Length, written))
                : (string.Format(CultureInfo.CurrentCulture, Strings.SearchNoFolder, typed), null);
        }

        foreach (var term in _parsed.Tags.OrderBy(t => t.Start))
        {
            if (warnings.ContainsKey(term.Chip) || !_answers.TryGetValue((term.Group, term.Name), out var answer) || answer.Exists) continue;
            (int Start, int End, TagRef Tag)? fix = fixes.TryGetValue(term, out var joined) ? joined
                : answer.Close is { } close ? (term.Start, term.Start + term.Length, close)
                : null;
            var name = DisplayText.SanitizeName(term.Group is null ? term.Name : $"{term.Group}:{term.Name}");
            warnings[term.Chip] = fix is { } f
                ? (string.Format(CultureInfo.CurrentCulture, Strings.SearchNoTagDidYouMean, name, DisplayText.SanitizeName(f.Tag.ToString())),
                    new FixTerm(this, Text, f.Start, f.End, SearchText.QuoteTag(f.Tag)))
                : (string.Format(CultureInfo.CurrentCulture, Strings.SearchNoTag, name), null);
        }

        return warnings;
    }

    // A record, so that a chip built again from the same text is equal to the one shown.
    private sealed record FixTerm(SearchBarViewModel Bar, string Text, int Start, int End, string Written) : ICommand
    {
        public event EventHandler? CanExecuteChanged
        {
            add { }
            remove { }
        }

        public bool CanExecute(object? parameter) => true;

        public void Execute(object? parameter)
        {
            if (Bar._closed || Bar.Text != Text) return;
            Bar.Replace(Start, End, Written, spaceAfter: false);
            Bar.Dismiss();
            Bar.SubmitNow();
        }
    }

    // Puts the term where [start, end) is, with the caret behind it (and, for a pick, behind a space).
    private void Replace(int start, int end, string written, bool spaceAfter)
    {
        var rest = Text[end..];
        var caret = start + written.Length;
        if (spaceAfter)
        {
            if (rest.Length == 0 || !char.IsWhiteSpace(rest[0])) rest = " " + rest;
            caret++;
        }

        Text = string.Concat(Text.AsSpan(0, start), written, rest);
        CaretIndex = caret;
    }

    // The term the caret is in or right after.
    private int TermAtCaret()
    {
        for (var i = 0; i < _parsed.Tags.Count; i++)
        {
            var term = _parsed.Tags[i];
            if (CaretIndex > term.Start && CaretIndex <= term.Start + term.Length) return i;
        }

        return -1;
    }

    // A word that could be part of a name typed with spaces: nothing but the name itself.
    private bool IsPlain(TagTerm term) =>
        term.Group is null
        && (term.Start == 0 || Text[term.Start - 1] != '-')
        && !Text.AsSpan(term.Start, term.Length).ContainsAny('"', ':');

    private bool SideBySide(TagTerm first, TagTerm second) =>
        Text.AsSpan(first.Start + first.Length, second.Start - first.Start - first.Length).IsWhiteSpace();

    // The plain words that end with the term, as far back as they stand side by side.
    private List<TagTerm> WordsUpTo(int index)
    {
        var words = new List<TagTerm> { _parsed.Tags[index] };
        for (var i = index - 1; i >= 0 && words.Count < JoinedWords; i--)
        {
            if (!IsPlain(words[0]) || !IsPlain(_parsed.Tags[i]) || !SideBySide(_parsed.Tags[i], words[0])) break;
            words.Insert(0, _parsed.Tags[i]);
        }

        return words;
    }

    // The stretches of plain words side by side.
    private List<List<TagTerm>> Stretches()
    {
        var stretches = new List<List<TagTerm>>();
        foreach (var term in _parsed.Tags)
        {
            if (!IsPlain(term)) continue;
            if (stretches is [.., var last] && SideBySide(last[^1], term)) last.Add(term);
            else stretches.Add([term]);
        }

        return stretches;
    }

    // Of those, the runs of two or more unknown words: what could be one name typed with spaces.
    private static IEnumerable<List<TagTerm>> Runs(List<List<TagTerm>> stretches, IReadOnlyDictionary<(string? Group, string Name), Answer> answers)
    {
        foreach (var stretch in stretches)
        {
            var run = new List<TagTerm>();
            foreach (var term in stretch)
            {
                if (answers.TryGetValue((term.Group, term.Name), out var answer) && !answer.Exists)
                {
                    run.Add(term);
                    continue;
                }

                if (run.Count > 1) yield return run;
                run = [];
            }

            if (run.Count > 1) yield return run;
        }
    }

    private static IEnumerable<(int From, int Count)> Parts(int words)
    {
        for (var count = Math.Min(words, JoinedWords); count > 1; count--)
        {
            for (var from = 0; from + count <= words; from++) yield return (from, count);
        }
    }

    private static string Joined(IEnumerable<TagTerm> words) =>
        TagName.Canonical(string.Join('_', words.Select(w => w.Name))) ?? "";

    // ---- the lookups for warnings ----

    private void LookUp()
    {
        if (_tags is null || _closed) return;
        _lookVersion++;
        _looking?.Cancel();
        _looking?.Dispose();
        _looking = null;
        var known = !_outdated;
        var stretches = Stretches();
        Forget(stretches);
        if (known && _parsed.Tags.All(t => _answers.ContainsKey((t.Group, t.Name)))
            && _parsed.Folders.All(t => _folderAnswers.ContainsKey(FolderKey(t)))
            && Runs(stretches, _answers).All(run => Parts(run.Count).All(p => _joined.ContainsKey(Joined(run.GetRange(p.From, p.Count))))))
        {
            return;
        }

        _looking = CancellationTokenSource.CreateLinkedTokenSource(_closing.Token);
        var answers = known ? new Dictionary<(string? Group, string Name), Answer>(_answers) : [];
        var joined = known ? new Dictionary<string, TagRef?>(_joined) : [];
        var folders = known ? new Dictionary<string, FolderAnswer>(_folderAnswers) : [];
        Run(LookUpAsync(_tags, [.. _parsed.Tags], [.. _parsed.Folders], FolderTree?.Invoke(), stretches, answers, joined, folders,
            _lookVersion, _looking.Token));
    }

    // Keeps only what was looked up for the text as it is now, so that typing for long does not pile answers up.
    private void Forget(List<List<TagTerm>> stretches)
    {
        var terms = _parsed.Tags.Select(t => (t.Group, t.Name)).ToHashSet();
        foreach (var key in _answers.Keys.Where(k => !terms.Contains(k)).ToList()) _answers.Remove(key);
        var names = Runs(stretches, _answers).SelectMany(run => Parts(run.Count).Select(p => Joined(run.GetRange(p.From, p.Count)))).ToHashSet();
        foreach (var name in _joined.Keys.Where(n => !names.Contains(n)).ToList()) _joined.Remove(name);
        var paths = _parsed.Folders.Select(FolderKey).ToHashSet();
        foreach (var path in _folderAnswers.Keys.Where(p => !paths.Contains(p)).ToList()) _folderAnswers.Remove(path);
    }

    // The dictionaries are this call's own until it posts them.
    private async Task LookUpAsync(ITagSource tags, TagTerm[] terms, FolderTerm[] folderTerms, FolderTree? tree,
        List<List<TagTerm>> stretches, Dictionary<(string? Group, string Name), Answer> answers, Dictionary<string, TagRef?> joined,
        Dictionary<string, FolderAnswer> folders, int version, CancellationToken ct)
    {
        try
        {
            await _delay(Debounce, ct).ConfigureAwait(false);
            foreach (var term in folderTerms)
            {
                ct.ThrowIfCancellationRequested();
                if (tree is not null && !folders.ContainsKey(FolderKey(term))) folders[FolderKey(term)] = LookUpFolder(tree, term.Path);
            }

            foreach (var term in terms)
            {
                ct.ThrowIfCancellationRequested();
                if (answers.ContainsKey((term.Group, term.Name))) continue;
                var exists = await tags.FindAsync(term.Group, term.Name, ct).ConfigureAwait(false) is not null;
                var close = exists ? null : await tags.ClosestAsync(term.Group is null ? term.Name : $"{term.Group}:{term.Name}", ct).ConfigureAwait(false);
                answers[(term.Group, term.Name)] = new Answer(exists, close?.Ref);
            }

            foreach (var run in Runs(stretches, answers))
            {
                foreach (var (from, count) in Parts(run.Count))
                {
                    var name = Joined(run.GetRange(from, count));
                    if (name.Length == 0 || joined.ContainsKey(name)) continue;
                    joined[name] = (await tags.FindAsync(null, name, ct).ConfigureAwait(false))?.Ref;
                }
            }

            _ui.Post(() =>
            {
                if (version != _lookVersion || _closed) return;
                (_answers, _joined, _folderAnswers, _outdated) = (answers, joined, folders, false);
                ShowChips();
            });
        }
        catch (OperationCanceledException)
        {
            // another text, or closing
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Trace.TraceWarning($"Looking up the searched tags failed: {e}");
        }
    }

    private static string FolderKey(FolderTerm term) => string.Join('/', term.Path.Select(FolderName.Key));

    // A folder of the typed name anywhere comes first, else the one with the closest name (as the warning of a tag does).
    private static FolderAnswer LookUpFolder(FolderTree tree, IReadOnlyList<string> path)
    {
        if (tree.Find(path) is not null) return new FolderAnswer(true, null, null);
        var found = tree.Named(path[^1]) is [var named, ..] ? named : Closest(tree, FolderName.Key(path[^1]));
        if (found is null) return new FolderAnswer(false, null, null);
        var full = tree.PathOf(found.Id);
        return new FolderAnswer(false, SearchText.QuoteFolder(full), string.Join('/', full));
    }

    private static FolderNode? Closest(FolderTree tree, string key)
    {
        var typed = key.EnumerateRunes().ToArray();
        if (typed.Length < 3) return null;
        var allowed = TagSuggest.Allowed(typed.Length);
        FolderNode? best = null;
        var distance = allowed + 1;
        // Level by level, so that of two equally close names the one nearer the top wins.
        var queue = new Queue<FolderNode>(tree.Children(null));
        while (queue.TryDequeue(out var node))
        {
            foreach (var child in tree.Children(node.Id)) queue.Enqueue(child);
            if (Math.Abs(node.Key.Length - key.Length) > 2 * allowed) continue;
            var d = TagSuggest.Distance(typed, [.. node.Key.EnumerateRunes()]);
            if (d < distance) (best, distance) = (node, d);
        }

        return best;
    }

    // ---- the list ----

    private void UpdateList()
    {
        var term = _tags is null || _closed || !_focused ? -1 : TermAtCaret();
        (string, int)? wanted = term < 0 ? null : (Text, _parsed.Tags[term].Start);
        if (wanted == _listFor) return;
        _listFor = wanted;
        _listVersion++;
        _suggesting?.Cancel();
        _suggesting?.Dispose();
        _suggesting = null;
        _stale = true;
        SelectedIndex = -1;
        if (wanted is null)
        {
            IsOpen = false;
            return;
        }

        _suggesting = CancellationTokenSource.CreateLinkedTokenSource(_closing.Token);
        Run(SuggestAsync(_tags!, WordsUpTo(term), _listVersion, _suggesting.Token));
    }

    // Reads the open list again for the same term. The rows and the pick stay until the new rows are there.
    private void ReloadList()
    {
        var term = TermAtCaret();
        if (term < 0 || _tags is null) return;
        _listVersion++;
        _suggesting?.Cancel();
        _suggesting?.Dispose();
        _suggesting = CancellationTokenSource.CreateLinkedTokenSource(_closing.Token);
        Run(SuggestAsync(_tags, WordsUpTo(term), _listVersion, _suggesting.Token));
    }

    // Closes the list until the caret is in another term or the text changes.
    private void Dismiss()
    {
        _listVersion++;
        _suggesting?.Cancel();
        _stale = true;
        SelectedIndex = -1;
        IsOpen = false;
    }

    private async Task SuggestAsync(ITagSource tags, List<TagTerm> words, int version, CancellationToken ct)
    {
        var term = words[^1];
        var end = term.Start + term.Length;
        try
        {
            await _delay(SuggestWait, ct).ConfigureAwait(false);
            var rows = new List<(TagSuggestionViewModel Row, int Start, int End)>();

            // Several words that start one name stand above what fits the last word alone.
            for (var from = 0; from < words.Count - 1 && rows.Count == 0; from++)
            {
                var name = Joined(words.Skip(from));
                if (name.Length == 0) continue;
                var found = await tags.SuggestAsync(name, Limit, ct).ConfigureAwait(false);
                if (found.FirstOrDefault(s => s.Ref.Name.StartsWith(name, StringComparison.Ordinal)) is { } whole)
                    rows.Add((Row(tags, whole), words[from].Start, end));
            }

            var typed = term.Group is null ? term.Name : $"{term.Group}:{term.Name}";
            foreach (var found in await tags.SuggestAsync(typed, Limit, ct).ConfigureAwait(false))
            {
                var row = Row(tags, found);
                if (rows.Count < Limit && rows.All(r => r.Row.Request.Tag != found.Ref)) rows.Add((row, term.Start, end));
            }

            _ui.Post(() =>
            {
                if (version == _listVersion && !_closed) Show(rows);
            });
        }
        catch (OperationCanceledException)
        {
            // a newer key, or closing
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Trace.TraceWarning($"Reading tag suggestions for the search failed: {e}");
            _ui.Post(() =>
            {
                if (version == _listVersion && !_closed) Show([]);
            });
        }

        static TagSuggestionViewModel Row(ITagSource tags, Data.Tags.TagSuggestion s) =>
            TagSuggestionViewModel.Of(s.Ref, s.Display, s.FileCount, s.Target, tags.Groups);
    }

    private void Show(List<(TagSuggestionViewModel Row, int Start, int End)> rows)
    {
        // Rows read again keep the pick while its tag is listed; those of a new text start without one.
        TagRef? picked = !_stale && SelectedIndex >= 0 && SelectedIndex < Suggestions.Count ? Suggestions[SelectedIndex].Request.Tag : null;
        SelectedIndex = -1;
        _ranges = [.. rows.Select(r => (r.Start, r.End))];
        Suggestions.Clear();
        foreach (var row in rows) Suggestions.Add(row.Row);
        SelectedIndex = rows.FindIndex(r => r.Row.Request.Tag == picked);
        _stale = false;
        IsOpen = rows.Count > 0;
    }

    private void Run(Task task)
    {
        _running.RemoveAll(t => t.IsCompleted);
        _running.Add(Settled(task));

        static async Task Settled(Task work) => await work.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
    }

    // Read at every parse: groups come and go on the Tags page.
    private SearchVocabulary? Vocabulary() =>
        _tags is null ? null : new SearchVocabulary(_tags.Groups.Where(g => g.Name.Length > 0).Select(g => g.Name).ToHashSet(StringComparer.Ordinal));

    private void HintChanged()
    {
        OnPropertyChanged(nameof(Hint));
        OnPropertyChanged(nameof(HasHint));
        OnPropertyChanged(nameof(HasFeedback));
    }

    private static string ErrorText(string code) => code switch
    {
        SearchErrors.UnknownPredicate => Strings.SearchErrorUnknownPredicate,
        SearchErrors.BadOperator => Strings.SearchErrorBadOperator,
        SearchErrors.BadHash => Strings.SearchErrorBadHash,
        SearchErrors.BadPattern => Strings.SearchErrorBadPattern,
        SearchErrors.BadDate => Strings.SearchErrorBadDate,
        SearchErrors.BadFolder => Strings.SearchErrorBadFolder,
        SearchErrors.UnbalancedGroup => Strings.SearchErrorUnbalancedGroup,
        SearchErrors.UnbalancedQuote => Strings.SearchErrorUnbalancedQuote,
        SearchErrors.EmptyGroup => Strings.SearchErrorEmptyGroup,
        SearchErrors.TooComplex => Strings.SearchErrorTooComplex,
        _ => Strings.SearchErrorBadValue,
    };

    private string Message(DeletedHashNotice notice)
    {
        if (notice.AtMs is not { } at) return notice.Skipped ? Strings.SearchSkipped : Strings.SearchDeleted;
        var date = TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeMilliseconds(at), _zone).ToString("d", CultureInfo.CurrentCulture);
        return string.Format(CultureInfo.CurrentCulture, notice.Skipped ? Strings.SearchSkippedOn : Strings.SearchDeletedOn, date);
    }
}
