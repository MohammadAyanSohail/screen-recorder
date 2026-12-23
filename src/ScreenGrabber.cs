using System.Runtime.InteropServices;

namespace ScreenRec;

/// <summary>
/// Grabs one monitor as top-down BGRA. Uses DXGI desktop duplication (GPU, fast) and falls back to GDI.
/// The mouse pointer is drawn in by us, so it can be left out while it is over the notes or controls.
/// Use from a single thread.
/// </summary>
sealed unsafe class ScreenGrabber : IDisposable
{
    readonly MonitorInfo _mon;
    readonly int _w, _h;
    readonly byte[] _clean;
    readonly IntPtr _screenDc, _memDc, _bitmap, _oldBitmap;
    readonly byte* _bits;
    IntPtr _device, _context, _dup, _staging;
    bool _haveFrame;
    long _nextRetry;

    public int Width => _w;
    public int Height => _h;
    public bool UsingGpu => _dup != IntPtr.Zero;

    public ScreenGrabber(MonitorInfo mon)
    {
        _mon = mon;
        _w = mon.Bounds.Width & ~1; // H.264 needs even sizes
        _h = mon.Bounds.Height & ~1;
        _clean = new byte[_w * _h * 4];
        _screenDc = Native.GetDC(IntPtr.Zero);
        _memDc = Native.CreateCompatibleDC(_screenDc);
        _bitmap = Native.CreateDIBSection(_screenDc, new[] { 40, _w, -_h, 1 | 32 << 16, 0, 0, 0, 0, 0, 0 }, 0, out var bits, IntPtr.Zero, 0);
        if (_bitmap == IntPtr.Zero) throw new InvalidOperationException("Could not allocate the capture buffer.");
        _oldBitmap = Native.SelectObject(_memDc, _bitmap);
        _bits = (byte*)bits;
        OpenDuplication();
    }

    /// <summary>Fills <paramref name="dest"/> with the current screen, including the pointer.</summary>
    public void Grab(byte[] dest)
    {
        if (_dup == IntPtr.Zero && Environment.TickCount64 >= _nextRetry) OpenDuplication();
        if (_dup != IntPtr.Zero) ReadDuplication();
        if (_dup == IntPtr.Zero || !_haveFrame) ReadGdi();

        _clean.AsSpan().CopyTo(new Span<byte>(_bits, _clean.Length));
        DrawPointer();
        Native.GdiFlush();
        new Span<byte>(_bits, dest.Length).CopyTo(dest);
    }

    void ReadGdi()
    {
        // On failure (e.g. a Windows security prompt is up) the last good picture is kept.
        if (Native.BitBlt(_memDc, 0, 0, _w, _h, _screenDc, _mon.Bounds.Left, _mon.Bounds.Top, 0x40CC0020))
        {
            Native.GdiFlush();
            new Span<byte>(_bits, _clean.Length).CopyTo(_clean);
        }
    }

    void DrawPointer()
    {
        var ci = new Native.CURSORINFO { Size = sizeof(Native.CURSORINFO) };
        if (!Native.GetCursorInfo(ref ci) || (ci.Flags & 1) == 0 || ci.Cursor == IntPtr.Zero) return;
        Native.GetWindowThreadProcessId(Native.WindowFromPoint(ci.Pos), out int pid);
        if (pid == Environment.ProcessId) return;
        if (!Native.GetIconInfo(ci.Cursor, out var ii)) return;
        Native.DrawIconEx(_memDc, ci.Pos.X - _mon.Bounds.Left - ii.XHot, ci.Pos.Y - _mon.Bounds.Top - ii.YHot, ci.Cursor, 0, 0, 0, IntPtr.Zero, 3);
        if (ii.Mask != IntPtr.Zero) Native.DeleteObject(ii.Mask);
        if (ii.Color != IntPtr.Zero) Native.DeleteObject(ii.Color);
    }

    // ---- DXGI desktop duplication, called through COM vtables so no extra packages are needed ----

    [DllImport("dxgi")] static extern int CreateDXGIFactory1(in Guid iid, out IntPtr factory);
    [DllImport("d3d11")] static extern int D3D11CreateDevice(IntPtr adapter, int driverType, IntPtr software, int flags, IntPtr levels, int levelCount, int sdk, out IntPtr device, IntPtr level, out IntPtr context);

    [StructLayout(LayoutKind.Sequential)] struct OUTPUT_DESC { public fixed char Name[32]; public RECT Bounds; public int Attached, Rotation; public IntPtr Monitor; }
    [StructLayout(LayoutKind.Sequential)] struct TEX_DESC { public int Width, Height, Mips, Array, Format, Samples, Quality, Usage, Bind, Cpu, Misc; }
    [StructLayout(LayoutKind.Sequential)] struct MAPPED { public IntPtr Data; public int RowPitch, DepthPitch; }
    [StructLayout(LayoutKind.Sequential)] struct FRAME_INFO { public long LastPresent, LastMouse; public int Accumulated, Coalesced, Protected, X, Y, Visible, MetaSize, ShapeSize; }

    static readonly Guid IID_Factory1 = new("770aae78-f26f-4dba-a829-253c83d1b387");
    static readonly Guid IID_Output1 = new("00cddea8-939b-4b83-a340-a685226666cc");
    static readonly Guid IID_Texture2D = new("6f15aaf2-d208-4e89-9ab4-489535d34f9c");

