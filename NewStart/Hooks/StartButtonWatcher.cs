using System.Collections.Concurrent;
using System.Diagnostics;
using System.Windows.Threading;
using NewStart.Interop;
using NewStart.Services;

namespace NewStart.Hooks
{
    /// <summary>
    /// Catches the shell's own Start menu opening — which is what a click on the taskbar's Start
    /// button does, below the level a keyboard hook can see — puts it away, and asks for ours
    /// instead.
    /// <para>
    /// Windows 11 does not create or show that window on each click: it is built once and then
    /// cloaked and uncloaked in DWM, so the uncloak event is the one that actually fires.
    /// Foreground and show are watched too, because the very first open of a session (and Windows
    /// 10) do go through them.
    /// </para>
    /// <para>
    /// The hook is deliberately narrow: it only ever acts on a window whose class and owning
    /// process both match StartMenuExperienceHost, so nothing else can be hidden by mistake.
    /// </para>
    /// </summary>
    internal sealed class StartButtonWatcher : IDisposable
    {
        /// <summary>One click can raise several of the events we watch; collapse them.</summary>
        private const long DebounceMs = 400;

        /// <summary>
        /// How soon after we answer a request a close from the shell is read as the shell's own
        /// doing rather than the user's. The shell sometimes puts its menu away by itself once our
        /// window has the foreground, and that must not close the menu it has just opened.
        /// </summary>
        private const long CloseGraceMs = 600;

        private readonly NativeMethods.WinEventProc _proc;
        private readonly ConcurrentDictionary<uint, bool> _processIsStartHost = new();
        private readonly List<IntPtr> _hooks = new();

        private readonly Dispatcher      _dispatcher = Dispatcher.CurrentDispatcher;
        private readonly DispatcherTimer _reHideTimer;

        private IntPtr _pendingHwnd  = IntPtr.Zero;
        private int    _reHideTries;
        private long   _lastRequestTicks;
        private long   _suspendedUntil;

        /// <summary>
        /// Every window this watcher has taken WS_VISIBLE from and not yet given back.
        /// <para>
        /// A single slot was not enough. Opening Start on this build uncloaks two windows, one from
        /// StartMenuExperienceHost and one from SearchHost, and both are suppressed; remembering
        /// only the last of them left the other hidden for the rest of the logon session. The shell
        /// would still open Start onto that window — uncloak it, hand it the foreground — and it
        /// would paint nothing, which is indistinguishable, from the desk, from Start being dead.
        /// </para>
        /// </summary>
        private readonly HashSet<IntPtr> _suppressed = new();

        /// <summary>
        /// Every shell Start window seen this run, suppressed or not. EnumWindows cannot find these
        /// at all — they are immersive windows of an app the system suspends, left out of the
        /// classic enumeration — so watching the events go past is the only way to learn a handle.
        /// </summary>
        private readonly HashSet<IntPtr> _known = new();

        /// <summary>Raised on the UI thread — the hook is installed out-of-context on it.</summary>
        public event EventHandler? StartRequested;

        /// <summary>
        /// Raised when the user's click on the taskbar's Start button closes a Start window we are
        /// holding hidden — the one trace that half of the shell's toggle leaves behind.
        /// <para>
        /// Raised only for a click. The shell closes that window for its own reasons too, often in
        /// answer to something the user did inside our menu, and those must not reach the menu as
        /// a request to toggle it.
        /// </para>
        /// </summary>
        public event EventHandler? ShellStartClosed;

        public StartButtonWatcher()
        {
            _proc = OnWinEvent;

            // The shell often re-shows its window a beat after we hide it, as the click it is still
            // processing finishes. A couple of follow-up passes settle that without a busy loop.
            _reHideTimer = new DispatcherTimer(DispatcherPriority.Send, _dispatcher)
            {
                Interval = TimeSpan.FromMilliseconds(60)
            };
            _reHideTimer.Tick += ReHide_Tick;
        }

        public bool IsInstalled => _hooks.Count > 0;

        /// <summary>
        /// Stands down for a moment so the shell's own Start menu can open and stay open — what
        /// the menu's "Windows Start" button asks for. Without this the watcher would hide the
        /// very window the user just asked to see.
        /// </summary>
        public void Suspend(TimeSpan window)
        {
            _suspendedUntil = Environment.TickCount64 + (long)window.TotalMilliseconds;

            _reHideTimer.Stop();
            _pendingHwnd = IntPtr.Zero;

            // Standing down while still holding the shell's windows would be the same as not
            // standing down at all: Start would open, and nothing would appear.
            ReleaseHiddenWindows();

            LogService.Debug($"Start button watcher suspended for {window.TotalMilliseconds:F0}ms.");
        }

