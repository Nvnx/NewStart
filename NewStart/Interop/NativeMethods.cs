using System.Runtime.InteropServices;

namespace NewStart.Interop
{
    /// <summary>
    /// Win32 surface used by the host: low-level input, DWM composition,
    /// monitor/DPI geometry, WinEvent hooks and power actions.
    /// </summary>
    internal static class NativeMethods
    {
        // ── Low-level keyboard hook ──────────────────────────────────────────
        public const int WH_KEYBOARD_LL = 13;
        public const int WH_MOUSE_LL    = 14;

        public const int WM_LBUTTONDOWN = 0x0201;
        public const int WM_RBUTTONDOWN = 0x0204;
        public const int WM_MBUTTONDOWN = 0x0207;
        public const int WM_XBUTTONDOWN = 0x020B;
        public const int WM_KEYDOWN     = 0x0100;
        public const int WM_KEYUP       = 0x0101;
        public const int WM_SYSKEYDOWN  = 0x0104;
        public const int WM_SYSKEYUP    = 0x0105;
        public const int VK_LWIN        = 0x5B;
        public const int VK_RWIN        = 0x5C;

        /// <summary>Stamped into dwExtraInfo on keystrokes we synthesise so the hook ignores them.</summary>
        public static readonly IntPtr InjectedTag = new(0x53544D48);

        // ── Global hotkeys ───────────────────────────────────────────────────
        public const int WM_HOTKEY = 0x0312;

        // ── The taskbar's own request to open Start ──────────────────────────
        public const int WM_SYSCOMMAND = 0x0112;

        /// <summary>The taskbar's "open the Start menu" command, as its own menu sends it.</summary>
        public const int SC_TASKLIST = 0xF130;

        public const string ShellTrayClass          = "Shell_TrayWnd";
        public const string ShellSecondaryTrayClass = "Shell_SecondaryTrayWnd";


        public const uint MOD_ALT      = 0x0001;
        public const uint MOD_CONTROL  = 0x0002;
        public const uint MOD_SHIFT    = 0x0004;
        public const uint MOD_WIN      = 0x0008;

        /// <summary>Suppresses the repeat storm a held-down combination would otherwise send.</summary>
        public const uint MOD_NOREPEAT = 0x4000;

        public static readonly IntPtr HWND_MESSAGE = new(-3);

        public const int VK_SHIFT   = 0x10;
        public const int VK_CONTROL = 0x11;
        public const int VK_MENU    = 0x12;
        public const int VK_ESCAPE  = 0x1B;

        /// <summary>Checked before synthesising input, so a held-down key cannot change its meaning.</summary>
        private static readonly ushort[] ModifierKeys = { VK_SHIFT, VK_CONTROL, VK_MENU, VK_LWIN, VK_RWIN };

        // ── SendInput ────────────────────────────────────────────────────────
        public const uint INPUT_KEYBOARD        = 1;
        public const uint KEYEVENTF_KEYUP       = 0x0002;
        public const uint KEYEVENTF_EXTENDEDKEY = 0x0001;

        /// <summary>KBDLLHOOKSTRUCT.flags: the stroke came from an extended key (arrows, Home, PrtSc…).</summary>
        public const uint LLKHF_EXTENDED = 0x0001;

        // ── DWM ──────────────────────────────────────────────────────────────
        public const int DWMWA_USE_IMMERSIVE_DARK_MODE  = 20;
        public const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
        public const int DWMWA_BORDER_COLOR             = 34;
        public const int DWMWA_SYSTEMBACKDROP_TYPE      = 38;

        public const int DWMWCP_DEFAULT    = 0;
        public const int DWMWCP_DONOTROUND = 1;
        public const int DWMWCP_ROUND      = 2;
        public const int DWMWCP_ROUNDSMALL = 3;

        public const int DWMSBT_AUTO            = 0;
        public const int DWMSBT_NONE            = 1;
        public const int DWMSBT_MAINWINDOW      = 2; // Mica
        public const int DWMSBT_TRANSIENTWINDOW = 3; // Acrylic
        public const int DWMSBT_TABBEDWINDOW    = 4; // Mica Alt

        public const uint DWMWA_COLOR_NONE = 0xFFFFFFFE;

        // ── Monitor / DPI ────────────────────────────────────────────────────
        public const uint MONITOR_DEFAULTTOPRIMARY = 1;
        public const uint MONITOR_DEFAULTTONEAREST = 2;
        public const int  MDT_EFFECTIVE_DPI        = 0;

