using System.Diagnostics;
using System.Runtime.InteropServices;

namespace ScreenRec;

public record MicInfo(string Name, int Id) { public override string ToString() => Name; }

/// <summary>Captures 48 kHz mono 16-bit audio. If the device disappears, it reconnects to whatever mic is available.</summary>
sealed class Microphone : IDisposable
{
    public const int Rate = 48000;
    const int BufferSamples = Rate / 25, BufferCount = 10; // 40 ms each

    [StructLayout(LayoutKind.Sequential, Pack = 1)] struct WAVEFORMATEX { public short Tag, Channels; public int Rate, BytesPerSec; public short Align, Bits, Extra; }
    [StructLayout(LayoutKind.Sequential)] struct WAVEHDR { public IntPtr Data; public int Length, Recorded; public IntPtr User; public int Flags, Loops; public IntPtr Next, Reserved; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode, Pack = 4)]
    struct WAVEINCAPS { public short Mid, Pid; public int Version; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Name; public int Formats; public short Channels, Reserved; }
    [DllImport("winmm")] static extern int waveInGetNumDevs();
    [DllImport("winmm", CharSet = CharSet.Unicode)] static extern int waveInGetDevCapsW(IntPtr id, out WAVEINCAPS caps, int size);
    [DllImport("winmm")] static extern int waveInOpen(out IntPtr h, int id, ref WAVEFORMATEX f, IntPtr cb, IntPtr inst, int flags);
    [DllImport("winmm")] static extern int waveInPrepareHeader(IntPtr h, IntPtr hdr, int size);
    [DllImport("winmm")] static extern int waveInUnprepareHeader(IntPtr h, IntPtr hdr, int size);
    [DllImport("winmm")] static extern int waveInAddBuffer(IntPtr h, IntPtr hdr, int size);
    [DllImport("winmm")] static extern int waveInStart(IntPtr h);
    [DllImport("winmm")] static extern int waveInReset(IntPtr h);
    [DllImport("winmm")] static extern int waveInClose(IntPtr h);

    static readonly int HdrSize = Marshal.SizeOf<WAVEHDR>();
    readonly AutoResetEvent _signal = new(false);
    readonly Thread _thread;
    int _id;
    volatile bool _stop;

    /// <summary>Samples and the Stopwatch timestamp at which the last of them was captured. Raised on the audio thread.</summary>
    public event Action<short[], long>? Data;
    /// <summary>Loudest sample (0..1) since last read.</summary>
    public float TakePeak() => Interlocked.Exchange(ref _peak, 0);
    float _peak;
    public volatile bool Connected;

    public static List<MicInfo> List()
    {
        var list = new List<MicInfo>();
        for (int i = 0; i < waveInGetNumDevs(); i++)
            if (waveInGetDevCapsW(i, out var c, Marshal.SizeOf<WAVEINCAPS>()) == 0) list.Add(new MicInfo(c.Name, i));
        if (list.Count > 0) list.Insert(0, new MicInfo("Windows default microphone", -1));
        return list;
    }

    public Microphone(int id)
    {
        _id = id;
        _thread = new Thread(Run) { IsBackground = true, Name = "Microphone", Priority = ThreadPriority.AboveNormal };
        _thread.Start();
    }

    void Run()
    {
        while (!_stop)
        {
            try { Session(); } catch (Exception e) { Debug.WriteLine(e); }
            Connected = false;
            if (_stop) break;
            _id = -1; // the chosen mic went away: use the Windows default from now on
            Thread.Sleep(700);
        }
    }

    void Session()
    {
        var f = new WAVEFORMATEX { Tag = 1, Channels = 1, Rate = Rate, BytesPerSec = Rate * 2, Align = 2, Bits = 16 };
        if (waveInOpen(out var h, _id, ref f, _signal.SafeWaitHandle.DangerousGetHandle(), IntPtr.Zero, 0x50000) != 0) return;
        var hdrs = new IntPtr[BufferCount];
        try
        {
            for (int i = 0; i < BufferCount; i++)
            {
                hdrs[i] = Marshal.AllocHGlobal(HdrSize);
                Marshal.StructureToPtr(new WAVEHDR { Data = Marshal.AllocHGlobal(BufferSamples * 2), Length = BufferSamples * 2 }, hdrs[i], false);
                if (waveInPrepareHeader(h, hdrs[i], HdrSize) != 0 || waveInAddBuffer(h, hdrs[i], HdrSize) != 0) return;
            }
            if (waveInStart(h) != 0) return;
            int next = 0;
            long lastData = Environment.TickCount64;
            while (!_stop)
            {
                _signal.WaitOne(200);
                var ready = new List<short[]>();
                while (ready.Count < BufferCount)
                {
                    var hdr = Marshal.PtrToStructure<WAVEHDR>(hdrs[next]);
                    if ((hdr.Flags & 1) == 0) break;
                    var s = new short[hdr.Recorded / 2];
                    if (s.Length > 0) Marshal.Copy(hdr.Data, s, 0, s.Length);
                    if (waveInAddBuffer(h, hdrs[next], HdrSize) != 0) return;
                    next = (next + 1) % BufferCount;
                    ready.Add(s);
                }
                long now = Stopwatch.GetTimestamp();
                for (int i = 0; i < ready.Count; i++)
                {
                    if (ready[i].Length == 0) continue;
                    lastData = Environment.TickCount64;
                    Connected = true;
                    int max = 0;
                    foreach (var v in ready[i]) max = Math.Max(max, Math.Abs((int)v));
                    if (max / 32768f > _peak) _peak = max / 32768f;
                    // Several buffers at once means we woke late: the earlier ones ended earlier.
                    long behind = (long)(ready.Count - 1 - i) * BufferSamples * Stopwatch.Frequency / Rate;
                    Data?.Invoke(ready[i], now - behind);
                }
                if (Environment.TickCount64 - lastData > 3000) return;
            }
        }
        finally
        {
            waveInReset(h);
            foreach (var p in hdrs)
            {
                if (p == IntPtr.Zero) continue;
                waveInUnprepareHeader(h, p, HdrSize);
                Marshal.FreeHGlobal(Marshal.PtrToStructure<WAVEHDR>(p).Data);
                Marshal.FreeHGlobal(p);
            }
            waveInClose(h);
        }
    }

    public void Dispose()
    {
        _stop = true;
        _signal.Set();
        _thread.Join(2000);
    }
}