        /// <summary>
        /// Gives the shell back every window we took from it.
        /// <para>
        /// Hiding one of those windows clears WS_VISIBLE on it, and the shell keeps and reuses the
        /// same windows rather than building new ones per opening. Left hidden, the shell's own
        /// Start menu still opens and still takes the foreground — it simply paints nothing, which
        /// looks exactly like the request to open it never arriving, and stays that way for the
        /// rest of the logon session.
        /// </para>
        /// <para>
        /// Shown without activation, so whatever asks for Start next is what brings it forward, and
        /// called on shutdown too: leaving the desktop with a Start menu that can never be seen
        /// again would outlive this process by as long as the shell does.
        /// </para>
        /// </summary>
        public void ReleaseHiddenWindows()
        {
            if (_suppressed.Count == 0) return;

            foreach (var hwnd in _suppressed)
            {
                NativeMethods.ShowWindow(hwnd, NativeMethods.SW_SHOWNA);
                LogService.Debug($"Gave the shell back window 0x{hwnd:X}.");
            }

            _suppressed.Clear();
            ShellStartWindows.Forget();
        }

        /// <summary>
        /// Brings an already-open shell Start menu forward, and says whether there was one.
        /// <para>
        /// Asking the shell to open Start is a toggle, so it cannot be used blind. One state makes
        /// that matter: we hid the window while the shell still believed its menu was open, and
        /// handing it back leaves it visible and uncloaked — open in every sense but the
        /// foreground. Toggling from there would close it, and the user would have asked for the
        /// built-in menu twice to see it once.
        /// </para>
        /// </summary>
        public bool TryFocusOpenShellStart()
        {
            foreach (var hwnd in _known)
            {
                if (!NativeMethods.IsWindow(hwnd))        continue;
                if (!NativeMethods.IsWindowShowing(hwnd)) continue;

                NativeMethods.ForceForeground(hwnd);
                return true;
            }

            return false;
        }

        /// <summary>Must be called from a thread with a message pump; events arrive on that thread.</summary>
        public void Install()
        {
            if (IsInstalled) return;

            Hook(NativeMethods.EVENT_SYSTEM_FOREGROUND);
            Hook(NativeMethods.EVENT_OBJECT_SHOW);
            Hook(NativeMethods.EVENT_OBJECT_UNCLOAKED);
            Hook(NativeMethods.EVENT_OBJECT_CLOAKED);

            if (!IsInstalled)
                throw new InvalidOperationException("SetWinEventHook failed for every Start menu event.");
        }

        private void Hook(uint eventId)
        {
            // One hook per event rather than one spanning range: the events in between
            // (location and name changes above all) fire constantly for every window on the desktop.
            var handle = NativeMethods.SetWinEventHook(
                eventId, eventId, IntPtr.Zero, _proc, 0, 0,
                NativeMethods.WINEVENT_OUTOFCONTEXT | NativeMethods.WINEVENT_SKIPOWNPROCESS);

            if (handle != IntPtr.Zero) _hooks.Add(handle);
        }

        public void Uninstall()
        {
            _reHideTimer.Stop();
            _pendingHwnd = IntPtr.Zero;

            ReleaseHiddenWindows();

            foreach (var handle in _hooks) NativeMethods.UnhookWinEvent(handle);
            _hooks.Clear();
        }

