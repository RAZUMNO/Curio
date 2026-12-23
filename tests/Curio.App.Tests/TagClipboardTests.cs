using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Curio.App.ViewModels;
using Curio.Data.Tags;
using static Curio.App.Tests.TagFixture;

namespace Curio.App.Tests;

/// <summary>Ctrl+Shift+C and Ctrl+Shift+V in the shell's window.</summary>
public class TagClipboardTests
{
    private const RawInputModifiers CtrlShift = RawInputModifiers.Control | RawInputModifiers.Shift;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly FakeClipboardText _clipboard = new();

    private Task<GridRefreshTests.Page> OpenAsync(int files = 3) => GridRefreshTests.Page.OpenAsync(files, clipboardText: _clipboard);

    private static long[] Ids(GridRefreshTests.Page p) => [.. Enumerable.Range(0, p.Grid.Items.Count).Select(p.Grid.Items.IdAt)];

    private static List<string> Given(GridRefreshTests.Page p, long file)
    {
        using var c = p.Library.Host!.Session.Db.OpenReader();
        using var cmd = c.CreateCommand();
        cmd.CommandText = """
            SELECT CASE g.name WHEN '' THEN t.name ELSE g.name || ':' || t.name END
              FROM file_tags ft JOIN tags t ON t.id = ft.tag_id JOIN tag_groups g ON g.id = t.group_id
             WHERE ft.file_id = 
            """ + file + " ORDER BY 1";
        using var r = cmd.ExecuteReader();
        var names = new List<string>();
        while (r.Read()) names.Add(r.GetString(0));
        return names;
    }

    private static void Copy(GridRefreshTests.Page p) => p.Press(Key.C, PhysicalKey.C, CtrlShift);

    private static void Paste(GridRefreshTests.Page p) => p.Press(Key.V, PhysicalKey.V, CtrlShift);

    private static async Task PastedAsync(GridRefreshTests.Page p)
    {
        await p.SettleAsync();
        await p.PumpAsync(() => !p.Library.Edits!.IsWorking, "the paste");
    }

    [AvaloniaFact]
    public async Task Copy_takes_the_given_tags_of_the_focused_file_one_per_line()
    {
        await using var p = await OpenAsync();
        var ids = Ids(p);
        var tags = p.Library.Host!.Tags;
        await tags.AddAsync([ids[1]], [Tag("wlop", "artist"), Tag("saber"), Tag("sky")], null, Ct);
        await tags.AddAsync([ids[0]], [Tag("other")], null, Ct);
        await tags.AddParentAsync(await tags.EnsureTagAsync(Tag("saber"), Ct), await tags.EnsureTagAsync(Tag("fate"), Ct), Ct);
        p.ClickTile(1);

        Copy(p);
        await p.PumpAsync(() => _clipboard.Texts.Count == 1, "the copy");

        // Not "fate": only a rule adds it.
        Assert.Equal(["saber", "sky", "artist:wlop"], _clipboard.Texts[0].Split(Environment.NewLine));
        await p.PumpAsync(() => p.Toasts.Shown.Any(t => t.Text == "Copied 3 tags."), "the message");
    }

    [AvaloniaFact]
    public async Task Copied_tags_with_numbers_are_in_the_order_of_the_numbers()
    {
        await using var p = await OpenAsync();
        await p.Library.Host!.Tags.AddAsync([Ids(p)[1]], [Tag("zz20"), Tag("zz3"), Tag("zz200")], null, Ct);
        p.ClickTile(1);

        Copy(p);
        await p.PumpAsync(() => _clipboard.Texts.Count == 1, "the copy");

        Assert.Equal(["zz3", "zz20", "zz200"], _clipboard.Texts[0].Split(Environment.NewLine));
    }

    [AvaloniaFact]
    public async Task Copy_works_from_the_tag_box_and_says_when_there_is_nothing()
    {
        await using var p = await OpenAsync();
        var ids = Ids(p);
        await p.Library.Host!.Tags.AddAsync([ids[2]], [Tag("sky")], null, Ct);
        p.ClickTile(2);
        p.Press(Key.T, PhysicalKey.T);
        await p.PumpAsync(() => p.Window.FocusManager!.GetFocusedElement() is TextBox { Name: "TagText" }, "the box");

        Copy(p);
        await p.PumpAsync(() => _clipboard.Texts.Count == 1, "the copy");
        Assert.Equal("sky", _clipboard.Texts[0]);

        p.ClickTile(0);
        Copy(p);
        await p.PumpAsync(() => p.Toasts.Shown.Any(t => t.Text == "This file has no tags to copy."), "the message");
        Assert.Single(_clipboard.Texts);
    }

