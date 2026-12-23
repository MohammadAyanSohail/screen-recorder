using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using Microsoft.Win32;

namespace ScreenRec;

public partial class MainWindow : Window
{
    enum State { Ready, Starting, Recording, Saving }

    const string TitleText = "Screen Recorder";
    readonly Settings _settings = Settings.Load();
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(50) };
    readonly NotesWindow _notes;
    BarWindow? _bar;
    Microphone? _mic;
    Recorder? _recorder;
    State _state = State.Ready;
    CancellationTokenSource? _countdown;
    string? _lastFile;
    double _level;
    long _lastHeard = Environment.TickCount64;
    long _lastMicScan;
    bool _heardEver, _closing;
    IntPtr _handle;

    public bool IsClosing => _closing;

    public MainWindow(bool showPinTip)
    {
        InitializeComponent();
        MaxHeight = SystemParameters.WorkArea.Height; // small or scaled-up screens scroll instead
        PinTip.Visibility = showPinTip ? Visibility.Visible : Visibility.Collapsed;
        PinDoneBtn.Click += (_, _) => PinTip.Visibility = Visibility.Collapsed;
        _notes = new NotesWindow(_settings);
        _timer.Tick += (_, _) => Tick();
        RecordBtn.Click += async (_, _) => await StartAsync();
        NotesBtn.Click += (_, _) => ToggleNotes();
        _notes.IsVisibleChanged += (_, _) => NotesVisibilityChanged();
        OpenNotesBtn.Click += (_, _) => OpenNotes();
        FolderBtn.Click += (_, _) => ChooseFolder();
        PlayBtn.Click += (_, _) => { if (File.Exists(_lastFile)) Process.Start(new ProcessStartInfo(_lastFile) { UseShellExecute = true }); };
        ShowBtn.Click += (_, _) => { if (File.Exists(_lastFile)) Process.Start("explorer.exe", $"/select,\"{_lastFile}\""); };
        MicBox.DropDownOpened += (_, _) => FillMics();
        MicBox.SelectionChanged += (_, _) => OpenMic();
        FolderText.Text = _settings.Folder;
        ContentRendered += async (_, _) => await FirstShown();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _handle = new WindowInteropHelper(this).Handle;
        Privacy.Protect(_handle);
        HwndSource.FromHwnd(_handle).AddHook(OnMessage);
    }

    async Task FirstShown()
    {
        FillScreens();
        FillMics();
        if (_settings.ShowNotes) ShowNotes();
        _timer.Start();
        if (!Ffmpeg.Available) { RecordBtn.IsEnabled = false; MessageBox.Show(this, "ffmpeg.exe is missing from the app folder, so recording is not possible.", TitleText); return; }
        var rescued = await Recorder.RecoverAsync(_settings.Folder);
        if (rescued.Count > 0 && _state == State.Ready) ShowDone(rescued[^1], "A recording that was cut off last time has been rescued:");
    }

    // ---- Setup ----

    void FillScreens()
    {
        var old = (ScreenBox.SelectedItem as MonitorInfo)?.Device;
        var list = Native.Monitors();
        ScreenBox.ItemsSource = list;
        ScreenBox.SelectedItem = list.FirstOrDefault(m => m.Device == old) ?? list[0];
        ScreenPanel.Visibility = list.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
    }

    void FillMics()
    {
        var list = Microphone.List();
        if (MicBox.ItemsSource is List<MicInfo> old && old.SequenceEqual(list)) return;
        string want = (MicBox.SelectedItem as MicInfo)?.Name ?? _settings.Mic;
        MicBox.ItemsSource = list;
        MicBox.SelectedItem = list.FirstOrDefault(m => m.Name == want) ?? list.FirstOrDefault();
    }

    void OpenMic()
    {
        if (_state != State.Ready) return;
        _mic?.Dispose();
        _mic = null;
        _heardEver = false;
        _lastHeard = Environment.TickCount64;
        if (MicBox.SelectedItem is not MicInfo m) return;
        _settings.Mic = m.Name;
        _mic = new Microphone(m.Id);
    }

    void OpenNotes()
    {
        var d = new OpenFileDialog { Title = "Open notes", Filter = "Text files|*.txt;*.md|All files|*.*" };
        if (d.ShowDialog(this) != true) return;
        if (new FileInfo(d.FileName).Length > 2_000_000) { MessageBox.Show(this, "That file is too large to be used as notes.", TitleText); return; }
        _notes.SetText(File.ReadAllText(d.FileName));
        ShowNotes();
    }

    void ChooseFolder()
    {
        var d = new OpenFolderDialog { Title = "Where should recordings be saved?", InitialDirectory = _settings.Folder };
        if (d.ShowDialog(this) == true) FolderText.Text = _settings.Folder = d.FolderName;
    }

    void ShowNotes() => _notes.Show();
    void ToggleNotes() { if (_notes.IsVisible) _notes.Hide(); else ShowNotes(); }
    void NotesVisibilityChanged()
    {
        NotesBtn.Content = _notes.IsVisible ? "Hide notes" : "Show notes";
        _bar?.NotesShown(_notes.IsVisible);
        if (!_closing) _settings.ShowNotes = _notes.IsVisible;
    }

    // ---- Recording ----

    async Task StartAsync()
    {
        if (_state != State.Ready) return;
        FillScreens();
        var monitor = (MonitorInfo)ScreenBox.SelectedItem;
        if (_mic is not { Connected: true } &&
            MessageBox.Show(this, "No microphone is working, so your voice will not be recorded.\n\nRecord without sound?", TitleText, MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;

        _state = State.Starting;
        DonePanel.Visibility = Visibility.Collapsed;
        _settings.Save();
        _notes.SaveNow();
        _bar = new BarWindow();
        _bar.PauseClicked += TogglePause;
        _bar.StopClicked += async () => await StopAsync();
        _bar.NotesClicked += ToggleNotes;
        _bar.NotesShown(_notes.IsVisible);
        _bar.Countdown(3);
        _bar.Show();
        _bar.PlaceOn(monitor);
        _notes.Lock(true);
        if (_notes.Handle == IntPtr.Zero) new WindowInteropHelper(_notes).EnsureHandle();

        if (!Privacy.IsHidden(_bar.Handle) || !Privacy.IsHidden(_notes.Handle))
        {
            Reset();
            MessageBox.Show(this, "This version of Windows cannot hide the notes from the recording. Windows 10 version 2004 or newer is needed.", TitleText);
            return;
        }

        Hide(); // also removes the taskbar button, which would be recorded
        RegisterKeys(true);
        _countdown = new CancellationTokenSource();
        try
        {
            var encoder = Ffmpeg.PickEncoder(monitor.Bounds.Width, monitor.Bounds.Height);
            for (int n = 3; n > 0; n--) { _bar.Countdown(n); await Task.Delay(1000, _countdown.Token); }
            var r = new Recorder(monitor, _mic, _settings.Folder, await encoder);
            r.Failed += m => Dispatcher.BeginInvoke(async () => await StopAsync(m));
            await Task.Run(r.Start);
            _recorder = r;
            _lastHeard = Environment.TickCount64;
            _state = State.Recording;
            Native.SetThreadExecutionState(0x80000003); // keep screen and PC awake
        }
        catch (OperationCanceledException) { Reset(); }
        catch (Exception e) { Reset(); MessageBox.Show(this, "Recording could not start.\n\n" + e.Message, TitleText, MessageBoxButton.OK, MessageBoxImage.Error); }
    }

    void TogglePause()
    {
        if (_state != State.Recording || _recorder == null) return;
        if (_recorder.Paused) _recorder.Resume(); else _recorder.Pause();
        _notes.HoldScroll = _recorder.Paused;
        _notes.Lock(!_recorder.Paused); // notes can be edited during a pause
        _lastHeard = Environment.TickCount64;
        UpdateBar();
    }

    async Task StopAsync(string? problem = null)
    {
        if (_state == State.Starting) { _countdown?.Cancel(); return; }
        if (_state != State.Recording || _recorder == null) return;
        _state = State.Saving;
        _bar!.Finishing();
        try
        {
            string file = await _recorder.StopAsync();
            Reset();
            ShowDone(file, problem == null ? "Saved:" : $"Recording stopped early. {problem} What was recorded is saved:");
        }
        catch (Exception e)
        {
            Reset();
            if (!_closing) MessageBox.Show(this, (problem == null ? "" : problem + "\n\n") + e.Message, TitleText, MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    void Reset()
    {
        RegisterKeys(false);
        Native.SetThreadExecutionState(0x80000000);
        _recorder = null;
        _bar?.Close();
        _bar = null;
        _notes.HoldScroll = false;
        _notes.Lock(false);
        _state = State.Ready;
        if (!_closing) { Show(); Activate(); }
    }

    void ShowDone(string file, string text)
    {
        _lastFile = file;
        DoneText.Text = $"{text}\n{Path.GetFileName(file)}";
        DonePanel.Visibility = Visibility.Visible;
    }

    // ---- Live display ----

    void Tick()
    {
        float peak = _mic?.TakePeak() ?? 0;
        // Decibel scale, so normal speech fills a good part of the bar.
        double shown = peak <= 0 ? 0 : Math.Clamp((20 * Math.Log10(peak) + 55) / 50, 0, 1);
        _level = Math.Max(shown, _level * 0.85);
        if (peak > 0.02) { _lastHeard = Environment.TickCount64; _heardEver = true; }
        bool connected = _mic is { Connected: true };
        double quiet = (Environment.TickCount64 - _lastHeard) / 1000.0;

        if (_state == State.Ready)
        {
            if (_mic == null && Environment.TickCount64 - _lastMicScan > 2000) { _lastMicScan = Environment.TickCount64; FillMics(); } // plugged in later
            Level.Width = LevelTrack.ActualWidth * _level;
            MicHint.Text = !connected && quiet > 2.5 ? "No microphone is working. Plug one in or pick another above, and check Windows Settings > Privacy > Microphone."
                : _heardEver ? "Your microphone is working."
                : quiet > 8 ? "Nothing heard yet. If you are speaking, pick another microphone above."
                : "Say something. The green bar should move.";
        }
        else if (_bar != null)
        {
            _bar.SetLevel(_level);
            if (_state != State.Recording) return;
            UpdateBar();
            _bar.Warn(_mic == null || _recorder!.Paused ? null
                : !connected ? "The microphone stopped working. Trying to reconnect…"
                : quiet > 20 ? "No voice heard for a while. Is your microphone muted?" : null);
        }
    }

    void UpdateBar() { if (_recorder != null) _bar?.Recording(_recorder.Seconds, _recorder.Paused); }

    void RegisterKeys(bool on)
    {
        for (int i = 0; i < 3; i++)
            if (on) Native.RegisterHotKey(_handle, i + 1, 0x4006, 0x78 + i); else Native.UnregisterHotKey(_handle, i + 1);
    }

    IntPtr OnMessage(IntPtr h, int msg, IntPtr w, IntPtr l, ref bool handled)
    {
        if (msg == 0x312)
        {
            handled = true;
            if (w == 1) TogglePause();
            else if (w == 2) _ = StopAsync();
            else if (w == 3) ToggleNotes();
        }
        return IntPtr.Zero;
    }

    protected override async void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (_closing || _state != State.Ready)
        {
            // Closed (e.g. by Windows) mid-recording: save first, then exit.
            if (!_closing) { e.Cancel = true; _closing = true; await StopAsync(); _ = Dispatcher.BeginInvoke(Close); }
            return;
        }
        _closing = true;
    }

    protected override void OnClosed(EventArgs e)
    {
        _closing = true;
        _timer.Stop();
        _notes.SaveNow();
        _settings.Save();
        _mic?.Dispose();
        base.OnClosed(e);
        Application.Current.Shutdown();
    }
}
