using System.Runtime.InteropServices;
using System.Windows.Automation;
using System.Windows.Threading;
using NewStart.Interop;
using NewStart.Services;

namespace NewStart.Hooks
{
    /// <summary>
    /// Takes right-clicks on the taskbar's Start button away from the shell, whose Win+X menu they
    /// would open, and reports them so this app can show its own.
    /// <para>
    /// The Start button has no window of its own — it is drawn inside the taskbar — so where it is
    /// comes from UI Automation. That is a call into Explorer, far too slow for the hook callback,
    /// so the button's bounds are looked up ahead of time: whenever the pointer moves onto a
    /// taskbar, at most once a second, on this class's own thread. By the time a right-click lands
    /// the bounds it is checked against are fresh. The lookup runs on the thread pool, never on
    /// the hook's thread: the hook thread holds up every mouse event in the system while it is busy.
    /// </para>
    /// </summary>
    internal sealed class StartButtonRightClick : IDisposable
    {
        private const int WM_MOUSEMOVE   = 0x0200;
        private const int WM_LBUTTONDOWN = 0x0201;
        private const int WM_LBUTTONUP   = 0x0202;
        private const int WM_RBUTTONDOWN = 0x0204;
        private const int WM_RBUTTONUP   = 0x0205;

        private static readonly TimeSpan RefreshEvery = TimeSpan.FromSeconds(1);

        /// <summary>How long something dragged has to rest on the Start button before the menu opens for it.</summary>
        private static readonly TimeSpan DragHoverDelay = TimeSpan.FromMilliseconds(600);

        // Same signature as the keyboard hook's; SetWindowsHookEx is declared against that type.
        private readonly NativeMethods.LowLevelKeyboardProc _proc;
        private readonly Dispatcher _dispatcher;

        // Hook thread only.
        private IntPtr _hook = IntPtr.Zero;
        private bool   _disposed;
        private bool   _swallowingUp;
        private bool   _leftDown;
        private bool   _leftDownOnButton;
        private bool   _dragHoverRaised;
        private DispatcherTimer? _dragHover;

        // Written by the lookup, read by the hook; each array is swapped in whole.
        private volatile NativeMethods.RECT[] _taskbars = Array.Empty<NativeMethods.RECT>();
        private volatile NativeMethods.RECT[] _buttons  = Array.Empty<NativeMethods.RECT>();
        private long          _refreshedAt;
        private volatile bool _refreshing;

        /// <summary>Raised on the hook thread when a right-click on a Start button is released.</summary>
        public event EventHandler? RightClicked;

        /// <summary>
        /// Raised on the hook thread when something being dragged — a file from Explorer, say —
        /// has been held over a Start button for a moment, so the menu can open to take it.
        /// </summary>
        public event EventHandler? DragHovered;

        public StartButtonRightClick()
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
                Name         = "StartButtonRightClick",
                Priority     = ThreadPriority.AboveNormal,
            };

            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            ready.Wait();

