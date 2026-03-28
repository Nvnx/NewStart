using System.IO;
using System.Text.Json;
using Microsoft.Win32;
using StartMenuHost.Models;

namespace StartMenuHost.Services
{
    public class SettingsService
    {
        private static readonly string SettingsPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "StartMenuHost", "settings.json");

        private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };

        public AppSettings Settings { get; private set; } = new();

        public void Load()
        {
            try
            {
                if (File.Exists(SettingsPath))
                    Settings = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(SettingsPath), JsonOpts)
                               ?? new AppSettings();
            }
            catch
            {
                Settings = new AppSettings();
            }
        }

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
                File.WriteAllText(SettingsPath, JsonSerializer.Serialize(Settings, JsonOpts));
            }
            catch { /* best-effort */ }
        }

        public void ApplyStartWithWindows(bool enable)
        {
            const string keyPath   = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run";
            const string valueName = "StartMenuHost";

            using var key = Registry.CurrentUser.OpenSubKey(keyPath, writable: true);
            if (key == null) return;

            if (enable)
            {
                var exe = System.Diagnostics.Process.GetCurrentProcess().MainModule?.FileName ?? string.Empty;
                key.SetValue(valueName, $"\"{exe}\"");
            }
            else
            {
                key.DeleteValue(valueName, throwOnMissingValue: false);
            }
        }
    }
}
