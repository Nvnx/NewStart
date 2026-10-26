using NewStart.Models;

namespace NewStart.Services
{
    /// <summary>
    /// Small hand-maintained list of Settings pages. Windows Search does not index ms-settings
    /// URIs, so without this "bluetooth" or "display" finds nothing useful — which is most of what
    /// people type the Start menu looking for.
    /// </summary>
    public static class SystemSettingsCatalog
    {
        private static readonly (string Name, string Uri, string Keywords)[] Pages =
        {
            ("Display settings",          "ms-settings:display",              "screen resolution scale monitor brightness night light"),
            ("Sound settings",            "ms-settings:sound",                "audio volume speakers microphone output input"),
            ("Notifications",             "ms-settings:notifications",        "focus assist alerts do not disturb"),
            ("Power & battery",           "ms-settings:powersleep",           "sleep screen timeout battery saver"),
            ("Storage",                   "ms-settings:storagesense",          "disk space cleanup temporary files"),
            ("Bluetooth & devices",       "ms-settings:bluetooth",            "pair device headphones mouse keyboard"),
            ("Printers & scanners",       "ms-settings:printers",             "print scanner add printer"),
            ("Mouse",                     "ms-settings:mousetouchpad",        "pointer cursor speed scroll"),
            ("Touchpad",                  "ms-settings:devices-touchpad",     "gestures trackpad"),
            ("Network & internet",        "ms-settings:network",              "wifi ethernet internet connection"),
            ("Wi-Fi",                     "ms-settings:network-wifi",         "wireless wlan hotspot"),
            ("VPN",                       "ms-settings:network-vpn",          "virtual private network"),
            ("Personalization",           "ms-settings:personalization",      "theme wallpaper appearance"),
            ("Background",                "ms-settings:personalization-background", "wallpaper desktop picture slideshow"),
            ("Colors",                    "ms-settings:colors",               "accent colour dark mode light mode theme"),
            ("Themes",                    "ms-settings:themes",               "desktop theme cursor sounds"),
            ("Taskbar",                   "ms-settings:taskbar",              "taskbar alignment corner icons"),
            ("Start",                     "ms-settings:personalization-start", "start menu layout pinned recommended"),
            ("Apps & features",           "ms-settings:appsfeatures",         "uninstall installed programs remove app"),
            ("Default apps",              "ms-settings:defaultapps",          "browser default file associations"),
            ("Startup apps",              "ms-settings:startupapps",          "launch on boot autostart"),
            ("Accounts",                  "ms-settings:yourinfo",             "user account profile picture"),
            ("Sign-in options",           "ms-settings:signinoptions",        "password pin hello fingerprint face"),
            ("Windows Update",            "ms-settings:windowsupdate",        "update patch upgrade check for updates"),
            ("Windows Security",          "windowsdefender:",                 "antivirus defender firewall virus protection"),
            ("Privacy & security",        "ms-settings:privacy",              "permissions camera microphone location"),
            ("Date & time",               "ms-settings:dateandtime",          "clock timezone sync time"),
            ("Language & region",         "ms-settings:regionlanguage",       "keyboard layout locale input language"),
            ("Accessibility",             "ms-settings:easeofaccess",         "narrator magnifier contrast captions"),
            ("Multitasking",              "ms-settings:multitasking",         "snap windows alt tab desktops"),
            ("About this PC",             "ms-settings:about",                "system info specs device name rename pc"),
            ("Recovery",                  "ms-settings:recovery",             "reset this pc restore advanced startup"),
            ("Troubleshoot",              "ms-settings:troubleshoot",         "fix problems diagnostics"),
            ("Task Manager",              "taskmgr.exe",                      "processes performance cpu memory kill"),
            ("Control Panel",             "control.exe",                      "legacy classic settings"),
        };

        /// <summary>Ranked matches for <paramref name="query"/>, best first.</summary>
        public static List<SearchResultItem> Search(string query, int max)
        {
            var results = new List<SearchResultItem>();
            if (string.IsNullOrWhiteSpace(query)) return results;

            var q = query.Trim();
            var scored = new List<(int Score, string Name, string Uri)>();

            foreach (var (name, uri, keywords) in Pages)
            {
                int score = Rank(name, keywords, q);
                if (score >= 0) scored.Add((score, name, uri));
            }

            scored.Sort((a, b) => a.Score != b.Score
                ? a.Score.CompareTo(b.Score)
                : string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase));

            foreach (var (_, name, uri) in scored)
            {
                if (results.Count >= max) break;
                results.Add(new SearchResultItem
                {
                    Name   = name,
                    Target = uri,
                    Kind   = SearchResultKind.Setting,
                });
            }

            return results;
        }

        private static int Rank(string name, string keywords, string query)
        {
            const StringComparison Ci = StringComparison.CurrentCultureIgnoreCase;

            if (name.Equals(query, Ci))     return 0;
            if (name.StartsWith(query, Ci)) return 1;
            if (name.Contains(query, Ci))   return 2;

            foreach (var word in keywords.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                if (word.Equals(query, Ci))     return 3;
                if (word.StartsWith(query, Ci)) return 4;
            }

            return -1;
        }
    }
}
