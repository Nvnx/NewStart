using System.IO;
using System.Text.Json;
using NewStart.Models;

namespace NewStart.Services
{
    /// <summary>
    /// When each app first turned up in the index, which is what "Recently added" is built from:
    /// AppsFolder carries no install date that holds for packaged and Win32 apps alike.
    /// <para>
    /// The first index ever seen is the baseline — everything in it was already installed, so
    /// none of it is new. An app missing from one refresh keeps its date rather than losing it,
    /// so a namespace that comes back short once does not make half the list "recently added"
    /// when it recovers. Kept in a file of its own beside settings.json, which it would only bloat.
    /// </para>
    /// </summary>
    internal sealed class FirstSeenStore
    {
        private static readonly string StorePath = Path.Combine(SettingsService.DataDirectory, "apps-seen.json");

        /// <summary>How long an app counts as recently added, and how many the section shows at most.</summary>
        public static readonly TimeSpan Window = TimeSpan.FromDays(14);
        public const int MaxShown = 3;

        private Dictionary<string, DateTime>? _seen;

        /// <summary>
        /// Records anything not seen before and returns the apps added inside <see cref="Window"/>,
        /// newest first. Runs on the shell worker, which is the only caller.
        /// </summary>
        public List<AppEntry> Update(IReadOnlyList<AppEntry> apps)
        {
            _seen ??= Load();

            bool baseline = _seen.Count == 0;
            var  stamp    = baseline ? DateTime.MinValue : DateTime.UtcNow;
            bool changed  = false;

            foreach (var app in apps)
            {
                if (_seen.ContainsKey(app.Id)) continue;
                _seen[app.Id] = stamp;
                changed = true;
            }

            var since = DateTime.UtcNow - Window;

            // Forget apps that have gone, once they are too old to be shown anyway, so the file does
            // not keep every app ever installed. Not sooner: an app missing from one refresh and
            // back in the next must not come back as "recently added".
            if (!baseline && apps.Count > 0)
            {
                var present = new HashSet<string>(apps.Select(a => a.Id), StringComparer.OrdinalIgnoreCase);
                var gone    = _seen.Where(p => p.Value <= since && !present.Contains(p.Key)).Select(p => p.Key).ToList();

                foreach (var id in gone) _seen.Remove(id);
                changed |= gone.Count > 0;
            }

            if (changed) Save();

            return apps.Where(a => _seen.TryGetValue(a.Id, out var at) && at > since)
                       .OrderByDescending(a => _seen[a.Id])
                       .Take(MaxShown)
                       .ToList();
        }

        private static Dictionary<string, DateTime> Load()
        {
            try
            {
                if (File.Exists(StorePath) &&
                    JsonSerializer.Deserialize<Dictionary<string, DateTime>>(File.ReadAllText(StorePath)) is { } read)
                    return new Dictionary<string, DateTime>(read, StringComparer.OrdinalIgnoreCase);
            }
            catch (Exception ex)
            {
                LogService.Warn($"Could not read {StorePath}: {ex.Message}");
            }

            return new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        }

        private void Save()
        {
            try
            {
                Directory.CreateDirectory(SettingsService.DataDirectory);

                // Written beside and moved over, so a crash mid-write never leaves half a file.
                var temp = StorePath + ".tmp";
                File.WriteAllText(temp, JsonSerializer.Serialize(_seen));
                File.Move(temp, StorePath, overwrite: true);
            }
            catch (Exception ex)
            {
                LogService.Warn($"Could not write {StorePath}: {ex.Message}");
            }
        }
    }
}
