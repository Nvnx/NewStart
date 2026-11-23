using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Threading;
using NewStart.Interop;
using NewStart.Services;

namespace NewStart.Hooks
{
    /// <summary>
    /// Low-level keyboard hook that claims a bare Windows key press (and Ctrl+Esc) for this app
    /// while leaving every Win+key shortcut working.
    /// <para>
    /// The Windows key down stroke is swallowed on arrival, because letting it through would open
    /// the shell's own Start menu. If another key then arrives before the Win key is released, the
    /// press was a shortcut after all: the swallowed Win down stroke and the new key are re-injected
    /// together, in order, so the system sees an intact Win+key combination. Releasing Win with
    /// nothing in between raises <see cref="StartRequested"/> instead.
    /// </para>
    /// <para>
    /// The hook lives on a thread of its own. A low-level hook is called on the thread that
    /// installed it, and every keystroke in the system waits for that thread to pump. On the UI
    /// thread that meant any busy moment — a layout pass, a GC, the pinned grid being rebuilt —
    /// was typing lag in every other app, and past LowLevelHooksTimeout Windows silently removes
    /// the hook altogether, with no notification, leaving the Windows key back with the shell.
    /// </para>
    /// </summary>
    internal sealed class KeyboardHook : IDisposable
    {
        private readonly NativeMethods.LowLevelKeyboardProc _proc;

        private Thread?     _thread;
        private Dispatcher? _dispatcher;

        // Owned by the hook thread from Install to Uninstall.
        private IntPtr _hook = IntPtr.Zero;
        private bool   _winSwallowed;   // a Win down stroke is being held back
        private bool   _winReinjected;  // ...and has since been replayed as part of a shortcut
        private ushort _winVk;
        private long   _winDownAt;      // tick count of the swallowed down stroke
        private bool   _disposed;

        /// <summary>
        /// Keystrokes typed between asking for the menu and the menu being ready to take them.
        /// <para>
        /// Tap Win and type straight away, and the first letters arrive while the menu is still
        /// being shown — so they went to whatever app was underneath, and the search box started
        /// part-way through the word, or, typed fast enough, with nothing at all. They are held
        /// here instead and replayed, in order, once the search box has the keyboard.
        /// </para>
        /// </summary>
        private readonly List<(ushort Vk, ushort Scan, bool Up, bool Extended)> _typeAhead = new();
        private long             _holdUntil;
        private DispatcherTimer? _holdDeadline;

        /// <summary>
        /// The longest keystrokes are held for. The menu is normally ready in a few tens of
        /// milliseconds; this only matters if it never says so, and then the strokes still go
        /// through rather than being lost.
        /// </summary>
        private const long TypeAheadHoldMs = 600;

        /// <summary>Raised on the hook thread; handlers must not block.</summary>
        public event EventHandler? StartRequested;

        /// <summary>
        /// While set, typing is caught here instead of going to the foreground window: the menu is
        /// open but Windows refused it the foreground (see <see cref="SetTypingCapture"/>).
        /// </summary>
        private volatile bool _captureTyping;

        // Hook thread: keys whose down stroke was captured, so their up strokes go the same way.
        private readonly HashSet<uint> _capturedDown = new();

        /// <summary>
        /// A keystroke caught while capturing: its virtual-key code, the text it types (null for
        /// a key that types nothing, such as Enter or Backspace), and whether Shift was down.
        /// Raised on the hook thread; handlers must not block.
        /// </summary>
        public event Action<int, string?, bool>? KeyCaptured;

        /// <summary>
        /// Raised for a Windows key held down rather than tapped: the way back to the shell's own
        /// Start menu, on the one key every user already reaches for. Raised on the hook thread.
        /// </summary>
        public event EventHandler? ShellStartRequested;

        /// <summary>
        /// How long the Windows key must be held for the press to mean the shell's menu instead of
        /// ours. Comfortably past any tap, and short enough to find by accident and remember.
        /// </summary>
        private const long ShellStartHoldMs = 700;

        public KeyboardHook()
        {
            // Rooted so the GC cannot collect the delegate while the OS still holds the pointer.
            _proc = HookCallback;
        }

        public bool IsInstalled => _thread is not null;

