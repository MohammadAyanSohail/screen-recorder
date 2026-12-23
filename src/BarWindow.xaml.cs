using System.Windows;
using System.Windows.Media;

namespace ScreenRec;

public partial class BarWindow : FloatingWindow
{
    static readonly Brush Red = new SolidColorBrush(Color.FromRgb(0xE5, 0x48, 0x4D)), Amber = new SolidColorBrush(Color.FromRgb(0xFF, 0xC4, 0x6B));
    public event Action? PauseClicked, StopClicked, NotesClicked;

    public BarWindow()
    {
        InitializeComponent();
        NoActivate = true;
        DragWith(Handle_);
        foreach (var b in new[] { PauseBtn, StopBtn, NotesBtn }) b.Focusable = false;
        PauseBtn.Click += (_, _) => PauseClicked?.Invoke();
        StopBtn.Click += (_, _) => StopClicked?.Invoke();
        NotesBtn.Click += (_, _) => NotesClicked?.Invoke();
    }

    internal void PlaceOn(MonitorInfo m)
    {
        Native.GetWindowRect(Handle, out var r);
        Native.SetWindowPos(Handle, IntPtr.Zero, m.Bounds.Left + (m.Bounds.Width - r.Width) / 2, m.Bounds.Top + 14, 0, 0, 0x15);
    }

    public void Countdown(int n) { Set("Starting in", n.ToString(), Amber); PauseBtn.IsEnabled = false; StopBtn.Content = "Cancel"; }
    public void Finishing() { Set("Saving…", "", Amber); PauseBtn.IsEnabled = StopBtn.IsEnabled = false; }

    public void Recording(double seconds, bool paused)
    {
        var t = TimeSpan.FromSeconds(seconds);
        Set(paused ? "Paused" : "Recording", t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"mm\:ss"), paused ? Amber : Red);
        PauseBtn.IsEnabled = true;
        PauseBtn.Content = paused ? "Resume" : "Pause";
        StopBtn.Content = "Stop";
    }

    void Set(string status, string clock, Brush dot) { Status.Text = status; Clock.Text = clock; Dot.Fill = dot; }
    public void SetLevel(double fraction) => Level.Width = 54 * fraction;
    public void NotesShown(bool shown) => NotesBtn.Content = shown ? "Hide notes" : "Show notes";
    public void Warn(string? text) { Warning.Text = text; Warning.Visibility = text == null ? Visibility.Collapsed : Visibility.Visible; }
}