        // ── WinEvents ────────────────────────────────────────────────────────
        public const uint EVENT_SYSTEM_FOREGROUND = 0x0003;
        public const uint EVENT_OBJECT_SHOW       = 0x8002;

        /// <summary>
        /// Windows 11 keeps the shell's Start window alive and swaps it in and out by cloaking it
        /// in DWM rather than by showing and hiding it, so this — not EVENT_OBJECT_SHOW — is the
        /// event that actually fires when Start opens.
        /// </summary>
        public const uint EVENT_OBJECT_UNCLOAKED = 0x8018;

        /// <summary>
        /// The other half of that pair: the shell putting its Start menu away. Worth hearing
        /// because a click on the taskbar's Start button that closes the shell's menu produces
        /// nothing else at all — no show, no uncloak, no foreground change.
        /// </summary>
        public const uint EVENT_OBJECT_CLOAKED = 0x8017;

        public const uint WINEVENT_OUTOFCONTEXT   = 0x0000;
        public const uint WINEVENT_SKIPOWNPROCESS = 0x0002;
        public const int  OBJID_WINDOW            = 0;

        public const int SW_HIDE = 0;

        /// <summary>Shows a window without taking the activation from whatever has it.</summary>
        public const int SW_SHOWNA = 8;

        /// <summary>Read-only counterpart of the cloak attribute: non-zero while cloaked.</summary>
        /// <summary>Settable: hides a window from the screen while it keeps rendering.</summary>
        public const int DWMWA_CLOAK   = 13;

        public const int DWMWA_CLOAKED = 14;

        // ── Window styles / placement ────────────────────────────────────────
        public const int GWL_STYLE        = -16;
        public const int GWL_EXSTYLE      = -20;

        public const int WS_SYSMENU     = 0x00080000;
        public const int WS_MINIMIZEBOX = 0x00020000;
        public const int WS_MAXIMIZEBOX = 0x00010000;
        public const int WS_THICKFRAME  = 0x00040000;
        public const int WS_EX_TOOLWINDOW = 0x00000080;
        public const int WS_EX_APPWINDOW  = 0x00040000;
        public const int WS_EX_NOACTIVATE = 0x08000000;
        public const int WS_EX_TOPMOST    = 0x00000008;
        public const int WS_EX_LAYERED    = 0x00080000;

        public const uint LWA_ALPHA = 0x00000002;

        /// <summary>Whole-window opacity, composited by DWM, so fading a full-screen window costs nothing.</summary>
        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool SetLayeredWindowAttributes(IntPtr hwnd, uint crKey, byte bAlpha, uint dwFlags);

        public static readonly IntPtr HWND_TOPMOST = new(-1);

        public const uint SWP_NOSIZE       = 0x0001;
        public const uint SWP_NOMOVE       = 0x0002;
        public const uint SWP_NOZORDER     = 0x0004;
        public const uint SWP_NOACTIVATE   = 0x0010;
        public const uint SWP_NOOWNERZORDER = 0x0200;
        public const uint SWP_FRAMECHANGED  = 0x0020;
        public const uint SWP_SHOWWINDOW    = 0x0040;

        // ── Shutdown / privileges ────────────────────────────────────────────
        public const uint EWX_LOGOFF   = 0x00000000;
        public const uint EWX_SHUTDOWN = 0x00000001;
        public const uint EWX_REBOOT   = 0x00000002;
        public const uint EWX_POWEROFF = 0x00000008;

        /// <summary>Fast Startup: what Windows' own Shut down does when it is switched on.</summary>
        public const uint EWX_HYBRID_SHUTDOWN = 0x00400000;
        public const uint SHTDN_REASON_MAJOR_OTHER  = 0x00000000;
        public const uint SHTDN_REASON_FLAG_PLANNED = 0x80000000;

        public const uint TOKEN_QUERY             = 0x0008;
        public const uint TOKEN_ADJUST_PRIVILEGES = 0x0020;
        public const uint SE_PRIVILEGE_ENABLED    = 0x00000002;

        // ── Delegates ────────────────────────────────────────────────────────
        public delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);

        public delegate void WinEventProc(IntPtr hWinEventHook, uint eventType, IntPtr hwnd,
                                          int idObject, int idChild, uint dwEventThread, uint dwmsEventTime);

        // ── user32: hooks & input ────────────────────────────────────────────
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern IntPtr SetWindowsHookEx(int idHook, LowLevelKeyboardProc lpfn, IntPtr hMod, uint dwThreadId);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool UnhookWindowsHookEx(IntPtr hhk);

