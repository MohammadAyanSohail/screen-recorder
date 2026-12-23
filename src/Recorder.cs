using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Text;

namespace ScreenRec;

/// <summary>Maps wall-clock time to position in the finished video. Time spent paused does not count.</summary>
sealed class RecordingClock
{
    readonly object _lock = new();
    readonly List<(long Start, long End)> _spans = new();

    public void Resume() { lock (_lock) if (!Running) _spans.Add((Stopwatch.GetTimestamp(), long.MaxValue)); }
    public void Pause() { lock (_lock) if (Running) _spans[^1] = (_spans[^1].Start, Stopwatch.GetTimestamp()); }
    public bool Running { get { lock (_lock) return _spans.Count > 0 && _spans[^1].End == long.MaxValue; } }
    public double Seconds => At(Stopwatch.GetTimestamp());

    public double At(long time)
    {
        lock (_lock)
        {
            long total = 0;
            foreach (var (s, e) in _spans) total += Math.Max(0, Math.Min(e, time) - s);
            return total / (double)Stopwatch.Frequency;
        }
    }

    public bool IsActiveAt(long time) { lock (_lock) return _spans.Any(s => time >= s.Start && time < s.End); }
}

/// <summary>Records one screen and the microphone to an MP4.</summary>
sealed class Recorder
{
    public const int Fps = 30;
    sealed record Frame(byte[] Pixels) { public int Repeat; }

    readonly MonitorInfo _monitor;
    readonly Microphone? _mic;
    readonly string _workDir, _output, _encoder;
    readonly RecordingClock _clock = new();
    readonly BlockingCollection<Frame> _free = new(), _filled = new();
    readonly object _audioLock = new();
    readonly StringBuilder _ffmpegLog = new();
    Process? _ffmpeg;
    FileStream? _audio;
    long _samplesWritten;
    Thread? _capture, _writer;
    volatile bool _stopping;
    int _failed;

    /// <summary>Raised (on a background thread) if recording cannot continue.</summary>
    public event Action<string>? Failed;
    public double Seconds => _clock.Seconds;
    public bool Paused => !_clock.Running;

    public Recorder(MonitorInfo monitor, Microphone? mic, string folder, string encoder)
    {
        _monitor = monitor; _mic = mic; _encoder = encoder;
        Directory.CreateDirectory(folder);
        // Invariant: some regions use other calendars or digits.
        string name = "Recording " + DateTime.Now.ToString("yyyy-MM-dd HH.mm.ss", System.Globalization.CultureInfo.InvariantCulture);
        _output = Path.Combine(folder, name + ".mp4");
        _workDir = Path.Combine(folder, UnfinishedPrefix + name);
        Directory.CreateDirectory(_workDir);
    }

    public void Start()
    {
        using var ready = new ManualResetEventSlim();
        Exception? error = null;
        _capture = new Thread(() =>
        {
            Native.timeBeginPeriod(1);
            try
            {
                using var grabber = new ScreenGrabber(_monitor);
                for (int i = 0; i < 4; i++) _free.Add(new Frame(new byte[grabber.Width * grabber.Height * 4]));
                StartFfmpeg(grabber.Width, grabber.Height);
                if (_mic != null)
                {
                    _audio = new FileStream(Path.Combine(_workDir, "voice.pcm"), FileMode.Create, FileAccess.Write, FileShare.Read);
                    _mic.Data += OnAudio;
                }
                _clock.Resume();
                ready.Set();
                CaptureLoop(grabber);
            }
            catch (Exception e)
            {
                if (ready.IsSet) Fail(e.Message); else { error = e; ready.Set(); }
            }
            finally { _filled.CompleteAdding(); Native.timeEndPeriod(1); }
        }) { IsBackground = true, Name = "Capture", Priority = ThreadPriority.AboveNormal };
        _capture.Start();
        ready.Wait();
        if (error != null) throw new InvalidOperationException(error.Message, error);
    }

    public void Pause() => _clock.Pause();
    public void Resume() => _clock.Resume();

