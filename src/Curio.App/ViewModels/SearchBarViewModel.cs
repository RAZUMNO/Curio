using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Curio.App.Resources;
using Curio.App.Services;
using Curio.Core.Search;
using SortKey = Curio.Core.Search.SortKey;

namespace Curio.App.ViewModels;

/// <summary>
/// The search box, its chips, the sort pickers and the lines under them. It parses at every change and asks for a search
/// (<see cref="SearchRequested"/>) 250 ms after the last keystroke, or at once for Enter, a sort change or a view change. A
/// text with an error chip is never searched; a sort or view change then re-runs the last text that had none. UI thread only.
/// </summary>
public sealed partial class SearchBarViewModel : ObservableObject
{
    private static readonly TimeSpan Debounce = TimeSpan.FromMilliseconds(250);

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
    }

    [ObservableProperty]
    public partial string Text { get; set; } = "";

    public ObservableCollection<ChipViewModel> Chips { get; } = [];

    /// <summary>The lines under the chips: a failed search, else the first error; null when there is nothing to say.</summary>
    public string? Hint => _failure ?? _queryHint;

    public bool HasHint => Hint is not null;

    /// <summary>"You deleted this file on …" for hashes in the search that the library remembers.</summary>
    [ObservableProperty]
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

    public ICommand SubmitCommand { get; }

    public event Action<SearchRequest>? SearchRequested;

    /// <summary>Enter: searches the text now, unless it has an error.</summary>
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
        _closed = true;
        CancelPending();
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
    }

    partial void OnSortIndexChanged(int oldValue, int newValue)
    {
        if (!Enum.IsDefined((SortKey)newValue))
        {
            SortIndex = oldValue;   // a picker reports -1 while it is rebuilt
            return;
        }

        if (Enum.IsDefined((SortKey)oldValue)) SearchAgain();
    }

    partial void OnDirectionIndexChanged(int oldValue, int newValue)
    {
        if (newValue is not (0 or 1))
        {
            DirectionIndex = oldValue;
            return;
        }

        if (oldValue is 0 or 1) SearchAgain();
    }

    partial void OnViewChanged(LibraryView value) => SearchAgain();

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
        SearchRequested?.Invoke(new SearchRequest(query, View, new SortOrder(Sort, Descending)));
    }

    // Parses the box and brings the chips and the hint up to date.
    private ParseResult Parse()
    {
        var result = SearchParser.Parse(Text ?? "", _now(), _zone, Vocabulary());
        ChipViewModel[] chips = [.. result.Chips.Select(c => new ChipViewModel(c.Text, c.ErrorCode is null ? null : ErrorText(c.ErrorCode)))];
        if (!chips.SequenceEqual(Chips))
        {
            Chips.Clear();
            foreach (var chip in chips) Chips.Add(chip);
        }

        _queryHint = chips.FirstOrDefault(c => c.HasError)?.ErrorText;
        HintChanged();
        return result;
    }

    // Read at every parse: groups come and go on the Tags page.
    private SearchVocabulary? Vocabulary() =>
        _tags is null ? null : new SearchVocabulary(_tags.Groups.Where(g => g.Name.Length > 0).Select(g => g.Name).ToHashSet(StringComparer.Ordinal));

    private void HintChanged()
    {
        OnPropertyChanged(nameof(Hint));
        OnPropertyChanged(nameof(HasHint));
    }

    private static string ErrorText(string code) => code switch
    {
        SearchErrors.UnknownPredicate => Strings.SearchErrorUnknownPredicate,
        SearchErrors.BadOperator => Strings.SearchErrorBadOperator,
        SearchErrors.BadHash => Strings.SearchErrorBadHash,
        SearchErrors.BadPattern => Strings.SearchErrorBadPattern,
        SearchErrors.BadDate => Strings.SearchErrorBadDate,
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
