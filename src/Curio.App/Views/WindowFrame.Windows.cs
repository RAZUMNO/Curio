using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Avalonia.Controls;

namespace Curio.App.Views;

internal static partial class WindowFrame
{
    private const int GwlStyle = -16, GwlExStyle = -20;
    private const uint WsBorder = 0x00800000, MonitorDefaultToNearest = 2, AbmGetAutoHideBarEx = 0x000B;
    private const uint SwpNoSize = 0x0001, SwpNoMove = 0x0002, SwpNoZOrder = 0x0004, SwpNoActivate = 0x0010;
    private const uint SwpFrameChanged = 0x0020;

    // For a window with a caption, in place of Avalonia's answer to WM_GETMINMAXINFO, which adds the whole frame of the
    // style, caption and all, to the window's smallest and largest size. Its other part, placing a maximized window
    // without a caption, is not needed: Windows places one with a caption.
    [SupportedOSPlatform("windows")]
    private static unsafe bool SetTrackSizes(Window window, nint handle, nint lParam)
    {
        var style = (uint)GetWindowLong(handle, GwlStyle);
        if (!HasCaption(style)) return false;

        var scaling = window.RenderScaling;
        var frame = default(PixelBox);
        if (!AdjustWindowRectExForDpi(ref frame, style, false, (uint)GetWindowLong(handle, GwlExStyle), (uint)(scaling * 96)))
            return false;

        // The top of the frame is left out: the client area takes it.
        var (across, down) = (frame.Right - frame.Left, frame.Bottom);
        var info = (MinMaxInfo*)lParam;
        if (TrackSize(window.MinWidth, scaling, across) is { } least) info->MinTrackSize.X = least;
        if (TrackSize(window.MinHeight, scaling, down) is { } leastHigh) info->MinTrackSize.Y = leastHigh;
        if (TrackSize(window.MaxWidth, scaling, across) is { } most) info->MaxTrackSize.X = most;
        if (TrackSize(window.MaxHeight, scaling, down) is { } mostHigh) info->MaxTrackSize.Y = mostHigh;
        return true;
    }

    // Avalonia sets the margins to 0 whenever the state or the frame changes, and asks for the client area right after it.
    [SupportedOSPlatform("windows")]
    private static void KeepFrame(nint handle)
    {
        if (!HasCaption((uint)GetWindowLong(handle, GwlStyle)) || IsZoomed(handle) || IsIconic(handle)) return;
        var margins = new Margins { Top = 1 };
        _ = DwmExtendFrameIntoClientArea(handle, in margins);
    }

    // For a maximized window with a caption where a taskbar hides, in place of Avalonia's answer to WM_NCCALCSIZE: the
    // same, but for the strips. Otherwise Avalonia's stands.
    [SupportedOSPlatform("windows")]
    private static unsafe bool KeepBarEdges(Window window, nint handle, nint lParam)
    {
        var style = (uint)GetWindowLong(handle, GwlStyle);
        // No caption: a fixed dialog, or full screen.
        if (!HasCaption(style) || !IsZoomed(handle) || IsIconic(handle)) return false;

        // The first of NCCALCSIZE_PARAMS's rectangles: the window as proposed, on the way out its client.
        var proposed = (PixelBox*)lParam;
        var bars = HiddenBars(*proposed);
        if (bars == Edges.None) return false;

        var frame = default(PixelBox);
        var thickOnly = (style & ~WsCaption) | WsBorder | WsThickFrame;   // as Avalonia reckons a maximized window
        if (!AdjustWindowRectExForDpi(ref frame, thickOnly, false, 0, (uint)(window.RenderScaling * 96))) return false;

        *proposed = MaximizedClient(*proposed, frame, bars);
        return true;
    }

    // The edges of the screen nearest to the window that have a taskbar, or another bar, that hides itself.
    private static Edges HiddenBars(PixelBox window)
    {
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfo(MonitorFromRect(in window, MonitorDefaultToNearest), ref info)) return Edges.None;

        var bars = Edges.None;
        // ABE_LEFT, ABE_TOP, ABE_RIGHT, ABE_BOTTOM, in the order of their numbers.
        ReadOnlySpan<Edges> edges = [Edges.Left, Edges.Top, Edges.Right, Edges.Bottom];
        for (var edge = 0; edge < edges.Length; edge++)
        {
            var data = new AppBarData
            {
                Size = Marshal.SizeOf<AppBarData>(), Edge = (uint)edge, Area = info.Monitor,
            };
            if (SHAppBarMessage(AbmGetAutoHideBarEx, ref data) != 0) bars |= edges[edge];
        }

        return bars;
    }

    // Windows resizes a maximized window when the work area changes, which asks for the client area anew; this asks again,
    // in case the bar was not yet known as hidden then, or the window was not resized.
    private static void Recalculate(nint handle)
    {
        if (IsZoomed(handle) && !IsIconic(handle))
            SetWindowPos(handle, 0, 0, 0, 0, 0, SwpNoSize | SwpNoMove | SwpNoZOrder | SwpNoActivate | SwpFrameChanged);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public PixelBox Monitor, Work;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AppBarData
    {
        public int Size;
        public nint Window;
        public uint CallbackMessage, Edge;
        public PixelBox Area;
        public nint LParam;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Point
    {
        public int X, Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MinMaxInfo
    {
        public Point Reserved, MaxSize, MaxPosition, MinTrackSize, MaxTrackSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Margins
    {
        public int Left, Right, Top, Bottom;
    }

    [LibraryImport("dwmapi.dll")]
    private static partial int DwmExtendFrameIntoClientArea(nint window, in Margins margins);

    [LibraryImport("user32.dll", EntryPoint = "DefWindowProcW")]
    private static partial nint DefWindowProc(nint window, uint message, nint wParam, nint lParam);

    [LibraryImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static partial int GetWindowLong(nint window, int index);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AdjustWindowRectExForDpi(ref PixelBox rect, uint style,
        [MarshalAs(UnmanagedType.Bool)] bool menu, uint exStyle, uint dpi);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsZoomed(nint window);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsIconic(nint window);

    [LibraryImport("user32.dll")]
    private static partial nint MonitorFromRect(in PixelBox rect, uint flags);

    [LibraryImport("user32.dll", EntryPoint = "GetMonitorInfoW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetMonitorInfo(nint monitor, ref MonitorInfo info);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);

    [LibraryImport("shell32.dll")]
    private static partial nuint SHAppBarMessage(uint message, ref AppBarData data);
}
