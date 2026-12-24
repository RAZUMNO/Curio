using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Curio.App.ViewModels;
using Avalonia.VisualTree;
using Curio.App.Controls;

namespace Curio.App.Views;

/// <summary>
/// The chips' keys and menu. The menu key or a right click opens the tag's menu; the arrows go from chip to chip; Delete
/// takes the tag off, as the chip's ✕ does.
/// </summary>
public partial class TagPanel : UserControl
{
    // A library with hundreds of groups would take seconds to lay all out.
    private const int ManyGroups = 50;

    private TagChip? _menuOn;
    private TagPanelViewModel? _panel;

    public TagPanel()
    {
        InitializeComponent();
        TagList.AddHandler(ContextRequestedEvent, OnMenuAsked);
        TagList.AddHandler(KeyDownEvent, OnChipKeyDown);
        // Before the button takes the key and presses itself.
        TagList.AddHandler(KeyDownEvent, OnCrossKeyDown, RoutingStrategies.Tunnel);
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        Follow(TopLevel.GetTopLevel(this) is null ? null : DataContext as TagPanelViewModel);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Follow(DataContext as TagPanelViewModel);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        Follow(null);
        StopRefocus();
        base.OnDetachedFromVisualTree(e);
    }

    // Listened to only while on screen: the view model lives longer.
    private void Follow(TagPanelViewModel? panel)
    {
        if (_panel is not null) _panel.PropertyChanged -= OnPanelChanged;
        _panel = panel;
        if (panel is null) return;
        panel.PropertyChanged += OnPanelChanged;
        PickPanel();
    }

    private void OnPanelChanged(object? sender, PropertyChangedEventArgs e)
    {
        // The list of the next selection: the groups are all known by then.
        if (e.PropertyName == nameof(TagPanelViewModel.ShownGroups)) PickPanel();
    }

    private void PickPanel()
    {
        var key = _panel?.Groups.Count > ManyGroups ? "GroupsInSight" : "AllGroups";
        if (this.TryFindResource(key, out var found) && found is ITemplate<Panel?> template && !ReferenceEquals(TagList.ItemsPanel, template))
            TagList.ItemsPanel = template;
    }

    /// <summary>The last chip was taken off by keyboard: the focus is wanted in the tag box.</summary>
    internal event Action? LastChipGone;

    private EventHandler? _refocus;   // waits for a chip to go

    private List<TagChip> Chips() => [.. TagList.GetVisualDescendants().OfType<TagChip>().Where(c => c.IsEffectivelyVisible)];

    private void OnCrossKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers == KeyModifiers.None && e.Key is Key.Enter or Key.Space
            && e.Source is Button { Name: "PART_Remove" } button && ChipAt(button) is { } chip)
            FocusBeyond(chip);
    }

    // A tag taken off by keyboard takes the focused button with it: once the chip is gone, or has nothing to remove any
    // more, the focus goes to the next one, else the one before, else the tag box. Not for another selection, and not when
    // the focus went elsewhere meanwhile.
    private void FocusBeyond(TagChip chip)
    {
        StopRefocus();
        if (DataContext is not TagPanelViewModel panel || chip.DataContext is not TagPanelItem gone) return;
        var list = panel.ShownGroups;
        var chips = Chips();
        var at = chips.IndexOf(chip);
        var near = chips.Skip(at + 1).Concat(chips.Take(Math.Max(0, at)).Reverse()).Select(c => c.DataContext).ToList();
        _refocus = (_, _) =>
        {
            if (DataContext != panel || panel.ShownGroups != list)
            {
                StopRefocus();
                return;
            }

            var stays = list.Any(g => g.Shown.Contains(gone));
            if (stays && gone.RemoveShown is not null) return;   // not yet
            var focused = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() as Visual;
            StopRefocus();
            if (focused is { IsEffectivelyVisible: true } && focused.IsAttachedToVisualTree() && ChipAt(focused) != chip) return;
            var now = Chips();
            var to = stays ? now.FirstOrDefault(c => c.DataContext == gone)
                : near.Select(item => now.FirstOrDefault(c => c.DataContext == item)).FirstOrDefault(c => c is not null);
            if (to?.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.Name == "PART_Name") is { } name)
                name.Focus(NavigationMethod.Directional);
            else LastChipGone?.Invoke();
        };
        LayoutUpdated += _refocus;
    }

    private void StopRefocus()
    {
        if (_refocus is not null) LayoutUpdated -= _refocus;
        _refocus = null;
    }

    private static TagChip? ChipAt(object? source) => (source as Visual)?.FindAncestorOfType<TagChip>(includeSelf: true);

    // One menu, given to the chip it is asked on: a menu keeps hold of every control it was ever given to.
    private void OnMenuAsked(object? sender, ContextRequestedEventArgs e)
    {
        if (e.Handled || ChipAt(e.Source) is not { } chip || !this.TryFindResource("TagMenu", out var found)) return;
        if (found is not ContextMenu menu) return;
        if (_menuOn is not null) _menuOn.ContextMenu = null;
        _menuOn = chip;
        chip.ContextMenu = menu;
        // The menu key has no place of its own: not wherever the pointer happens to be.
        menu.Placement = e.TryGetPosition(chip, out _) ? PlacementMode.Pointer : PlacementMode.BottomEdgeAlignedLeft;
        menu.Open(chip);
        e.Handled = true;
    }

    private void OnChipKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Handled || e.KeyModifiers != KeyModifiers.None || e.Source is not Button from) return;
        if (e.Key == Key.Delete)
        {
            if (ChipAt(from) is not { RemoveCommand: { } remove } chip) return;
            e.Handled = true;
            FocusBeyond(chip);
            remove.Execute(null);
            return;
        }

        if (e.Key is not (Key.Left or Key.Right or Key.Up or Key.Down)) return;
        // The chips' names and the "Show more" buttons, as they stand on screen.
        var stops = TagList.GetVisualDescendants().OfType<Button>()
            .Where(b => b.Name is "PART_Name" or "MoreTags" && b.IsEffectivelyVisible).ToList();
        var here = ChipAt(from) is { } held ? stops.FindIndex(b => ChipAt(b) == held) : stops.IndexOf(from);
        if (here < 0) return;
        var to = e.Key switch
        {
            Key.Left => here > 0 ? stops[here - 1] : null,
            Key.Right => here < stops.Count - 1 ? stops[here + 1] : null,
            _ => Nearest(stops, stops[here], e.Key == Key.Down),
        };
        e.Handled = true;   // at an end too: the panel does not scroll away under the focus
        to?.Focus(NavigationMethod.Directional);
    }

    // The stop on the next line up or down that is nearest sideways.
    private Button? Nearest(List<Button> stops, Button from, bool down)
    {
        Point Middle(Button b) => b.TranslatePoint(new Point(b.Bounds.Width / 2, b.Bounds.Height / 2), this) ?? default;
        var at = Middle(from);
        return stops.Select(b => (Button: b, At: Middle(b)))
            .Where(s => down ? s.At.Y > at.Y + from.Bounds.Height / 2 : s.At.Y < at.Y - from.Bounds.Height / 2)
            .OrderBy(s => Math.Abs(s.At.Y - at.Y))
            .ThenBy(s => Math.Abs(s.At.X - at.X))
            .Select(s => s.Button)
            .FirstOrDefault();
    }
}
