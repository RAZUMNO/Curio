using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using Curio.App.Controls;

namespace Curio.App.Views;

/// <summary>
/// The chips' keys and menu. The menu key or a right click opens the tag's menu; the arrows go from chip to chip; Delete
/// takes the tag off, as the chip's ✕ does.
/// </summary>
public partial class TagPanel : UserControl
{
    private TagChip? _menuOn;

    public TagPanel()
    {
        InitializeComponent();
        TagList.AddHandler(ContextRequestedEvent, OnMenuAsked);
        TagList.AddHandler(KeyDownEvent, OnChipKeyDown);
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
        menu.Open(chip);
        e.Handled = true;
    }

    private void OnChipKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Handled || e.KeyModifiers != KeyModifiers.None || e.Source is not Button from) return;
        if (e.Key == Key.Delete)
        {
            if (ChipAt(from)?.RemoveCommand is not { } remove) return;
            e.Handled = true;
            remove.Execute(null);
            return;
        }

        if (e.Key is not (Key.Left or Key.Right or Key.Up or Key.Down)) return;
        // The chips' names and the "Show more" buttons, as they stand on screen.
        var stops = TagList.GetVisualDescendants().OfType<Button>()
            .Where(b => b.Name is "PART_Name" or "MoreTags" && b.IsEffectivelyVisible).ToList();
        var here = ChipAt(from) is { } chip ? stops.FindIndex(b => ChipAt(b) == chip) : stops.IndexOf(from);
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