        /// <summary>Starts the hook thread and installs the hook on it. Throws if Windows refuses.</summary>
        public void Install()
        {
            if (_thread is not null) return;

            using var ready = new ManualResetEventSlim(false);
            Exception? failure = null;

            var thread = new Thread(() =>
            {
                _dispatcher = Dispatcher.CurrentDispatcher;

                _hook = NativeMethods.SetWindowsHookEx(
                    NativeMethods.WH_KEYBOARD_LL, _proc, NativeMethods.GetModuleHandle(null), 0);

                if (_hook == IntPtr.Zero)
                    failure = new InvalidOperationException(
                        $"SetWindowsHookEx failed (Win32 error {Marshal.GetLastWin32Error()}).");

                ready.Set();

                // The pump is the hook: Windows delivers every keystroke through this loop.
                if (failure is null) Dispatcher.Run();
            })
            {
                IsBackground = true,
                Name         = "KeyboardHook",
                Priority     = ThreadPriority.Highest,
            };

            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            ready.Wait();

            if (failure is not null)
            {
                thread.Join();
                _dispatcher = null;
                throw failure;
            }

            _thread = thread;
        }

        public void Uninstall()
        {
            if (_thread is null || _dispatcher is null) return;

            // On the hook thread, which owns all of this state.
            _dispatcher.Invoke(() =>
            {
                // Never leave the Win key latched down in the system's view, or keystrokes held.
                ReleaseReinjectedWinKey();
                FlushTypeAhead();

                NativeMethods.UnhookWindowsHookEx(_hook);
                _hook         = IntPtr.Zero;
                _winSwallowed = false;
            });

            _dispatcher.InvokeShutdown();
            _thread.Join(TimeSpan.FromSeconds(2));

            _thread     = null;
            _dispatcher = null;
        }

        // ── Hook callback ────────────────────────────────────────────────────
        // Runs on the hook thread and blocks all system input while it does, so it reads the
        // struct field-by-field rather than marshalling it, and never calls back synchronously
        // into the UI.

        private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode < 0) return NativeMethods.CallNextHookEx(_hook, nCode, wParam, lParam);

            // KBDLLHOOKSTRUCT: vkCode @0, scanCode @4, flags @8, time @12, dwExtraInfo @16.
            uint   vk        = (uint)Marshal.ReadInt32(lParam);
            uint   scan      = (uint)Marshal.ReadInt32(lParam, 4);
            uint   flags     = (uint)Marshal.ReadInt32(lParam, 8);
            IntPtr extraInfo = Marshal.ReadIntPtr(lParam, 16);

            // Our own replayed strokes must pass straight through.
            if (extraInfo == NativeMethods.InjectedTag)
                return NativeMethods.CallNextHookEx(_hook, nCode, wParam, lParam);

            int  message = wParam.ToInt32();
            bool isDown  = message is NativeMethods.WM_KEYDOWN or NativeMethods.WM_SYSKEYDOWN;
            bool isUp    = message is NativeMethods.WM_KEYUP   or NativeMethods.WM_SYSKEYUP;
            bool isWin   = vk is NativeMethods.VK_LWIN or NativeMethods.VK_RWIN;

            if (isWin)
            {
                if (isDown)
                {
                    if (!_winSwallowed && !_winReinjected)
                    {
                        _winSwallowed = true;
                        _winVk        = (ushort)vk;
                        _winDownAt    = Environment.TickCount64;
                    }
                    return Suppress;
                }

                if (isUp)
                {
                    bool wasSwallowed = _winSwallowed;
                    bool wasShortcut  = _winReinjected;

                    _winSwallowed  = false;
                    _winReinjected = false;

                    if (wasShortcut)
                    {
                        NativeMethods.SendTaggedKey(_winVk, keyUp: true, extended: true);
                        return Suppress;
                    }

                    // A bare Win press. Modifier combinations that never reached another key
                    // (Ctrl+Win, Shift+Win) are not ours to claim.
                    if (wasSwallowed && !AnyModifierDown())
                    {
                        if (Environment.TickCount64 - _winDownAt >= ShellStartHoldMs)
                        {
                            LogService.Debug("Keyboard hook: Windows key held.");
                            ShellStartRequested?.Invoke(this, EventArgs.Empty);
                        }
                        else
                        {
                            LogService.Debug("Keyboard hook: bare Windows key.");
                            BeginTypeAhead();
                            StartRequested?.Invoke(this, EventArgs.Empty);
                        }
                    }

                    return Suppress;
                }

                return Suppress;
            }