    void StartFfmpeg(int w, int h)
    {
        _ffmpeg = Ffmpeg.Start($"-y -f rawvideo -pixel_format bgra -video_size {w}x{h} -framerate {Fps} -i pipe:0 " +
            $"-vf scale=out_color_matrix=bt709:out_range=tv,format=nv12 -c:v {_encoder} -g {Fps * 2} " +
            $"-colorspace bt709 -color_primaries bt709 -color_trc bt709 -color_range tv \"{Path.Combine(_workDir, "screen.mkv")}\"", _ffmpegLog);
        _writer = new Thread(WriteLoop) { IsBackground = true, Name = "Encoder feed" };
        _writer.Start();
    }

    void CaptureLoop(ScreenGrabber grabber)
    {
        long queued = 0;
        while (!_stopping)
        {
            double now = _clock.Seconds;
            long due = (long)(now * Fps) + 1 - queued;
            if (due <= 0 || Paused)
            {
                double wait = Paused ? 0.01 : queued / (double)Fps - now;
                Thread.Sleep(Math.Clamp((int)(wait * 1000), 1, 20));
                continue;
            }
            // If the encoder is behind, wait for a buffer; the next picture then fills the gap, keeping sound in sync.
            if (!_free.TryTake(out var frame, 50)) continue;
            grabber.Grab(frame.Pixels);
            if (Paused) { _free.Add(frame); continue; }
            frame.Repeat = (int)Math.Max(1, (long)(_clock.Seconds * Fps) + 1 - queued);
            queued += frame.Repeat;
            _filled.Add(frame);
        }
    }

    void WriteLoop()
    {
        try
        {
            var pipe = _ffmpeg!.StandardInput.BaseStream;
            foreach (var f in _filled.GetConsumingEnumerable())
            {
                for (int i = 0; i < f.Repeat; i++) pipe.Write(f.Pixels);
                _free.Add(f);
            }
            pipe.Close();
        }
        catch (Exception) { Fail("The video could not be written. The disk may be full."); }
    }

    void OnAudio(short[] data, long endTime)
    {
        lock (_audioLock)
        {
            if (_audio == null) return;
            long startTime = endTime - (long)data.Length * Stopwatch.Frequency / Microphone.Rate;
            double from = _clock.At(startTime), to = _clock.At(endTime);
            int keep = Math.Min(data.Length, (int)Math.Round((to - from) * Microphone.Rate));
            if (keep <= 0) return;
            // Pausing mid-buffer keeps its beginning; resuming mid-buffer keeps its end.
            int offset = keep == data.Length || _clock.IsActiveAt(startTime) ? 0 : data.Length - keep;

            // Hold the sound to the clock: fill dropouts with silence, skip if the device runs ahead.
            long drift = (long)(from * Microphone.Rate) - _samplesWritten;
            if (drift > Microphone.Rate / 8) WriteSilence(drift);
            else if (drift < -Microphone.Rate / 8) return;
            try
            {
                _audio.Write(System.Runtime.InteropServices.MemoryMarshal.AsBytes(data.AsSpan(offset, keep)));
                _samplesWritten += keep;
            }
            catch (IOException) { Fail("The sound could not be written. The disk may be full."); }
        }
    }

    void WriteSilence(long samples)
    {
        var zero = new byte[8192];
        for (long left = samples * 2; left > 0; left -= zero.Length) _audio!.Write(zero, 0, (int)Math.Min(left, zero.Length));
        _samplesWritten += samples;
    }

    void Fail(string message)
    {
        if (_stopping || Interlocked.Exchange(ref _failed, 1) == 1) return;
        _clock.Pause();
        _stopping = true;
        Failed?.Invoke(message);
    }

