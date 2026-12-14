using System.IO;
using System.Runtime.InteropServices;
using NewStart.Interop;
using NewStart.Models;

namespace NewStart.Services
{
    /// <summary>
    /// Builds and maintains the list of launchable apps.
    /// <para>
    /// The index comes from the AppsFolder shell namespace — the same source Windows' own All Apps
    /// list uses — so packaged (Store/UWP) apps appear alongside Win32 ones, already de-duplicated
    /// and with the display names Windows shows. Scanning Start Menu shortcuts is kept only as a
    /// fallback for when that namespace is unavailable.
    /// </para>
    /// </summary>
    public sealed class AppIndexService
    {
        private static readonly string[] StartMenuRoots =
        {
            Environment.GetFolderPath(Environment.SpecialFolder.StartMenu),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu),
        };

        private readonly List<FileSystemWatcher> _watchers = new();
        private readonly object                  _refreshGate = new();

        /// <summary>
        /// The list and its lookup tables are swapped as one reference. Publishing them separately
        /// opened a window where IsLoaded already reported true but the id lookup was still empty,
        /// which silently produced an empty pinned grid.
        /// </summary>
        private sealed record Snapshot(
            IReadOnlyList<AppEntry>              Apps,
            IReadOnlyDictionary<string, AppEntry> ById,
            IReadOnlyDictionary<string, AppEntry> ByPath,
            IReadOnlyList<AppEntry>              RecentlyAdded)
        {
            public static readonly Snapshot Empty = new(
                Array.Empty<AppEntry>(),
                new Dictionary<string, AppEntry>(StringComparer.OrdinalIgnoreCase),
                new Dictionary<string, AppEntry>(StringComparer.OrdinalIgnoreCase),
                Array.Empty<AppEntry>());
        }

        private volatile Snapshot _snapshot = Snapshot.Empty;

        private readonly FirstSeenStore _firstSeen = new();

        private Task?  _inFlight;
        private bool   _refreshAgain;
        private Timer? _debounce;

        /// <summary>Raised on the shell worker thread once a refresh has produced a new index.</summary>
        public event EventHandler? Changed;

        public IReadOnlyList<AppEntry> Apps => _snapshot.Apps;

        /// <summary>Apps that first appeared in the last couple of weeks, newest first; a few at most.</summary>
        public IReadOnlyList<AppEntry> RecentlyAdded => _snapshot.RecentlyAdded;

        public bool IsLoaded => _snapshot.Apps.Count > 0;

        // ── Indexing ─────────────────────────────────────────────────────────

        /// <summary>
        /// Rebuilds the index. Concurrent callers share the in-flight refresh, which runs once more
        /// if asked for while it was already enumerating: an installer that drops its shortcut
        /// mid-scan would otherwise be missed until the next unrelated change.
        /// </summary>
        public Task RefreshAsync()
        {
            lock (_refreshGate)
            {
                if (_inFlight is { IsCompleted: false })
                {
                    _refreshAgain = true;
                    return _inFlight;
                }

                _refreshAgain = false;
                _inFlight = ShellWorker.Run(() =>
                {
                    do
                    {
                        lock (_refreshGate) _refreshAgain = false;
                        Publish(Enumerate());
                    }
                    while (RefreshRequestedSince());
                });

                return _inFlight;
            }
        }

        private bool RefreshRequestedSince()
        {
            lock (_refreshGate) return _refreshAgain;
        }

        /// <summary>Swaps in a new index. Internal so the tests can give it apps without the shell.</summary>
        internal void Publish(List<AppEntry> apps)
        {
            var byId = apps.GroupBy(a => a.Id, StringComparer.OrdinalIgnoreCase)
                           .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var byPath = apps.Where(a => !string.IsNullOrEmpty(a.FilePath))
                             .GroupBy(a => a.FilePath!, StringComparer.OrdinalIgnoreCase)
                             .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            // The shortcut-scan fallback keys apps by .lnk path rather than AppsFolder id; counting
            // those as first sightings would make every app "recently added" at once.
            IReadOnlyList<AppEntry> recent = apps.All(a => a.IsShellApp)
                ? _firstSeen.Update(apps)
                : _snapshot.RecentlyAdded;

            _snapshot = new Snapshot(apps, byId, byPath, recent);

            Changed?.Invoke(this, EventArgs.Empty);
        }

