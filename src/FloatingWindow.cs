using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;

namespace ScreenRec;

/// <summary>Always-on-top window that is hidden from captures and can avoid taking focus from the app being recorded.</summary>
public class FloatingWindow : Window
{
    public IntPtr Handle { get; private set; }
    bool _noActivate;
    POINT _grab; RECT _start; bool _moving;

    public FloatingWindow()
    {
        WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false; Topmost = true; ShowActivated = false;
        WindowStartupLocation = WindowStartupLocation.Manual;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        Handle = new WindowInteropHelper(this).Handle;
        Privacy.Protect(Handle);
        Native.SetStyles(Handle, _noActivate);
        HwndSource.FromHwnd(Handle).AddHook(Hook);
    }

    /// <summary>While on, clicking this window leaves the recorded app focused.</summary>
    public bool NoActivate
    {
        get => _noActivate;
        set { _noActivate = value; if (Handle != IntPtr.Zero) Native.SetStyles(Handle, value); }
    }

    IntPtr Hook(IntPtr h, int msg, IntPtr w, IntPtr l, ref bool handled)
    {
        if (msg == 0x21 && _noActivate) { handled = true; return 3; } // WM_MOUSEACTIVATE -> MA_NOACTIVATE
        return IntPtr.Zero;
    }

    /// <summary>Makes an element drag the window. Done by hand because the built-in drag activates it.</summary>
    protected void DragWith(UIElement el)
    {
        el.MouseLeftButtonDown += (_, e) => { Native.GetCursorPos(out _grab); Native.GetWindowRect(Handle, out _start); _moving = el.CaptureMouse(); e.Handled = true; };
        el.MouseMove += (_, _) =>
        {
            if (!_moving) return;
            Native.GetCursorPos(out var p);
            Native.SetWindowPos(Handle, IntPtr.Zero, _start.Left + p.X - _grab.X, _start.Top + p.Y - _grab.Y, 0, 0, 0x15);
        };
        el.MouseLeftButtonUp += (_, _) => el.ReleaseMouseCapture();
        el.LostMouseCapture += (_, _) => _moving = false;
    }
}
