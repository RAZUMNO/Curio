using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Curio.App.Resources;
using Curio.App.Services;
using Curio.Core.Text;
using Curio.Data.Tags;

namespace Curio.App.ViewModels;

/// <summary>One rule of the selected tag, with the button that removes it.</summary>
public sealed record TagRuleLineViewModel(TagRule Rule, string Text, string RemoveName, ICommand Remove);

/// <summary>
/// What the Tags page says of the selection under its list: the tag's name and its stored rules, those of a loop included,
/// or how many tags are selected. UI thread only; the reads run on worker threads and are posted back.
/// </summary>
public sealed partial class TagDetailViewModel : ObservableObject
{
    private readonly LibraryHost _host;
    private readonly IUiDispatcher _ui;
    private readonly TagActions _actions;
    private readonly CancellationTokenSource _closing = new();
    private readonly List<Task> _running = [];
    private long[] _selected = [];
    private int _version;

    public TagDetailViewModel(LibraryHost host, UiContext ui, TagActions actions)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(ui);
        ArgumentNullException.ThrowIfNull(actions);
        (_host, _ui, _actions) = (host, ui.Dispatcher, actions);
    }

    public ObservableCollection<TagRuleLineViewModel> Rules { get; } = [];

    /// <summary>The tag's name, how many are selected, or what to do.</summary>
    [ObservableProperty]
    public partial string Title { get; private set; } = Strings.TagsDetailNone;

    /// <summary>One tag: it can be renamed and get rules.</summary>
    [ObservableProperty]
    public partial bool HasOne { get; private set; }

    [ObservableProperty]
    public partial bool HasSelection { get; private set; }

    /// <summary>The tag has no rule.</summary>
    [ObservableProperty]
    public partial bool HasNoRules { get; private set; }

    internal Task Idle => Task.WhenAll(_running.ToArray());

    /// <summary>The selected tags, or a change of the tags: read again.</summary>
    internal void Show(long[] selected)
    {
        if (_closing.IsCancellationRequested) return;
        if (!_selected.AsSpan().SequenceEqual(selected))
        {
            // Nothing of the tag before stays to be pressed.
            Rules.Clear();
            HasNoRules = false;
            if (selected.Length == 1) Title = "";
        }

        _selected = selected;
        var version = ++_version;
        HasSelection = selected.Length > 0;
        HasOne = selected.Length == 1;
        if (selected.Length != 1)
        {
            Title = selected.Length == 0
                ? Strings.TagsDetailNone
                : string.Format(CultureInfo.CurrentCulture, Strings.TagsDetailMany, selected.Length);
            return;
        }

        _running.RemoveAll(t => t.IsCompleted);
        _running.Add(ReadAsync(selected[0], version));
    }

    internal Task CloseAsync()
    {
        _closing.Cancel();
        return Idle;
    }

    private async Task ReadAsync(long tag, int version)
    {
        try
        {
            var db = _host.Session.Db;
            var ct = _closing.Token;
            var tags = await TagQueries.GetAsync(db, [tag], ct).ConfigureAwait(false);
            var rules = await TagPageQueries.RulesAsync(db, tag, ct).ConfigureAwait(false);
            _ui.Post(() =>
            {
                if (version != _version || _closing.IsCancellationRequested || !tags.TryGetValue(tag, out var info)) return;
                Title = DisplayText.SanitizeName(TagActions.NameOf(info.Ref, info.Display));
                var lines = rules.Select(Line).ToList();
                if (!lines.Select(l => l.Rule).SequenceEqual(Rules.Select(l => l.Rule)))
                {
                    Rules.Clear();
                    foreach (var line in lines) Rules.Add(line);
                }

                HasNoRules = lines.Count == 0;
            });
        }
        catch (OperationCanceledException)
        {
            // the library is closing
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Trace.TraceWarning($"Reading a tag's rules failed: {e.Message}");
        }
    }

    private TagRuleLineViewModel Line(TagRule rule)
    {
        var culture = CultureInfo.CurrentCulture;
        var other = DisplayText.SanitizeName(TagActions.NameOf(rule.OtherRef, rule.OtherDisplay));
        var text = string.Format(culture, rule.Kind switch
        {
            TagRuleKind.SynonymOf => Strings.TagsRuleSynonymOf,
            TagRuleKind.Synonym => Strings.TagsRuleSynonym,
            TagRuleKind.Parent => Strings.TagsRuleParent,
            _ => Strings.TagsRuleChild,
        }, other);
        return new TagRuleLineViewModel(rule, text, string.Format(culture, Strings.TagsRuleRemoveName, text),
            new RelayCommand(() => _ = _actions.RemoveRuleAsync(rule)));
    }
}
