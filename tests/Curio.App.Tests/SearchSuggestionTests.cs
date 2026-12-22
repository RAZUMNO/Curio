using Curio.App.Resources;
using Curio.App.ViewModels;
using Curio.Core.Search;
using Curio.Core.Tags;

namespace Curio.App.Tests;

/// <summary>The search box's tag suggestions, its unknown-tag warnings and how it writes a tag name.</summary>
public class SearchSuggestionTests
{
    private readonly FakeTagSource _tags = new FakeTagSource()
        .Add("saber", "character", 40).Add("sabaku", "series", 3).Add("blue_eyes", files: 12).Add("sky", files: 9);

    private readonly List<SearchRequest> _requests = [];

    // Every wait ends at once, so that a change has its answers when the setter returns.
    private SearchBarViewModel Bar(Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        var bar = new SearchBarViewModel(ImmediateUiDispatcher.Instance, _tags, delay ?? ((_, _) => Task.CompletedTask),
            () => new DateTimeOffset(2026, 12, 22, 12, 0, 0, TimeSpan.Zero), TimeZoneInfo.Utc);
        bar.SearchRequested += _requests.Add;
        bar.Focus();
        return bar;
    }

    // The text with the caret at the "^", or at its end.
    private static void Type(SearchBarViewModel bar, string text)
    {
        var caret = text.IndexOf('^', StringComparison.Ordinal);
        bar.Text = text.Replace("^", "", StringComparison.Ordinal);
        bar.CaretIndex = caret < 0 ? bar.Text.Length : caret;
    }

    private static string[] Offered(SearchBarViewModel bar) => bar.IsOpen ? [.. bar.Suggestions.Select(s => s.Text)] : [];

    /// <summary>Each chip's warning, "" where it has none.</summary>
    private static string[] Warnings(SearchBarViewModel bar) => [.. bar.Chips.Select(c => c.WarningText ?? "")];

    private static string NoTag(string name) => string.Format(Strings.SearchNoTag, name);

    private static string NoTag(string name, string meant) => string.Format(Strings.SearchNoTagDidYouMean, name, meant);

    [Theory]
    [InlineData("sab")]
    [InlineData("sab^ type:image")]
    [InlineData("type:image sa^b")]
    [InlineData("-sab")]
    [InlineData("( sky | sab^ )")]
    [InlineData("tag:sab")]
    public void The_tag_term_at_the_caret_gets_suggestions(string text)
    {
        var bar = Bar();

        Type(bar, text);

        Assert.Equal(["saber", "sabaku"], Offered(bar));
        Assert.Equal(-1, bar.SelectedIndex);
    }

    [Theory]
    [InlineData("")]
    [InlineData("sab ")]                 // after the space
    [InlineData("^sab")]                 // before it
    [InlineData("-^sab")]
    [InlineData("type:sab")]
    [InlineData("size:>2")]
    [InlineData("name:sab")]
    [InlineData("rating:s")]
    [InlineData("sab*")]
    [InlineData("\"sab")]
    public void Nothing_is_suggested_outside_a_tag_term(string text)
    {
        var bar = Bar();

        Type(bar, text);

        Assert.False(bar.IsOpen);
        Assert.DoesNotContain(_tags.Queries, q => q.StartsWith("suggest ", StringComparison.Ordinal));
    }

    [Fact]
    public void A_group_prefix_is_passed_on()
    {
        var bar = Bar();

        Type(bar, "character:sab");

        Assert.Contains("suggest character:sab", _tags.Queries);
    }

    [Theory]
    [InlineData("sab", "character:saber ", 16)]
    [InlineData("-sa^b type:image", "-character:saber type:image", 17)]
    [InlineData("sky tag:sab", "sky character:saber ", 20)]
    [InlineData("( sky | sab^)", "( sky | character:saber )", 24)]
    public void A_pick_replaces_that_term_and_puts_a_space_after_it(string text, string expected, int caret)
    {
        var bar = Bar();
        Type(bar, text);

        bar.Pick(0);

        Assert.Equal((expected, caret), (bar.Text, bar.CaretIndex));
        Assert.False(bar.IsOpen);
    }

