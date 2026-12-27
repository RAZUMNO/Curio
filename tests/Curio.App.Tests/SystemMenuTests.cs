using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Curio.App.Views;
using Xunit;

namespace Curio.App.Tests;

/// <summary>
/// Windows' own window menu (right click on the top row, Alt+Space) for windows that draw their own frame. Windows is not
/// here: the style bits are checked, and that every such window asks for them.
/// </summary>
public sealed class SystemMenuTests
{
    private const uint Border = 0x00800000, Caption = 0x00C00000, SysMenu = 0x00080000;
    private const uint ThickFrame = 0x00040000, MinimizeBox = 0x00020000, MaximizeBox = 0x00010000;

    [Theory]
    [InlineData(true, true, true)]
    [InlineData(true, false, true)]
    [InlineData(false, false, false)]
    [InlineData(false, true, false)]
    public void Only_the_menu_is_added_to_what_Avalonia_sets(bool resize, bool minimize, bool maximize)
    {
        // What Avalonia 12.2.1 gives a BorderOnly window with these abilities.
        var style = Border | (resize ? ThickFrame : 0) | (minimize ? MinimizeBox : 0) | (maximize ? MaximizeBox : 0);

        var made = SystemMenu.Styles(style);

        Assert.Equal(style | SysMenu, made);
        Assert.NotEqual(Caption, made & Caption);   // no title bar, so Windows draws no buttons of its own
    }

    // A focused button or list row takes Space, Alt or not, and Windows never hears of it: the window passes it by them.
    [Theory]
    [InlineData(0x0104, 0x20, 0x20390001, true)]    // WM_SYSKEYDOWN, Space, Alt held
    [InlineData(0x0104, 0x20, 0x00390001, false)]   // no Alt: no window has the focus
    [InlineData(0x0100, 0x20, 0x00390001, false)]   // WM_KEYDOWN: Space, Ctrl+Alt+Space
    [InlineData(0x0104, 0x73, 0x203E0001, false)]   // Alt+F4
    [InlineData(0x0105, 0x20, 0x20390001, false)]   // the release
    public void Alt_and_Space_is_left_to_Windows(int message, int key, int state, bool left) =>
        Assert.Equal(left, SystemMenu.IsAltSpace((uint)message, key, state));

    [Fact]
    public void Every_window_without_a_system_title_bar_has_the_menu()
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
        Assert.All(frameless, p => Assert.Contains("SystemMenu.Attach(this)", File.ReadAllText(p), StringComparison.Ordinal));
    }

    // The menu offers what the window can do: a modal window draws no minimize button.
    [AvaloniaFact]
    public void Modal_windows_cannot_be_minimized()
    {
        foreach (var window in new Window[] { new DialogWindow(), new SettingsWindow(), new MakeThumbnailWindow(), new ReviewPeekWindow() })
            Assert.False(window.CanMinimize, window.GetType().Name);
    }

    private static string RepositoryRoot()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null && !File.Exists(Path.Combine(folder.FullName, "Curio.slnx"))) folder = folder.Parent;
        return folder!.FullName;
    }
}