        private void OnWinEvent(IntPtr hook, uint eventType, IntPtr hwnd,
                                int idObject, int idChild, uint thread, uint time)
        {
            if (hwnd == IntPtr.Zero || idObject != NativeMethods.OBJID_WINDOW) return;
            if (Environment.TickCount64 < _suspendedUntil) return;

            // Class check first: it rejects essentially every event for the price of one call.
            if (!NativeMethods.GetWindowClass(hwnd).Equals(ShellStartWindows.WindowClass, StringComparison.Ordinal)) return;
            if (!IsNewStart(hwnd)) return;

            // Recorded before the showing test, because a handle is worth having whatever state the
            // window is in: it is the only route back to a window we may have to un-hide later.
            _known.Add(hwnd);

            if (eventType == NativeMethods.EVENT_OBJECT_CLOAKED)
            {
                NoteShellClosedItsMenu(hwnd);
                return;
            }

            if (!NativeMethods.IsWindowShowing(hwnd)) return;

            Suppress(hwnd);

            _pendingHwnd = hwnd;
            _reHideTries = 0;
            _reHideTimer.Start();

            // Foreground, show and uncloak can all land for a single click. Opening once per click
            // matters because the second call would arrive while our own window is coming up and
            // read as a toggle.
            long now = Environment.TickCount64;
            if (now - _lastRequestTicks < DebounceMs) return;

            _lastRequestTicks = now;
            StartRequested?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>
        /// Reads the shell putting away a menu we are holding hidden as the click that asked for it.
        /// <para>
        /// The shell's Start button is a toggle and the shell keeps the state for it. Taking its
        /// window away does not tell it anything, so while our menu is up the shell goes on holding
        /// "open" for a window nobody can see. The user's next click therefore lands on the closing
        /// half of that toggle: the shell cloaks the hidden window and stops. No show, no uncloak,
        /// no foreground change — the click leaves no other trace, which is why it reached neither
        /// this watcher nor the log, and why it read as a click that did nothing.
        /// </para>
        /// <para>
        /// Where the pointer is decides whether this is heard at all. The shell also closes that
        /// window for reasons of its own — clicking a folder or All apps inside our menu is enough
        /// to prompt it — and acting on those would close the menu under the hand of someone who
        /// was using it. A pointer on a taskbar is what separates the two.
        /// </para>
        /// </summary>
        private void NoteShellClosedItsMenu(IntPtr hwnd)
        {
            if (!_suppressed.Contains(hwnd)) return;

            // Both the Start and the Search window cloak together, and the shell sometimes closes
            // its menu by itself moments after ours takes the foreground. One timer covers both:
            // the first cloak of a burst is the only one heard, and none is heard at all until the
            // menu we opened has had time to settle.
            long now = Environment.TickCount64;
            if (now - _lastRequestTicks < CloseGraceMs) return;

            // The cloak alone does not say who asked, and most of the time it is not the user at
            // all: clicking anything inside our own menu — a folder, All apps — is enough to make
            // the shell put away the window it still thinks is open. Only a pointer resting on a
            // taskbar at this instant makes it a press of the Start button.
            if (!Taskbar.ContainsCursor())
            {
                LogService.Debug($"Shell closed the Start window we were holding (0x{hwnd:X}); " +
                                 "not a taskbar click, so nothing to do.");
                return;
            }

            _lastRequestTicks = now;

            LogService.Debug($"Shell closed the Start window we were holding (0x{hwnd:X}).");
            ShellStartClosed?.Invoke(this, EventArgs.Empty);
        }

        private void ReHide_Tick(object? sender, EventArgs e)
        {
            if (_pendingHwnd == IntPtr.Zero || ++_reHideTries > 5)
            {
                _reHideTimer.Stop();
                _pendingHwnd = IntPtr.Zero;
                return;
            }

            if (NativeMethods.IsWindowShowing(_pendingHwnd)) Suppress(_pendingHwnd);
        }

        /// <summary>
        /// Hides rather than closes: the shell owns that window and rebuilds it lazily, so asking
        /// it to go away for good is both slower and easier to get wrong than putting it back in
        /// the state it spends most of its life in.
        /// </summary>
        private void Suppress(IntPtr hwnd)
        {
            NativeMethods.ShowWindow(hwnd, NativeMethods.SW_HIDE);

            // Written out the moment it is taken rather than on the way down: a crash or a kill
            // never reaches the code that gives it back, and the next run reads this to repair it.
            if (_suppressed.Add(hwnd)) ShellStartWindows.Remember(_suppressed);
        }

        /// <summary>
        /// Describes every window the shell could be showing Start in, for the log. Whether the
        /// menu never opened, opened but stayed cloaked, opened while still hidden by us, or opened
        /// somewhere off the screen are four different faults that look identical to someone
        /// watching the desktop.
        /// <para>
        /// Drawn from the handles the event hooks have seen rather than from EnumWindows, which
        /// never returns these windows at all. Reporting "none exists" for a window that plainly
        /// did exist is what kept this fault hidden.
        /// </para>
        /// </summary>
        public string DescribeShellWindows()
        {
            var found = new List<string>();

            foreach (var hwnd in _known)
            {
                if (!NativeMethods.IsWindow(hwnd)) continue;

                NativeMethods.GetWindowRect(hwnd, out var rect);

                bool cloaked = NativeMethods.DwmGetWindowAttribute(
                    hwnd, NativeMethods.DWMWA_CLOAKED, out int cloak, sizeof(int)) == 0 && cloak != 0;

                found.Add($"0x{hwnd:X} visible={NativeMethods.IsWindowVisible(hwnd)} cloaked={cloaked} " +
                          $"heldByUs={_suppressed.Contains(hwnd)} " +
                          $"rect=({rect.Left},{rect.Top})-({rect.Right},{rect.Bottom})");
            }

            return found.Count == 0 ? "none seen yet" : string.Join("; ", found);
        }

        private bool IsNewStart(IntPtr hwnd)
        {
            NativeMethods.GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid == 0) return false;

            return _processIsStartHost.GetOrAdd(pid, static id =>
            {
                try
                {
                    using var process = Process.GetProcessById((int)id);
                    return ShellStartWindows.IsHostProcess(process.ProcessName);
                }
                catch { return false; }
            });
        }

        public void Dispose() => Uninstall();
    }
}
