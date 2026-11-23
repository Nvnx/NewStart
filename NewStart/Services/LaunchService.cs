using System.Diagnostics;
using System.IO;
using NewStart.Interop;
using NewStart.Models;

namespace NewStart.Services
{
    /// <summary>Starts apps, files and URLs, and keeps the tallies that rank search results.</summary>
    public sealed class LaunchService
    {
        private readonly SettingsService _settings;

        public LaunchService(SettingsService settings) => _settings = settings;

        /// <summary>Raised when a launch fails, so the caller can surface it however it likes.</summary>
        public event EventHandler<string>? LaunchFailed;

        public void Launch(AppEntry app)
        {
            RecordUse(app.Id);

            // Packaged apps have no runnable path — they can only be started through AppsFolder.
            if (app.IsShellApp && !TryStart($@"{Shell.AppsFolder}\{app.Id}", silent: true))
            {
                if (TryStartExplorer($@"{Shell.AppsFolder}\{app.Id}")) return;
                if (!string.IsNullOrEmpty(app.FilePath)) { LaunchPath(app.FilePath); return; }
                Report(app.Name);
                return;
            }

            if (!app.IsShellApp) LaunchPath(app.Id);
        }

        /// <summary>
        /// Opens a file, folder or shortcut. Not tallied: the tallies rank apps, and recording every
        /// document opened from search or Recommended only grew the settings file without limit —
        /// and counted a fallback-index app, whose id is its path, twice per launch.
        /// </summary>
        public void LaunchPath(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            if (!TryStart(path, silent: true)) Report(path);
        }

        public void OpenUrl(string url)
        {
            if (!TryStart(url, silent: true)) Report(url);
        }

        /// <summary>
        /// Opens the chosen engine on <paramref name="query"/>.
        /// <para>
        /// Falls back to the default engine when the choice does not resolve — an empty custom
        /// address, or one that is not http(s). Silently searching somewhere else is a poor outcome, but
        /// it is a better one than a click that appears to do nothing at all, and the settings
        /// screen refuses to save an address that would land here.
        /// </para>
        /// </summary>
        public void OpenWebSearch(string query)
        {
            var settings = _settings.Settings;

            var url = SearchEngines.UrlFor(settings.SearchEngine, settings.SearchEngineUrl, query);

            if (url is null)
            {
                LogService.Warn($"No usable address for {settings.SearchEngine}; searching with " +
                                $"{SearchEngines.DisplayName(SearchEngines.Default)} instead.");

                url = SearchEngines.UrlFor(SearchEngines.Default, null, query);
            }

            if (url is not null) OpenUrl(url);
        }

        /// <summary>Opens Explorer with the item selected, resolving shortcuts to their target.</summary>
        public void OpenFileLocation(string? path)
        {
            if (string.IsNullOrWhiteSpace(path)) return;

            var target = path;
            if (Path.GetExtension(path).Equals(".lnk", StringComparison.OrdinalIgnoreCase))
                target = Shell.ResolveLnkTarget(path) ?? path;

            if (!File.Exists(target) && !Directory.Exists(target)) return;

            try
            {
                Process.Start(new ProcessStartInfo(SystemPaths.Resolve("explorer.exe"), $"/select,\"{target}\"")
                {
                    UseShellExecute = true
                });
            }
            catch { /* nothing useful to say if Explorer itself will not start */ }
        }

        // ── Internals ────────────────────────────────────────────────────────

        private static bool TryStart(string target, bool silent)
        {
            try
            {
                Process.Start(new ProcessStartInfo(SystemPaths.Resolve(target)) { UseShellExecute = true });
                return true;
            }
            catch when (silent)
            {
                return false;
            }
        }

        private static bool TryStartExplorer(string target)
        {
            try
            {
                Process.Start(new ProcessStartInfo(SystemPaths.Resolve("explorer.exe"), target) { UseShellExecute = true });
                return true;
            }
            catch { return false; }
        }

        private void RecordUse(string key)
        {
            if (string.IsNullOrEmpty(key)) return;

            var counts = _settings.Settings.LaunchCounts;
            counts[key] = counts.TryGetValue(key, out int n) ? n + 1 : 1;
            _settings.SaveDeferred();
        }

        private void Report(string what) =>
            LaunchFailed?.Invoke(this, what);
    }
}
