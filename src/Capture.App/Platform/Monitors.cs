using System.Runtime.InteropServices;

namespace Capture.App.Platform;

/// <summary>Monitor geometry in physical pixels, for placing the HUD and the flyout.</summary>
internal static partial class Monitors
{
    [StructLayout(LayoutKind.Sequential)]
    internal struct Rect { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    struct MonitorInfo { public int Size; public Rect Monitor; public Rect Work; public uint Flags; }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Point { public int X, Y; }

    public static Point Cursor()
    {
        GetCursorPos(out var p);
        return p;
    }

    /// <summary>The work area (screen minus taskbar) and DPI scale of the monitor under the mouse.</summary>
    public static bool WorkAreaUnderCursor(out Rect work, out double scale) => WorkAreaAt(Cursor(), out work, out _, out scale);

    /// <summary>The work area, full monitor bounds and DPI scale of the monitor at a point.</summary>
    public static bool WorkAreaAt(Point point, out Rect work, out Rect bounds, out double scale)
    {
        var monitor = MonitorFromPoint(point, 2 /* MONITOR_DEFAULTTONEAREST */);
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        scale = 1;
        if (monitor == 0 || !GetMonitorInfo(monitor, ref info)) { work = default; bounds = default; return false; }
        work = info.Work;
        bounds = info.Monitor;
        if (GetDpiForMonitor(monitor, 0 /* MDT_EFFECTIVE_DPI */, out var dpiX, out _) == 0) scale = dpiX / 96.0;
        return true;
    }

    /// <summary>Moves a window (keeping its size) without activating it, and keeps it topmost.</summary>
    public static void MoveWithoutActivating(nint hwnd, int x, int y) =>
        SetWindowPos(hwnd, new nint(-1) /* HWND_TOPMOST */, x, y, 0, 0, 0x0001 /* NOSIZE */ | 0x0010 /* NOACTIVATE */);

    /// <summary>Moves a window (keeping its size), topmost.</summary>
    public static void Move(nint hwnd, int x, int y) => SetWindowPos(hwnd, new nint(-1), x, y, 0, 0, 0x0001);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetCursorPos(out Point point);

    [LibraryImport("user32.dll")]
    private static partial nint MonitorFromPoint(Point point, uint flags);

    [LibraryImport("user32.dll", EntryPoint = "GetMonitorInfoW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetMonitorInfo(nint monitor, ref MonitorInfo info);

    [LibraryImport("shcore.dll")]
    private static partial int GetDpiForMonitor(nint monitor, int type, out uint dpiX, out uint dpiY);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetWindowPos(nint hwnd, nint after, int x, int y, int w, int h, uint flags);
}
