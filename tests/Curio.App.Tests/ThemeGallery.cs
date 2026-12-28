using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.Input;
using Curio.App.Controls;
using Curio.App.Themes;

namespace Curio.App.Tests;

/// <summary>
/// A window with every ordinary control in every state, for looking at a pack. Hover and press are put on by their
/// pseudo-classes. MD-b runs it with its packs.
/// </summary>
internal static class ThemeGallery
{
    public static Window Create()
    {
        var left = Column(
            Row(Text("Button"), Button("Normal"), Hover(Button("Hover")), Press(Button("Pressed")), Off(Button("Disabled"))),
            Row(Text("main"), Button("Add files", "main"), Hover(Button("Hover", "main")), Press(Button("Pressed", "main")), Off(Button("Disabled", "main"))),
            Row(Text("quiet"), Button("Newest first", "quiet"), Hover(Button("Hover", "quiet")), Off(Button("Disabled", "quiet"))),
            Row(Text("icon"), IconButton("PlusGeometry"), Hover(IconButton("SettingsGeometry")), Off(IconButton("CloseGeometry"))),
            Row(Text("link"), Button("12 more in All files", "link"), new HyperlinkButton { Content = "Review" }, Off(Button("Disabled", "link"))),
            Row(Text("danger"), Button("Delete", "danger"), Hover(Button("Hover", "danger")), Off(Button("Disabled", "danger"))),
            Chrome(Row(Text("place"), Toggle("place", "InboxGeometry", "Inbox", true), Toggle("place", "FilesGeometry", "All files"),
                Hover(Toggle("place", "TagsGeometry", "Tags")), Off(Toggle("place", "TrashGeometry", "Trash")))),
            Chrome(Row(Text("panel"), Toggle("panel", "JobsGeometry", "Jobs", true), Toggle("panel", "ReviewGeometry", "Review"),
                Toggle("panel", "CheckGeometry", "Check"), Off(Toggle("panel", "SettingsGeometry", "Settings")))),
            Row(Text("switch"), Toggle("switch", null, "With subfolders", true), Toggle("switch", null, "With subfolders"),
                Off(Toggle("switch", null, "Off", true))),
            Row(Text("toggle"), Toggle(null, null, "On", true), Toggle(null, null, "Off")),
            Row(Text("TextBox"), Box(null, "Search tags and files"), Box("rousseau_tiger_buffalo.png", null), Off(Box("Disabled", null))),
            Row(Text("ComboBox"), Combo(1), Combo(-1), Off(Combo(0))),
            Row(Text("CheckBox"), Check(false, "Unchecked"), Check(true, "Checked"), Check(null, "Mixed"), Off(Check(true, "Disabled"))),
            Row(Text("Slider"), new Slider { Width = 160, Maximum = 10, Value = 4 }, Off(new Slider { Width = 160, Maximum = 10, Value = 4 })),
            Row(Text("Progress"), new ProgressBar { Width = 160, Value = 40 }, new ProgressBar { Width = 160, IsIndeterminate = true }),
            Row(Text("segments"), Segments(1), Off(Segments(0))),
            Row(Text("Expander"), new Expander { Header = "3 problems", Content = Text("Open") , IsExpanded = true },
                new Expander { Header = "Closed", Content = Text("Hidden") }),
            Row(Text("Splitter"), SplitterSample()));

        var right = Column(
            Text("ListBoxItem"),
            List(),
            Text("ComboBoxItem"),
            Column(new ComboBoxItem { Content = "Newest first", IsSelected = true }, Hover(new ComboBoxItem { Content = "Size" }),
                Off(new ComboBoxItem { Content = "Duration" })),
            Text("Menu"),
            Menu(),
            Text("ToolTip"),
            new ToolTip { Content = "Light theme is on. Switch to dark", HorizontalAlignment = HorizontalAlignment.Left },
            Text("ScrollBar"),
            Row(new ScrollBar { Orientation = Orientation.Vertical, Height = 90, Maximum = 100, ViewportSize = 40, Value = 30, Visibility = ScrollBarVisibility.Visible },
                new ScrollBar { Orientation = Orientation.Horizontal, Width = 160, Maximum = 100, ViewportSize = 40, Value = 30, Visibility = ScrollBarVisibility.Visible }),
            Text("Icons"),
            Icons());

        var cover = new Bitmap(Path.Combine(RepoPaths.Root, "docs", "design", "boards", "assets", "coral.jpg"));
        var parts = Column(
            Text("Enter"),
            Row(Enter(Button("Normal")), Enter(Button("main", "main")), Enter(Button("Delete", "danger"))),
            Text("banner"),
            Banner("info", "A newer backup is available."),
            Banner("warning", "This library is in a synced folder."),
            Banner("error", "The disk is full."),
            Text("chip and fix"),
            Row(Chip(null, "tiger"), Chip("warning", "Unknown tag"), Chip("error", "Not a number"), Fix("Did you mean \"tiger\"?")),
            Text("tag chip"),
            Row(Tag("henri rousseau", "red", "1"), Hover(Tag("jungle", "blue", "1")), Tag("saber", "green", "4", implied: true)),
            Row(Tag("fate", "purple", "12 of 40", add: true), Tag("oil painting", "grey", "6"), Tag("sketch", "amber", null, remove: false)),
            Text("badge and key cap"),
            Row(Badge("GIF"), Badge("0:42"), Badge("12"), KeyCap("T"), KeyCap("A"), KeyCap("Del")),
            Text("heading and secondary"),
            Row(Classed("heading", "Smart folders"), Classed("secondary", "20 files")),
            Text("folder icon: with cover, empty, smart"),
            Row(new FolderIcon { Cover = cover }, new FolderIcon(), new FolderIcon { Cover = cover, IsSmart = true },
                new FolderIcon { IsSmart = true }),
            Text("empty state"),
            new EmptyNote
            {
                IconKey = "TrashGeometry", Title = "The Trash is empty.", Text = "Files you delete wait here.",
                Content = Button("Add files", "main"), HorizontalAlignment = HorizontalAlignment.Left,
            });
        parts.Width = 380;

        var body = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 24, Margin = new Thickness(16), Children = { left, right, parts },
        };
        var window = new Window { Content = body, Width = 1600, Height = 940 };
        window[!TemplatedControl.BackgroundProperty] = new DynamicResourceExtension("SurfaceBaseBrush");
        window[!TemplatedControl.FontSizeProperty] = new DynamicResourceExtension("FontSizeBody");
        return window;
    }

    private static Button Enter(Button button)
    {
        button.Classes.Add("enter");
        button.Margin = new Thickness(6);
        return button;
    }

    private static Border Banner(string kind, string text)
    {
        var banner = new Border { Child = new TextBlock { Text = text } };
        banner.Classes.AddRange(["banner", kind]);
        return banner;
    }

    private static Border Chip(string? kind, string text)
    {
        var chip = new Border { Child = new TextBlock { Text = text } };
        chip.Classes.Add("chip");
        if (kind is not null) chip.Classes.Add(kind);
        return chip;
    }

    private static Button Fix(string text) => Button(text, "fix");

    private static TagChip Tag(string text, string color, string? count, bool implied = false, bool add = false, bool remove = true)
    {
        var nothing = new RelayCommand(() => { });
        return new TagChip
        {
            Text = text, ColorKey = color, CountText = count, IsImplied = implied, Command = nothing,
            AddCommand = add ? nothing : null, AddName = add ? "Add to all" : null,
            RemoveCommand = remove ? nothing : null, RemoveName = remove ? "Remove" : null,
        };
    }

    private static Border Badge(string text)
    {
        var badge = new Border { Child = new TextBlock { Text = text } };
        badge.Classes.Add("badge");
        return badge;
    }

    private static Border KeyCap(string text)
    {
        var cap = new Border { Child = new TextBlock { Text = text } };
        cap.Classes.Add("keycap");
        return cap;
    }

    private static TextBlock Classed(string kind, string text)
    {
        var block = new TextBlock { Text = text };
        block.Classes.Add(kind);
        return block;
    }

    private static StackPanel Column(params Control[] children)
    {
        var panel = new StackPanel { Spacing = 8 };
        panel.Children.AddRange(children);
        return panel;
    }

    private static StackPanel Row(params Control[] children)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        foreach (var child in children) child.VerticalAlignment = VerticalAlignment.Center;
        panel.Children.AddRange(children);
        return panel;
    }

    private static Border Chrome(Control child)
    {
        var border = new Border { Child = child };
        border[!Border.BackgroundProperty] = new DynamicResourceExtension("ChromeBrush");
        return border;
    }

    private static TextBlock Text(string text) => new() { Text = text, MinWidth = 64 };

    private static T Pseudo<T>(T control, string name) where T : Control
    {
        // After the window has opened: a control clears its own pseudo-classes as it is set up.
        control.Loaded += (_, _) => ((IPseudoClasses)control.Classes).Set(name, true);
        return control;
    }

    private static T Hover<T>(T control) where T : Control => Pseudo(control, ":pointerover");

    private static T Press<T>(T control) where T : Control => Pseudo(Pseudo(control, ":pointerover"), ":pressed");

    private static T Off<T>(T control) where T : Control
    {
        control.IsEnabled = false;
        return control;
    }

    private static Button Button(string text, string? kind = null)
    {
        var button = new Button { Content = text };
        if (kind is not null) button.Classes.Add(kind);
        return button;
    }

    private static Button IconButton(string key)
    {
        var button = new Button { Content = new ThemeIcon { IconKey = key } };
        button.Classes.Add("icon");
        return button;
    }

    private static ToggleButton Toggle(string? kind, string? icon, string text, bool isChecked = false)
    {
        var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        if (icon is not null) content.Children.Add(new ThemeIcon { IconKey = icon });
        content.Children.Add(new TextBlock { Text = text });
        var button = new ToggleButton { Content = content, IsChecked = isChecked };
        if (kind is not null) button.Classes.Add(kind);
        return button;
    }

    private static TextBox Box(string? text, string? placeholder) =>
        new() { Text = text, PlaceholderText = placeholder, Width = 220 };

    private static ComboBox Combo(int selected) =>
        new() { ItemsSource = new[] { "Newest first", "Size", "Duration" }, SelectedIndex = selected, PlaceholderText = "Mixed", Width = 150 };

    private static CheckBox Check(bool? isChecked, string text) => new() { IsChecked = isChecked, IsThreeState = true, Content = text };

    private static ListBox Segments(int selected)
    {
        var list = new ListBox { ItemsSource = new[] { "Light", "Dark", "Same as Windows" }, SelectedIndex = selected };
        list.Classes.Add("segments");
        return list;
    }

    private static ListBox List()
    {
        var list = new ListBox { Width = 260 };
        list.Items.Add(new ListBoxItem { Content = "Japanese prints" });
        list.Items.Add(Hover(new ListBoxItem { Content = "Paintings" }));
        list.Items.Add(new ListBoxItem { Content = "Botanical", IsSelected = true });
        list.Items.Add(Off(new ListBoxItem { Content = "Reference" }));
        return list;
    }

    private static MenuFlyoutPresenter Menu()
    {
        var menu = new MenuFlyoutPresenter { HorizontalAlignment = HorizontalAlignment.Left, Width = 260 };
        menu.Items.Add(new MenuItem { Header = "Archive", InputGesture = new KeyGesture(Key.A) });
        menu.Items.Add(Pseudo(new MenuItem { Header = "Add to folder…", InputGesture = new KeyGesture(Key.F) }, ":selected"));
        menu.Items.Add(new MenuItem { Header = "With subfolders", ToggleType = MenuItemToggleType.CheckBox, IsChecked = true });
        menu.Items.Add(new MenuItem { Header = "Sort", Items = { new MenuItem { Header = "Size" } } });
        menu.Items.Add(new Separator());
        menu.Items.Add(Off(new MenuItem { Header = "Move to Trash", InputGesture = new KeyGesture(Key.Delete) }));
        return menu;
    }

    private static Grid SplitterSample()
    {
        var grid = new Grid { Width = 200, Height = 40, ColumnDefinitions = new ColumnDefinitions("*,1,*") };
        var splitter = new GridSplitter { ResizeDirection = GridResizeDirection.Columns };
        Grid.SetColumn(splitter, 1);
        grid.Children.Add(splitter);
        return grid;
    }

    private static WrapPanel Icons()
    {
        var panel = new WrapPanel { Width = 300 };
        foreach (var key in TokenKeys.Icons)
            panel.Children.Add(new ThemeIcon { IconKey = key, Size = 20, Margin = new Thickness(0, 0, 8, 8) });
        return panel;
    }
}
