using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Curio.App.Views;
using Xunit;

namespace Curio.App.Tests;

/// <summary>
/// What Windows is asked of the windows that draw their own frame: the window menu, the caption style that brings the
/// minimize and maximize animations, and its consequences. Windows is not here: the decisions are checked, and that every
/// such window asks for them.
/// </summary>
public sealed class WindowFrameTests
{
    private const uint Border = 0x00800000, Caption = 0x00C00000, SysMenu = 0x00080000;
    private const uint ThickFrame = 0x00040000, MinimizeBox = 0x00020000, MaximizeBox = 0x00010000;

    // A window that can be resized and minimized or maximized gets the caption, without which Windows animates neither. A
    // fixed dialog has nothing to animate, and with a caption Windows would draw a frame around it.
    [Theory]
    [InlineData(true, true, true, true)]
    [InlineData(true, false, true, true)]     // Review peek, Settings
    [InlineData(true, true, false, true)]
    [InlineData(true, false, false, false)]
    [InlineData(false, false, false, false)]  // a dialog
    [InlineData(false, true, false, false)]
    public void The_menu_is_added_and_the_caption_where_there_is_something_to_animate(
        bool resize, bool minimize, bool maximize, bool caption)
    {
        // What Avalonia 12.2.1 gives a BorderOnly window with these abilities.
        var style = Border | (resize ? ThickFrame : 0) | (minimize ? MinimizeBox : 0) | (maximize ? MaximizeBox : 0);

        var made = WindowFrame.Styles(style);

        Assert.Equal(style | SysMenu | (caption ? Caption : 0), made);
        Assert.Equal(caption, (made & Caption) == Caption);
    }

    // The smallest window is the smallest content plus the frame Windows leaves around it, so that the content of a window
    // with a caption does not stop 31 px short of its MinHeight.
    [Theory]
    [InlineData(900, 1.0, 16, 916)]
    [InlineData(560, 1.0, 8, 568)]
    [InlineData(560, 1.5, 11, 851)]
    [InlineData(900, 1.25, 20, 1145)]
    public void The_smallest_window_holds_the_smallest_content(double least, double scaling, int frame, int window) =>
        Assert.Equal(window, WindowFrame.TrackSize(least, scaling, frame));

    [Theory]
    [InlineData(0)]
    [InlineData(double.PositiveInfinity)]
    public void Without_a_limit_Windows_own_stays(double limit) => Assert.Null(WindowFrame.TrackSize(limit, 1, 16));

    // Maximized, Windows lays the window 8 px beyond the work area on every side; the client is what is left, less 2 px at
    // an edge where the taskbar hides, so that the pointer can reach it there.
    [Theory]
    [InlineData((int)WindowFrame.Edges.None, 0, 0, 1920, 1080)]
    [InlineData((int)WindowFrame.Edges.Bottom, 0, 0, 1920, 1078)]
    [InlineData((int)WindowFrame.Edges.Top, 0, 2, 1920, 1080)]
    [InlineData((int)WindowFrame.Edges.Left, 2, 0, 1920, 1080)]
    [InlineData((int)WindowFrame.Edges.Right, 0, 0, 1918, 1080)]
    [InlineData((int)(WindowFrame.Edges.Bottom | WindowFrame.Edges.Left), 2, 0, 1920, 1078)]
    public void A_maximized_window_leaves_a_hidden_taskbar_reachable(
        int bars, int left, int top, int right, int bottom)
    {
        var client = WindowFrame.MaximizedClient(
            new WindowFrame.PixelBox(-8, -8, 1928, 1088), new WindowFrame.PixelBox(-8, -8, 8, 8), (WindowFrame.Edges)bars);

        Assert.Equal(new WindowFrame.PixelBox(left, top, right, bottom), client);
    }

    // The same on a second screen at the left of the first, at 150 %.
    [Fact]
    public void The_edges_are_those_of_the_screen_the_window_is_on() =>
        Assert.Equal(new WindowFrame.PixelBox(-2560, 100, 0, 1538), WindowFrame.MaximizedClient(
            new WindowFrame.PixelBox(-2571, 89, 11, 1551), new WindowFrame.PixelBox(-11, -11, 11, 11), WindowFrame.Edges.Bottom));

    // Switching "Automatically hide the taskbar" changes the work area: a maximized window is then reckoned again.
    [Theory]
    [InlineData(0x001A, 0x002F, true)]    // WM_SETTINGCHANGE, SPI_SETWORKAREA
    [InlineData(0x001A, 0x0000, false)]   // another setting
    [InlineData(0x0024, 0x002F, false)]   // another message
    public void A_changed_work_area_is_noticed(int message, int setting, bool noticed) =>
        Assert.Equal(noticed, WindowFrame.IsWorkAreaChange((uint)message, setting));

