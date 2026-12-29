using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless.XUnit;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Curio.App.Controls;
using Curio.App.Resources;
using Curio.App.Services;
using Curio.App.Themes;
using Curio.App.Themes.SilverPalace;
using Curio.App.ViewModels;
using Curio.App.Views;
using Curio.Data.Tests;
using Xunit;

namespace Curio.App.Tests;

/// <summary>Silver Palace's dialogs, empty pages and pages outside the library; read the sp-*.png snapshots.</summary>
public class SilverScreensTests
{
    private const double ClearRadius = 198.0 / 1024;   // the rosette's innermost ring, of its width

    private static Rect In(Control control, Visual root) =>
        new(control.TranslatePoint(default, root)!.Value, control.Bounds.Size);

    private static void TitleInsideRing(EmptyNote note, Window window)
    {
        var seal = note.GetVisualDescendants().OfType<Rosette>().Single();
        var title = note.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Name == "Title");
        var ring = In(seal, window);
        var said = In(title, window);
        var radius = ring.Width * ClearRadius;
        foreach (var corner in new[] { said.TopLeft, said.TopRight, said.BottomLeft, said.BottomRight })
        {
            var away = corner - ring.Center;
            Assert.True(Math.Sqrt((away.X * away.X) + (away.Y * away.Y)) <= radius + 0.5,
                $"\"{title.Text}\" {said} reaches out of the ring of {ring.Width}");
        }

