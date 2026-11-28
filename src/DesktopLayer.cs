using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace PebbleNotes;

/// <summary>
/// Puts a window on the desktop layer: behind every normal window, never taking focus unless it's
/// allowed to (a note being written on), and still showing after Win+D.
///
/// The window is owned by the desktop window (Progman), so Windows always keeps it above the
/// wallpaper, and any attempt to bring it forward is turned into "go to the bottom".
/// </summary>
static class DesktopLayer
{
    const int GWLP_HWNDPARENT = -8, WM_WINDOWPOSCHANGING = 0x46;
    const long WS_EX_NOACTIVATE = 0x8000000;
    const uint SWP_NOSIZE = 0x1, SWP_NOMOVE = 0x2, SWP_NOZORDER = 0x4, SWP_NOACTIVATE = 0x10;
    static readonly IntPtr HWND_BOTTOM = new(1), HWND_TOPMOST = new(-1);

    [StructLayout(LayoutKind.Sequential)]
    struct WINDOWPOS { public IntPtr hwnd, hwndInsertAfter; public int x, y, cx, cy; public uint flags; }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindow(string? className, string? title);
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] static extern bool AttachThreadInput(uint attach, uint to, bool on);

    /// <summary>The desktop window that owns ours (Explorer makes a new one if it restarts).</summary>
    public static IntPtr Desktop => FindWindow("Progman", null);

    /// <param name="focusable">It can take the keyboard (a sticky note being written on); it still stays down on the desktop.</param>
    public static void Attach(Window window, bool focusable = false)
    {
        IntPtr mine = IntPtr.Zero;
        window.SourceInitialized += (_, _) =>
        {
            var hwnd = mine = new WindowInteropHelper(window).Handle;
            long ex = Native.GetWindowLongPtr(hwnd, Native.GWL_EXSTYLE).ToInt64();
            ex = (ex | Native.WS_EX_TOOLWINDOW | (focusable ? 0 : WS_EX_NOACTIVATE)) & ~Native.WS_EX_APPWINDOW;
            Native.SetWindowLongPtr(hwnd, Native.GWL_EXSTYLE, new IntPtr(ex));

            var desktop = Desktop;
            if (desktop != IntPtr.Zero) Native.SetWindowLongPtr(hwnd, GWLP_HWNDPARENT, desktop);

            lock (Ours) Ours.Add(hwnd);
            HwndSource.FromHwnd(hwnd).AddHook(StayAtBottom);
        };
        // Forget windows that are gone
        window.Closed += (_, _) => { lock (Ours) { Ours.Remove(mine); Raised.Remove(mine); } };
        window.IsVisibleChanged += (_, _) => { if (window.IsVisible) SendToBack(window); };
    }

    // The desktop-layer windows; one may be placed just under another
    static readonly HashSet<IntPtr> Ours = new();

    /// <summary>To the bottom of the stack: each window sent goes under the one sent before it.</summary>
    public static void SendToBack(Window window)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd != IntPtr.Zero) Native.SetWindowPos(hwnd, HWND_BOTTOM, 0, 0, 0, 0, SWP_NOSIZE | SWP_NOMOVE | SWP_NOACTIVATE);
    }

    // Desktop-layer windows allowed in front for now (a note being dragged)
    static readonly HashSet<IntPtr> Raised = new();

    /// <summary>
    /// Brings a desktop window in front of the app windows, without taking focus, e.g. a note while
    /// it's being dragged, so it doesn't disappear under a window. Lower puts it back.
    /// </summary>
    public static void Raise(Window window)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero) return;
        bool added;
        lock (Ours) added = Raised.Add(hwnd);
        bool onTop = (Native.GetWindowLongPtr(hwnd, Native.GWL_EXSTYLE).ToInt64() & 0x8) != 0; // WS_EX_TOPMOST
        if (!added && onTop && AboveForeground(hwnd)) return; // already up
        // While owned by the desktop, Windows keeps it down with the desktop (bringing it to the top
        // "succeeds" but nothing moves), so let go of the desktop first, then go always-on-top
        Native.SetWindowLongPtr(hwnd, GWLP_HWNDPARENT, IntPtr.Zero);
        Native.SetWindowPos(hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOSIZE | SWP_NOMOVE | SWP_NOACTIVATE);
        if (AboveForeground(hwnd)) return;

        // Windows only lets a program move a window to the top while it may take the foreground
        // (roughly: it got the user's last click or key). When it may not, the call above quietly
        // does nothing. The standard way round it: briefly share input with the app in front, which
        // grants the permission, move the window, then stop sharing straight away.
        // At most once every 2 seconds, so a stubborn case can't hammer the app in front
        if (DateTime.Now - _lastWorkaround < TimeSpan.FromSeconds(2)) return;
        _lastWorkaround = DateTime.Now;
        var fg = Native.GetForegroundWindow();
        uint fgThread = Native.GetWindowThreadProcessId(fg, out _), me = GetCurrentThreadId();
        bool attached = fgThread != 0 && fgThread != me && AttachThreadInput(me, fgThread, true);
        try { Native.SetWindowPos(hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOSIZE | SWP_NOMOVE | SWP_NOACTIVATE); }
        finally { if (attached) AttachThreadInput(me, fgThread, false); }
    }

    static DateTime _lastWorkaround;

    /// <summary>Whether the window is now above the app in front (it's always-on-top and the foreground window isn't over it).</summary>
    static bool AboveForeground(IntPtr hwnd)
    {
        if ((Native.GetWindowLongPtr(hwnd, Native.GWL_EXSTYLE).ToInt64() & 0x8) == 0) return false; // not WS_EX_TOPMOST
        var fg = Native.GetForegroundWindow();
        if (fg == IntPtr.Zero || fg == hwnd) return true;
        for (var h = Native.GetWindow(hwnd, 3); h != IntPtr.Zero; h = Native.GetWindow(h, 3)) // GW_HWNDPREV: upwards
            if (h == fg) return false;
        return true;
    }

    public static bool IsRaised(Window window)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        lock (Ours) return Raised.Contains(hwnd);
    }

    public static void Lower(Window window)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        bool was;
        lock (Ours) was = Raised.Remove(hwnd);
        if (!was) return;
        SendToBack(window); // going to the bottom also drops always-on-top
        var desktop = Desktop;
        if (desktop != IntPtr.Zero) Native.SetWindowLongPtr(hwnd, GWLP_HWNDPARENT, desktop);
        SendToBack(window);
    }

    /// <summary>Puts a desktop window back if something minimised it (Windows has no way to restore a window it can't see).</summary>
    public static void Unminimize(Window window)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd != IntPtr.Zero && Native.IsIconic(hwnd)) Native.ShowWindow(hwnd, 4); // SW_SHOWNOACTIVATE
    }

    static IntPtr StayAtBottom(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_WINDOWPOSCHANGING)
        {
            var pos = Marshal.PtrToStructure<WINDOWPOS>(lParam);
            bool underOurs, raised;
            lock (Ours) { underOurs = Ours.Contains(pos.hwndInsertAfter); raised = Raised.Contains(hwnd); }
            if ((pos.flags & SWP_NOZORDER) == 0 && pos.hwndInsertAfter != HWND_BOTTOM && !underOurs && !raised)
            {
                pos.hwndInsertAfter = HWND_BOTTOM;
                Marshal.StructureToPtr(pos, lParam, false);
            }
        }
        return IntPtr.Zero;
    }
}
