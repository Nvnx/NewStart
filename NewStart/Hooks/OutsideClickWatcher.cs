using System.Runtime.InteropServices;
using System.Windows.Threading;
using NewStart.Interop;
using NewStart.Services;

namespace NewStart.Hooks
{
    /// <summary>
    /// Reports every mouse button press anywhere on the desktop while armed, so the menu can close
    /// on a click outside itself the way the shell's Start menu does.
    /// <para>
    /// Losing activation is not enough on its own. A menu that never got the foreground — the
    /// shell refused it, or took it back mid-animation, before the menu would act on it — has
    /// nothing to lose, and stays on screen through any number of clicks on the desktop. A press
    /// of a mouse button is the user's intent whatever the activation state says.
    /// </para>
    /// <para>
    /// Armed only while the menu is open: a low-level mouse hook sits in front of every mouse
    /// event in the system. It runs on its own thread for the same reason the keyboard hook does,
    /// and does nothing in the callback but note the press — deciding whether the press landed
    /// outside the menu happens back on the UI thread, which knows where the menu and its panels
    /// are in its own coordinates.
    /// </para>
    /// </summary>
    internal sealed class OutsideClickWatcher : IDisposable
    {
        // Same signature as the keyboard hook's; SetWindowsHookEx is declared against that type.
        private readonly NativeMethods.LowLevelKeyboardProc _proc;
        private readonly Dispatcher _dispatcher;

        private IntPtr _hook = IntPtr.Zero;   // hook thread only
        private bool   _disposed;

        /// <summary>
        /// Raised on the hook thread for any mouse button pressed while armed, with where it was
        /// pressed. The position has to travel with the event: by the time the UI thread looks at
        /// the cursor it may be somewhere else entirely, and a right-click on a tile was read as a
        /// click halfway across the screen.
        /// </summary>
        public event EventHandler<NativeMethods.POINT>? ButtonPressed;

        public OutsideClickWatcher()
        {
            _proc = HookCallback;

            using var ready = new ManualResetEventSlim(false);
            Dispatcher? dispatcher = null;

            var thread = new Thread(() =>
            {
                dispatcher = Dispatcher.CurrentDispatcher;
                ready.Set();
                Dispatcher.Run();
            })
            {
                IsBackground = true,
                Name         = "OutsideClickWatcher",
                Priority     = ThreadPriority.AboveNormal,
            };

            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            ready.Wait();

            _dispatcher = dispatcher!;
        }

        /// <summary>Starts reporting presses. Does not wait for the hook to go in.</summary>
        public void Arm() => _dispatcher.BeginInvoke(() =>
        {
            if (_hook != IntPtr.Zero || _disposed) return;

            _hook = NativeMethods.SetWindowsHookEx(
                NativeMethods.WH_MOUSE_LL, _proc, NativeMethods.GetModuleHandle(null), 0);

            if (_hook == IntPtr.Zero)
                LogService.Warn("Could not install the click-outside hook; the menu will close on focus loss only.");
        });

        /// <summary>Stops reporting presses and takes the hook out of the system's mouse path.</summary>
        public void Disarm() => _dispatcher.BeginInvoke(Unhook);

        private void Unhook()
        {
            if (_hook == IntPtr.Zero) return;

            NativeMethods.UnhookWindowsHookEx(_hook);
            _hook = IntPtr.Zero;
        }

        private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0 && wParam.ToInt32() is NativeMethods.WM_LBUTTONDOWN or NativeMethods.WM_RBUTTONDOWN
                                                 or NativeMethods.WM_MBUTTONDOWN or NativeMethods.WM_XBUTTONDOWN)
            {
                // MSLLHOOKSTRUCT: pt.x at offset 0, pt.y at 4, in physical screen pixels.
                var point = new NativeMethods.POINT { X = Marshal.ReadInt32(lParam), Y = Marshal.ReadInt32(lParam, 4) };
                ButtonPressed?.Invoke(this, point);
            }

            // Never swallowed: a click on the desktop or another window should land there as well
            // as closing the menu, as it does with the shell's own.
            return NativeMethods.CallNextHookEx(_hook, nCode, wParam, lParam);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            _dispatcher.Invoke(Unhook);
            _dispatcher.InvokeShutdown();
        }
    }
}