        Assert.True(title.Bounds.Width >= title.DesiredSize.Width - title.Margin.Left - title.Margin.Right - 0.5, "the title is cut");
    }

    private static bool Sealed(EmptyNote note) => note.GetVisualDescendants().OfType<Rosette>().Any(r => r.Bounds.Width > 0);

    [AvaloniaTheory]
    [InlineData(900, 560, false)]
    [InlineData(1440, 900, true)]
    public async Task The_rosette_leaves_room_for_the_buttons(int width, int height, bool rosette)
    {
        App.Themes.Apply("silver-palace", ThemeMode.Dark);
        try
        {
            await using var f = await FolderFixture.OpenAsync(0, width: width, height: height);
            f.Window.RequestedThemeVariant = ThemeVariant.Default;
            var note = f.Named<EmptyNote>("EmptyState");
            await f.UntilAsync(() => note.IsEffectivelyVisible && !string.IsNullOrEmpty(note.Title), "the empty Inbox");
            await WholeLook.SettleAsync(f.Window);
            Snapshots.Capture(f.Window, $"sp-empty-inbox-{width}");

            Assert.Equal(rosette, Sealed(note));
            var area = In((Control)note.GetVisualParent()!, f.Window);
            var parts = note.GetVisualDescendants().OfType<Control>()
                .Where(c => c.IsEffectivelyVisible && c.Bounds.Width > 0 && (c is Button || c is TextBlock { Text.Length: > 0, TemplatedParent: EmptyNote } || c is Rosette))
                .Select(c => (c, At: In(c, f.Window))).ToList();
            Assert.NotEmpty(parts);
            foreach (var (part, at) in parts)
                Assert.True(area.Contains(at), $"{part.GetType().Name} at {at} in {area}");
            foreach (var (a, atA) in parts)
            {
                foreach (var (b, atB) in parts)
                {
                    var onSeal = (a is Rosette && b.Name == "Title") || (b is Rosette && a.Name == "Title");
                    if (a == b || onSeal) continue;
                    var both = atA.Intersect(atB);
                    Assert.False(both is { Width: > 0.5, Height: > 0.5 }, $"{a.GetType().Name} {atA} over {b.GetType().Name} {atB}");
                }
            }

            if (rosette) TitleInsideRing(note, f.Window);
        }
        finally
        {
            App.Themes.Apply("curio", ThemeMode.System);
        }
    }

    public static TheoryData<string> Titles() =>
    [
        Strings.EmptyNoMatch, Strings.EmptyFolder, Strings.EmptyLibrary, Strings.EmptyTrash, Strings.EmptyInbox,
        Strings.EmptyNoFilesHere, Strings.EmptyImporting,
    ];

    [AvaloniaTheory]
    [MemberData(nameof(Titles))]
    public void Every_title_stands_inside_the_ring(string title)
    {
        App.Themes.Apply("silver-palace", ThemeMode.Dark);
        var note = new EmptyNote { IconKey = "EmptyInboxGeometry", Title = title, Text = Strings.EmptyFolderHint };
        var window = new Window { Width = 900, Height = 900, Content = note };
        try
        {
            window.Show();
            foreach (var (width, height) in new[] { (900, 900), (900, 580), (420, 700) })
            {
                WholeLook.Resize(window, width, height);
                window.UpdateLayout();
                Assert.True(Sealed(note), $"no rosette at {width} x {height}");
                TitleInsideRing(note, window);
            }

            WholeLook.Resize(window, 330, 700);   // a side panel
            window.UpdateLayout();
            Assert.False(Sealed(note));
        }
        finally
        {
            window.Close();
            App.Themes.Apply("curio", ThemeMode.System);
        }
    }

    [AvaloniaFact]
    public void A_title_too_long_for_the_ring_keeps_the_icon()
    {
        App.Themes.Apply("silver-palace", ThemeMode.Dark);
        var title = string.Join(' ', Enumerable.Repeat(Strings.EmptyNoMatch, 4));
        var note = new EmptyNote { IconKey = "EmptyInboxGeometry", Title = title };
        var window = new Window { Width = 900, Height = 900, Content = note };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            Assert.False(Sealed(note));
        }
        finally
        {
            window.Close();
            App.Themes.Apply("curio", ThemeMode.System);
        }
    }

    [AvaloniaFact]
    public void A_rosette_that_left_frees_its_bitmap()
    {
        Rosette.Release();
        var window = new Window { Width = 300, Height = 300, Content = new Rosette { Width = 160, Height = 160 } };
        try
        {
            window.Show();
            Snapshots.Capture(window, "sp-rosette-freed");
            Assert.Equal(1, Rosette.Cached);
            window.Content = null;
            Assert.Equal(0, Rosette.Cached);
        }
        finally
        {
            window.Close();
            Rosette.Release();
        }
    }

    public static TheoryData<string> Dialogs() =>
        [.. DialogLookTests.AllDialogs.Select(d => d.Data), "delete-forever", "empty-trash"];

    [AvaloniaTheory]
    [MemberData(nameof(Dialogs))]
    public async Task A_dialog_is_readable_inside_its_frame(string name)
    {
        App.Themes.Apply("silver-palace", ThemeMode.Dark);
        try
        {
            await using var subject = name switch
            {
                "delete-forever" => Confirm(Strings.DeleteForeverTitle, string.Format(Strings.DeleteForeverMany, 500_000, "1.2 TB"),
                    Strings.GridDeleteForever),
                "empty-trash" => Confirm(Strings.EmptyTrashTitle,
                    string.Format(Strings.DeleteForeverMany, 12_345, "48 GB") + " " + Strings.EmptyTrashHidden,
                    Strings.GridEmptyTrash),
                _ => await DialogLookTests.CreateAsync(name),
            };
            var dialog = subject.Dialog;
            var owner = new MainWindow { DataContext = UiTestHarness.DemoShell(0), Width = 900, Height = 560 };
            owner.Show();
            try
            {
                dialog.RequestedThemeVariant = ThemeVariant.Default;
                _ = dialog.ShowDialog(owner);
                await WholeLook.SettleAsync(dialog);
                var found = LookChecks.Contrast(dialog, "sp-dialog-" + name);
                Snapshots.Capture(dialog, "sp-dialog-" + name);

                Assert.True(found.Count == 0, string.Join(Environment.NewLine, found));
                if (!dialog.CanResize) Assert.True(dialog.Bounds.Height <= 544, $"{dialog.Bounds.Height} high");
                var inside = new Rect(dialog.ClientSize).Deflate(20);
                foreach (var button in dialog.GetVisualDescendants().OfType<ContentPresenter>().Single(p => p.Name == "Foot")
                             .GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible))
                {
                    Assert.True(inside.Contains(In(button, dialog)), $"{button.Name} at {In(button, dialog)} in {inside}");
                    Assert.True(button.Bounds.Width >= button.DesiredSize.Width - button.Margin.Left - button.Margin.Right - 0.5,
                        $"{button.Name} is cut");
                }
            }
            finally
            {
                owner.Close();
            }
        }
        finally
        {
            App.Themes.Apply("curio", ThemeMode.System);
        }

        static DialogLookTests.Subject Confirm(string title, string message, string confirm) =>
            new(new ConfirmDialog(title, message, confirm, cancelByDefault: true, danger: true));
    }
}
