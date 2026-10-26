using System.Windows.Threading;
using NewStart.Services;

namespace NewStart.Interop
{
    /// <summary>
    /// Puts a taskbar the menu raised back beneath a full-screen window once that window is in
    /// front again.
    /// <para>
    /// Checking once, the moment the menu hid, was not enough: the full-screen app often takes the
    /// foreground back a beat later — after a click on it, an Alt+Tab, or the shell settling — and
    /// by then nobody was looking. The taskbar stayed over the game or video until it was clicked
    /// and the app clicked again. This watches the foreground for a while after the menu closes
    /// instead, and lowers the taskbar under whichever full-screen window on its display comes up.
    /// </para>
    /// <para>
    /// Must be used from a thread with a message pump: the WinEvent arrives on it.
    /// </para>
    /// </summary>
    internal sealed class FullScreenTaskbarGuard : IDisposable
    {
        /// <summary>How long after closing a full-screen window coming back still counts.</summary>
        private static readonly TimeSpan WatchFor = TimeSpan.FromSeconds(15);

        private readonly NativeMethods.WinEventProc _proc;
        private readonly DispatcherTimer            _expiry;
        private readonly DispatcherTimer            _settle;

        private IntPtr _hook;
        private IntPtr _taskbar;

        public FullScreenTaskbarGuard()
        {
            // Rooted so the GC cannot collect the delegate while the OS still holds the pointer.
            _proc = OnForegroundChanged;

            _expiry = new DispatcherTimer { Interval = WatchFor };
            _expiry.Tick += (_, _) => Disarm();

            // The foreground event can fire before the window has finished coming back up; one more
            // look shortly afterwards catches the shell re-raising the taskbar as it settles.
            _settle = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(250) };
            _settle.Tick += (_, _) =>
            {
                _settle.Stop();
                Check(NativeMethods.GetForegroundWindow());
            };
        }

        /// <summary>Starts watching on behalf of <paramref name="taskbar"/>, which the menu lifted to the top.</summary>
        public void Arm(IntPtr taskbar)
        {
            if (taskbar == IntPtr.Zero) return;

            _taskbar = taskbar;

            if (_hook == IntPtr.Zero)
                _hook = NativeMethods.SetWinEventHook(
                    NativeMethods.EVENT_SYSTEM_FOREGROUND, NativeMethods.EVENT_SYSTEM_FOREGROUND,
                    IntPtr.Zero, _proc, 0, 0,
                    NativeMethods.WINEVENT_OUTOFCONTEXT | NativeMethods.WINEVENT_SKIPOWNPROCESS);

            _expiry.Stop();
            _expiry.Start();

            // It may be back in front already.
            Check(NativeMethods.GetForegroundWindow());
            _settle.Stop();
            _settle.Start();
        }

        /// <summary>Stops watching: the menu is opening again, or the time is up.</summary>
        public void Disarm()
        {
            _expiry.Stop();
            _settle.Stop();
            _taskbar = IntPtr.Zero;

            if (_hook != IntPtr.Zero)
            {
                NativeMethods.UnhookWinEvent(_hook);
                _hook = IntPtr.Zero;
            }
        }

        private void OnForegroundChanged(IntPtr hook, uint eventType, IntPtr hwnd,
                                         int idObject, int idChild, uint thread, uint time)
        {
            if (idObject != NativeMethods.OBJID_WINDOW) return;

            Check(hwnd);
            _settle.Stop();
            _settle.Start();
        }

        private void Check(IntPtr foreground)
        {
            if (_taskbar == IntPtr.Zero || foreground == IntPtr.Zero) return;

            IntPtr monitor = NativeMethods.MonitorFromWindow(_taskbar, NativeMethods.MONITOR_DEFAULTTONEAREST);
            if (!IsFullScreen(foreground, monitor)) return;

            Taskbar.Lower(_taskbar, foreground);
            LogService.Debug($"Taskbar tucked back under the full-screen window {NativeMethods.DescribeForegroundWindow()}.");
        }

        /// <summary>
        /// True when <paramref name="hwnd"/> covers the whole of <paramref name="monitor"/> and is
        /// an app's window, not the desktop or the shell's own.
        /// </summary>
        public static bool IsFullScreen(IntPtr hwnd, IntPtr monitor)
        {
            if (hwnd == IntPtr.Zero || monitor == IntPtr.Zero || !NativeMethods.IsWindowVisible(hwnd)) return false;

            string cls = NativeMethods.GetWindowClass(hwnd);
            if (cls is "Progman" or "WorkerW" or NativeMethods.ShellTrayClass or NativeMethods.ShellSecondaryTrayClass)
                return false;

            if (NativeMethods.MonitorFromWindow(hwnd, NativeMethods.MONITOR_DEFAULTTONEAREST) != monitor) return false;

            var info = new NativeMethods.MONITORINFO
            {
                cbSize = System.Runtime.InteropServices.Marshal.SizeOf<NativeMethods.MONITORINFO>()
            };
            if (!NativeMethods.GetMonitorInfo(monitor, ref info) || !NativeMethods.GetWindowRect(hwnd, out var r))
                return false;

            var m = info.rcMonitor;
            return r.Left <= m.Left && r.Top <= m.Top && r.Right >= m.Right && r.Bottom >= m.Bottom;
        }

        public void Dispose() => Disarm();
    }
}
