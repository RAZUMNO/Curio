using System.Globalization;
using Curio.App.Resources;
using Curio.App.ViewModels;
using Curio.Core.Tags;
using Curio.Data.Tags;
using Xunit;

namespace Curio.App.Tests;

public sealed class TagBoxViewModelTests : IDisposable
{
    private readonly FakeTagSource _source = new();
    private readonly ManualDelay _delay = new();
    private readonly string _folder = Directory.CreateTempSubdirectory("curio-tagbox").FullName;
    private readonly List<IReadOnlyList<TagRequest>> _submitted = [];

    public void Dispose() => Directory.Delete(_folder, true);

    private TagBoxViewModel Box(bool focused = true)
    {
        var box = new TagBoxViewModel(_source, SearchTestSupport.Ui(ImmediateUiDispatcher.Instance, _folder), _delay.Delay);
        box.Submitted += _submitted.Add;
        if (focused) box.Focus();
        return box;
    }

    private void Type(TagBoxViewModel box, string text)
    {
        box.Text = text;
        _delay.Fire();
    }

    private static string[] Rows(TagBoxViewModel box) => [.. box.Suggestions.Select(s => s.Text)];

    private string[] Submitted() => [.. Assert.Single(_submitted).Select(r => r.Tag.ToString())];

    [Fact]
    public void Enter_without_a_pick_submits_exactly_what_was_typed()
    {
        _source.Add("saber_alter");
        var box = Box();
        Type(box, "Saber");

        box.SubmitCommand.Execute(null);

        var request = Assert.Single(Assert.Single(_submitted));
        Assert.Equal(new TagRequest(new TagRef("", "saber"), "Saber"), request);
        Assert.Equal("", box.Text);
        Assert.False(box.IsOpen);
    }

    [Fact]
    public void Down_picks_a_suggestion_and_up_from_the_first_goes_back_to_the_text()
    {
        _source.Add("saber_alter").Add("saber_lily");
        var box = Box();
        Type(box, "saber");
        Assert.Equal(-1, box.SelectedIndex);

        Assert.True(box.Next());
        Assert.Equal(0, box.SelectedIndex);
        Assert.True(box.Next());
        Assert.Equal(1, box.SelectedIndex);
        Assert.True(box.Previous());
        Assert.True(box.Previous());
        Assert.Equal(-1, box.SelectedIndex);
        Assert.False(box.Previous());

        box.Next();
        box.SubmitCommand.Execute(null);
        Assert.Equal(["saber_alter"], Submitted());
    }

    [Fact]
    public void Escape_closes_the_list_and_escape_again_leaves()
    {
        _source.Add("saber");
        var box = Box();
        var left = 0;
        box.LeaveRequested += () => left++;
        Type(box, "sab");
        Assert.True(box.IsOpen);

        box.Escape();
        Assert.False(box.IsOpen);
        Assert.Equal(0, left);

        box.Escape();
        Assert.Equal(1, left);
        Assert.Equal("sab", box.Text);
    }

    [Fact]
    public void Down_reopens_a_closed_list()
    {
        _source.Add("saber");
        var box = Box();
        Type(box, "sab");
        box.Escape();

        box.Next();
        _delay.Fire();

        Assert.True(box.IsOpen);
    }

    [Theory]
    [InlineData("a, b,c", new[] { "a", "b", "c" })]
    [InlineData("a\r\nb\nc\rd", new[] { "a", "b", "c", "d" })]
    [InlineData("あお，そら、うみ", new[] { "あお", "そら", "うみ" })]
    [InlineData("artist：wlop", new[] { "artist:wlop" })]
    [InlineData("\"crosby, stills\", b", new[] { "crosby,_stills", "b" })]
    [InlineData("artist:\"a, b\"", new[] { "artist:a,_b" })]
    [InlineData("12\" vinyl, b", new[] { "12\"_vinyl", "b" })]
    [InlineData("a,, b,", new[] { "a", "b" })]
    [InlineData("a, A", new[] { "a" })]
    public void Commas_and_line_breaks_separate_tags_and_quotes_keep_a_comma(string typed, string[] expected)
    {
        var box = Box();
        Type(box, typed);

        box.SubmitCommand.Execute(null);

        Assert.Equal(expected, Submitted());
    }

    [Theory]
    [InlineData("good, artist:, other", "“artist:” has no name. Nothing was added.")]
    [InlineData("good, \"open, other", "A quote is not closed. Nothing was added.")]
    public void An_invalid_part_stays_with_a_message_and_nothing_is_added(string typed, string message)
    {
        var box = Box();
        Type(box, typed);

        box.SubmitCommand.Execute(null);

        Assert.Empty(_submitted);
        Assert.Equal(typed, box.Text);
        Assert.Equal(message, box.Message);
        box.Text = typed + "x";
        Assert.Null(box.Message);
    }