            // Ctrl+Esc is the shell's other route into Start; claim it the same way.
            if (isDown && vk == VK_ESCAPE && IsDown(VK_CONTROL) && !IsDown(VK_SHIFT))
            {
                LogService.Debug("Keyboard hook: Ctrl+Esc.");
                BeginTypeAhead();
                StartRequested?.Invoke(this, EventArgs.Empty);
                return Suppress;
            }

            if (_holdUntil != 0)
            {
                if (Environment.TickCount64 < _holdUntil)
                {
                    _typeAhead.Add(((ushort)vk, (ushort)scan, isUp, (flags & NativeMethods.LLKHF_EXTENDED) != 0));
                    return Suppress;
                }

                // Past the deadline with no word from the menu: let go of what was held, ahead of
                // this stroke, so nothing arrives out of order.
                FlushTypeAhead();
            }

            if (isUp && _capturedDown.Remove(vk)) return Suppress;

            if (isDown && _captureTyping && !_winSwallowed && !_winReinjected &&
                TryCapture(vk, scan, IsDown(VK_SHIFT), IsDown(VK_CONTROL), IsDown(VK_MENU)))
            {
                _capturedDown.Add(vk);
                return Suppress;
            }

            // First key after a swallowed Win: replay both, in order, so the shortcut survives.
            if (isDown && _winSwallowed && !_winReinjected)
            {
                _winReinjected = true;
                NativeMethods.SendTaggedKey(_winVk, keyUp: false, extended: true);
                NativeMethods.SendTaggedKey((ushort)vk, (ushort)scan, keyUp: false,
                                            extended: (flags & NativeMethods.LLKHF_EXTENDED) != 0);
                return Suppress;
            }