    // With the caption style, Avalonia would call the whole height of a title bar draggable, over buttons too; a title bar
    // height hint makes it keep to the resize frame.
    [AvaloniaFact]
    public void Every_window_keeps_the_top_of_its_content_clickable()
    {
        foreach (var window in Frameless())
            Assert.Equal(0, window.ExtendClientAreaTitleBarHeightHint);
    }

    // A window that draws its own frame has Windows told nothing of it by Avalonia, and then DWM draws no accent border.
    // With a caption, the two messages go to Windows as for a window with Avalonia's full decorations.
    [Theory]
    [InlineData(0x0085, Caption, true)]              // WM_NCPAINT
    [InlineData(0x0086, Caption, true)]              // WM_NCACTIVATE
    [InlineData(0x0086, Caption | ThickFrame, true)]
    [InlineData(0x0085, Border, false)]              // a dialog: half of the caption's bits
    [InlineData(0x0086, Border | ThickFrame, false)]
    [InlineData(0x0086, 0x00400000u, false)]         // WS_DLGFRAME, the other half
    [InlineData(0x0083, Caption, false)]             // WM_NCCALCSIZE stays Avalonia's
    [InlineData(0x0006, Caption, false)]             // WM_ACTIVATE too
    public void The_frame_messages_of_a_window_with_a_caption_go_to_Windows(int message, uint style, bool passed) =>
        Assert.Equal(passed, WindowFrame.IsPassedToWindows((uint)message, style));

    // Without a caption Windows 11 does not round by itself a window whose frame is changed; DWM still leaves a maximized or
    // snapped one square.
    [AvaloniaFact]
    public void Every_window_asks_for_round_corners()
    {
        foreach (var window in Frameless())
            Assert.Equal(Win32Properties.WindowCornerPreference.Round,
                Win32Properties.GetWindowCornerPreference(window));
    }

    // A focused button or list row takes Space, Alt or not, and Windows never hears of it: the window passes it by them.
    [Theory]
    [InlineData(0x0104, 0x20, 0x20390001, true)]    // WM_SYSKEYDOWN, Space, Alt held
    [InlineData(0x0104, 0x20, 0x00390001, false)]   // no Alt: no window has the focus
    [InlineData(0x0100, 0x20, 0x00390001, false)]   // WM_KEYDOWN: Space, Ctrl+Alt+Space
    [InlineData(0x0104, 0x73, 0x203E0001, false)]   // Alt+F4
    [InlineData(0x0105, 0x20, 0x20390001, false)]   // the release
    public void Alt_and_Space_is_left_to_Windows(int message, int key, int state, bool left) =>
        Assert.Equal(left, WindowFrame.IsAltSpace((uint)message, key, state));

    [Fact]
    public void Every_window_without_a_system_title_bar_asks_before_its_properties_are_set()
    {
        var app = Path.Combine(RepositoryRoot(), "src", "Curio.App");
        var frameless = Directory.EnumerateFiles(app, "*.*", SearchOption.AllDirectories)
            .Where(p => p.EndsWith(".axaml", StringComparison.Ordinal) || p.EndsWith(".cs", StringComparison.Ordinal))
            .Where(p => File.ReadAllText(p) is var text
                && (text.Contains("WindowDecorations=\"BorderOnly\"", StringComparison.Ordinal)
                    || text.Contains("WindowDecorations = WindowDecorations.BorderOnly", StringComparison.Ordinal)))
            .Select(p => p.EndsWith(".axaml", StringComparison.Ordinal) ? p + ".cs" : p)
            .ToList();

        Assert.Equal(4, frameless.Count);
        // Before InitializeComponent or the decorations: Avalonia applies the styles when a property changes, and the size the
        // window is opened with is reckoned from them.
        Assert.All(frameless, p =>
        {
            var text = File.ReadAllText(p);
            var attach = text.IndexOf("WindowFrame.Attach(this)", StringComparison.Ordinal);
            var first = text.IndexOf(text.Contains("InitializeComponent();", StringComparison.Ordinal)
                ? "InitializeComponent();" : "WindowDecorations = WindowDecorations.BorderOnly", StringComparison.Ordinal);
            Assert.InRange(attach, 0, first);
            Assert.True(attach >= 0, p);
        });
    }

    // The menu offers what the window can do: a modal window draws no minimize button.
    [AvaloniaFact]
    public void Modal_windows_cannot_be_minimized()
    {
        foreach (var window in Frameless().Where(w => w is not MainWindow))
            Assert.False(window.CanMinimize, window.GetType().Name);
    }

    private static Window[] Frameless() =>
        [new MainWindow(), new DialogWindow(), new SettingsWindow(), new MakeThumbnailWindow(), new ReviewPeekWindow()];

    private static string RepositoryRoot()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null && !File.Exists(Path.Combine(folder.FullName, "Curio.slnx"))) folder = folder.Parent;
        return folder!.FullName;
    }
}