    [Fact]
    public void A_name_that_is_too_long_is_refused()
    {
        var box = Box();
        Type(box, new string('a', TagName.MaxLength + 1));

        box.SubmitCommand.Execute(null);

        Assert.Empty(_submitted);
        Assert.Equal($"“{new string('a', 30)}…” is longer than 200 characters. Nothing was added.", box.Message);
    }

    [Fact]
    public void The_general_tag_wins_over_other_groups()
    {
        _source.Add("saber", "character").Add("saber");
        var box = Box();
        Type(box, "saber");

        box.SubmitCommand.Execute(null);

        Assert.Equal(["saber"], Submitted());
    }

    [Fact]
    public void The_one_other_group_that_has_the_name_is_used()
    {
        _source.Add("saber", "character");
        var box = Box();
        Type(box, "Saber");

        box.SubmitCommand.Execute(null);

        Assert.Equal(["character:saber"], Submitted());
    }

    [Fact]
    public void Several_groups_ask_which_and_nothing_is_added_yet()
    {
        _source.Add("saber", "character", 1204).Add("saber", "series", 1);
        var box = Box();
        Type(box, "blue, saber");
        box.Escape();

        box.SubmitCommand.Execute(null);

        Assert.Empty(_submitted);
        Assert.True(box.IsOpen);
        Assert.Equal(-1, box.SelectedIndex);
        Assert.Equal("Several groups have “saber”. Pick one from the list.", box.Message);
        Assert.Equal(["character", "series"], box.Suggestions.Select(s => s.GroupText));
        _delay.Fire();   // a list that was still waiting must not replace the question
        Assert.Equal(["character", "series"], box.Suggestions.Select(s => s.GroupText));

        box.Next();
        box.Next();
        box.SubmitCommand.Execute(null);

        Assert.Equal(["blue", "series:saber"], Submitted());
    }

    [Fact]
    public void A_second_ambiguous_name_is_asked_after_the_first()
    {
        _source.Add("saber", "character").Add("saber", "series").Add("nero", "character").Add("nero", "series");
        var box = Box();
        Type(box, "saber, nero");

        box.SubmitCommand.Execute(null);
        box.Next();
        box.SubmitCommand.Execute(null);

        Assert.Empty(_submitted);
        Assert.Equal("character:saber, nero", box.Text);
        Assert.Equal("Several groups have “nero”. Pick one from the list.", box.Message);
        box.Next();
        box.SubmitCommand.Execute(null);
        Assert.Equal(["character:saber", "character:nero"], Submitted());
    }

    [Fact]
    public void A_new_tag_is_marked_new_with_its_group()
    {
        _source.Add("wlop", "artist");
        var box = Box();

        Type(box, "artits:wlop");

        var row = Assert.Single(box.Suggestions);
        Assert.True(row.IsNew);
        Assert.Equal("new general tag artits:wlop", row.Text);
        Assert.Equal("new general tag artits:wlop", row.AccessibleName);
        Assert.Equal(new TagRef("", "artits:wlop"), row.Request.Tag);

        Type(box, "artist:Nobody");
        Assert.Equal("new artist tag Nobody", Assert.Single(box.Suggestions).Text);
    }

    [Fact]
    public void A_close_name_stands_above_the_new_line()
    {
        _source.Add("wlop", "artist");
        _source.Closest["artits:wlop"] = new TagRef("artist", "wlop");
        var box = Box();

        Type(box, "artits:wlop");

        Assert.Equal(["wlop", "new general tag artits:wlop"], Rows(box));
        Assert.Equal("artist", box.Suggestions[0].GroupText);
        Assert.Equal("red", box.Suggestions[0].ColorKey);
    }

    [Fact]
    public void A_tag_that_exists_has_no_new_line()
    {
        _source.Add("saber", "character");
        var box = Box();

        Type(box, "saber");

        Assert.Equal(["saber"], Rows(box));
        Assert.DoesNotContain(_source.Queries, q => q.StartsWith("closest", StringComparison.Ordinal));
    }

    [Fact]
    public void The_list_holds_ten_rows_and_keeps_room_for_the_new_line()
    {
        for (var i = 0; i < 20; i++) _source.Add($"sab{i:00}");
        var box = Box();

        Type(box, "sab");

        Assert.Equal(10, box.Suggestions.Count);
        Assert.Equal("new general tag sab", box.Suggestions[9].Text);
    }

    [Fact]
    public void The_empty_box_shows_recent_tags()
    {
        _source.Add("saber", "character").Add("sky");
        _source.Recent.Add(new TagRef("", "sky"));
        var box = Box(focused: false);
        Assert.False(box.IsOpen);

        box.Focus();
        _delay.Fire();

        Assert.True(box.IsOpen);
        Assert.Equal(["sky"], Rows(box));
        box.Next();
        box.SubmitCommand.Execute(null);
        Assert.Equal(["sky"], Submitted());
    }

    [Fact]
    public void Enter_in_the_empty_box_adds_nothing()
    {
        var box = Box();

        box.SubmitCommand.Execute(null);

        Assert.Empty(_submitted);
        Assert.Null(box.Message);
    }