    [AvaloniaFact]
    public async Task Paste_adds_the_tags_to_the_selection_and_creates_missing_ones()
    {
        await using var p = await OpenAsync();
        var ids = Ids(p);
        await p.Library.Host!.Tags.AddAsync([ids[0]], [Tag("sky")], null, Ct);
        _clipboard.Text = "sky\r\nartist:Wlop\n\n  blue eyes  \nre:zero\n";
        p.ClickTile(0);
        p.Grid.Selection.Select(1);

        Paste(p);
        await PastedAsync(p);

        Assert.Equal(["artist:wlop", "blue_eyes", "re:zero", "sky"], Given(p, ids[0]));
        Assert.Equal(["artist:wlop", "blue_eyes", "re:zero", "sky"], Given(p, ids[1]));
        Assert.Empty(Given(p, ids[2]));
        Assert.Equal("Added tags to 2 files.", Assert.Single(p.Toasts.Shown).Text);
    }

    public static TheoryData<string?, string> Refused => new()
    {
        { new string('a', 201), NotAList },
        { "ok\n" + new string('a', 201), NotAList },
        { string.Join('\n', Enumerable.Range(0, 201).Select(i => "t" + i)), NotAList },
        { new string('\n', 1_000_000), NotAList },
        { "ok\n\u0001\u0002", NotAList },          // a line that names nothing
        { "ok\n" + new string('\uFB03', 70), NotAList },   // 210 letters once NFKC has unfolded them
        { null, "There are no tags on the clipboard." },
        { " \r\n \n", "There are no tags on the clipboard." },
    };

    private const string NotAList = "The clipboard does not hold a tag list: one tag per line, at most 200 lines of 200 characters.";

    [AvaloniaTheory]
    [MemberData(nameof(Refused), DisableDiscoveryEnumeration = true)]
    public async Task Text_that_is_no_tag_list_is_refused_with_a_message(string? text, string message)
    {
        await using var p = await OpenAsync(1);
        _clipboard.Text = text;
        p.ClickTile(0);

        Paste(p);
        await p.PumpAsync(() => p.Toasts.Shown.Count > 0, "the message");
        await PastedAsync(p);

        Assert.Equal(message, Assert.Single(p.Toasts.Shown).Text);
        Assert.Empty(Given(p, Ids(p)[0]));
    }

    [AvaloniaFact]
    public async Task A_list_at_the_limits_is_accepted()
    {
        await using var p = await OpenAsync(1);
        _clipboard.Text = new string('a', 200) + "\r\n" + string.Join("\r\n", Enumerable.Range(0, 199).Select(i => "t" + i)) + "\r\n";
        p.ClickTile(0);

        Paste(p);
        await p.PumpAsync(() => Given(p, Ids(p)[0]).Count == 200, "the tags");
    }

    [AvaloniaFact]
    public async Task A_paste_goes_to_the_files_selected_at_the_key_press()
    {
        await using var p = await OpenAsync();
        var ids = Ids(p);
        _clipboard.Held = new TaskCompletionSource<string?>();
        p.ClickTile(0);
        Paste(p);
        p.ClickTile(2);

        _clipboard.Held.SetResult("sky");
        await p.PumpAsync(() => Given(p, ids[0]).Count == 1, "the tag");

        Assert.Empty(Given(p, ids[2]));
    }

    [AvaloniaFact]
    public async Task A_clipboard_that_fails_says_so()
    {
        await using var p = await OpenAsync(1);
        await p.Library.Host!.Tags.AddAsync(Ids(p), [Tag("sky")], null, Ct);
        _clipboard.Error = new InvalidOperationException("busy");
        p.ClickTile(0);

        Paste(p);
        await p.PumpAsync(() => p.Toasts.Shown.Count == 1, "the message");
        Copy(p);
        await p.PumpAsync(() => p.Toasts.Shown.Count == 2, "the message");

        Assert.All(p.Toasts.Shown, t => Assert.Equal("The clipboard could not be used. Try again.", t.Text));
    }

    [AvaloniaFact]
    public async Task The_search_box_keeps_its_keys_and_the_trash_takes_no_paste()
    {
        await using var p = await OpenAsync(2);
        _clipboard.Text = "sky";
        p.ClickTile(0);
        p.Search.Focus();
        Dispatcher.UIThread.RunJobs();
        Copy(p);
        Paste(p);
        await p.SettleAsync();
        Assert.Empty(_clipboard.Texts);
        Assert.Empty(p.Toasts.Shown);
        Assert.Empty(Given(p, Ids(p)[0]));

        await p.Library.Host!.Trash.TrashAsync(Ids(p)[0]);
        p.Library.SelectedView = p.Library.NavItems.First(n => n.Key == "trash");
        await p.PumpAsync(() => p.Grid.IsTrashView && p.Grid.Items.Count == 1);
        p.ClickTile(0);
        Paste(p);
        await p.SettleAsync();
        Assert.Empty(Given(p, Ids(p)[0]));
    }

    [AvaloniaFact]
    public async Task Closing_drops_a_paste_that_still_reads_the_clipboard()
    {
        await using var p = await OpenAsync(1);
        _clipboard.Held = new TaskCompletionSource<string?>();
        p.ClickTile(0);
        Paste(p);
        var library = p.Library;

        var close = p.Shell.CloseLibraryAsync();
        await p.PumpAsync(() => close.IsCompleted, "closing");
        _clipboard.Held.SetResult("sky");
        await p.SettleAsync();

        Assert.Empty(p.Toasts.Shown);
        Assert.False(library.Edits!.IsWorking);
    }
}