        [DllImport("user32.dll")]
        public static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern IntPtr GetModuleHandle(string? lpModuleName);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool UnregisterHotKey(IntPtr hWnd, int id);

        // ── user32: windows ──────────────────────────────────────────────────
        [DllImport("user32.dll")]
        public static extern IntPtr SetWinEventHook(uint eventMin, uint eventMax, IntPtr hmodWinEventProc,
            WinEventProc lpfnWinEventProc, uint idProcess, uint idThread, uint dwFlags);

        [DllImport("user32.dll")]
        public static extern bool UnhookWinEvent(IntPtr hWinEventHook);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern int GetClassName(IntPtr hWnd, char[] lpClassName, int nMaxCount);

        [DllImport("user32.dll")]
        public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        public delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

        [DllImport("user32.dll")]
        public static extern bool EnumThreadWindows(uint dwThreadId, EnumWindowsProc lpfn, IntPtr lParam);

        /// <summary>Switches to a window as if the user had; not bound by the foreground lock.</summary>
        [DllImport("user32.dll")]
        public static extern void SwitchToThisWindow(IntPtr hWnd, bool fUnknown);

        /// <summary>Maps a physical screen point into the DPI space of the window's process.</summary>
        [DllImport("user32.dll")]
        public static extern bool PhysicalToLogicalPointForPerMonitorDPI(IntPtr hWnd, ref POINT lpPoint);

