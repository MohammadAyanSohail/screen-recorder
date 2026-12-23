using System.Windows;

namespace ScreenRec;

public partial class App : Application
{
    Mutex? _single;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        _single = new Mutex(true, "ScreenRec.SingleInstance", out bool first);
        if (!first) { MessageBox.Show("The Screen Recorder is already open.", "Screen Recorder"); Shutdown(); return; }
        Privacy.ProtectAllWindowsOnThisThread(); // before any window exists
        DispatcherUnhandledException += (_, a) => { a.Handled = true; MessageBox.Show(a.Exception.Message, "Screen Recorder – something went wrong"); };
        MainWindow = new MainWindow(showPinTip: e.Args.Contains("--pin-tip"));
        MainWindow.Show();
    }
}
