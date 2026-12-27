using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using Avalonia.VisualTree;
using Curio.App.Controls;

namespace Curio.App.Tests;

/// <summary>What can be wrong with a screen.</summary>
internal enum Look { Layout, Stock, Unnamed, Link }

internal sealed record LookFinding(string Screen, string Size, Look Kind, string Text)
{
    public override string ToString() => $"{Screen} {Size}: {Text}";
}

/// <summary>Looks at a shown window: what leaves it, overlaps or is cut; what Fluent draws; icon buttons without a name.</summary>
internal static class LookChecks
{
    // Layout rounding can push an edge out by a whole pixel (two halves of an odd width, both rounded up).
    private const double Slack = 1;

    public static void Run(string screen, string size, Window window, List<LookFinding> found)
    {
        void Add(Look kind, string text) => found.Add(new LookFinding(screen, size, kind, text));
        var all = window.GetVisualDescendants().OfType<Control>().Where(c => c.IsEffectivelyVisible).ToList();
        Layout(window, all, t => Add(Look.Layout, t));
        Stock(window, all.Prepend(window), t => Add(Look.Stock, t));
        Names(all, t => Add(Look.Unnamed, t));
        Links(all, t => Add(Look.Link, t));
    }

    private static string Say(Control c)
    {
        var text = c switch
        {
            TextBlock t => t.Text,
            ContentControl { Content: string s } => s,
            _ => AutomationProperties.GetName(c),
        };
        var name = c.Name ?? c.FindAncestorOfType<Control>()?.Name;
        return $"{c.GetType().Name} {name} '{(text?.Length > 40 ? text[..40] + "…" : text)}'";
    }

    // ---- layout

    private static bool IsLeaf(Control c) => c switch
    {
        TextBlock t => !string.IsNullOrWhiteSpace(t.Text) || t.Inlines is { Count: > 0 },
        Button or TextBox or ComboBox or Slider => true,
        _ => false,
    };

    // A part of a control's own template (a scroll bar's arrows, a text box's buttons) is that control's business.
    private static bool InsideALeaf(Control c) =>
        c.GetVisualAncestors().OfType<Control>().Any(a => a is Button or TextBox or ComboBox or Slider or ScrollBar);

    private static Rect In(Visual v, Visual root) => new(v.TranslatePoint(default, root)!.Value, v.Bounds.Size);

    private static void Layout(Window window, List<Control> all, Action<string> add)
    {
        var client = new Rect(window.ClientSize);
        var leaves = new List<(Control Control, Rect Seen)>();
        foreach (var c in all)
        {
            if (!IsLeaf(c) || c.Bounds.Width <= 0 || c.Bounds.Height <= 0 || c.GetVisualAncestors().OfType<ScrollBar>().Any()) continue;
            if (c.FindAncestorOfType<TextBox>() is not null || c.Opacity == 0 || c.GetVisualAncestors().Any(a => a.Opacity == 0)) continue;
            if (c.TranslatePoint(default, window) is null) continue;
            var rect = In(c, window);
            Rect seen;
            var (across, down) = (false, false);   // may be scrolled out of sight that way
            var clip = client;
            foreach (var a in c.GetVisualAncestors().OfType<Control>())
            {
                if (a is ScrollContentPresenter { Parent: not null } presenter && presenter.FindAncestorOfType<ScrollViewer>() is { } scroll)
                {
                    across |= scroll.Extent.Width > scroll.Viewport.Width + Slack;
                    down |= scroll.Extent.Height > scroll.Viewport.Height + Slack;
                }

                if (a.ClipToBounds && a != window) clip = clip.Intersect(In(a, window));
            }

            seen = rect.Intersect(clip);
            if ((across || down) && (seen.Width <= 0 || seen.Height <= 0)) continue;   // scrolled out of sight
            var cutAcross = !across && (rect.Left < clip.Left - Slack || rect.Right > clip.Right + Slack);
            var cutDown = !down && (rect.Top < clip.Top - Slack || rect.Bottom > clip.Bottom + Slack);
            if (cutAcross || cutDown) add($"cut: {Say(c)} at {rect} within {clip}");
            if (c is TextBlock text) Text(text, add);
            if (seen.Width > 1 && seen.Height > 1) leaves.Add((c, seen));
        }

        for (var i = 0; i < leaves.Count; i++)
        {
            for (var j = i + 1; j < leaves.Count; j++)
            {
                var (a, b) = (leaves[i], leaves[j]);
                var shared = a.Seen.Intersect(b.Seen);
                if (shared.Width <= 1 || shared.Height <= 1) continue;
                if (a.Control.IsVisualAncestorOf(b.Control) || b.Control.IsVisualAncestorOf(a.Control)) continue;
                if (Layer(a.Control) != Layer(b.Control)) continue;
                add($"overlap {shared.Width:0}x{shared.Height:0}: {Say(a.Control)} at {a.Seen} and {Say(b.Control)} at {b.Seen}");
            }
        }
    }

