using Avalonia.Controls;

namespace Curio.App.Views;

/// <summary>
/// Windows' own window menu (right click on the top row, Alt+Space) for a window that draws its own frame. Avalonia 12.2.1
/// gives a <c>BorderOnly</c> window the resize frame and the minimize and maximize styles its abilities allow, but no
/// <c>WS_SYSMENU</c>, without which Windows has no menu to show. Without a caption Windows draws no buttons for it.
/// Alt+Space is kept from the controls: a focused button or list row would take it as Space. Windows' own WM_SYSCHAR,
/// which follows, then opens the menu. Nothing happens on other systems.
/// </summary>
internal static class SystemMenu
{
    private const uint WsSysMenu = 0x00080000;
    private const uint WmSysKeyDown = 0x0104;
    private const nint VkSpace = 0x20;
    private const nint AltHeld = 1 << 29;   // of a key message's lParam

    public static void Attach(Window window)
    {
        Win32Properties.AddWindowStylesCallback(window, (style, exStyle) => (Styles(style), exStyle));
        Win32Properties.AddWndProcHookCallback(window, OnMessage);
    }

    internal static uint Styles(uint style) => style | WsSysMenu;

    internal static bool IsAltSpace(uint message, nint wParam, nint lParam) =>
        message == WmSysKeyDown && wParam == VkSpace && (lParam & AltHeld) != 0;

    private static nint OnMessage(nint window, uint message, nint wParam, nint lParam, ref bool handled)
    {
        handled = IsAltSpace(message, wParam, lParam);
        return 0;
    }
}