    /// <summary>Stops and returns the path of the finished MP4.</summary>
    public async Task<string> StopAsync()
    {
        _clock.Pause();
        _stopping = true;
        await Task.Delay(120); // let the last words arrive from the mic
        if (_mic != null) _mic.Data -= OnAudio;
        lock (_audioLock) { _audio?.Dispose(); _audio = null; }
        await Task.Run(() =>
        {
            _capture?.Join();
            _writer?.Join();
            if (_ffmpeg != null && !_ffmpeg.WaitForExit(60000)) _ffmpeg.Kill();
        });
        try { File.AppendAllText(Path.Combine(_workDir, "log.txt"), _ffmpegLog.ToString()); } catch (IOException) { }
        await Finish(_workDir, _output);
        return _output;
    }

    // ---- Finishing, also used to rescue recordings after a crash or power cut ----

    public const string UnfinishedPrefix = "Unfinished - ";

    static async Task Finish(string workDir, string output)
    {
        string video = Path.Combine(workDir, "screen.mkv"), voice = Path.Combine(workDir, "voice.pcm");
        bool sound = File.Exists(voice) && new FileInfo(voice).Length > 0;
        var log = new StringBuilder();
        string part = Path.Combine(workDir, "finished.mp4");
        using var p = Ffmpeg.Start($"-y -i \"{video}\" " +
            (sound ? $"-f s16le -ar {Microphone.Rate} -ac 1 -i \"{voice}\" -map 0:v -map 1:a -c:a aac -b:a 160k " : "") +
            $"-c:v copy -movflags +faststart \"{part}\"", log);
        await p.WaitForExitAsync();
        if (p.ExitCode != 0) throw new InvalidOperationException($"The video could not be finished. The recorded parts are kept in:\n{workDir}\n\n{log}");
        File.Move(part, output, false);
        foreach (var f in new[] { video, voice, Path.Combine(workDir, "log.txt") }) File.Delete(f);
        Directory.Delete(workDir); // only succeeds when empty
    }

    public static async Task<List<string>> RecoverAsync(string folder)
    {
        var done = new List<string>();
        if (!Directory.Exists(folder)) return done;
        foreach (var dir in Directory.GetDirectories(folder, UnfinishedPrefix + "*"))
        {
            if (!File.Exists(Path.Combine(dir, "screen.mkv"))) continue;
            string output = Path.Combine(folder, Path.GetFileName(dir)[UnfinishedPrefix.Length..] + " (rescued).mp4");
            try { await Finish(dir, output); done.Add(output); } catch (Exception e) { Debug.WriteLine(e); }
        }
        return done;
    }
}

static class Ffmpeg
{
    static readonly string? Exe = new[] { AppContext.BaseDirectory }
        .Concat((Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
        .Select(d => Path.Combine(d.Trim('"'), "ffmpeg.exe")).FirstOrDefault(File.Exists);

    public static bool Available => Exe != null;

    public static Process Start(string args, StringBuilder log)
    {
        var p = new Process
        {
            StartInfo = new ProcessStartInfo(Exe ?? throw new FileNotFoundException("ffmpeg.exe is missing from the app folder."), "-hide_banner -loglevel error " + args)
            { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardError = true }
        };
        p.ErrorDataReceived += (_, e) => { if (e.Data != null && log.Length < 20000) lock (log) log.AppendLine(e.Data); };
        p.Start();
        p.BeginErrorReadLine();
        return p;
    }

    const string Software = "libx264 -preset veryfast -crf 21";
    static readonly string[] Hardware =
    {
        "h264_nvenc -preset p4 -rc vbr -cq 22 -b:v 0",
        "h264_amf -quality balanced -rc cqp -qp_i 20 -qp_p 22",
        "h264_qsv -global_quality 22",
    };

    /// <summary>Uses the graphics card if it really works for this picture size, otherwise the CPU.</summary>
    public static async Task<string> PickEncoder(int w, int h)
    {
        foreach (var e in Hardware)
        {
            using var p = Start($"-f lavfi -i color=s={w & ~1}x{h & ~1}:r=30:d=0.3,format=nv12 -c:v {e} -f null -", new StringBuilder());
            await p.WaitForExitAsync();
            if (p.ExitCode == 0) return e;
        }
        return Software;
    }
}
