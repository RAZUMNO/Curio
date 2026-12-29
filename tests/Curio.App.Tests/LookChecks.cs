using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using Avalonia.VisualTree;
using Curio.App.Controls;

namespace Curio.App.Tests;

/// <summary>What can be wrong with a screen.</summary>
internal enum Look { Layout, Stock, Unnamed, Link, Yellow }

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

    /// <summary>
    /// Words, icons and small filled marks in yellow, which on a light page is 1.1 : 1 and so marks nothing: only a yellow
    /// surface right under them, where they are read by the surface's own ink, is allowed. A heading's bar
    /// (<c>HeadingBar</c>) is the one mark that stays yellow, beside its black heading.
    /// </summary>
    public static void Yellow(string screen, string size, Window window, List<LookFinding> found)
    {
        const double Thin = 16;   // a filled shape up to this across is a mark, a larger one a surface
        static bool IsYellow(IBrush? brush) => brush is ISolidColorBrush { Color: { A: > 0, R: > 200, G: > 180, B: < 110 } };
        static bool IsOpaque(IBrush? brush) => brush switch
        {
            ISolidColorBrush solid => solid.Color.A == 255 && solid.Opacity >= 1,
            IGradientBrush gradient => gradient.Opacity >= 1 && gradient.GradientStops.All(s => s.Color.A == 255),
            _ => false,
        };
        static IBrush? Fill(Visual v) => v switch
        {
            Border border => border.Background,
            ContentPresenter presenter => presenter.Background,
            Panel panel => panel.Background,
            _ => null,
        };
        foreach (var c in window.GetVisualDescendants().OfType<Control>().Where(c => c.IsEffectivelyVisible))
        {
            // A shape is as large as what it draws, whatever room it has.
            var drawn = (c as Shape)?.RenderedGeometry?.Bounds.Size ?? c.Bounds.Size;
            var small = Math.Min(drawn.Width, drawn.Height) is > 0 and <= Thin && c.Name != "HeadingBar"
                && c.Parent is not Canvas;   // a piece of a drawing (a folder's brass strip) marks nothing by itself
            var ink = c switch
            {
                TextBlock { Text.Length: > 0 } text => text.Foreground,
                ThemeIcon icon => icon.Foreground,
                Border { Child: null } border when small => border.Background,
                Shape shape when small => shape.Fill,
                _ => null,
            };
            if (!IsYellow(ink)) continue;
            var under = c.GetVisualAncestors().Select(Fill).FirstOrDefault(IsOpaque);
            if (!IsYellow(under)) found.Add(new LookFinding(screen, size, Look.Yellow, $"{Say(c)} is yellow"));
        }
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

    // ---- what text stands on

    /// <summary>
    /// The texts of <paramref name="window"/> that are hard to read on what is really behind them: the window is drawn
    /// without its texts, and each text's colour is held against the pixels under its lines. More than 2 % of them under
    /// 4.5 : 1 is a finding. Disabled and unseen texts do not count.
    /// </summary>
    public static List<string> Contrast(Window window, string? name = null)
    {
        // The words' places and the frame must show one state. Taking the frame runs what waits on the UI thread, and a
        // number that arrives then (a count read on a worker) moves what is beside it: the places are read again after
        // the frame, and a frame that is not of the state they were read in is taken anew.
        for (var attempt = 0; attempt < 10; attempt++)
        {
            var before = Read(window);
            var hidden = before.Texts.Select(t => t.SetValue(Visual.OpacityProperty, 0d, Avalonia.Data.BindingPriority.Animation)).ToList();
            WriteableBitmap frame;
            try
            {
                frame = Snapshots.Capture(window, name ?? "contrast-last");
            }
            finally
            {
                foreach (var one in hidden) one?.Dispose();
            }

            using (frame)
            {
                var after = Read(window);
                if (after.Texts.SequenceEqual(before.Texts) && after.Words.Select(Where).SequenceEqual(before.Words.Select(Where)))
                    return Judge(window, frame, after.Words, after.Found);
            }
        }

        return ["The window does not come to rest: its words moved while each of 10 frames was taken."];

        static (TextBlock, Color, double, string) Where((TextBlock Text, Color Ink, double Alpha, List<Rect> Lines) word) =>
            (word.Text, word.Ink, word.Alpha, string.Join(';', word.Lines));
    }

    // The shown texts, what each is written with and where its lines are.
    private static (List<TextBlock> Texts, List<(TextBlock Text, Color Ink, double Alpha, List<Rect> Lines)> Words, List<string> Found)
        Read(Window window)
    {
        var texts = window.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).ToList();
        var read = new List<(TextBlock Text, Color Ink, double Alpha, List<Rect> Lines)>();
        var found = new List<string>();
        foreach (var text in texts)
        {
            if (!text.IsEffectivelyEnabled || (string.IsNullOrWhiteSpace(text.Text) && text.Inlines is not { Count: > 0 })) continue;
            var seen = text.GetSelfAndVisualAncestors().Aggregate(1.0, (a, v) => a * v.Opacity);
            if (seen <= 0) continue;
            var lines = Lines(text, window);
            if (lines.Count == 0) continue;
            if (text.Foreground is not ISolidColorBrush brush)
            {
                found.Add($"no solid colour: {Say(text)}");
                continue;
            }

            read.Add((text, brush.Color, seen * brush.Opacity * brush.Color.A / 255, lines));
        }

        return (texts, read, found);
    }

    private static List<string> Judge(Window window, WriteableBitmap frame,
        List<(TextBlock Text, Color Ink, double Alpha, List<Rect> Lines)> read, List<string> found)
    {
        using var pixels = frame.Lock();
        var red = pixels.Format == Avalonia.Platform.PixelFormat.Rgba8888 ? 0 : 16;
        var scale = window.RenderScaling;
        var row = new int[pixels.Size.Width];
        foreach (var (text, ink, alpha, lines) in read)
        {
            var (all, bad, worst, at) = (0, 0, 21.0, default(Color));
            foreach (var line in lines)
            {
                for (var y = (int)(line.Top * scale); y < Math.Min((int)(line.Bottom * scale), pixels.Size.Height); y++)
                {
                    System.Runtime.InteropServices.Marshal.Copy(pixels.Address + (y * pixels.RowBytes), row, 0, row.Length);
                    for (var x = (int)(line.Left * scale); x < Math.Min((int)(line.Right * scale), row.Length); x++)
                    {
                        var behind = Color.FromRgb((byte)(row[x] >> red), (byte)(row[x] >> 8), (byte)(row[x] >> (16 - red)));
                        var ratio = ThemeKitTests.Contrast(Over(ink, alpha, behind), behind);
                        all++;
                        if (ratio < 4.5) bad++;
                        if (ratio < worst) (worst, at) = (ratio, behind);
                    }
                }
            }

            if (bad > all * 0.02) found.Add($"{Say(text)}: {100.0 * bad / all:0} % under 4.5, the worst {worst:0.0} on {at}");
        }

        return found;

        static Color Over(Color ink, double alpha, Color behind)
        {
            byte Mix(byte a, byte b) => (byte)Math.Round((a * alpha) + (b * (1 - alpha)));
            return Color.FromRgb(Mix(ink.R, behind.R), Mix(ink.G, behind.G), Mix(ink.B, behind.B));
        }
    }

    // Where the letters of each line are, in the window, as far as they are seen.
    private static List<Rect> Lines(TextBlock text, Window window)
    {
        var lines = new List<Rect>();
        if (text.TransformToVisual(window) is not { } place) return lines;
        var clip = new Rect(window.ClientSize);
        foreach (var a in text.GetVisualAncestors().OfType<Control>())
        {
            if (a != window && (a.ClipToBounds || a is ScrollContentPresenter)) clip = clip.Intersect(In(a, window));
        }

        // The right side over the grid hides what is under it.
        var over = window.GetVisualDescendants().OfType<Border>()
            .FirstOrDefault(b => b.Name == "Inspector" && b.Classes.Contains("overlay") && b.IsEffectivelyVisible);
        if (over is not null && !over.IsVisualAncestorOf(text)) clip = clip.Intersect(new Rect(0, 0, In(over, window).Left, clip.Bottom));

        var y = text.Padding.Top;
        foreach (var line in text.TextLayout.TextLines)
        {
            var at = new Rect(text.Padding.Left + line.Start, y, line.Width, line.Height)
                .Intersect(new Rect(text.Bounds.Size)).TransformToAABB(place).Intersect(clip);
            y += line.Height;
            if (at.Width >= 1 && at.Height >= 1) lines.Add(at);
        }

        return lines;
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
