using System.Runtime.InteropServices;
using Microsoft.Win32;
using Windows.Devices.Radios;

namespace NewStart.Services
{
    /// <summary>
    /// The system switches the footer can carry: the Wi-Fi and Bluetooth radios, the volume of the
    /// default speakers, and the Windows light or dark theme.
    /// </summary>
    internal static class QuickToggles
    {
        // ── Radios ───────────────────────────────────────────────────────────

        private static async Task<Radio?> FindRadio(RadioKind kind)
        {
            try
            {
                await Radio.RequestAccessAsync();
                var radios = await Radio.GetRadiosAsync();
                return radios.FirstOrDefault(r => r.Kind == kind);
            }
            catch (Exception ex)
            {
                LogService.Debug($"Could not reach the {kind} radio: {ex.Message}");
                return null;
            }
        }

        /// <summary>Whether the radio is on, or null when this machine does not have one.</summary>
        public static async Task<bool?> RadioIsOn(RadioKind kind) =>
            await FindRadio(kind) is { } radio ? radio.State == RadioState.On : null;

        /// <summary>Flips the radio, and returns whether it is on now, or null if it could not be reached.</summary>
        public static async Task<bool?> ToggleRadio(RadioKind kind)
        {
            if (await FindRadio(kind) is not { } radio) return null;

            bool on = radio.State == RadioState.On;

            try
            {
                var result = await radio.SetStateAsync(on ? RadioState.Off : RadioState.On);
                if (result != RadioAccessStatus.Allowed) LogService.Warn($"{kind} radio: {result}.");
            }
            catch (Exception ex)
            {
                LogService.Warn($"Could not switch the {kind} radio: {ex.Message}");
            }

            return radio.State == RadioState.On;
        }

        // ── Volume ───────────────────────────────────────────────────────────

        [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E"), ClassInterface(ClassInterfaceType.None)]
        private class MMDeviceEnumerator { }

        [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"),
         InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDeviceEnumerator
        {
            void EnumAudioEndpoints(int dataFlow, int stateMask, out IntPtr devices);
            void GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice device);
        }

        [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"),
         InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDevice
        {
            void Activate([MarshalAs(UnmanagedType.LPStruct)] Guid iid, int clsCtx, IntPtr activationParams,
                          [MarshalAs(UnmanagedType.Interface)] out object endpoint);
        }

        [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"),
         InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioEndpointVolume
        {
            void RegisterControlChangeNotify(IntPtr notify);
            void UnregisterControlChangeNotify(IntPtr notify);
            void GetChannelCount(out uint count);
            void SetMasterVolumeLevel(float levelDb, ref Guid context);
            void SetMasterVolumeLevelScalar(float level, ref Guid context);
            void GetMasterVolumeLevel(out float levelDb);
            void GetMasterVolumeLevelScalar(out float level);
            void SetChannelVolumeLevel(uint channel, float levelDb, ref Guid context);
            void SetChannelVolumeLevelScalar(uint channel, float level, ref Guid context);
            void GetChannelVolumeLevel(uint channel, out float levelDb);
            void GetChannelVolumeLevelScalar(uint channel, out float level);
            void SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid context);
            void GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
        }

        private const int RenderFlow = 0, ConsoleRole = 0, ClsCtxAll = 23;

        /// <summary>
        /// Kept for the life of the process. The device and its volume control are asked for
        /// fresh each time — the default output changes as headphones come and go — and released
        /// straight after: a scroll over the volume button used to leave three COM objects behind
        /// per notch, for the finalizer to find whenever it got round to it.
        /// </summary>
        private static IMMDeviceEnumerator? _devices;

        /// <summary>Runs <paramref name="use"/> on the default speakers' volume control, or returns null without one.</summary>
        private static T? WithSpeakers<T>(Func<IAudioEndpointVolume, T> use) where T : struct
        {
            if (Speakers() is not { } speakers) return null;

            try     { return use(speakers); }
            finally { Marshal.ReleaseComObject(speakers); }
        }

        private static IAudioEndpointVolume? Speakers()
        {
            IMMDevice? device = null;
            try
            {
                _devices ??= (IMMDeviceEnumerator)new MMDeviceEnumerator();
                _devices.GetDefaultAudioEndpoint(RenderFlow, ConsoleRole, out device);
                device.Activate(typeof(IAudioEndpointVolume).GUID, ClsCtxAll, IntPtr.Zero, out object endpoint);
                return (IAudioEndpointVolume)endpoint;
            }
            catch (Exception ex)
            {
                // No speakers plugged in is an ordinary state to be in.
                LogService.Debug($"No default audio output: {ex.Message}");
                return null;
            }
            finally
            {
                if (device is not null) Marshal.ReleaseComObject(device);
            }
        }

        /// <summary>The volume from 0 to 100 and whether it is muted, or null with no audio output.</summary>
        public static (int Percent, bool Muted)? ReadVolume() => WithSpeakers(speakers =>
        {
            speakers.GetMasterVolumeLevelScalar(out float level);
            speakers.GetMute(out bool muted);
            return ((int)Math.Round(level * 100), muted);
        });

        public static void ToggleMute() => WithSpeakers(speakers =>
        {
            var context = Guid.Empty;
            speakers.GetMute(out bool muted);
            speakers.SetMute(!muted, ref context);
            return true;
        });

        /// <summary>Moves the volume by <paramref name="points"/> out of 100, unmuting on the way up.</summary>
        public static void NudgeVolume(int points) => WithSpeakers(speakers =>
        {
            var context = Guid.Empty;
            speakers.GetMasterVolumeLevelScalar(out float level);
            speakers.SetMasterVolumeLevelScalar(Math.Clamp(level + points / 100f, 0f, 1f), ref context);
            if (points > 0) speakers.SetMute(false, ref context);
            return true;
        });

        // ── Light and dark ───────────────────────────────────────────────────

        private const string ThemeKey = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr SendMessageTimeout(IntPtr hWnd, uint msg, IntPtr wParam, string lParam,
                                                        uint flags, uint timeout, out IntPtr result);

        private static readonly IntPtr HWND_BROADCAST = new(0xFFFF);
        private const uint WM_SETTINGCHANGE = 0x001A, SMTO_ABORTIFHUNG = 0x0002;

        /// <summary>Whether Windows' apps are set to dark.</summary>
        public static bool IsDarkTheme()
        {
            using var key = Registry.CurrentUser.OpenSubKey(ThemeKey);
            return key?.GetValue("AppsUseLightTheme") is int light && light == 0;
        }

        /// <summary>Switches apps and the shell together, and tells everything running to look again.</summary>
        public static void ToggleTheme()
        {
            int light = IsDarkTheme() ? 1 : 0;

            using (var key = Registry.CurrentUser.CreateSubKey(ThemeKey))
            {
                key.SetValue("AppsUseLightTheme",    light, RegistryValueKind.DWord);
                key.SetValue("SystemUsesLightTheme", light, RegistryValueKind.DWord);
            }

            // On the thread pool: every window in the system gets to answer this.
            Task.Run(() => SendMessageTimeout(HWND_BROADCAST, WM_SETTINGCHANGE, IntPtr.Zero, "ImmersiveColorSet",
                                              SMTO_ABORTIFHUNG, 1000, out _));
        }
    }
}
