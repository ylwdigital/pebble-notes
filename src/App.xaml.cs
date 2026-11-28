using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;

namespace PebbleNotes;

public partial class App : Application
{
    Mutex? _single;
    HwndSource? _watcher;
    readonly DispatcherTimer _guard = new() { Interval = TimeSpan.FromSeconds(2) };
    readonly DispatcherTimer _explorerBack = new() { Interval = TimeSpan.FromMilliseconds(1500) };

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // One copy at a time
        _single = new Mutex(true, "PebbleNotes.SingleInstance", out bool first);
        if (!first) { Shutdown(); return; }

        StickyNotes.Start();

        // When Explorer restarts (or starts late at sign-in) it sends every top-level window
        // "TaskbarCreated". The desktop the notes belonged to is gone then, so they're made again.
        // A hidden window of our own listens for it, since the notes themselves may already be gone.
        uint taskbarCreated = Native.RegisterWindowMessage("TaskbarCreated");
        _watcher = new HwndSource(new HwndSourceParameters("Pebble Notes watcher") { Width = 0, Height = 0, WindowStyle = 0 });
        _watcher.AddHook((IntPtr h, int msg, IntPtr wParam, IntPtr lParam, ref bool handled) =>
        {
            if (msg == taskbarCreated) { _explorerBack.Stop(); _explorerBack.Start(); }
            return IntPtr.Zero;
        });
        // Give the new desktop a moment to settle before moving onto it
        _explorerBack.Tick += (_, _) => { _explorerBack.Stop(); StickyNotes.Rebuild(); };

        // Every couple of seconds: put the notes back if something minimised them
        _guard.Tick += (_, _) => StickyNotes.KeepShowing();
        _guard.Start();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _watcher?.Dispose();
        _single?.Dispose();
        base.OnExit(e);
    }
}
