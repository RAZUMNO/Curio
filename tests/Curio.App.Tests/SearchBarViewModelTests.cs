using System.Globalization;
using System.Reflection;
using Curio.App.Resources;
using Curio.App.ViewModels;
using Curio.Core.Search;
using SortKey = Curio.Core.Search.SortKey;
using TypeFilter = Curio.Core.Search.TypeFilter;

namespace Curio.App.Tests;

public class SearchBarViewModelTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 21, 12, 0, 0, TimeSpan.Zero);

    private readonly ManualDelay _delay = new();
    private readonly List<SearchRequest> _requests = [];

    private SearchBarViewModel Bar()
    {
        var bar = new SearchBarViewModel(ImmediateUiDispatcher.Instance, delay: _delay.Delay, now: () => Now, zone: TimeZoneInfo.Utc);
        bar.SearchRequested += _requests.Add;
        return bar;
    }

    private static Predicate[] Predicates(SearchRequest request) =>
        [.. Assert.IsType<AndNode>(request.Query).Terms.Select(t => Assert.IsType<PredicateNode>(t).Predicate)];

    [Fact]
    public void Chips_follow_text()
    {
        var bar = Bar();

        bar.Text = "type:image";
        Assert.Equal(["type:image"], bar.Chips.Select(c => c.Text));
        bar.Text = "type:image width:>100";
        Assert.Equal(["type:image", "width:>100"], bar.Chips.Select(c => c.Text));
        Assert.All(bar.Chips, c => Assert.False(c.HasError));
        bar.Text = "";
        Assert.Empty(bar.Chips);
    }

    [Fact]
    public void Debounces_250ms()
    {
        var bar = Bar();

        bar.Text = "type:image";
        bar.Text = "type:video";

        Assert.Equal([TimeSpan.FromMilliseconds(250), TimeSpan.FromMilliseconds(250)], _delay.Calls.Select(c => c.Span));
        Assert.True(_delay.Calls[0].Token.IsCancellationRequested);
        Assert.Empty(_requests);
        _delay.Fire();
        var request = Assert.Single(_requests);
        Assert.Equal(new TypePredicate(TypeFilter.Video, null), Assert.Single(Predicates(request)));
        Assert.Equal(LibraryView.Inbox, request.View);
        Assert.Equal(SortOrder.Default, request.Sort);
    }

    [Fact]
    public void Enter_searches_at_once()
    {
        var bar = Bar();
        bar.Text = "type:image";

        bar.SubmitNow();

        Assert.Single(_requests);
        _delay.Fire();
        Assert.Single(_requests);   // the pending debounce was dropped
    }

    public static TheoryData<string, string> Errors => new()
    {
        { SearchErrors.UnknownPredicate, "foo:>1" },
        { SearchErrors.BadValue, "width:abc" },
        { SearchErrors.BadOperator, "type:>image" },
        { SearchErrors.BadHash, "md5:12" },
        { SearchErrors.BadPattern, "*" },
        { SearchErrors.BadDate, "imported:yesterday" },
        { SearchErrors.BadFolder, "folder:a//b" },
        { SearchErrors.UnbalancedGroup, "(" },
        { SearchErrors.UnbalancedQuote, "\"x" },
        { SearchErrors.EmptyGroup, "()" },
        { SearchErrors.TooComplex, new string('a', 5_000) },
    };

    private static string ErrorText(string code) => code switch
    {
        SearchErrors.UnknownPredicate => Strings.SearchErrorUnknownPredicate,
        SearchErrors.BadValue => Strings.SearchErrorBadValue,
        SearchErrors.BadOperator => Strings.SearchErrorBadOperator,
        SearchErrors.BadHash => Strings.SearchErrorBadHash,
        SearchErrors.BadPattern => Strings.SearchErrorBadPattern,
        SearchErrors.BadDate => Strings.SearchErrorBadDate,
        SearchErrors.BadFolder => Strings.SearchErrorBadFolder,
        SearchErrors.UnbalancedGroup => Strings.SearchErrorUnbalancedGroup,
        SearchErrors.UnbalancedQuote => Strings.SearchErrorUnbalancedQuote,
        SearchErrors.EmptyGroup => Strings.SearchErrorEmptyGroup,
        SearchErrors.TooComplex => Strings.SearchErrorTooComplex,
        _ => throw new ArgumentOutOfRangeException(nameof(code)),
    };

    [Theory]
    [MemberData(nameof(Errors))]
    public void Error_chip_blocks_search(string code, string input)
    {
        var bar = Bar();

        bar.Text = input;
        _delay.Fire();
        bar.SubmitNow();

        Assert.Empty(_requests);
        var expected = ErrorText(code);
        Assert.False(string.IsNullOrWhiteSpace(expected));
        Assert.Equal(expected, Assert.Single(bar.Chips, c => c.HasError).ErrorText);
        Assert.Equal(expected, bar.Hint);
    }

    [Fact]
    public void Every_error_code_is_in_the_theory()
    {
        var codes = typeof(SearchErrors).GetFields(BindingFlags.Public | BindingFlags.Static).Select(f => (string)f.GetValue(null)!);

        Assert.Equal(codes.Order(), Errors.Select(row => row.Data.Item1).Order());
        Assert.Equal(Errors.Count, Errors.Select(row => ErrorText(row.Data.Item1)).Distinct().Count());
    }

    [Fact]
    public void A_bare_word_is_a_tag_and_needs_no_hint()
    {
        var bar = Bar();

        bar.Text = "cat";
        bar.SubmitNow();

        Assert.Null(bar.Hint);
        Assert.Equal(new TagPredicate(null, "cat"), Assert.Single(Predicates(Assert.Single(_requests))));
        bar.Text = "cat foo:>1";
        Assert.Equal(Strings.SearchErrorUnknownPredicate, bar.Hint);
    }

    [Fact]
    public void Deleted_and_skipped_messages()
    {
        var bar = Bar();
        var at = new DateTimeOffset(2026, 3, 9, 23, 30, 0, TimeSpan.Zero).ToUnixTimeMilliseconds();
        var date = new DateTime(2026, 3, 9).ToString("d", CultureInfo.CurrentCulture);

        bar.ShowDeleted([
            new DeletedHashNotice(HashAlgoFilter.Md5, false, at),
            new DeletedHashNotice(HashAlgoFilter.Sha256, true, at),
            new DeletedHashNotice(HashAlgoFilter.Sha256, false, null),
            new DeletedHashNotice(HashAlgoFilter.Sha256, true, null),
        ]);

        Assert.Equal(
            [$"You deleted this file on {date}", $"You skipped this file on {date}", "You deleted this file", "You skipped this file"],
            bar.DeletedMessages);
        bar.Text = "x";
        Assert.Empty(bar.DeletedMessages);
    }

    [Fact]
    public void Deleted_date_is_the_local_one()
    {
        var zone = TimeZoneInfo.CreateCustomTimeZone("plus2", TimeSpan.FromHours(2), "plus2", "plus2");
        var bar = new SearchBarViewModel(ImmediateUiDispatcher.Instance, delay: _delay.Delay, now: () => Now, zone: zone);

        bar.ShowDeleted([new DeletedHashNotice(HashAlgoFilter.Md5, false, new DateTimeOffset(2026, 3, 9, 23, 30, 0, TimeSpan.Zero).ToUnixTimeMilliseconds())]);

        Assert.EndsWith(new DateTime(2026, 3, 10).ToString("d", CultureInfo.CurrentCulture), Assert.Single(bar.DeletedMessages));
    }

    [Fact]
    public void Failure_shows_in_the_hint_until_the_next_search()
    {
        var bar = Bar();

        bar.ShowFailure("disk I/O error");
        Assert.Equal("Search failed: disk I/O error", bar.Hint);
        bar.SubmitNow();
        Assert.Null(bar.Hint);
    }

    [Fact]
    public void Sort_change_searches()
    {
        var bar = Bar();

        bar.SortIndex = 1;
        Assert.Equal(new SortOrder(SortKey.Size, true), Assert.Single(_requests).Sort);
        bar.DirectionIndex = 1;
        Assert.Equal(new SortOrder(SortKey.Size, false), _requests[^1].Sort);
        bar.SortIndex = 2;
        Assert.Equal(SortKey.Resolution, _requests[^1].Sort.Key);
        bar.SortIndex = 3;
        Assert.Equal(SortKey.Duration, _requests[^1].Sort.Key);
        Assert.Equal(SortKey.Duration, bar.Sort);
        Assert.False(bar.Descending);
        bar.SortIndex = -1;   // a picker being rebuilt reports "nothing": the sort stays
        Assert.Equal(SortKey.Duration, bar.Sort);
        Assert.Equal(4, _requests.Count);
    }

    [Fact]
    public void View_change_searches_and_keeps_the_query()
    {
        var bar = Bar();
        bar.Text = "type:image";

        bar.View = LibraryView.Trash;

        var request = Assert.Single(_requests);
        Assert.Equal(LibraryView.Trash, request.View);
        Assert.Equal(new TypePredicate(TypeFilter.Image, null), Assert.Single(Predicates(request)));
        Assert.Equal("type:image", bar.Text);
    }

    [Fact]
    public void View_change_with_an_error_in_the_box_searches_the_last_good_query_there()
    {
        var bar = Bar();
        bar.Text = "type:image";
        bar.SubmitNow();
        bar.Text = "type:image foo:>1";

        bar.View = LibraryView.All;

        Assert.Equal(2, _requests.Count);
        Assert.Equal(LibraryView.All, _requests[^1].View);
        Assert.Equal(_requests[0].Query, _requests[^1].Query);
        Assert.Equal(Strings.SearchErrorUnknownPredicate, bar.Hint);
    }

    [Fact]
    public void A_closed_bar_searches_no_more()
    {
        var bar = Bar();
        bar.Text = "type:image";

        bar.Close();
        _delay.Fire();
        bar.SubmitNow();

        Assert.Empty(_requests);
    }

    [Fact]
    public void A_late_failure_or_deleted_line_is_dropped_once_the_text_changed()
    {
        var bar = Bar();
        bar.Text = "type:image";
        bar.SubmitNow();

        bar.Text = "type:image foo:>1";   // the search of "type:image" still runs
        bar.ShowFailure("boom");
        bar.ShowDeleted([new DeletedHashNotice(HashAlgoFilter.Md5, false, null)]);

        Assert.Equal(Strings.SearchErrorUnknownPredicate, bar.Hint);
        Assert.Empty(bar.DeletedMessages);

        bar.View = LibraryView.Trash;    // runs the last good query again: its failure is news
        bar.ShowFailure("boom");
        Assert.Equal(string.Format(CultureInfo.CurrentCulture, Strings.SearchFailed, "boom"), bar.Hint);
    }

    [Fact]
    public void The_library_s_groups_are_known_from_the_first_parse()
    {
        var tags = new FakeTagSource();
        tags.GroupList.Add(new(9, "re", "re", "grey", 4, false));
        var bar = new SearchBarViewModel(ImmediateUiDispatcher.Instance, tags, _delay.Delay, () => Now, TimeZoneInfo.Utc);
        bar.SearchRequested += _requests.Add;

        bar.Text = "re:zero";
        bar.SubmitNow();

        Assert.Equal(new TagPredicate("re", "zero"), Assert.Single(Predicates(Assert.Single(_requests))));
    }
}
