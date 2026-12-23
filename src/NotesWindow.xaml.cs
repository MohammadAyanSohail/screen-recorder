using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace ScreenRec;

public partial class NotesWindow : FloatingWindow
{
    readonly Settings _settings;
    readonly DispatcherTimer _save = new() { Interval = TimeSpan.FromSeconds(1) };
    bool _scrolling, _locked;
    double _offset;
    TimeSpan _last;
    ScrollViewer? _viewer;

    /// <summary>Holds auto-scroll in place while the recording is paused.</summary>
    public bool HoldScroll { get; set; }

    internal NotesWindow(Settings settings)
    {
        _settings = settings;
        InitializeComponent();
        DragWith(Header);
        Editor.Text = Settings.LoadNotes() ?? "";
        Editor.FontSize = settings.NotesFont;
        Fade.Value = 1 - settings.NotesOpacity;
        UpdateHint();
        _save.Tick += (_, _) => SaveNow();
        Editor.TextChanged += (_, _) => { UpdateHint(); _save.Stop(); _save.Start(); };
        CloseBtn.Click += (_, _) => Hide();
        ScrollBtn.Click += (_, _) => SetScrolling(!_scrolling);
        SlowerBtn.Click += (_, _) => _settings.ScrollSpeed = Math.Max(8, _settings.ScrollSpeed / 1.25);
        FasterBtn.Click += (_, _) => _settings.ScrollSpeed = Math.Min(300, _settings.ScrollSpeed * 1.25);
        SmallerBtn.Click += (_, _) => Editor.FontSize = _settings.NotesFont = Math.Max(12, Editor.FontSize - 2);
        BiggerBtn.Click += (_, _) => Editor.FontSize = _settings.NotesFont = Math.Min(72, Editor.FontSize + 2);
        Fade.ValueChanged += (_, _) => { _settings.NotesOpacity = 1 - Fade.Value; Native.SetOpacity(Handle, _settings.NotesOpacity); };
        Grip.DragDelta += (_, e) => { Width = Math.Max(MinWidth, ActualWidth + e.HorizontalChange); Height = Math.Max(MinHeight, ActualHeight + e.VerticalChange); };
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        Native.SetOpacity(Handle, _settings.NotesOpacity);
        // Restore position only if the title bar would land on a connected screen.
        if (_settings.NotesRect is { Length: 4 } r && Native.Monitors().Any(m => r[0] + 100 < m.Bounds.Right && r[0] + 100 > m.Bounds.Left && r[1] >= m.Bounds.Top && r[1] + 60 < m.Bounds.Bottom))
            Native.SetWindowPos(Handle, IntPtr.Zero, r[0], r[1], r[2], r[3], 0x14);
        else
        {
            // Beside the main window, so the Start button is never covered.
            Left = Math.Max(10, SystemParameters.PrimaryScreenWidth / 2 - 255 - Width);
            Top = Math.Max(10, (SystemParameters.PrimaryScreenHeight - Height) / 2);
        }
    }

    /// <summary>While recording the notes are for reading only, so touching them never takes focus from your app.</summary>
    public void Lock(bool locked)
    {
        _locked = locked;
        NoActivate = locked;
        Editor.IsReadOnly = locked;
        Editor.Focusable = !locked;
        Editor.Cursor = locked ? System.Windows.Input.Cursors.Arrow : null;
        Editor.ContextMenu = locked ? new ContextMenu { Visibility = Visibility.Collapsed } : null;
        if (!locked) Editor.ClearValue(ContextMenuProperty);
        UpdateHint();
    }

    void UpdateHint() => Hint.Visibility = Editor.Text.Length == 0 && !_locked ? Visibility.Visible : Visibility.Collapsed;

    void SetScrolling(bool on)
    {
        if (on == _scrolling) return;
        _scrolling = on;
        ScrollBtn.Content = on ? "❚❚ Auto-scroll" : "▶ Auto-scroll";
        _viewer ??= Editor.Template.FindName("PART_ContentHost", Editor) as ScrollViewer;
        if (on)
        {
            _last = TimeSpan.Zero;
            if (_viewer != null && _viewer.VerticalOffset >= _viewer.ScrollableHeight - 1) _viewer.ScrollToTop();
            _offset = -1;
            CompositionTarget.Rendering += Step;
        }
        else CompositionTarget.Rendering -= Step;
    }

    void Step(object? sender, EventArgs e)
    {
        var now = ((RenderingEventArgs)e).RenderingTime;
        double dt = _last == TimeSpan.Zero ? 0 : (now - _last).TotalSeconds;
        _last = now;
        if (HoldScroll || !IsVisible || _viewer == null || dt == 0) return;
        if (_offset < 0 || Math.Abs(_offset - _viewer.VerticalOffset) > 3) _offset = _viewer.VerticalOffset; // you scrolled by hand
        _offset += dt * _settings.ScrollSpeed;
        _viewer.ScrollToVerticalOffset(_offset);
        if (_offset >= _viewer.ScrollableHeight) SetScrolling(false);
    }

    public void SaveNow()
    {
        _save.Stop();
        Settings.SaveNotes(Editor.Text);
        if (Handle != IntPtr.Zero && Native.GetWindowRect(Handle, out var r)) _settings.NotesRect = new[] { r.Left, r.Top, r.Width, r.Height };
    }

    /// <summary>Alt+F4 only hides the notes; a closed window could not be shown again.</summary>
    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        base.OnClosing(e);
        if (Application.Current?.MainWindow is not MainWindow { IsClosing: false }) return;
        e.Cancel = true;
        Hide();
    }

    public void SetText(string text) => Editor.Text = text;
}