    [Fact]
    public void Words_that_start_a_tag_s_name_are_offered_as_that_tag_first()
    {
        _tags.Add("eyepatch");
        var bar = Bar();

        Type(bar, "sky blue eye");

        Assert.Equal(["blue_eyes", "eyepatch"], Offered(bar));
        bar.Pick(0);
        Assert.Equal("sky blue_eyes ", bar.Text);
    }

    [Theory]
    [InlineData("-blue eye")]        // a left-out word is not part of a name
    [InlineData("blue -eye")]
    [InlineData("tag:blue eye")]
    [InlineData("blue | eye")]
    [InlineData("\"blue\" eye")]
    [InlineData("character:blue eye")]
    public void Only_plain_words_side_by_side_are_joined(string text)
    {
        var bar = Bar();

        Type(bar, text);
        bar.Pick(0);

        // The fake's "contains" still offers blue_eyes for "eye": it replaces that word only.
        Assert.Equal(text[..^3] + "blue_eyes ", bar.Text);
    }

    [Fact]
    public void Enter_without_a_pick_searches()
    {
        var delay = new ManualDelay();
        var bar = Bar(delay.Delay);
        Type(bar, "sab");
        delay.Fire();
        _requests.Clear();

        bar.Enter();

        Assert.Single(_requests);
        Assert.Equal("sab", bar.Text);
        Assert.False(bar.IsOpen);
    }

    [Fact]
    public void Enter_on_a_picked_row_writes_it()
    {
        var bar = Bar();
        Type(bar, "sab");

        Assert.True(bar.Next());
        Assert.True(bar.Next());
        Assert.True(bar.Previous());
        Assert.True(bar.Next());
        bar.Enter();

        Assert.Equal("series:sabaku ", bar.Text);
    }

    [Fact]
    public void Escape_closes_the_list_and_down_opens_it_again()
    {
        var bar = Bar();
        Type(bar, "sab");

        Assert.True(bar.Escape());
        Assert.False(bar.IsOpen);
        bar.CaretIndex = 3;
        Assert.False(bar.IsOpen);
        Assert.False(bar.Escape());

        Assert.True(bar.Next());
        Assert.True(bar.IsOpen);
    }

    [Fact]
    public void Leaving_the_box_closes_the_list()
    {
        var bar = Bar();
        Type(bar, "sab");

        bar.Blur();

        Assert.False(bar.IsOpen);
    }

    [Fact]
    public void A_late_list_is_dropped()
    {
        var held = _tags.Held["sab"] = new TaskCompletionSource();
        var bar = Bar();
        Type(bar, "sab");

        Type(bar, "sk");
        held.SetResult();

        Assert.Equal(["sky"], Offered(bar));
    }

    [Fact]
    public void An_unknown_tag_warns_with_the_close_name_and_one_click_fixes_it()
    {
        _tags.Closest["saberr"] = new TagRef("character", "saber");
        var bar = Bar();

        Type(bar, "-saberr type:image");

        Assert.Equal([NoTag("saberr", "character:saber"), ""], Warnings(bar));
        Assert.Equal("No tag saberr. Did you mean character:saber?", bar.Chips[0].WarningText);
        Assert.False(bar.Chips[0].HasError);
        Assert.Null(bar.Hint);
        var searched = Assert.IsType<AndNode>(_requests[^1].Query);   // the search runs
        Assert.Equal(2, searched.Terms.Count);

        bar.Chips[0].FixCommand!.Execute(null);

        Assert.Equal("-character:saber type:image", bar.Text);
        Assert.Equal(["", ""], Warnings(bar));
        Assert.Equal(new NotNode(new PredicateNode(new TagPredicate("character", "saber"))),
            Assert.IsType<AndNode>(_requests[^1].Query).Terms[0]);
        Assert.False(bar.IsOpen);
    }

    [Fact]
    public void Without_a_close_name_only_the_first_sentence()
    {
        var bar = Bar();

        Type(bar, "artist:qqq");

        Assert.Equal(["No tag artist:qqq."], Warnings(bar));
        Assert.Null(bar.Chips[0].FixCommand);
    }

