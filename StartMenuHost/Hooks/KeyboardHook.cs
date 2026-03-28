using System.Diagnostics;
using System.Runtime.InteropServices;
using StartMenuHost.Interop;

namespace StartMenuHost.Hooks
{
    /// <summary>
    /// Low-level WH_KEYBOARD_LL hook that suppresses the Windows key and raises
    /// <see cref="WinKeyPressed"/> on each Win key up stroke.
    /// </summary>
    internal sealed class KeyboardHook : IDisposable
    {
        private IntPtr _hookHandle = IntPtr.Zero;
        private readonly NativeMethods.LowLevelKeyboardProc _proc;
        private bool _winKeyDown;
        private bool _disposed;

        public event EventHandler? WinKeyPressed;

        public KeyboardHook()
        {
            // Keep a rooted delegate so the GC cannot collect it while the hook is active.
            _proc = HookCallback;
        }

        public void Install()
        {
            if (_hookHandle != IntPtr.Zero) return;

            using var curProcess = Process.GetCurrentProcess();
            using var curModule  = curProcess.MainModule!;

            _hookHandle = NativeMethods.SetWindowsHookEx(
                NativeMethods.WH_KEYBOARD_LL,
                _proc,
                NativeMethods.GetModuleHandle(curModule.ModuleName),
                0);

            if (_hookHandle == IntPtr.Zero)
                throw new InvalidOperationException(
                    $"SetWindowsHookEx failed (Win32 error {Marshal.GetLastWin32Error()}).");
        }

        public void Uninstall()
        {
            if (_hookHandle != IntPtr.Zero)
            {
                NativeMethods.UnhookWindowsHookEx(_hookHandle);
                _hookHandle = IntPtr.Zero;
            }
        }

        private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0)
            {
                var kb = Marshal.PtrToStructure<NativeMethods.KBDLLHOOKSTRUCT>(lParam);
                bool isWin = kb.vkCode == NativeMethods.VK_LWIN || kb.vkCode == NativeMethods.VK_RWIN;

                if (isWin)
                {
                    int msg = wParam.ToInt32();
                    if (msg == NativeMethods.WM_KEYDOWN || msg == NativeMethods.WM_SYSKEYDOWN)
                    {
                        _winKeyDown = true;
                        return new IntPtr(1); // suppress
                    }
                    if (msg == NativeMethods.WM_KEYUP || msg == NativeMethods.WM_SYSKEYUP)
                    {
                        if (_winKeyDown)
                        {
                            _winKeyDown = false;
                            WinKeyPressed?.Invoke(this, EventArgs.Empty);
                        }
                        return new IntPtr(1); // suppress
                    }
                }
            }

            return NativeMethods.CallNextHookEx(_hookHandle, nCode, wParam, lParam);
        }

        public void Dispose()
        {
            if (!_disposed)
            {
                Uninstall();
                _disposed = true;
            }
        }
    }
}