    static void* Slot(IntPtr obj, int i) => (*(void***)obj)[i];
    static void Release(ref IntPtr p) { if (p != IntPtr.Zero) Marshal.Release(p); p = IntPtr.Zero; }

    void OpenDuplication()
    {
        CloseDuplication();
        _nextRetry = Environment.TickCount64 + 500;
        if (CreateDXGIFactory1(IID_Factory1, out var factory) < 0) return;
        try
        {
            for (int a = 0; _dup == IntPtr.Zero; a++)
            {
                IntPtr adapter;
                if (((delegate* unmanaged<IntPtr, int, IntPtr*, int>)Slot(factory, 7))(factory, a, &adapter) < 0) break;
                for (int o = 0; _dup == IntPtr.Zero; o++)
                {
                    IntPtr output;
                    if (((delegate* unmanaged<IntPtr, int, IntPtr*, int>)Slot(adapter, 7))(adapter, o, &output) < 0) break;
                    OUTPUT_DESC d;
                    ((delegate* unmanaged<IntPtr, OUTPUT_DESC*, int>)Slot(output, 7))(output, &d);
                    // Rotated screens are delivered unrotated by DXGI; GDI handles those correctly.
                    if (new string(d.Name) == _mon.Device && d.Rotation <= 1) Duplicate(adapter, output);
                    Marshal.Release(output);
                }
                Marshal.Release(adapter);
            }
        }
        finally { Marshal.Release(factory); }
        if (_dup == IntPtr.Zero) CloseDuplication();
    }

    void Duplicate(IntPtr adapter, IntPtr output)
    {
        if (D3D11CreateDevice(adapter, 0, IntPtr.Zero, 0x20, IntPtr.Zero, 0, 7, out _device, IntPtr.Zero, out _context) < 0) return;
        if (Marshal.QueryInterface(output, in IID_Output1, out var output1) < 0) return;
        IntPtr dup;
        int hr = ((delegate* unmanaged<IntPtr, IntPtr, IntPtr*, int>)Slot(output1, 22))(output1, _device, &dup);
        Marshal.Release(output1);
        if (hr >= 0) _dup = dup;
    }

    void ReadDuplication()
    {
        FRAME_INFO info; IntPtr resource;
        int hr = ((delegate* unmanaged<IntPtr, int, FRAME_INFO*, IntPtr*, int>)Slot(_dup, 8))(_dup, 0, &info, &resource);
        if (hr == unchecked((int)0x887A0027)) return;    // timeout: nothing changed on screen
        if (hr < 0) { CloseDuplication(); return; }      // access lost: reopened on the next try
        bool ok = true;
        try
        {
            // 0 means only the pointer moved; right after opening, such a picture is still empty (black).
            if (info.LastPresent != 0) ok = CopyFrame(resource);
        }
        finally
        {
            Marshal.Release(resource);
            ((delegate* unmanaged<IntPtr, int>)Slot(_dup, 14))(_dup);
        }
        if (!ok) CloseDuplication();
    }

    bool CopyFrame(IntPtr resource)
    {
        if (Marshal.QueryInterface(resource, in IID_Texture2D, out var tex) < 0) return false;
        try
        {
            TEX_DESC d;
            ((delegate* unmanaged<IntPtr, TEX_DESC*, void>)Slot(tex, 10))(tex, &d);
            if (d.Width < _w || d.Height < _h || d.Format != 87) return false;
            if (_staging == IntPtr.Zero)
            {
                d.Usage = 3; d.Bind = 0; d.Cpu = 0x20000; d.Misc = 0; d.Mips = 1; d.Array = 1;
                IntPtr s;
                if (((delegate* unmanaged<IntPtr, TEX_DESC*, IntPtr, IntPtr*, int>)Slot(_device, 5))(_device, &d, IntPtr.Zero, &s) < 0) return false;
                _staging = s;
            }
            ((delegate* unmanaged<IntPtr, IntPtr, IntPtr, void>)Slot(_context, 47))(_context, _staging, tex);
            MAPPED m;
            if (((delegate* unmanaged<IntPtr, IntPtr, int, int, int, MAPPED*, int>)Slot(_context, 14))(_context, _staging, 0, 1, 0, &m) < 0) return false;
            int row = _w * 4;
            for (int y = 0; y < _h; y++)
                new Span<byte>((byte*)m.Data + (long)y * m.RowPitch, row).CopyTo(_clean.AsSpan(y * row, row));
            ((delegate* unmanaged<IntPtr, IntPtr, int, void>)Slot(_context, 15))(_context, _staging, 0);
            _haveFrame = true;
            return true;
        }
        finally { Marshal.Release(tex); }
    }

    void CloseDuplication()
    {
        Release(ref _staging); Release(ref _dup); Release(ref _context); Release(ref _device);
        _haveFrame = false;
    }

    public void Dispose()
    {
        CloseDuplication();
        Native.SelectObject(_memDc, _oldBitmap);
        Native.DeleteObject(_bitmap);
        Native.DeleteDC(_memDc);
        Native.ReleaseDC(IntPtr.Zero, _screenDc);
    }
}