    [Fact]
    public void A_group_chip_warns_for_its_first_unknown_tag()
    {
        var bar = Bar();

        Type(bar, "( sky | qqq | rrr )");

        Assert.Equal([NoTag("qqq")], Warnings(bar));
    }

    [Fact]
    public void Tags_that_exist_and_broken_chips_get_no_warning()
    {
        var bar = Bar();

        Type(bar, "saber sky size:x ( qqq | size:x )");

        Assert.Equal(["", "", "", ""], Warnings(bar));
    }

    [Theory]
    [InlineData("blue eyes")]
    [InlineData("sky  Blue EYES")]
    public void Two_unknown_words_that_make_a_tag_are_fixed_together(string text)
    {
        var bar = Bar();

        Type(bar, text);

        var chips = bar.Chips.Where(c => c.HasWarning).ToList();
        Assert.Equal([NoTag("blue", "blue_eyes"), NoTag("eyes", "blue_eyes")], chips.Select(c => c.Shown));

        chips[0].FixCommand!.Execute(null);

        Assert.Equal(text.StartsWith("sky", StringComparison.Ordinal) ? "sky  blue_eyes" : "blue_eyes", bar.Text);
    }

    [Fact]
    public void A_known_word_is_not_swallowed_by_the_joined_fix()
    {
        _tags.Add("sky_blue");
        var bar = Bar();

        Type(bar, "sky blue");

        Assert.Equal(["", NoTag("blue")], Warnings(bar));
    }

    [Fact]
    public void The_answer_for_an_old_text_is_dropped()
    {
        var held = _tags.HeldFinds["qqq"] = new TaskCompletionSource();
        var bar = Bar();
        Type(bar, "qqq");
        var rows = 0;

        Type(bar, "sky");
        bar.Chips.CollectionChanged += (_, _) => rows++;
        held.SetResult();

        Assert.Equal([""], Warnings(bar));
        Assert.Equal(0, rows);
    }

    [Fact]
    public void A_group_that_comes_or_goes_changes_the_reading_at_once()
    {
        var bar = Bar();
        Type(bar, "re:zero");
        Assert.Equal([NoTag("re:zero")], Warnings(bar));

        _tags.GroupList.Add(new(9, "re", "re", "grey", 4, false));
        _tags.Add("zero", "re");
        bar.TagsChanged();

        Assert.Equal([""], Warnings(bar));
        bar.SubmitNow();
        Assert.Equal(new PredicateNode(new TagPredicate("re", "zero")), Assert.Single(Assert.IsType<AndNode>(_requests[^1].Query).Terms));

        _tags.GroupList.RemoveAt(_tags.GroupList.Count - 1);
        bar.TagsChanged();

        Assert.Equal([NoTag("re:zero")], Warnings(bar));
    }

    [Fact]
    public void A_failed_read_leaves_the_box_searching()
    {
        _tags.Failure = new InvalidOperationException("boom");
        var bar = Bar();

        Type(bar, "sab");

        Assert.False(bar.IsOpen);
        Assert.Equal([""], Warnings(bar));
        Assert.Single(_requests);
    }

    [Fact]
    public async Task Closing_waits_for_the_reads_and_shows_nothing_after()
    {
        var list = _tags.Held["qqq"] = new TaskCompletionSource();
        var find = _tags.HeldFinds["qqq"] = new TaskCompletionSource();
        var bar = Bar();
        Type(bar, "qqq");

        var closing = bar.CloseAsync();
        Assert.False(closing.IsCompleted);
        list.SetResult();
        find.SetResult();
        await closing.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        Assert.False(bar.IsOpen);
        Assert.Equal([""], Warnings(bar));
        bar.TagsChanged();
        Assert.False(bar.IsOpen);
    }

    [Fact]
    public void The_placeholder_names_tags_and_the_old_hint_is_gone()
    {
        Assert.Contains("tags", Strings.SearchPlaceholder, StringComparison.OrdinalIgnoreCase);
        Assert.Null(Strings.ResourceManager.GetString("SearchBareWordHint", Strings.Culture));
    }

