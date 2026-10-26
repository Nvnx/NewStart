using System.Runtime.InteropServices;
using Microsoft.Win32;
using NewStart.Services;

namespace NewStart.Interop
{
    /// <summary>
    /// Where the taskbar puts its icons: centred, as Windows 11 ships, or along the left as
    /// Windows 10 had them. The same switch as Settings → Personalization → Taskbar → Taskbar
    /// behaviors → Taskbar alignment, kept in the registry and picked up by the shell live once it
    /// is told the tray's settings changed.
    /// </summary>
    internal static class TaskbarAlignment
    {
        private const string Key   = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced";
        private const string Value = "TaskbarAl";   // 0 = left, 1 = centre

        private const int  WM_SETTINGCHANGE  = 0x001A;
        private const uint SMTO_ABORTIFHUNG  = 0x0002;
        private static readonly IntPtr HWND_BROADCAST = new(0xFFFF);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr SendMessageTimeout(IntPtr hwnd, int msg, IntPtr wParam, string lParam,
                                                        uint flags, uint timeout, out IntPtr result);

        /// <summary>Moves the taskbar's icons to the left, or back to the centre. Never throws.</summary>
        public static void Set(bool left)
        {
            try
            {
                using var key = Registry.CurrentUser.CreateSubKey(Key, writable: true);
                int want = left ? 0 : 1;

                // An absent value means the shell's default, which is centred.
                int now = key.GetValue(Value) is int current ? current : 1;
                if (now == want) return;

                key.SetValue(Value, want, RegistryValueKind.DWord);

                // Posted to everyone with a short timeout: a hung window must not hold Settings up.
                SendMessageTimeout(HWND_BROADCAST, WM_SETTINGCHANGE, IntPtr.Zero, "TraySettings",
                                   SMTO_ABORTIFHUNG, 200, out _);

                LogService.Info($"Taskbar icons aligned {(left ? "left" : "centre")} to match the menu.");
            }
            catch (Exception ex)
            {
                LogService.Warn($"Could not change the taskbar alignment: {ex.Message}");
            }
        }
    }
}
