using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Curio.App.Resources;
using Curio.App.Services;
using Curio.Core.Tags;
using Curio.Core.Text;
using Curio.Data.Tags;

namespace Curio.App.ViewModels;

/// <summary>What the tag box reads (<see cref="TagSuggest"/> and the groups); tests use a fake.</summary>
public interface ITagSource
{
    IReadOnlyList<TagGroup> Groups { get; }

    Task<IReadOnlyList<TagSuggestion>> SuggestAsync(string typed, int limit, CancellationToken ct);

    Task<IReadOnlyList<TagSuggestion>> RecentAsync(int limit, CancellationToken ct);

    Task<TagInfo?> FindAsync(string? group, string name, CancellationToken ct);

    Task<TagSuggestion?> ClosestAsync(string typed, CancellationToken ct);
}

/// <summary>The open library's tags.</summary>
public sealed class LibraryTagSource(TagSuggest suggest, TagService tags) : ITagSource
{
    public IReadOnlyList<TagGroup> Groups => tags.Groups;

    public Task<IReadOnlyList<TagSuggestion>> SuggestAsync(string typed, int limit, CancellationToken ct) => suggest.SuggestAsync(typed, limit, ct);

    public Task<IReadOnlyList<TagSuggestion>> RecentAsync(int limit, CancellationToken ct) => suggest.RecentAsync(limit, ct);

    public Task<TagInfo?> FindAsync(string? group, string name, CancellationToken ct) => suggest.FindAsync(group, name, ct);

    public Task<TagSuggestion?> ClosestAsync(string typed, CancellationToken ct) => suggest.ClosestAsync(typed, ct);
}

/// <summary>
/// The tag box (spec §6.1): the text, the list under it, and what Enter adds. It only names tags; the owner adds them
/// (<see cref="Submitted"/>). UI thread only; the reads run on worker threads and are posted back.
/// </summary>
public sealed partial class TagBoxViewModel : ObservableObject, ITagSuggestionList
{
    private const int Limit = 10;
    private const int ShownNameLength = 30;

    /// <summary>The wait after the last key; the read itself takes a few milliseconds of the 100 the list may take.</summary>
    private static readonly TimeSpan Debounce = TimeSpan.FromMilliseconds(50);

    private readonly ITagSource _source;
    private readonly IUiDispatcher _ui;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private readonly CancellationTokenSource _closing = new();
    private readonly List<Task> _running = [];
    private CancellationTokenSource? _loading;
    private int _version;          // of what the list should show; a result for an older one is dropped
    private bool _stale = true;    // the rows shown are not those of the text as it is now
    private int? _askedPart;       // the part whose group the list asks for
    private bool _focused;
    private bool _submitting;
    private bool _closed;

    /// <param name="delay">The debounce wait (tests end it by hand).</param>
    public TagBoxViewModel(ITagSource source, UiContext ui, Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(ui);
        _source = source;
        _ui = ui.Dispatcher;
        _delay = delay ?? ui.Delay;
        SubmitCommand = new RelayCommand(Submit);
    }

    [ObservableProperty]
    public partial string Text { get; set; } = "";

