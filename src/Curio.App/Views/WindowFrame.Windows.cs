using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Avalonia.Controls;

namespace Curio.App.Views;

internal static partial class WindowFrame
{
    private const int GwlStyle = -16, GwlExStyle = -20;

    // For a window with a caption, in place of Avalonia's answer to WM_GETMINMAXINFO, which adds the whole frame of the
    // style, caption and all, to the window's smallest and largest size. Its other part, placing a maximized window
    // without a caption, is not needed: Windows places one with a caption.
    [SupportedOSPlatform("windows")]
    private static unsafe bool SetTrackSizes(Window window, nint handle, nint lParam)
    {
        var style = (uint)GetWindowLong(handle, GwlStyle);
        if ((style & WsCaption) != WsCaption) return false;

        var scaling = window.RenderScaling;
        var frame = default(Rect);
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

    [StructLayout(LayoutKind.Sequential)]
    private struct Point
    {
        public int X, Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MinMaxInfo
    {
        public Point Reserved, MaxSize, MaxPosition, MinTrackSize, MaxTrackSize;
    }

    [LibraryImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static partial int GetWindowLong(nint window, int index);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AdjustWindowRectExForDpi(ref Rect rect, uint style,
        [MarshalAs(UnmanagedType.Bool)] bool menu, uint exStyle, uint dpi);
}