            _dispatcher = dispatcher!;
        }

        public void Install() => _dispatcher.Invoke(() =>
        {
            if (_hook != IntPtr.Zero || _disposed) return;

            _hook = NativeMethods.SetWindowsHookEx(
                NativeMethods.WH_MOUSE_LL, _proc, NativeMethods.GetModuleHandle(null), 0);

            if (_hook == IntPtr.Zero)
                throw new InvalidOperationException("SetWindowsHookEx failed for the Start button right-click hook.");

            _refreshing = true;
            Task.Run(Refresh);
        });

        private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode < 0) return NativeMethods.CallNextHookEx(_hook, nCode, wParam, lParam);

            int message = wParam.ToInt32();

            // MSLLHOOKSTRUCT: pt.x at offset 0, pt.y at 4, in physical screen pixels.
            int x = Marshal.ReadInt32(lParam), y = Marshal.ReadInt32(lParam, 4);

            switch (message)
            {
                case WM_MOUSEMOVE:
                    if (Inside(_taskbars, x, y) && !_refreshing &&
                        DateTime.UtcNow.Ticks - Interlocked.Read(ref _refreshedAt) > RefreshEvery.Ticks)
                    {
                        _refreshing = true;
                        Task.Run(Refresh);
                    }
                    WatchDragHover(x, y);
                    break;

                case WM_LBUTTONDOWN:
                    _leftDown         = true;
                    _leftDownOnButton = Inside(_buttons, x, y);
                    break;

                case WM_LBUTTONUP:
                    _leftDown        = false;
                    _dragHoverRaised = false;
                    _dragHover?.Stop();
                    break;

                case WM_RBUTTONDOWN when Inside(_buttons, x, y):
                    _swallowingUp = true;
                    return (IntPtr)1;

                case WM_RBUTTONUP when _swallowingUp:
                    _swallowingUp = false;
                    RightClicked?.Invoke(this, EventArgs.Empty);
                    return (IntPtr)1;
            }

            return NativeMethods.CallNextHookEx(_hook, nCode, wParam, lParam);
        }

        /// <summary>
        /// A button held down somewhere else and carried onto the Start button is a drag: once it
        /// has rested there for <see cref="DragHoverDelay"/>, the menu is asked to open. Timed
        /// rather than counted in moves, since a drag held still sends none.
        /// </summary>
        private void WatchDragHover(int x, int y)
        {
            bool over = _leftDown && !_leftDownOnButton && !_dragHoverRaised && Inside(_buttons, x, y);

            if (!over)
            {
                _dragHover?.Stop();
                return;
            }

            if (_dragHover is null)
            {
                _dragHover = new DispatcherTimer(DispatcherPriority.Normal, _dispatcher) { Interval = DragHoverDelay };
                _dragHover.Tick += (_, _) =>
                {
                    _dragHover.Stop();
                    if (!_leftDown || _dragHoverRaised || !NativeMethods.GetCursorPos(out var at) ||
                        !Inside(_buttons, at.X, at.Y)) return;

                    _dragHoverRaised = true;
                    DragHovered?.Invoke(this, EventArgs.Empty);
                };
            }

            if (!_dragHover.IsEnabled) _dragHover.Start();
        }

        private static bool Inside(NativeMethods.RECT[] rects, int x, int y)
        {
            foreach (var r in rects)
                if (x >= r.Left && x < r.Right && y >= r.Top && y < r.Bottom) return true;
            return false;
        }

        /// <summary>Looks up where every taskbar, and the Start button on each, is right now.</summary>
        private void Refresh()
        {
            try
            {
                var taskbars = new List<NativeMethods.RECT>();
                var buttons  = new List<NativeMethods.RECT>();

                foreach (var hwnd in Taskbar.Windows())
                {
                    if (NativeMethods.GetWindowRect(hwnd, out var bar)) taskbars.Add(bar);

                    var start = AutomationElement.FromHandle(hwnd).FindFirst(TreeScope.Descendants,
                        new PropertyCondition(AutomationElement.AutomationIdProperty, "StartButton"));
                    if (start is null) continue;

                    var b = start.Current.BoundingRectangle;
                    if (b.IsEmpty || b.Width <= 0) continue;

                    buttons.Add(new NativeMethods.RECT
                    {
                        Left = (int)b.Left, Top = (int)b.Top, Right = (int)b.Right, Bottom = (int)b.Bottom,
                    });
                }

                _taskbars = taskbars.ToArray();
                _buttons  = buttons.ToArray();
            }
            catch (Exception ex)
            {
                LogService.Debug($"Could not find the Start button: {ex.Message}");
            }
            finally
            {
                Interlocked.Exchange(ref _refreshedAt, DateTime.UtcNow.Ticks);
                _refreshing = false;
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            _dispatcher.Invoke(() =>
            {
                if (_hook != IntPtr.Zero) NativeMethods.UnhookWindowsHookEx(_hook);
                _hook = IntPtr.Zero;
            });
            _dispatcher.InvokeShutdown();
        }
    }
}