    [Fact]
    public void Losing_the_focus_closes_the_list_and_a_late_answer_does_not_reopen_it()
    {
        _source.Add("saber");
        var box = Box();
        box.Text = "sab";

        box.Blur();
        _delay.Fire();

        Assert.False(box.IsOpen);
    }

    [Fact]
    public void An_older_list_never_replaces_a_newer_one()
    {
        _source.Add("saber").Add("sky");
        var held = _source.Held["sa"] = new TaskCompletionSource();
        var box = Box();
        Type(box, "sa");
        Type(box, "sky");
        Assert.Equal(["sky"], Rows(box));

        held.SetResult();

        Assert.Equal(["sky"], Rows(box));
    }

    [Fact]
    public void While_a_newer_list_is_on_its_way_nothing_of_the_old_one_can_be_picked()
    {
        _source.Add("saber").Add("sky");
        var box = Box();
        Type(box, "sa");
        box.Next();

        box.Text = "sk";

        Assert.Equal(-1, box.SelectedIndex);
        box.Next();
        Assert.Equal(-1, box.SelectedIndex);
    }

    [Fact]
    public void The_query_waits_at_most_100_ms_after_the_last_key()
    {
        var box = Box();
        _source.Queries.Clear();

        box.Text = "s";
        box.Text = "sa";

        Assert.Empty(_source.Queries);
        Assert.InRange(_delay.Calls[^1].Span, TimeSpan.Zero, TimeSpan.FromMilliseconds(100));
        Assert.True(_delay.Calls[^2].Token.IsCancellationRequested);
        _delay.Fire();
        Assert.Equal("suggest sa", _source.Queries[0]);
    }

    [Fact]
    public void A_row_is_read_out_as_name_group_and_files()
    {
        var culture = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-US");
        try
        {
            _source.Add("saber", "character", 1204).Add("saber_lily", files: 1);
            var box = Box();

            Type(box, "saber");

            Assert.Equal(["saber, character, 1,204 files", "saber_lily, general, 1 file"],
                box.Suggestions.Select(s => s.AccessibleName));
            Assert.Equal("1,204 files", box.Suggestions[0].CountText);
        }
        finally
        {
            CultureInfo.CurrentCulture = culture;
        }
    }

    [Fact]
    public void A_failed_read_is_told_and_nothing_is_added()
    {
        _source.Failure = new InvalidOperationException("boom");
        var box = Box();

        Type(box, "saber");
        Assert.Equal("The tag suggestions could not be read.", box.Message);

        box.SubmitCommand.Execute(null);
        Assert.Equal("The tags could not be read. Nothing was added.", box.Message);
        Assert.Empty(_submitted);
        Assert.Equal("saber", box.Text);
    }

    [Fact]
    public async Task Closing_drops_the_pending_query_and_shows_nothing_afterwards()
    {
        _source.Add("saber");
        var held = _source.Held["sa"] = new TaskCompletionSource();
        var box = Box();
        Type(box, "sa");

        var closing = box.CloseAsync();
        Assert.False(closing.IsCompleted);
        held.SetResult();
        await closing.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        Assert.False(box.IsOpen);
        Assert.Empty(box.Suggestions);
        _source.Queries.Clear();
        box.Text = "sab";
        _delay.Fire();
        box.SubmitCommand.Execute(null);
        Assert.Empty(_source.Queries);
        Assert.Empty(_submitted);
    }

    [Fact]
    public void Submitting_is_raised_at_the_key_press_before_the_tags_are_known()
    {
        var box = Box();
        var order = new List<string>();
        box.Submitting += () => order.Add("submitting");
        box.Submitted += _ => order.Add("submitted");
        Type(box, "a");

        box.SubmitCommand.Execute(null);

        Assert.Equal(["submitting", "submitted"], order);
    }

    [Fact]
    public void A_name_that_grows_when_normalized_is_refused_as_too_long()
    {
        var box = Box();
        var typed = new string('\uFDFA', 12);
        Type(box, typed);

        box.SubmitCommand.Execute(null);

        Assert.Empty(_submitted);
        Assert.Equal(string.Format(CultureInfo.CurrentCulture, Strings.TagsBoxTooLong, typed, TagName.MaxLength), box.Message);
    }

    [Fact]
    public void More_than_200_names_are_refused_before_any_is_looked_up()
    {
        var box = Box();
        box.Text = string.Join(",", Enumerable.Range(0, 201).Select(i => "n" + i));
        _source.Queries.Clear();

        box.SubmitCommand.Execute(null);

        Assert.Empty(_submitted);
        Assert.Empty(_source.Queries);
        Assert.Equal("More than 200 tags at once. Nothing was added.", box.Message);

        box.Text = string.Join(",", Enumerable.Range(0, 200).Select(i => "n" + i));
        box.SubmitCommand.Execute(null);
        Assert.Equal(200, Assert.Single(_submitted).Count);
    }
}