        // Runs on the shell worker.
        private static List<AppEntry> Enumerate()
        {
            var apps = EnumerateAppsFolder();

            // A near-empty result means the namespace failed rather than that nothing is installed.
            return apps.Count >= 5 ? apps : ScanStartMenuShortcuts();
        }

        private static List<AppEntry> EnumerateAppsFolder()
        {
            var apps = new List<AppEntry>(256);

            var folder = Shell.CreateItem(Shell.AppsFolder);
            if (folder is null) return apps;

            try
            {
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                foreach (var child in Shell.EnumerateChildren(folder))
                {
                    try
                    {
                        var name = Shell.GetDisplayName(child, Shell.SIGDN_NORMALDISPLAY);
                        var id   = Shell.GetDisplayName(child, Shell.SIGDN_PARENTRELATIVEPARSING);

                        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(id)) continue;
                        if (!seen.Add(id)) continue;

                        var path = Shell.GetDisplayName(child, Shell.SIGDN_FILESYSPATH);

                        apps.Add(new AppEntry
                        {
                            Id       = id,
                            Name     = name.Trim(),
                            FilePath = string.IsNullOrWhiteSpace(path) ? null : path,
                        });
                    }
                    catch { /* skip malformed entries */ }
                    finally
                    {
                        Marshal.FinalReleaseComObject(child);
                    }
                }
            }
            catch { /* fall through to whatever we collected */ }
            finally
            {
                Marshal.FinalReleaseComObject(folder);
            }