            return NativeMethods.CallNextHookEx(_hook, nCode, wParam, lParam);
        }

        private static IntPtr Suppress => new(1);

        // ── Type-ahead ───────────────────────────────────────────────────────

        /// <summary>
        /// Lets go of held keystrokes: the menu is ready for them, or is closing and they belong to
        /// whatever gets the foreground next. Callable from any thread.
        /// </summary>
        public void ReleaseTypeAhead() => _dispatcher?.BeginInvoke(FlushTypeAhead);

        // Hook thread.
        private void BeginTypeAhead()
        {
            if (_typeAhead.Count > 0) FlushTypeAhead();

            _holdUntil = Environment.TickCount64 + TypeAheadHoldMs;

            _holdDeadline ??= new DispatcherTimer(DispatcherPriority.Send)
            {
                Interval = TimeSpan.FromMilliseconds(TypeAheadHoldMs)
            };
            _holdDeadline.Tick -= OnHoldDeadline;
            _holdDeadline.Tick += OnHoldDeadline;
            _holdDeadline.Stop();
            _holdDeadline.Start();
        }

        private void OnHoldDeadline(object? sender, EventArgs e)
        {
            if (_typeAhead.Count > 0) LogService.Info($"Type-ahead: menu not ready after {TypeAheadHoldMs}ms; releasing {_typeAhead.Count} held keystroke(s).");
            FlushTypeAhead();
        }

        // Hook thread. Replayed tagged, so this hook lets them straight through — or, while
        // capturing, handed to the menu like any other captured keystroke.
        private void FlushTypeAhead()
        {
            _holdUntil = 0;
            _holdDeadline?.Stop();

            // The held strokes never reached the system, so its view of the modifiers says
            // nothing about them; follow them through the list instead.
            bool shift = false, ctrl = false, alt = false;

            foreach (var (vk, scan, up, extended) in _typeAhead)
            {
                switch (vk)
                {
                    case VK_SHIFT   or VK_LSHIFT   or VK_RSHIFT:   shift = !up; break;
                    case VK_CONTROL or VK_LCONTROL or VK_RCONTROL: ctrl  = !up; break;
                    case VK_MENU    or VK_LMENU    or VK_RMENU:    alt   = !up; break;
                }

                if (_captureTyping)
                {
                    if (up && _capturedDown.Remove(vk)) continue;
                    if (!up && TryCapture(vk, scan, shift, ctrl, alt))
                    {
                        _capturedDown.Add(vk);
                        continue;
                    }
                }

                NativeMethods.SendTaggedKey(vk, scan, up, extended);
            }

            if (_typeAhead.Count > 0) LogService.Debug($"Type-ahead: replayed {_typeAhead.Count} keystroke(s).");
            _typeAhead.Clear();
        }

        // ── Typing capture ───────────────────────────────────────────────────

        /// <summary>
        /// Turns capturing on or off. Callable from any thread; strokes already held for
        /// type-ahead follow whichever is in force when they are let go.
        /// </summary>
        public void SetTypingCapture(bool capture)
        {
            _captureTyping = capture;
            if (!capture) _dispatcher?.BeginInvoke(() => _capturedDown.Clear());
        }

        // Hook thread only, reused for every captured stroke: nothing is allocated per keystroke
        // inside a callback all system input waits on.
        private readonly byte[]        _keyState = new byte[256];
        private readonly StringBuilder _typed    = new(8);

        // Hook thread. True when the stroke was handed to KeyCaptured and must not go further.
        private bool TryCapture(uint vk, uint scan, bool shift, bool ctrl, bool alt)
        {
            // Ctrl or Alt on their own make a shortcut, which is not typing; both together are
            // AltGr, which on many layouts is.
            bool altGr = ctrl && alt;
            if ((ctrl || alt) && !altGr) return false;

            if (vk is VK_BACK or VK_TAB or VK_RETURN or VK_ESCAPE or VK_UP or VK_DOWN)
            {
                KeyCaptured?.Invoke((int)vk, null, shift);
                return true;
            }

            var state = _keyState;
            Array.Clear(state);
            if (shift) state[VK_SHIFT] = 0x80;
            if (altGr) state[VK_CONTROL] = state[VK_MENU] = 0x80;
            if ((GetKeyState(VK_CAPITAL) & 1) != 0) state[VK_CAPITAL] = 0x01;

            // The layout of whoever has the foreground: the one the user is typing in.
            uint thread = NativeMethods.GetWindowThreadProcessId(NativeMethods.GetForegroundWindow(), out _);
            IntPtr layout = GetKeyboardLayout(thread);

            var buffer = _typed;
            buffer.Clear();
            // Flag 4: leave the kernel's dead-key state alone, so no other app's next key changes.
            int count = ToUnicodeEx(vk, scan, state, buffer, buffer.Capacity, 4, layout);
            if (count <= 0) return false;

            string text = buffer.ToString(0, count);
            if (text.Any(char.IsControl)) return false;

            KeyCaptured?.Invoke((int)vk, text, shift);
            return true;
        }

        private const int VK_BACK     = 0x08;
        private const int VK_TAB      = 0x09;
        private const int VK_RETURN   = 0x0D;
        private const int VK_CAPITAL  = 0x14;
        private const int VK_UP       = 0x26;
        private const int VK_DOWN     = 0x28;
        private const int VK_LSHIFT   = 0xA0;
        private const int VK_RSHIFT   = 0xA1;
        private const int VK_LCONTROL = 0xA2;
        private const int VK_RCONTROL = 0xA3;
        private const int VK_LMENU    = 0xA4;
        private const int VK_RMENU    = 0xA5;

        [DllImport("user32.dll")]
        private static extern short GetKeyState(int vKey);

        [DllImport("user32.dll")]
        private static extern IntPtr GetKeyboardLayout(uint idThread);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int ToUnicodeEx(uint wVirtKey, uint wScanCode, byte[] lpKeyState,
                                              StringBuilder pwszBuff, int cchBuff, uint wFlags, IntPtr dwhkl);

        // ── Modifier state ───────────────────────────────────────────────────

        private const int VK_SHIFT   = 0x10;
        private const int VK_CONTROL = 0x11;
        private const int VK_MENU    = 0x12;
        private const int VK_ESCAPE  = 0x1B;

        private static bool IsDown(int vk) => (GetAsyncKeyState(vk) & 0x8000) != 0;

        private static bool AnyModifierDown() =>
            IsDown(VK_SHIFT) || IsDown(VK_CONTROL) || IsDown(VK_MENU);

        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int vKey);

        private void ReleaseReinjectedWinKey()
        {
            if (!_winReinjected) return;
            _winReinjected = false;
            NativeMethods.SendTaggedKey(_winVk, keyUp: true, extended: true);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Uninstall();
        }
    }
}