    [Theory]
    [InlineData("", "blue_eyes", "blue_eyes")]
    [InlineData("artist", "wlop", "artist:wlop")]
    [InlineData("", "saber_(fate)", "saber_(fate)")]
    [InlineData("", "re:zero", "re:zero")]
    [InlineData("", ":)", "tag:\":)\"")]
    [InlineData("", "-_-", "tag:\"-_-\"")]
    [InlineData("", "___", "tag:\"___\"")]
    [InlineData("", "a|b", "tag:\"a|b\"")]
    [InlineData("", "a(b", "tag:\"a(b\"")]
    [InlineData("", "inbox", "tag:\"inbox\"")]
    [InlineData("", "type:soul", "tag:\"type:soul\"")]
    [InlineData("", "blue*", "tag:\"blue*\"")]
    [InlineData("", "a\"b\\c", "tag:\"a\\\"b\\\\c\"")]
    [InlineData("re", "a*b", "tag:\"re:a*b\"")]
    public void A_name_is_quoted_only_when_it_would_read_as_something_else(string group, string name, string expected) =>
        Assert.Equal(expected, SearchText.QuoteTag(new TagRef(group, name)));

    [Fact]
    public void Every_written_name_reads_back_as_the_same_tag()
    {
        string[] pieces = ["a", "b", "1", " ", "_", "-", ":", "：", "(", ")", "|", "\"", "\\", "*", "<", ">", "=", "é", "漢", "😀",
            "type", "tag", "inbox", "rating", "artist", "re"];
        string[] groups = ["", "artist", "re"];
        var vocabulary = new SearchVocabulary(new HashSet<string> { "artist", "character", "series", "meta", "re" });
        var random = new Random(18);
        var checkedNames = 0;
        while (checkedNames < 1_000)
        {
            var typed = string.Concat(Enumerable.Range(0, random.Next(1, 8)).Select(_ => pieces[random.Next(pieces.Length)]));
            if (TagName.Canonical(typed) is not { } name) continue;
            var group = groups[random.Next(groups.Length)];
            // A general tag cannot start with a group's name and a colon: no search text means it.
            if (group.Length == 0 && TagName.Split(name, vocabulary.Groups).Group is not null) continue;
            checkedNames++;
            var written = SearchText.QuoteTag(new TagRef(group, name));
            var expected = new TagPredicate(group.Length == 0 ? null : group, name);

            foreach (var (text, node) in new (string, SearchNode)[]
            {
                (written, new PredicateNode(expected)),
                ("-" + written, new NotNode(new PredicateNode(expected))),
                ($"( {written} )", new PredicateNode(expected)),
                ($"({written})", new PredicateNode(expected)),
            })
            {
                var query = SearchParser.Parse(text, DateTimeOffset.UnixEpoch, TimeZoneInfo.Utc, vocabulary).Query;
                Assert.True(query is AndNode { Terms: [var only] } && only.Equals(node), $"{group}|{name} written as {text}");
            }
        }
    }

    [Fact]
    public void What_was_looked_up_for_a_text_that_is_gone_is_forgotten()
    {
        var bar = Bar();
        Type(bar, "gone");
        Type(bar, "other");
        _tags.Queries.Clear();

        Type(bar, "gone");

        Assert.Contains("find *:gone", _tags.Queries);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Changed_tags_keep_the_picked_row_while_its_tag_is_listed(bool before)
    {
        var bar = Bar();
        Type(bar, "sab");
        bar.Next();
        bar.Next();
        Assert.Equal("sabaku", bar.Suggestions[bar.SelectedIndex].Request.Tag.Name);
        if (before) _tags.GroupList.Add(new(9, "re", "re", "grey", 4, false));
        else _tags.Add("sabre");

        bar.TagsChanged();

        Assert.Equal(1, bar.SelectedIndex);
        Assert.Equal("sabaku", bar.Suggestions[1].Request.Tag.Name);
    }
}