    public ObservableCollection<TagSuggestionViewModel> Suggestions { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Announcement))]
    public partial int SelectedIndex { get; set; } = -1;

    /// <summary>The picked row for a screen reader: the focus stays in the text, so the list itself says nothing.</summary>
    public string? Announcement => SelectedIndex >= 0 && SelectedIndex < Suggestions.Count ? Suggestions[SelectedIndex].AccessibleName : null;

    [ObservableProperty]
    public partial bool IsOpen { get; private set; }

    /// <summary>Why nothing was added, or what to pick; null: nothing to say.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMessage))]
    public partial string? Message { get; private set; }

    public bool HasMessage => Message is not null;

    public ICommand SubmitCommand { get; }

    /// <summary>
    /// Raised at the key press or click, before the names are looked up: the moment to note which files are meant. At most
    /// one <see cref="Submitted"/> follows, and none when the text cannot be added.
    /// </summary>
    public event Action? Submitting;

    public event Action<IReadOnlyList<TagRequest>>? Submitted;

    /// <summary>Esc with no list open.</summary>
    public event Action? LeaveRequested;

    /// <summary>The box got the focus.</summary>
    public void Focus()
    {
        _focused = true;
        if (Text.Length == 0) Load();
    }

    public void Blur()
    {
        _focused = false;
        CloseList();
    }

    /// <summary>Down or Tab. Opens a closed list. False when there is nothing to move to.</summary>
    public bool Next()
    {
        if (!IsOpen)
        {
            if (_closed) return false;
            Load();
            return true;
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

    public void Escape()
    {
        if (IsOpen) CloseList();
        else LeaveRequested?.Invoke();
    }

    public void Pick(int index)
    {
        if (_stale || index < 0 || index >= Suggestions.Count) return;
        SelectedIndex = index;
        Submit();
    }

    /// <summary>The library is closing: drops the reads and waits for them.</summary>
    internal async Task CloseAsync()
    {
        if (!_closed)
        {
            _closed = true;
            CloseList();
            Suggestions.Clear();
            _closing.Cancel();
        }

        await Task.WhenAll(_running.ToArray());
    }

    partial void OnTextChanged(string value)
    {
        Message = null;
        _askedPart = null;
        SelectedIndex = -1;
        _stale = true;
        Load();
    }

    private void CloseList()
    {
        _version++;
        _loading?.Cancel();
        _askedPart = null;
        _stale = true;
        SelectedIndex = -1;
        IsOpen = false;
    }

    private void Load()
    {
        if (_closed || !_focused) return;
        _version++;
        _loading?.Cancel();
        _loading = CancellationTokenSource.CreateLinkedTokenSource(_closing.Token);
        Run(LoadAsync(Text, _version, _loading.Token));
    }

    private async Task LoadAsync(string text, int version, CancellationToken ct)
    {
        try
        {
            await _delay(Debounce, ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            var rows = await RowsAsync(text, ct).ConfigureAwait(false);
            _ui.Post(() =>
            {
                if (version == _version && !_closed) Show(rows);
            });
        }
        catch (OperationCanceledException)
        {
            // a newer key, or closing
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Trace.TraceWarning($"Reading tag suggestions failed: {e}");
            _ui.Post(() =>
            {
                if (version != _version || _closed) return;
                Show([]);
                Message = Strings.TagsBoxSuggestFailed;
            });
        }
    }

    private void Show(IReadOnlyList<TagSuggestionViewModel> rows)
    {
        SelectedIndex = -1;
        Suggestions.Clear();
        foreach (var row in rows) Suggestions.Add(row);
        _stale = false;
        IsOpen = rows.Count > 0;
    }

    // The rows for the last part of the text: matches, a close name, and the "new" line.
    private async Task<IReadOnlyList<TagSuggestionViewModel>> RowsAsync(string text, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(text))
            return [.. (await _source.RecentAsync(Limit, ct).ConfigureAwait(false)).Select(Row)];

        var parts = Parts(text, out var endsOpen);
        if (endsOpen || parts.Count == 0) return [];
        var typed = parts[^1].Value;
        var rows = (await _source.SuggestAsync(typed, Limit, ct).ConfigureAwait(false)).Select(Row).ToList();

        var (group, rest) = TagName.Split(typed, GroupNames());
        if (TagName.Canonical(rest) is not { } name || await _source.FindAsync(group, rest, ct).ConfigureAwait(false) is not null)
            return rows;

        var close = await _source.ClosestAsync(typed, ct).ConfigureAwait(false) is { } closest ? Row(closest) : null;
        if (close is not null && rows.Any(r => r.Request.Tag == close.Request.Tag)) close = null;
        var room = Limit - 1 - (close is null ? 0 : 1);
        if (rows.Count > room) rows.RemoveRange(room, rows.Count - room);
        if (close is not null) rows.Insert(0, close);
        rows.Add(NewRow(new TagRef(group ?? "", name), TagName.Display(rest)));
        return rows;
    }

    private async void Submit()
    {
        if (_closed || _submitting) return;
        var text = Text;
        var parts = Parts(text, out _, out var openQuote);
        TagRequest? picked = !_stale && SelectedIndex >= 0 && SelectedIndex < Suggestions.Count ? Suggestions[SelectedIndex].Request : null;
        if (openQuote)
        {
            Refuse(Strings.TagsBoxQuoteOpen);
            return;
        }

        // A pick stands for the part that the list was about.
        var pickedPart = picked is null ? -1 : _askedPart ?? Math.Max(0, parts.Count - 1);
        if (picked is not null && parts.Count == 0) parts.Add(new Part("", ""));
        if (parts.Count == 0) return;

        _submitting = true;
        var version = _version;
        Submitting?.Invoke();
        var task = ResolveAsync(parts, pickedPart, picked, _closing.Token);
        Run(task);
        try
        {
            var result = await task;
            _ui.Post(() => Finish(text, version, parts, pickedPart, picked, result));
        }
        catch (OperationCanceledException)
        {
            _submitting = false;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Trace.TraceWarning($"Looking up the typed tags failed: {e}");
            _ui.Post(() =>
            {
                _submitting = false;
                if (!_closed && Text == text) Refuse(Strings.TagsBoxFailed);
            });
        }
    }

    private void Finish(string text, int version, List<Part> parts, int pickedPart, TagRequest? picked, Resolved result)
    {
        _submitting = false;
        if (_closed) return;
        if (result.Tags is { } tags)
        {
            if (Text == text)
            {
                Text = "";
                CloseList();
            }

            Submitted?.Invoke(tags);
            return;
        }

        if (Text != text) return;   // the text the message is about is gone
        if (result.Choices is null)
        {
            Refuse(result.Message!);
            return;
        }

        if (version != _version) return;   // the box was left or the list closed meanwhile
        if (picked is not null)
        {
            // Another part asks now: write the pick into the text so that it is not asked again.
            var names = parts.Select((p, i) => i == pickedPart ? Quote(picked.Tag.ToString()) : p.Raw);
            Text = string.Join(", ", names);
        }

        CloseList();
        _askedPart = result.AskedPart;
        Show(result.Choices);
        Message = result.Message;
    }

    private void Refuse(string message)
    {
        CloseList();
        Message = message;
    }

    private sealed record Resolved(
        IReadOnlyList<TagRequest>? Tags, string? Message = null, IReadOnlyList<TagSuggestionViewModel>? Choices = null, int AskedPart = 0);

    // All parts or none: the first that has no name or that several groups claim stops the whole text.
    private async Task<Resolved> ResolveAsync(List<Part> parts, int pickedPart, TagRequest? picked, CancellationToken ct)
    {
        var groups = GroupNames();
        var tags = new List<TagRequest>();
        for (var i = 0; i < parts.Count; i++)
        {
            if (i == pickedPart)
            {
                tags.Add(picked!);
                continue;
            }

            var (group, rest) = TagName.Split(parts[i].Value, groups);
            if (TagName.Canonical(rest) is not { } name)
                return new Resolved(null, NameError(parts[i].Value, rest));
            var display = TagName.Display(rest);
            if (group is not null)
            {
                tags.Add(new TagRequest(new TagRef(group, name), display));
                continue;
            }

            if (await _source.FindAsync("", name, ct).ConfigureAwait(false) is { } general)
            {
                tags.Add(new TagRequest(general.Ref, general.Display));
                continue;
            }

            var found = new List<TagInfo>();
            foreach (var other in groups)
            {
                if (await _source.FindAsync(other, name, ct).ConfigureAwait(false) is { } tag) found.Add(tag);
            }

            switch (found.Count)
            {
                case 0:
                    tags.Add(new TagRequest(new TagRef("", name), display));
                    break;
                case 1:
                    tags.Add(new TagRequest(found[0].Ref, found[0].Display));
                    break;
                default:
                    return new Resolved(null,
                        string.Format(CultureInfo.CurrentCulture, Strings.TagsBoxWhichGroup, DisplayText.SanitizeName(display)),
                        [.. found.Select(t => Row(t.Ref, t.Display, t.FileCount, null))], i);
            }
        }

        return new Resolved([.. tags.DistinctBy(t => t.Tag)]);
    }

    private static string NameError(string part, string rest)
    {
        var shown = DisplayText.SanitizeName(part).Trim();
        if (TagName.CanonicalPart(rest).Trim('_').Length <= TagName.MaxLength)
            return string.Format(CultureInfo.CurrentCulture, Strings.TagsBoxNoName, shown);
        var cut = char.IsHighSurrogate(shown[ShownNameLength - 1]) ? ShownNameLength - 1 : ShownNameLength;
        return string.Format(CultureInfo.CurrentCulture, Strings.TagsBoxTooLong, shown[..cut], TagName.MaxLength);
    }

    private TagSuggestionViewModel Row(TagSuggestion s) => Row(s.Ref, s.Display, s.FileCount, s.Target);

    private TagSuggestionViewModel Row(TagRef tag, string display, long files, TagRef? target)
    {
        var group = Group(tag.Group);
        return new TagSuggestionViewModel(
            DisplayText.SanitizeName(display),
            target is not { } to ? null : DisplayText.SanitizeName(to.Group == tag.Group ? to.Name : to.ToString()),
            DisplayText.SanitizeName(group.Display), group.Color,
            string.Format(CultureInfo.CurrentCulture, files == 1 ? Strings.TagsFileCountOne : Strings.TagsFileCount, files),
            false, new TagRequest(tag, display));
    }

    private TagSuggestionViewModel NewRow(TagRef tag, string display)
    {
        var group = Group(tag.Group);
        return new TagSuggestionViewModel(
            string.Format(CultureInfo.CurrentCulture, Strings.TagsSuggestionNew, DisplayText.SanitizeName(group.Display), DisplayText.SanitizeName(display)),
            null, DisplayText.SanitizeName(group.Display), group.Color, "", true, new TagRequest(tag, display));
    }

    private TagGroup Group(string name) => _source.Groups.First(g => g.Name == name);

    private HashSet<string> GroupNames() => [.. _source.Groups.Where(g => g.Name.Length > 0).Select(g => g.Name)];

    private void Run(Task task)
    {
        _running.RemoveAll(t => t.IsCompleted);
        _running.Add(Settled(task));

        // What a read throws is handled where it is awaited; closing only waits for its end.
        static async Task Settled(Task work) => await work.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
    }

    /// <param name="Raw">The part as typed, without outer blanks.</param>
    /// <param name="Value">The part without the quotes that keep its commas.</param>
    private readonly record struct Part(string Raw, string Value);

    private static List<Part> Parts(string text, out bool endsOpen) => Parts(text, out endsOpen, out _);

    /// <summary>
    /// Cuts at commas (also the full-width and ideographic ones) and line breaks. A quote at the start of a name, or after the group's
    /// colon, holds the commas up to the next quote; any other quote is part of the name. Empty parts are left out.
    /// </summary>
    /// <param name="endsOpen">The text ends with a comma: no name is being typed.</param>
    /// <param name="openQuote">A quote has no partner.</param>
    private static List<Part> Parts(string text, out bool endsOpen, out bool openQuote)
    {
        var parts = new List<Part>();
        var raw = new StringBuilder();
        var value = new StringBuilder();
        var quoted = false;
        var last = '\0';   // the last character that is not a blank, within the part

        void End()
        {
            if (raw.ToString().Trim() is { Length: > 0 } typed) parts.Add(new Part(typed, value.ToString().Trim()));
            raw.Clear();
            value.Clear();
            last = '\0';
        }

        endsOpen = false;
        foreach (var c in text)
        {
            if (!quoted && c is ',' or '\uFF0C' or '\u3001' or '\r' or '\n')
            {
                End();
                endsOpen = true;
                continue;
            }

            if (!char.IsWhiteSpace(c)) endsOpen = false;
            raw.Append(c);
            if (c == '"' && (quoted || last == '\0' || TagName.IsColon(last))) quoted = !quoted;
            else value.Append(c);
            if (!char.IsWhiteSpace(c)) last = c;
        }

        End();
        openQuote = quoted;
        return parts;
    }

    private static string Quote(string name) => name.AsSpan().ContainsAny(',', '\uFF0C', '\u3001') ? $"\"{name}\"" : name;
}