        [DllImport("user32.dll")]
        public static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);

        [DllImport("user32.dll")]
        public static extern bool EnumChildWindows(IntPtr parent, EnumWindowsProc callback, IntPtr lParam);

        [DllImport("user32.dll")]
        public static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

        [DllImport("user32.dll")]
        public static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

        [DllImport("user32.dll")]
        public static extern bool IsWindowVisible(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern bool IsWindow(IntPtr hWnd);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern IntPtr FindWindow(string? lpClassName, string? lpWindowName);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern IntPtr FindWindowEx(IntPtr parent, IntPtr childAfter, string? lpClassName, string? lpWindowName);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern bool PostMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        public static extern short GetAsyncKeyState(int vKey);

        [DllImport("user32.dll")]
        public static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        public static extern bool BringWindowToTop(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern IntPtr SetFocus(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);

        [DllImport("kernel32.dll")]
        public static extern uint GetCurrentThreadId();

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter,
            int X, int Y, int cx, int cy, uint uFlags);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern int GetWindowLong(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

        // ── user32: geometry ─────────────────────────────────────────────────
        [DllImport("user32.dll")]
        public static extern bool GetCursorPos(out POINT lpPoint);

        [DllImport("user32.dll")]
        public static extern IntPtr MonitorFromPoint(POINT pt, uint dwFlags);

        [DllImport("user32.dll")]
        public static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);

        [DllImport("shcore.dll")]
        public static extern int GetDpiForMonitor(IntPtr hmonitor, int dpiType, out uint dpiX, out uint dpiY);

        // ── dwmapi ───────────────────────────────────────────────────────────
        [DllImport("dwmapi.dll")]
        public static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        [DllImport("dwmapi.dll", EntryPoint = "DwmSetWindowAttribute")]
        public static extern int DwmSetWindowAttributeU(IntPtr hwnd, int attr, ref uint attrValue, int attrSize);

        [DllImport("dwmapi.dll")]
        public static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd, ref MARGINS pMarInset);

        [DllImport("dwmapi.dll")]
        public static extern int DwmIsCompositionEnabled(out bool enabled);

        [DllImport("dwmapi.dll")]
        public static extern int DwmGetWindowAttribute(IntPtr hwnd, int attr, out int attrValue, int attrSize);

        // ── gdi32 ────────────────────────────────────────────────────────────
        [DllImport("gdi32.dll")]
        public static extern bool DeleteObject(IntPtr hObject);

        [DllImport("gdi32.dll")]
        public static extern IntPtr CreateRoundRectRgn(int left, int top, int right, int bottom,
                                                       int widthEllipse, int heightEllipse);

        [DllImport("gdi32.dll")]
        public static extern IntPtr CreateRectRgn(int left, int top, int right, int bottom);

        [DllImport("gdi32.dll")]
        public static extern int CombineRgn(IntPtr dest, IntPtr a, IntPtr b, int mode);

        public const int RGN_AND = 1;
        public const int RGN_OR  = 2;

        /// <summary>The window takes ownership of the region; it must not be deleted afterwards.</summary>
        [DllImport("user32.dll")]
        public static extern int SetWindowRgn(IntPtr hwnd, IntPtr rgn, bool redraw);


        [DllImport("gdi32.dll")]
        public static extern int GetObject(IntPtr hgdiobj, int cbBuffer, ref DIBSECTION lpvObject);

        [DllImport("user32.dll")]
        public static extern bool DestroyIcon(IntPtr hIcon);

        // ── Vertical blank ───────────────────────────────────────────────────
        [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetMonitorInfoW")]
        public static extern bool GetMonitorInfoEx(IntPtr hMonitor, ref MONITORINFOEX lpmi);

        [DllImport("gdi32.dll", CharSet = CharSet.Unicode)]
        public static extern IntPtr CreateDC(string? driver, string device, string? output, IntPtr initData);

        [DllImport("gdi32.dll")]
        public static extern bool DeleteDC(IntPtr hdc);

        [DllImport("gdi32.dll")]
        public static extern int D3DKMTOpenAdapterFromHdc(ref D3DKMT_OPENADAPTERFROMHDC data);

        [DllImport("gdi32.dll")]
        public static extern int D3DKMTCloseAdapter(ref D3DKMT_CLOSEADAPTER data);

        [DllImport("gdi32.dll")]
        public static extern int D3DKMTWaitForVerticalBlankEvent(ref D3DKMT_WAITFORVERTICALBLANKEVENT data);

        [DllImport("dwmapi.dll")]
        public static extern int DwmFlush();


        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct MONITORINFOEX
        {
            public int  cbSize;
            public RECT rcMonitor;
            public RECT rcWork;
            public uint dwFlags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
            public string szDevice;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct D3DKMT_OPENADAPTERFROMHDC
        {
            public IntPtr hDc;
            public uint   hAdapter;
            public LUID   AdapterLuid;
            public uint   VidPnSourceId;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct D3DKMT_CLOSEADAPTER { public uint hAdapter; }

        [StructLayout(LayoutKind.Sequential)]
        public struct D3DKMT_WAITFORVERTICALBLANKEVENT
        {
            public uint hAdapter;
            public uint hDevice;
            public uint VidPnSourceId;
        }

        // ── Power ────────────────────────────────────────────────────────────
        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool ExitWindowsEx(uint uFlags, uint dwReason);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool LockWorkStation();

        [DllImport("powrprof.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool SetSuspendState(bool hibernate, bool forceCritical, bool disableWakeEvent);

        [DllImport("advapi32.dll", SetLastError = true)]
        public static extern bool OpenProcessToken(IntPtr processHandle, uint desiredAccess, out IntPtr tokenHandle);

        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        public static extern bool LookupPrivilegeValue(string? lpSystemName, string lpName, out LUID lpLuid);

        [DllImport("advapi32.dll", SetLastError = true)]
        public static extern bool AdjustTokenPrivileges(IntPtr tokenHandle, bool disableAllPrivileges,
            ref TOKEN_PRIVILEGES newState, uint bufferLength, IntPtr previousState, IntPtr returnLength);

        [DllImport("kernel32.dll")]
        public static extern bool CloseHandle(IntPtr hObject);

        // ── Structures ───────────────────────────────────────────────────────
        [StructLayout(LayoutKind.Sequential)]
        public struct POINT { public int X; public int Y; }

        [StructLayout(LayoutKind.Sequential)]
        public struct RECT { public int Left, Top, Right, Bottom; }

        [StructLayout(LayoutKind.Sequential)]
        public struct SIZE { public int cx; public int cy; }

        [StructLayout(LayoutKind.Sequential)]
        public struct MARGINS { public int cxLeftWidth, cxRightWidth, cyTopHeight, cyBottomHeight; }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct MONITORINFO
        {
            public int  cbSize;
            public RECT rcMonitor;
            public RECT rcWork;
            public uint dwFlags;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct KBDLLHOOKSTRUCT
        {
            public uint   vkCode;
            public uint   scanCode;
            public uint   flags;
            public uint   time;
            public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct KEYBDINPUT
        {
            public ushort wVk;
            public ushort wScan;
            public uint   dwFlags;
            public uint   time;
            public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct MOUSEINPUT
        {
            public int    dx, dy;
            public uint   mouseData, dwFlags, time;
            public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct HARDWAREINPUT { public uint uMsg; public ushort wParamL, wParamH; }

        [StructLayout(LayoutKind.Explicit)]
        public struct InputUnion
        {
            [FieldOffset(0)] public MOUSEINPUT    mi;
            [FieldOffset(0)] public KEYBDINPUT    ki;
            [FieldOffset(0)] public HARDWAREINPUT hi;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct INPUT { public uint type; public InputUnion U; }

        [StructLayout(LayoutKind.Sequential)]
        public struct BITMAP
        {
            public int    bmType, bmWidth, bmHeight, bmWidthBytes;
            public ushort bmPlanes, bmBitsPixel;
            public IntPtr bmBits;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct BITMAPINFOHEADER
        {
            public uint   biSize;
            public int    biWidth, biHeight;
            public ushort biPlanes, biBitCount;
            public uint   biCompression, biSizeImage;
            public int    biXPelsPerMeter, biYPelsPerMeter;
            public uint   biClrUsed, biClrImportant;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct DIBSECTION
        {
            public BITMAP           dsBm;
            public BITMAPINFOHEADER dsBmih;
            public uint             dsBitfields0, dsBitfields1, dsBitfields2;
            public IntPtr           dshSection;
            public uint             dsOffset;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct LUID { public uint LowPart; public int HighPart; }

        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        public struct TOKEN_PRIVILEGES
        {
            public uint PrivilegeCount;
            public LUID Luid;
            public uint Attributes;
        }

        // ── Helpers ──────────────────────────────────────────────────────────

        /// <summary>
        /// Asks the shell to open its own Start menu, and names the route taken for the log.
        /// <para>
        /// The taskbar's own SC_TASKLIST command comes first, because it says exactly what is meant
        /// and nothing about the keyboard can change what it means. Synthesised input can: our
        /// menu is reached by a chord, and a chord is still physically held down when the handover
        /// runs, so a Ctrl+Esc injected underneath a held Alt arrives as Ctrl+Alt+Esc — which does
        /// not open anything. Injected input stays as the fallback for a desktop with no taskbar
        /// to ask, and releases whatever is being held before it speaks.
        /// </para>
        /// </summary>
        public static string OpenShellStart()
        {
            IntPtr tray = FindWindow(ShellTrayClass, null);

            if (tray != IntPtr.Zero &&
                PostMessage(tray, WM_SYSCOMMAND, new IntPtr(SC_TASKLIST), IntPtr.Zero))
                return "the taskbar's own SC_TASKLIST command";

            ReleaseHeldModifiers();

            SendTaggedKey(VK_CONTROL, keyUp: false, extended: false);
            SendTaggedKey(VK_ESCAPE,  keyUp: false, extended: false);
            SendTaggedKey(VK_ESCAPE,  keyUp: true,  extended: false);
            SendTaggedKey(VK_CONTROL, keyUp: true,  extended: false);

            return "a synthesised Ctrl+Esc";
        }

        /// <summary>
        /// Lets go of every modifier the user is still holding, so the stroke that follows means
        /// what it says. Tagged like the rest, so our own hook does not read the releases as the
        /// user finishing a shortcut.
        /// </summary>
        public static void ReleaseHeldModifiers()
        {
            foreach (ushort vk in ModifierKeys)
            {
                if ((GetAsyncKeyState(vk) & 0x8000) == 0) continue;

                SendTaggedKey(vk, keyUp: true, extended: vk == VK_LWIN || vk == VK_RWIN);
            }
        }

        /// <summary>Synthesises a key stroke tagged so our own hook lets it through.</summary>
        public static void SendTaggedKey(ushort vk, bool keyUp, bool extended) =>
            SendTaggedKey(vk, scan: 0, keyUp, extended);

        /// <summary>
        /// As above, carrying the original stroke's scan code. A replayed key has to be the key the
        /// user pressed, not a reconstruction from its virtual-key code: without the scan code and
        /// extended bit, Win+Left arrives as the numpad 4 that shares its code, and anything that
        /// reads scan codes sees zero.
        /// </summary>
        public static void SendTaggedKey(ushort vk, ushort scan, bool keyUp, bool extended)
        {
            uint flags = (keyUp ? KEYEVENTF_KEYUP : 0) | (extended ? KEYEVENTF_EXTENDEDKEY : 0);

            var input = new INPUT
            {
                type = INPUT_KEYBOARD,
                U = new InputUnion
                {
                    ki = new KEYBDINPUT
                    {
                        wVk         = vk,
                        wScan       = scan,
                        dwFlags     = flags,
                        time        = 0,
                        dwExtraInfo = InjectedTag
                    }
                }
            };
            SendInput(1, new[] { input }, Marshal.SizeOf<INPUT>());
        }

        /// <summary>
        /// Takes the foreground reliably. SetForegroundWindow alone is refused whenever the calling
        /// process did not handle the most recent input — which is exactly our case, since the
        /// Windows key press was consumed in a hook while some other app held focus. Borrowing the
        /// foreground thread's input queue for the duration lifts that restriction.
        /// </summary>
        public static void ForceForeground(IntPtr hwnd)
        {
            IntPtr foreground = GetForegroundWindow();
            if (foreground == hwnd) return;

            uint ourThread    = GetCurrentThreadId();
            uint targetThread = foreground == IntPtr.Zero ? 0 : GetWindowThreadProcessId(foreground, out _);
            bool attached     = targetThread != 0 && targetThread != ourThread &&
                                AttachThreadInput(ourThread, targetThread, true);

            try
            {
                BringWindowToTop(hwnd);
                SetForegroundWindow(hwnd);
                SetFocus(hwnd);
            }
            finally
            {
                if (attached) AttachThreadInput(ourThread, targetThread, false);
            }
        }

        /// <summary>
        /// True when a window is both visible and not cloaked. Visibility alone is not enough for
        /// the shell's Start menu, whose window stays WS_VISIBLE the whole time it is put away.
        /// </summary>
        public static bool IsWindowShowing(IntPtr hwnd)
        {
            if (!IsWindowVisible(hwnd)) return false;

            return DwmGetWindowAttribute(hwnd, DWMWA_CLOAKED, out int cloaked, sizeof(int)) != 0 || cloaked == 0;
        }

        /// <summary>
        /// Names whatever currently holds the foreground, for the log. "Start did not appear" has
        /// several very different causes — it never opened, it opened and something closed it, or
        /// the keystroke toggled an already-open menu shut — and they are indistinguishable
        /// without knowing what was actually in front afterwards.
        /// </summary>
        public static string DescribeForegroundWindow()
        {
            IntPtr hwnd = GetForegroundWindow();
            if (hwnd == IntPtr.Zero) return "(nothing)";

            GetWindowThreadProcessId(hwnd, out uint pid);

            return $"{ProcessNameOf(pid)} (class {GetWindowClass(hwnd)})";
        }

        private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr OpenProcess(uint access, bool inherit, uint processId);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool QueryFullProcessImageName(IntPtr process, uint flags,
            System.Text.StringBuilder name, ref int size);

        /// <summary>
        /// A process's name, from its image path. Process.GetProcessById(..).ProcessName gets there
        /// by listing every process on the machine, which took long enough on the UI thread to
        /// cost the opening menu frames; this asks the one process directly.
        /// </summary>
        private static string ProcessNameOf(uint pid)
        {
            IntPtr process = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (process == IntPtr.Zero) return "?";

            try
            {
                var name = new System.Text.StringBuilder(260);
                int size = name.Capacity;
                return QueryFullProcessImageName(process, 0, name, ref size)
                    ? System.IO.Path.GetFileNameWithoutExtension(name.ToString(0, size))
                    : "?";
            }
            finally
            {
                CloseHandle(process);
            }
        }

        public static string GetWindowClass(IntPtr hwnd)
        {
            var buffer = new char[256];
            int len = GetClassName(hwnd, buffer, buffer.Length);
            return len > 0 ? new string(buffer, 0, len) : string.Empty;
        }

        /// <summary>Acquires SE_SHUTDOWN_NAME, required by <see cref="ExitWindowsEx"/>.</summary>
        public static bool AcquireShutdownPrivilege()
        {
            if (!OpenProcessToken(
                    System.Diagnostics.Process.GetCurrentProcess().Handle,
                    TOKEN_ADJUST_PRIVILEGES | TOKEN_QUERY,
                    out IntPtr token))
                return false;

            try
            {
                if (!LookupPrivilegeValue(null, "SeShutdownPrivilege", out LUID luid))
                    return false;

                var tp = new TOKEN_PRIVILEGES
                {
                    PrivilegeCount = 1,
                    Luid           = luid,
                    Attributes     = SE_PRIVILEGE_ENABLED
                };

                return AdjustTokenPrivileges(token, false, ref tp, 0, IntPtr.Zero, IntPtr.Zero);
            }
            finally
            {
                CloseHandle(token);
            }
        }
    }
}
