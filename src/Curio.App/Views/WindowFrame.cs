using Avalonia.Controls;

namespace Curio.App.Views;

/// <summary>
/// What Windows is asked of a window that draws its own frame (<c>BorderOnly</c> with the client area extended), beyond what
/// Avalonia 12.2.1 asks. Call <see cref="Attach"/> before any other property of the window is set: Avalonia applies the
/// styles when one changes, and reckons the window's first size from them. Nothing happens on other systems.
/// <list type="bullet">
/// <item><c>WS_SYSMENU</c>, without which Windows has no window menu (right click on the top row, Alt+Space). Alt+Space is
/// kept from the controls, as a focused button or list row would take it as Space.</item>
/// <item><c>WS_CAPTION</c> on a window that can be resized and minimized or maximized, without which Windows animates
/// neither. Avalonia's WM_NCCALCSIZE then still gives the caption's height to the client, so no title bar and no system
/// buttons show. It also maximizes to the work area as Windows does.</item>
/// <item>A title bar height hint, so that Avalonia's hit test does not take that height for a title bar.</item>
/// <item>The smallest size: Avalonia would add the caption's height to it.</item>
/// </list>
/// </summary>
internal static partial class WindowFrame
{
    private const uint WsSysMenu = 0x00080000, WsCaption = 0x00C00000, WsThickFrame = 0x00040000;
    private const uint WsMinimizeBox = 0x00020000, WsMaximizeBox = 0x00010000;
    private const uint WmGetMinMaxInfo = 0x0024, WmSysKeyDown = 0x0104;
    private const nint VkSpace = 0x20;
    private const nint AltHeld = 1 << 29;   // of a key message's lParam

    public static void Attach(Window window)
    {
        // Any value of 0 or more: Avalonia's hit test then takes the height of the resize frame for the top, not the
        // caption's. No title bar of Avalonia's is drawn for BorderOnly, so nothing else reads it.
        window.ExtendClientAreaTitleBarHeightHint = 0;
        Win32Properties.AddWindowStylesCallback(window, (style, exStyle) => (Styles(style), exStyle));
        Win32Properties.AddWndProcHookCallback(window,
            (nint handle, uint message, nint wParam, nint lParam, ref bool handled) =>
            {
                // An exception must not cross into Windows: Avalonia's own handling stands in for what failed.
                try
                {
                    handled = Handle(window, handle, message, wParam, lParam);
                }
                catch (Exception e)
                {
                    handled = false;
                    System.Diagnostics.Trace.TraceError(e.ToString());
                }

                return 0;
            });
    }

    internal static uint Styles(uint style)
    {
        var animated = (style & WsThickFrame) != 0 && (style & (WsMinimizeBox | WsMaximizeBox)) != 0;
        return style | WsSysMenu | (animated ? WsCaption : 0);
    }

    internal static bool IsAltSpace(uint message, nint wParam, nint lParam) =>
        message == WmSysKeyDown && wParam == VkSpace && (lParam & AltHeld) != 0;

    /// <summary>The window's size for a content of <paramref name="content"/> units, with <paramref name="frame"/> pixels of
    /// frame around it, reckoned as Avalonia does; null where there is no limit.</summary>
    internal static int? TrackSize(double content, double scaling, int frame) =>
        content > 0 && double.IsFinite(content) ? (int)(content * scaling) + frame : null;

    // True when Windows' and Avalonia's handling of the message is to be left out.
    private static bool Handle(Window window, nint handle, uint message, nint wParam, nint lParam)
    {
        if (IsAltSpace(message, wParam, lParam)) return true;   // Windows' WM_SYSCHAR, which follows, opens the menu
        if (message == WmGetMinMaxInfo && OperatingSystem.IsWindows()) return SetTrackSizes(window, handle, lParam);
        return false;
    }
}