            Sort(apps);
            return apps;
        }

        private static List<AppEntry> ScanStartMenuShortcuts()
        {
            var apps = new List<AppEntry>(128);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var root in StartMenuRoots)
            {
                if (string.IsNullOrEmpty(root) || !Directory.Exists(root)) continue;

                IEnumerable<string> files;
                try   { files = Directory.EnumerateFiles(root, "*.lnk", SearchOption.AllDirectories); }
                catch { continue; }

                foreach (var file in files)
                {
                    var name = Path.GetFileNameWithoutExtension(file);
                    if (string.IsNullOrWhiteSpace(name) || !seen.Add(name)) continue;

                    apps.Add(new AppEntry
                    {
                        Id         = file,
                        Name       = name,
                        FilePath   = file,
                        IsShellApp = false,
                    });
                }
            }

            Sort(apps);
            return apps;
        }

        private static void Sort(List<AppEntry> apps) =>
            apps.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase));

        // ── Lookup ───────────────────────────────────────────────────────────

        public AppEntry? FindById(string? id) =>
            !string.IsNullOrEmpty(id) && _snapshot.ById.TryGetValue(id, out var app) ? app : null;

        public AppEntry? FindByPath(string? path) =>
            !string.IsNullOrEmpty(path) && _snapshot.ByPath.TryGetValue(path, out var app) ? app : null;

        /// <summary>Resolves a saved pin, preferring its id and falling back to its old path.</summary>
        public AppEntry? Resolve(PinnedApp pin) => FindById(pin.Id) ?? FindByPath(pin.Path);

        // ── Search ───────────────────────────────────────────────────────────

        /// <summary>
        /// Ranks the index against <paramref name="query"/>. Runs in-memory against a few hundred
        /// strings, so it is cheap enough to call on every keystroke from the UI thread.
        /// </summary>
        public List<AppEntry> Search(string query, int max, IReadOnlyDictionary<string, int>? launchCounts = null)
        {
            var results = new List<AppEntry>();
            if (string.IsNullOrWhiteSpace(query)) return results;

            var q = query.Trim();
            var scored = new List<(AppEntry App, int Score, int Uses)>();

            foreach (var app in _snapshot.Apps)
            {
                int score = Score(app.Name, q);
                if (score < 0) continue;

                int uses = 0;
                launchCounts?.TryGetValue(app.Id, out uses);
                scored.Add((app, score, uses));
            }

            scored.Sort((x, y) =>
            {
                int c = x.Score.CompareTo(y.Score);
                if (c != 0) return c;
                c = y.Uses.CompareTo(x.Uses);                    // more-used wins ties
                if (c != 0) return c;
                c = x.App.Name.Length.CompareTo(y.App.Name.Length);
                return c != 0 ? c : string.Compare(x.App.Name, y.App.Name, StringComparison.CurrentCultureIgnoreCase);
            });

            for (int i = 0; i < scored.Count && results.Count < max; i++)
                results.Add(scored[i].App);

            return results;
        }

        /// <summary>Lower is better; -1 means no match.</summary>
        private static int Score(string name, string query)
        {
            const StringComparison Ci = StringComparison.CurrentCultureIgnoreCase;

            if (name.Equals(query, Ci))     return 0;
            if (name.StartsWith(query, Ci)) return 10;

            int wordRank = WordStartRank(name, query);
            if (wordRank >= 0) return 20 + Math.Min(wordRank, 9);

            if (IsAcronym(name, query)) return 40;

            int at = name.IndexOf(query, Ci);
            if (at >= 0) return 60 + Math.Min(at, 20);

            return IsSubsequence(name, query) ? 90 : -1;
        }

        /// <summary>Index of the word that <paramref name="query"/> prefixes, or -1.</summary>
        private static int WordStartRank(string name, string query)
        {
            int word = 0;
            for (int i = 1; i < name.Length; i++)
            {
                char prev = name[i - 1];
                bool boundary = prev is ' ' or '-' or '_' or '.' or '(' or '/';
                if (!boundary) continue;

                word++;
                if (string.Compare(name, i, query, 0, query.Length,
                                   StringComparison.CurrentCultureIgnoreCase) == 0)
                    return word;
            }
            return -1;
        }

        /// <summary>Matches "vsc" against "Visual Studio Code".</summary>
        private static bool IsAcronym(string name, string query)
        {
            if (query.Length < 2) return false;

            int q = 0;
            for (int i = 0; i < name.Length && q < query.Length; i++)
            {
                bool initial = i == 0 || name[i - 1] is ' ' or '-' or '_' or '.';
                if (initial && char.ToUpperInvariant(name[i]) == char.ToUpperInvariant(query[q]))
                    q++;
            }
            return q == query.Length;
        }

        /// <summary>Matches "chrm" against "Chrome" — the loosest tier, ranked last.</summary>
        private static bool IsSubsequence(string name, string query)
        {
            int q = 0;
            for (int i = 0; i < name.Length && q < query.Length; i++)
                if (char.ToUpperInvariant(name[i]) == char.ToUpperInvariant(query[q]))
                    q++;
            return q == query.Length;
        }

        // ── Change tracking ──────────────────────────────────────────────────

        /// <summary>
        /// Re-indexes a few seconds after the Start Menu folders change, so installs and uninstalls
        /// show up without polling.
        /// </summary>
        public void StartWatching()
        {
            _debounce ??= new Timer(_ => RefreshAsync(), null, Timeout.Infinite, Timeout.Infinite);

            foreach (var root in StartMenuRoots)
            {
                if (string.IsNullOrEmpty(root) || !Directory.Exists(root)) continue;

                try
                {
                    var watcher = new FileSystemWatcher(root)
                    {
                        IncludeSubdirectories = true,
                        NotifyFilter          = NotifyFilters.FileName | NotifyFilters.DirectoryName,
                        EnableRaisingEvents   = true,
                    };

                    void Bump(object? _, FileSystemEventArgs __) => ScheduleRefresh();
                    watcher.Created += Bump;
                    watcher.Deleted += Bump;
                    watcher.Renamed += (_, _) => ScheduleRefresh();

                    _watchers.Add(watcher);
                }
                catch { /* watching is best-effort */ }
            }
        }

        private void ScheduleRefresh() => _debounce?.Change(TimeSpan.FromSeconds(3), Timeout.InfiniteTimeSpan);

        public void StopWatching()
        {
            foreach (var watcher in _watchers) watcher.Dispose();
            _watchers.Clear();
            _debounce?.Dispose();
            _debounce = null;
        }
    }
}
