using System.Runtime.InteropServices;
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
/// <item>Round corners, which Windows 11 by itself may deny a window whose frame is changed. It leaves a maximized or
/// snapped window square.</item>
/// <item>With a caption, <c>WM_NCPAINT</c> and <c>WM_NCACTIVATE</c> go to Windows, as Avalonia does only for its full
/// decorations. Otherwise DWM is not told of the frame or whether it is active, and draws no shadow or accent border.</item>
/// <item>One px of DWM's frame under the top row of the client area, where Avalonia asks for none: with none at all DWM can
/// take the window for one without a frame. The page covers it.</item>
/// <item>A title bar height hint, so that Avalonia's hit test does not take that height for a title bar.</item>
/// <item>The smallest size: Avalonia would add the caption's height to it.</item>
/// <item>Maximized, 2 px left free at an edge of the screen where the taskbar hides. Without them the window covers the
/// whole screen, which Windows takes for full screen, and the taskbar does not come up.</item>
/// </list>
/// </summary>
internal static partial class WindowFrame
{
    private const uint WsSysMenu = 0x00080000, WsCaption = 0x00C00000, WsThickFrame = 0x00040000;
    private const uint WsMinimizeBox = 0x00020000, WsMaximizeBox = 0x00010000;
    private const uint WmSettingChange = 0x001A, WmGetMinMaxInfo = 0x0024, WmNcCalcSize = 0x0083, WmSysKeyDown = 0x0104;
    private const uint WmNcPaint = 0x0085, WmNcActivate = 0x0086;
    private const nint SpiSetWorkArea = 0x002F;
    private const nint VkSpace = 0x20;
    private const nint AltHeld = 1 << 29;   // of a key message's lParam
    private const int HiddenBarStrip = 2;   // px, what Windows Terminal leaves

    [Flags]
    internal enum Edges
    {
        None = 0, Left = 1, Top = 2, Right = 4, Bottom = 8,
    }

    /// <summary>A RECT of Windows.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal record struct PixelBox(int Left, int Top, int Right, int Bottom);

    public static void Attach(Window window)
    {
        // Any value of 0 or more: Avalonia's hit test then takes the height of the resize frame for the top, not the
        // caption's. No title bar of Avalonia's is drawn for BorderOnly, so nothing else reads it.
        window.ExtendClientAreaTitleBarHeightHint = 0;
        Win32Properties.SetWindowCornerPreference(window, Win32Properties.WindowCornerPreference.Round);
        Win32Properties.AddWindowStylesCallback(window, (style, exStyle) => (Styles(style), exStyle));
        Win32Properties.AddWndProcHookCallback(window,
            (nint handle, uint message, nint wParam, nint lParam, ref bool handled) =>
            {
                // An exception must not cross into Windows: Avalonia's own handling stands in for what failed.
                nint result = 0;
                try
                {
                    handled = Handle(window, handle, message, wParam, lParam, ref result);
                }
                catch (Exception e)
                {
                    handled = false;
                    System.Diagnostics.Trace.TraceError(e.ToString());
                }

                return result;
            });
    }

    internal static uint Styles(uint style)
    {
        var animated = (style & WsThickFrame) != 0 && (style & (WsMinimizeBox | WsMaximizeBox)) != 0;
        return style | WsSysMenu | (animated ? WsCaption : 0);
    }

    private static bool HasCaption(uint style) => (style & WsCaption) == WsCaption;   // both of its bits

    internal static bool IsPassedToWindows(uint message, uint style) =>
        message is WmNcPaint or WmNcActivate && HasCaption(style);

    internal static bool IsAltSpace(uint message, nint wParam, nint lParam) =>
        message == WmSysKeyDown && wParam == VkSpace && (lParam & AltHeld) != 0;

    /// <summary>The window's size for a content of <paramref name="content"/> units, with <paramref name="frame"/> pixels of
    /// frame around it, reckoned as Avalonia does; null where there is no limit.</summary>
    internal static int? TrackSize(double content, double scaling, int frame) =>
        content > 0 && double.IsFinite(content) ? (int)(content * scaling) + frame : null;

    /// <summary>The client area of a maximized window that Windows lays at <paramref name="window"/>:
    /// <paramref name="frame"/> is AdjustWindowRect's answer for an empty client, and <paramref name="bars"/> the screen's
    /// edges where a taskbar hides.</summary>
    internal static PixelBox MaximizedClient(PixelBox window, PixelBox frame, Edges bars)
    {
        int Strip(Edges edge) => (bars & edge) != 0 ? HiddenBarStrip : 0;

        return new PixelBox(
            window.Left - frame.Left + Strip(Edges.Left), window.Top - frame.Top + Strip(Edges.Top),
            window.Right - frame.Right - Strip(Edges.Right), window.Bottom - frame.Bottom - Strip(Edges.Bottom));
    }

    internal static bool IsWorkAreaChange(uint message, nint wParam) =>
        message == WmSettingChange && wParam == SpiSetWorkArea;

    // True when Avalonia's handling of the message is to be left out, and result is the answer.
    private static bool Handle(Window window, nint handle, uint message, nint wParam, nint lParam, ref nint result)
    {
        if (IsAltSpace(message, wParam, lParam)) return true;   // Windows' WM_SYSCHAR, which follows, opens the menu
        if (!OperatingSystem.IsWindows()) return false;
        if (message is WmNcPaint or WmNcActivate)
        {
            if (!IsPassedToWindows(message, (uint)GetWindowLong(handle, GwlStyle))) return false;
            result = DefWindowProc(handle, message, wParam, lParam);
            return true;
        }

        if (message == WmGetMinMaxInfo) return SetTrackSizes(window, handle, lParam);
        if (message == WmNcCalcSize && wParam != 0)
        {
            KeepFrame(handle);
            return KeepBarEdges(window, handle, lParam);
        }

        if (IsWorkAreaChange(message, wParam)) Recalculate(handle);   // and passed on: Avalonia hears of it as before
        return false;
    }
}
