using System.Runtime.InteropServices;
using System.Windows.Input;
using System.Windows.Interop;
using NewStart.Interop;
using NewStart.Models;
using NewStart.Services;

namespace NewStart.Hooks
{
    /// <summary>
    /// A user-chosen global hotkey, registered with the system rather than filtered out of a
    /// low-level hook.
    /// <para>
    /// RegisterHotKey is the right tool here where the keyboard hook is not: the Windows key needs
    /// a hook because it has to be swallowed before the shell sees it, but an ordinary combination
    /// only needs to be claimed, and letting the system arbitrate means it fails loudly when
    /// another app already owns the combination instead of quietly fighting over every keystroke.
    /// </para>
    /// </summary>
    internal sealed class HotKeyService : IDisposable
    {
        private const int HotkeyId = 0xB001;

        private HwndSource? _sink;
        private bool        _registered;

        /// <summary>Raised on the UI thread when the combination is pressed.</summary>
        public event EventHandler? Pressed;

        public Hotkey Current { get; private set; } = Hotkey.None;

        /// <summary>
        /// Claims <paramref name="hotkey"/>, replacing any previous one. Returns false when the
        /// system refuses it, which almost always means another app got there first.
        /// </summary>
        public bool Register(Hotkey hotkey)
        {
            Unregister();

            if (!hotkey.IsUsable) return false;

            EnsureSink();
            if (_sink is null) return false;

            uint modifiers = NativeMethods.MOD_NOREPEAT;
            if (hotkey.Modifiers.HasFlag(ModifierKeys.Control)) modifiers |= NativeMethods.MOD_CONTROL;
            if (hotkey.Modifiers.HasFlag(ModifierKeys.Alt))     modifiers |= NativeMethods.MOD_ALT;
            if (hotkey.Modifiers.HasFlag(ModifierKeys.Shift))   modifiers |= NativeMethods.MOD_SHIFT;
            if (hotkey.Modifiers.HasFlag(ModifierKeys.Windows)) modifiers |= NativeMethods.MOD_WIN;

            uint vk = (uint)KeyInterop.VirtualKeyFromKey(hotkey.Key);

            _registered = NativeMethods.RegisterHotKey(_sink.Handle, HotkeyId, modifiers, vk);

            if (_registered)
            {
                Current = hotkey;
                LogService.Info($"Hotkey registered: {hotkey}");
            }
            else
            {
                LogService.Warn($"Hotkey '{hotkey}' refused by the system " +
                                $"(Win32 error {Marshal.GetLastWin32Error()}); another app probably owns it.");
            }

            return _registered;
        }

        public void Unregister()
        {
            if (_registered && _sink is not null)
                NativeMethods.UnregisterHotKey(_sink.Handle, HotkeyId);

            _registered = false;
            Current     = Hotkey.None;
        }

        /// <summary>
        /// A message-only window to receive WM_HOTKEY. Deliberately not the menu window: that one
        /// is created, hidden and shown on its own schedule, and the hotkey has to work regardless.
        /// </summary>
        private void EnsureSink()
        {
            if (_sink is not null) return;

            var parameters = new HwndSourceParameters("NewStart.Hotkey")
            {
                ParentWindow  = NativeMethods.HWND_MESSAGE,
                WindowStyle   = 0,
            };

            _sink = new HwndSource(parameters);
            _sink.AddHook(OnMessage);
        }

        private IntPtr OnMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg != NativeMethods.WM_HOTKEY || wParam.ToInt32() != HotkeyId) return IntPtr.Zero;

            handled = true;
            Pressed?.Invoke(this, EventArgs.Empty);
            return IntPtr.Zero;
        }

        public void Dispose()
        {
            Unregister();

            _sink?.RemoveHook(OnMessage);
            _sink?.Dispose();
            _sink = null;
        }
    }
}
