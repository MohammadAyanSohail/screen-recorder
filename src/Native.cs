using System.Runtime.InteropServices;

namespace ScreenRec;

[StructLayout(LayoutKind.Sequential)] public struct POINT { public int X, Y; }
[StructLayout(LayoutKind.Sequential)] public struct RECT
{
    public int Left, Top, Right, Bottom;
    public int Width => Right - Left;
    public int Height => Bottom - Top;
}

public record MonitorInfo(string Device, RECT Bounds, bool Primary)
{
    public string Label => $"{(Primary ? "Main screen" : "Screen " + Device.TrimStart('\\', '.').Replace("DISPLAY", ""))} ({Bounds.Width} × {Bounds.Height})";
    public override string ToString() => Label;
}

static class Native
{
    [StructLayout(LayoutKind.Sequential)] public struct CURSORINFO { public int Size, Flags; public IntPtr Cursor; public POINT Pos; }
    [StructLayout(LayoutKind.Sequential)] public struct ICONINFO { public int IsIcon, XHot, YHot; public IntPtr Mask, Color; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct MONITORINFOEX { public int Size; public RECT Monitor, Work; public int Flags; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Device; }
    delegate bool MonitorProc(IntPtr mon, IntPtr dc, IntPtr rect, IntPtr data);

    [DllImport("user32")] static extern bool EnumDisplayMonitors(IntPtr dc, IntPtr clip, MonitorProc proc, IntPtr data);
    [DllImport("user32", CharSet = CharSet.Unicode)] static extern bool GetMonitorInfoW(IntPtr mon, ref MONITORINFOEX info);
    [DllImport("user32")] public static extern bool GetCursorInfo(ref CURSORINFO info);
    [DllImport("user32")] public static extern bool GetCursorPos(out POINT p);
    [DllImport("user32")] public static extern bool GetIconInfo(IntPtr icon, out ICONINFO info);
    [DllImport("user32")] public static extern bool DrawIconEx(IntPtr dc, int x, int y, IntPtr icon, int w, int h, int step, IntPtr brush, int flags);
    [DllImport("user32")] public static extern IntPtr WindowFromPoint(POINT p);
    [DllImport("user32")] public static extern IntPtr GetCapture();
    [DllImport("user32")] public static extern int GetWindowThreadProcessId(IntPtr hwnd, out int pid);
    [DllImport("user32")] public static extern IntPtr GetDC(IntPtr hwnd);
    [DllImport("user32")] public static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);
    [DllImport("gdi32")] public static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32")] public static extern IntPtr CreateDIBSection(IntPtr dc, int[] header, int usage, out IntPtr bits, IntPtr section, int offset);
    [DllImport("gdi32")] public static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
    [DllImport("gdi32")] public static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32")] public static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32")] public static extern bool BitBlt(IntPtr dst, int x, int y, int w, int h, IntPtr src, int sx, int sy, int rop);
    [DllImport("gdi32")] public static extern bool GdiFlush();
    [DllImport("winmm")] public static extern int timeBeginPeriod(int ms);
    [DllImport("winmm")] public static extern int timeEndPeriod(int ms);
    [DllImport("kernel32")] public static extern uint SetThreadExecutionState(uint flags);
    [DllImport("user32", EntryPoint = "GetWindowLongPtrW")] public static extern IntPtr GetWindowLongPtr(IntPtr hwnd, int index);
    [DllImport("user32", EntryPoint = "SetWindowLongPtrW")] public static extern IntPtr SetWindowLongPtr(IntPtr hwnd, int index, IntPtr value);
    [DllImport("user32")] public static extern bool SetLayeredWindowAttributes(IntPtr hwnd, int key, byte alpha, int flags);
    [DllImport("user32")] public static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int w, int h, int flags);
    [DllImport("user32")] public static extern bool GetWindowRect(IntPtr hwnd, out RECT r);
    [DllImport("user32")] public static extern bool RegisterHotKey(IntPtr hwnd, int id, int mods, int vk);
    [DllImport("user32")] public static extern bool UnregisterHotKey(IntPtr hwnd, int id);

    public static List<MonitorInfo> Monitors()
    {
        var list = new List<MonitorInfo>();
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (m, _, _, _) =>
        {
            var i = new MONITORINFOEX { Size = Marshal.SizeOf<MONITORINFOEX>() };
            if (GetMonitorInfoW(m, ref i)) list.Add(new MonitorInfo(i.Device, i.Monitor, (i.Flags & 1) != 0));
            return true;
        }, IntPtr.Zero);
        return list.OrderByDescending(m => m.Primary).ToList();
    }

    const int GWL_EXSTYLE = -20, WS_EX_LAYERED = 0x80000, WS_EX_NOACTIVATE = 0x8000000, WS_EX_TOOLWINDOW = 0x80;

    /// <summary>Tool windows stay out of the taskbar and Alt+Tab, both of which would be recorded.</summary>
    public static void SetStyles(IntPtr hwnd, bool noActivate)
    {
        long s = GetWindowLongPtr(hwnd, GWL_EXSTYLE).ToInt64() | WS_EX_TOOLWINDOW;
        s = noActivate ? s | WS_EX_NOACTIVATE : s & ~(long)WS_EX_NOACTIVATE;
        SetWindowLongPtr(hwnd, GWL_EXSTYLE, (IntPtr)s);
    }

    public static void SetOpacity(IntPtr hwnd, double opacity)
    {
        long s = GetWindowLongPtr(hwnd, GWL_EXSTYLE).ToInt64();
        SetWindowLongPtr(hwnd, GWL_EXSTYLE, (IntPtr)(s | WS_EX_LAYERED));
        SetLayeredWindowAttributes(hwnd, 0, (byte)Math.Round(opacity * 255), 2);
    }
}