    // What is meant to lie over the rest: the right side over the grid and a message over it.
    private static string Layer(Control c)
    {
        foreach (var a in c.GetSelfAndVisualAncestors().OfType<Control>())
        {
            if (a is Border { Name: "Inspector" } inspector && inspector.Classes.Contains("overlay")) return "right side";
            if (a is Decorator { Name: "NoticeOverlay" }) return "message";
            if (a is Border { Name: "WindowMessage" }) return "message";
        }

        return "page";
    }

    // Text that does not fit is cut with "…", and then a tooltip has all of it.
    private static void Text(TextBlock text, Action<string> add)
    {
        var layout = text.TextLayout;
        var room = text.Bounds.Size.Deflate(text.Padding);
        if (layout.Width > room.Width + 1) add($"cut without …: {Say(text)} needs {layout.Width:0} of {room.Width:0}");
        if (layout.Height > room.Height + 1) add($"cut without …: {Say(text)} needs {layout.Height:0} high of {room.Height:0}");
        if (layout.TextLines.Any(l => l.HasCollapsed)
            && !text.GetSelfAndVisualAncestors().OfType<Control>().Any(a => ToolTip.GetTip(a) is not null))
        {
            add($"… without a tooltip: {Say(text)}");
        }
    }

    // ---- stock looks

    private static void Stock(Window window, IEnumerable<Control> all, Action<string> add)
    {
        var fluent = Application.Current!.Styles.OfType<FluentTheme>().SingleOrDefault();
        if (fluent is null) return;
        var variant = window.ActualThemeVariant;
        foreach (var control in all.OfType<TemplatedControl>())
        {
            var theme = control.Theme ?? (control.TryFindResource(control.StyleKey, variant, out var found) ? found as ControlTheme : null);
            if (theme is null) continue;
            for (var at = theme; at is not null; at = at.BasedOn)
            {
                if (fluent.TryGetResource(at.TargetType!, variant, out var own) && ReferenceEquals(own, at))
                {
                    add($"Fluent's look: {control.GetType().Name} {control.Name}");
                    break;
                }
            }
        }
    }

    // ---- links

    private static void Links(List<Control> all, Action<string> add)
    {
        foreach (var link in all.OfType<Button>().Where(b => b is HyperlinkButton || b.Classes.Contains("link")))
        {
            foreach (var text in link.GetVisualDescendants().OfType<TextBlock>())
            {
                if (text.TextDecorations?.Any(d => d.Location == TextDecorationLocation.Underline) != true)
                    add($"link not underlined: {Say(link)}");
            }
        }
    }

    // ---- icon-only buttons

    private static void Names(List<Control> all, Action<string> add)
    {
        foreach (var button in all.OfType<Button>())
        {
            if (button.TemplatedParent is not null || button.Content is string) continue;
            if (button.GetVisualDescendants().OfType<TextBlock>().Any(t => t.IsEffectivelyVisible && !string.IsNullOrWhiteSpace(t.Text))) continue;
            if (string.IsNullOrEmpty(AutomationProperties.GetName(button))) add($"no name: {Say(button)}");
            if (ToolTip.GetTip(button) is null) add($"no tooltip: {Say(button)}");
        }
    }
}
