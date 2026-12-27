using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CommunityToolkit.Mvvm.Input;
using Curio.App.Controls;
using Xunit;

namespace Curio.App.Tests;

public class PartsTests
{
    [AvaloniaFact]
    public void A_chip_runs_its_commands_by_mouse_and_keyboard()
    {
        var ran = new List<string>();
        var chip = new TagChip
        {
            Text = "tiger", CountText = "1", ColorKey = "blue",
            Command = new RelayCommand(() => ran.Add("search")),
            AddCommand = new RelayCommand(() => ran.Add("add")), AddName = "Add tiger to all",
            RemoveCommand = new RelayCommand(() => ran.Add("remove")), RemoveName = "Remove tiger",
        };
        var window = Show(chip);
        try
        {
            foreach (var part in new[] { "PART_Name", "PART_Add", "PART_Remove" })
            {
                var button = Part<Button>(chip, part);
                var at = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), window)!.Value;
                window.MouseDown(at, MouseButton.Left);
                window.MouseUp(at, MouseButton.Left);
                Dispatcher.UIThread.RunJobs();
            }

            Assert.Equal(["search", "add", "remove"], ran);
            ran.Clear();
            Part<Button>(chip, "PART_Name").Focus(NavigationMethod.Tab);
            foreach (var key in new[] { Key.Enter, Key.Space, Key.Enter })
            {
                var physical = key == Key.Space ? PhysicalKey.Space : PhysicalKey.Enter;
                window.KeyPress(key, RawInputModifiers.None, physical, null);
                window.KeyRelease(key, RawInputModifiers.None, physical, null);
                window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
                Dispatcher.UIThread.RunJobs();
            }

            Assert.Equal(["search", "add", "remove"], ran);
            Assert.Equal("Remove tiger", Avalonia.Automation.AutomationProperties.GetName(Part<Button>(chip, "PART_Remove")));
            Assert.Equal("Remove tiger", ToolTip.GetTip(Part<Button>(chip, "PART_Remove")));
            Assert.Equal("Add tiger to all", ToolTip.GetTip(Part<Button>(chip, "PART_Add")));
            Assert.Equal("tiger 1", Avalonia.Automation.AutomationProperties.GetName(Part<Button>(chip, "PART_Name")));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void A_chip_shows_only_the_buttons_it_has_commands_for_and_dims_an_implied_tag()
    {
        var chip = new TagChip { Text = "saber", ColorKey = "green", IsImplied = true };
        var window = Show(chip);
        try
        {
            Assert.False(Part<Button>(chip, "PART_Add").IsVisible);
            Assert.False(Part<Button>(chip, "PART_Remove").IsVisible);
            Assert.Equal(26, chip.Bounds.Height);
            var name = Part<Button>(chip, "PART_Name").GetVisualDescendants().OfType<TextBlock>().First(t => t.Text == "saber");
            Assert.Equal(Token("TextSecondaryBrush"), ((ISolidColorBrush)name.Foreground!).Color);
            var dot = chip.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "Dot");
            Assert.Equal(Token("TagGreenBrush"), ((ISolidColorBrush)dot.Background!).Color);

            chip.IsImplied = false;
            chip.ColorKey = "no such colour";
            Dispatcher.UIThread.RunJobs();

            Assert.Equal(Token("TextPrimaryBrush"), ((ISolidColorBrush)name.Foreground!).Color);
            Assert.Equal(Token("TagGreyBrush"), ((ISolidColorBrush)dot.Background!).Color);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void A_very_long_tag_is_cut()
    {
        var chip = new TagChip { Text = new string('a', 200), RemoveCommand = new RelayCommand(() => { }), RemoveName = "Remove" };
        var window = Show(chip);
        try
        {
            Assert.True(chip.Bounds.Width <= 300, $"{chip.Bounds.Width}");
            Assert.True(Part<Button>(chip, "PART_Remove").Bounds.Width > 0);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void A_folder_icon_shows_its_cover_only_when_it_has_one_and_a_smart_folder_has_another_shape()
    {
        var folder = new FolderIcon();
        var window = Show(folder);
        try
        {
            var cover = Part<Control>(folder, "Cover");
            var label = Part<Control>(folder, "Label");
            var lens = Part<Control>(folder, "Lens");
            Assert.False(cover.IsVisible);
            Assert.True(label.IsVisible);
            Assert.False(lens.IsVisible);
            var size = folder.Bounds.Size;

            folder.Cover = new RenderTargetBitmap(new PixelSize(8, 8));
            folder.IsSmart = true;
            Dispatcher.UIThread.RunJobs();

            Assert.True(cover.IsVisible);
            Assert.False(label.IsVisible);
            Assert.True(lens.IsVisible);
            Assert.Equal(size, folder.Bounds.Size);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void A_cover_is_cut_to_fill_from_near_its_top()
    {
        // 100 x 200 into 24 x 25: the width fits, and a fifth of the height that is left over lies above.
        var tall = CoverImage.Source(new Size(100, 200), new Size(24, 25), 0.5, 0.2);
        Assert.Equal((0, 19.167, 100, 104.167), Rounded(tall));
        // A wide picture is cut at both sides alike.
        var wide = CoverImage.Source(new Size(200, 100), new Size(24, 25), 0.5, 0.2);
        Assert.Equal((52, 0, 96, 100), Rounded(wide));

        static (double, double, double, double) Rounded(Rect r) =>
            (Math.Round(r.X, 3), Math.Round(r.Y, 3), Math.Round(r.Width, 3), Math.Round(r.Height, 3));
    }

    [AvaloniaFact]
    public void An_empty_note_shows_what_it_is_given()
    {
        var note = new EmptyNote { IconKey = "TrashGeometry", Title = "The Trash is empty." };
        var window = Show(note);
        try
        {
            Assert.Equal("TrashGeometry", note.GetVisualDescendants().OfType<ThemeIcon>().Single().IconKey);
            Assert.False(Part<TextBlock>(note, "Text").IsVisible);
            var button = new Button { Content = "Add files" };

            note.Text = "Files you delete wait here.";
            note.Content = button;
            Dispatcher.UIThread.RunJobs();

            Assert.True(Part<TextBlock>(note, "Text").IsVisible);
            Assert.Same(window, TopLevel.GetTopLevel(button));
            Assert.True(button.Bounds.Width > 0);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData("banner info", "BannerInfoBrush")]
    [InlineData("banner warning", "BannerWarningBrush")]
    [InlineData("banner error", "BannerErrorBrush")]
    [InlineData("chip", "ChipBrush")]
    [InlineData("chip warning", "BannerWarningBrush")]
    [InlineData("chip error", "BannerErrorBrush")]
    [InlineData("badge", "BadgeBackgroundBrush")]
    public void A_class_has_the_look_of_the_pack(string classes, string brush)
    {
        var border = new Border { Width = 40, Height = 20 };
        border.Classes.AddRange(classes.Split(' '));
        var window = Show(border);
        try
        {
            Assert.Equal(Token(brush), ((ISolidColorBrush)border.Background!).Color);
        }
        finally
        {
            window.Close();
        }
    }

    private static Window Show(Control control)
    {
        control.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left;
        control.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top;
        var window = new Window { Content = control, Width = 600, Height = 300 };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        return window;
    }

    private static T Part<T>(Control owner, string name) where T : Control =>
        owner.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);

    private static Color Token(string key)
    {
        Assert.True(Application.Current!.TryFindResource(key, Application.Current!.ActualThemeVariant, out var value), key);
        return ((ISolidColorBrush)value!).Color;
    }
}
