using System.Runtime.InteropServices;

namespace ScreenRec;

/// <summary>
/// Removes every window of this app from screen captures; whatever is behind it is captured instead.
///
/// Windows 10 has a bug that makes such a window record as a BLACK RECTANGLE, although it still reports the
/// right setting. It was reproduced on this project in two ways:
///   1. the window was ever given WDA_MONITOR (1), so only WDA_EXCLUDEFROMCAPTURE is used here;
///   2. the window was hidden and shown again. Clearing and re-applying the setting while the window is still
///      hidden cures it, so that is done every single time a window is about to appear.
/// </summary>
static class Privacy
{
    const uint WDA_EXCLUDEFROMCAPTURE = 0x11;
    const int WH_CALLWNDPROC = 4, WM_SHOWWINDOW = 0x18, WM_WINDOWPOSCHANGING = 0x46, SWP_SHOWWINDOW = 0x40;

    [StructLayout(LayoutKind.Sequential)] struct CWPSTRUCT { public IntPtr LParam, WParam; public int Message; public IntPtr Hwnd; }
    [StructLayout(LayoutKind.Sequential)] struct WINDOWPOS { public IntPtr Hwnd, After; public int X, Y, W, H, Flags; }
    delegate IntPtr HookProc(int code, IntPtr w, IntPtr l);

    [DllImport("user32")] static extern bool SetWindowDisplayAffinity(IntPtr hwnd, uint affinity);
    [DllImport("user32")] static extern bool GetWindowDisplayAffinity(IntPtr hwnd, out uint affinity);
    [DllImport("user32")] static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32")] static extern IntPtr GetAncestor(IntPtr hwnd, int flags);
    [DllImport("user32")] static extern IntPtr SetWindowsHookExW(int id, HookProc proc, IntPtr module, int thread);
    [DllImport("user32")] static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr w, IntPtr l);
    [DllImport("kernel32")] static extern int GetCurrentThreadId();

    static readonly HookProc Proc = Hook; // keep alive

    /// <summary>Also covers menus, drop-downs and dialogs: each is its own window.</summary>
    public static void ProtectAllWindowsOnThisThread() => SetWindowsHookExW(WH_CALLWNDPROC, Proc, IntPtr.Zero, GetCurrentThreadId());

    public static bool IsHidden(IntPtr hwnd) => GetWindowDisplayAffinity(hwnd, out var a) && a == WDA_EXCLUDEFROMCAPTURE;

    public static bool Protect(IntPtr hwnd)
    {
        if (!IsWindowVisible(hwnd)) SetWindowDisplayAffinity(hwnd, 0); // see 2. above; never done while visible
        return IsHidden(hwnd) || (SetWindowDisplayAffinity(hwnd, WDA_EXCLUDEFROMCAPTURE) && IsHidden(hwnd));
    }

    static IntPtr Hook(int code, IntPtr w, IntPtr l)
    {
        if (code >= 0)
        {
            var m = Marshal.PtrToStructure<CWPSTRUCT>(l);
            bool showing = m.Message == WM_SHOWWINDOW && m.WParam != IntPtr.Zero
                || m.Message == WM_WINDOWPOSCHANGING && (Marshal.PtrToStructure<WINDOWPOS>(m.LParam).Flags & SWP_SHOWWINDOW) != 0;
            if (showing && GetAncestor(m.Hwnd, 2) == m.Hwnd) Protect(m.Hwnd);
        }
        return CallNextHookEx(IntPtr.Zero, code, w, l);
    }
}
