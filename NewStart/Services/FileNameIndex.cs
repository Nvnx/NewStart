using System.Collections.Concurrent;
using System.IO;
using NewStart.Models;

namespace NewStart.Services
{
    /// <summary>
    /// Every file and folder name under the user's own folders, held in memory so a search can
    /// match them on the keystroke instead of waiting on the Windows Search index.
    /// <para>
    /// Names only — no contents, nothing written to disk. Built on a background thread a little
    /// after start-up, then kept current by watchers: a file that appears or goes shows up in the
    /// next search at once, and a quiet rebuild follows to settle anything the events did not
    /// say (a renamed folder's contents, a watcher whose buffer overflowed).
    /// </para>
    /// <para>
    /// The Windows Search index is still asked afterwards and merged in underneath; it covers
    /// places this does not, and contents. This is what makes the common case instant.
    /// </para>
    /// </summary>
    public sealed class FileNameIndex : IDisposable
    {
        /// <summary>Past this many entries the scan stops: a bound on memory and rebuild time.</summary>
        public const int MaxEntries = 250_000;

        private const int MaxDepth = 16;

        /// <summary>Folders full of files nobody looks for by name, and that dwarf everything else.</summary>
        private static readonly HashSet<string> SkippedFolders = new(StringComparer.OrdinalIgnoreCase)
        {
            "node_modules", "__pycache__", "$RECYCLE.BIN", "System Volume Information",
            DataLocation.PortableFolderName,
        };

        /// <summary>Wait this long after the last change before rebuilding…</summary>
        private static readonly TimeSpan QuietPeriod = TimeSpan.FromSeconds(20);

        /// <summary>…and never rebuild more often than this, however busy a folder is.</summary>
        private static readonly TimeSpan MinRebuildGap = TimeSpan.FromMinutes(2);

        private readonly record struct Entry(string Name, int Folder, bool IsFolder);

        /// <summary>One scan's result, swapped in whole: searches never see one half built.</summary>
        private sealed record Snapshot(string[] Folders, Entry[] Entries);

        private volatile Snapshot? _snapshot;

        /// <summary>Changes the watchers have reported since the snapshot was taken, by full path.</summary>
        private readonly ConcurrentDictionary<string, bool> _added   = new(StringComparer.OrdinalIgnoreCase);
        private readonly ConcurrentDictionary<string, byte> _removed = new(StringComparer.OrdinalIgnoreCase);

        private readonly IReadOnlyList<string> _roots;
        private readonly List<FileSystemWatcher> _watchers = new();
        private readonly object _gate = new();
        private Timer?  _rebuild;
        private bool    _enabled;
        private int     _building;
        private long    _lastBuiltAt = long.MinValue / 2;

        public FileNameIndex() : this(DefaultRoots()) { }

        /// <summary>An index over <paramref name="roots"/>; the tests give it a folder of their own.</summary>
        internal FileNameIndex(IEnumerable<string> roots) => _roots = Distinct(roots);

        /// <summary>Whether a scan has finished, so a search can be answered from memory.</summary>
        public bool IsReady => _snapshot is not null;

        public int Count => _snapshot?.Entries.Length ?? 0;

        /// <summary>Raised on a background thread when a rebuild has been published.</summary>
        public event EventHandler? Rebuilt;

        // ── Roots ────────────────────────────────────────────────────────────

        /// <summary>Desktop, Documents, Downloads, Pictures, Music, Videos and OneDrive.</summary>
        public static IReadOnlyList<string> DefaultRoots()
        {
            var roots = new List<string>
            {
                Environment.GetFolderPath(Environment.SpecialFolder.Desktop),
                Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"),
                Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
                Environment.GetFolderPath(Environment.SpecialFolder.MyMusic),
                Environment.GetFolderPath(Environment.SpecialFolder.MyVideos),
            };

            if (Environment.GetEnvironmentVariable("OneDrive") is { Length: > 0 } oneDrive) roots.Add(oneDrive);

            return roots;
        }

        /// <summary>Existing folders only, and none inside another: Documents under OneDrive is scanned once.</summary>
        private static List<string> Distinct(IEnumerable<string> roots)
        {
            var full = roots.Where(r => !string.IsNullOrWhiteSpace(r))
                            .Select(r => Path.TrimEndingDirectorySeparator(Path.GetFullPath(r)))
                            .Where(Directory.Exists)
                            .Distinct(StringComparer.OrdinalIgnoreCase)
                            .OrderBy(r => r.Length)
                            .ToList();

            var kept = new List<string>();
            foreach (var root in full)
                if (!kept.Any(k => IsUnder(root, k))) kept.Add(root);
            return kept;
        }

        private static bool IsUnder(string path, string folder) =>
            path.Length > folder.Length &&
            path.StartsWith(folder, StringComparison.OrdinalIgnoreCase) &&
            path[folder.Length] == Path.DirectorySeparatorChar;

        // ── Lifetime ─────────────────────────────────────────────────────────

        /// <summary>
        /// Starts (or stops) indexing. The first build waits <paramref name="delay"/> so it does not
        /// compete with start-up; turning it off drops the index and its watchers at once.
        /// </summary>
        public void SetEnabled(bool enabled, TimeSpan delay)
        {
            lock (_gate)
            {
                if (enabled == _enabled) return;
                _enabled = enabled;

                if (!enabled)
                {
                    StopWatching();
                    _rebuild?.Change(Timeout.Infinite, Timeout.Infinite);
                    _snapshot = null;
                    _added.Clear();
                    _removed.Clear();
                    return;
                }

                _rebuild ??= new Timer(_ => RebuildFromTimer(), null, Timeout.Infinite, Timeout.Infinite);
                _rebuild.Change(delay, Timeout.InfiniteTimeSpan);
            }
        }

        public void Dispose()
        {
            lock (_gate)
            {
                _enabled = false;
                StopWatching();
                _rebuild?.Dispose();
                _rebuild = null;
            }
        }

        private void RebuildFromTimer()
        {
            if (!_enabled) return;

            // Busy folder: come back when the gap has passed rather than rescanning on every burst.
            long wait = (long)MinRebuildGap.TotalMilliseconds - (Environment.TickCount64 - Interlocked.Read(ref _lastBuiltAt));
            if (wait > 0 && IsReady)
            {
                lock (_gate) _rebuild?.Change(TimeSpan.FromMilliseconds(wait), Timeout.InfiniteTimeSpan);
                return;
            }

            // A thread of its own, below normal: a scan is seconds of disk work nobody is waiting on.
            new Thread(() =>
            {
                try
                {
                    Build();
                }
                catch (Exception ex)
                {
                    LogService.Warn($"File name index: rebuild failed: {ex.Message}");
                }

                lock (_gate)
                    if (_enabled && _watchers.Count == 0) StartWatching();
            })
            {
                IsBackground = true,
                Name         = "FileNameIndex",
                Priority     = ThreadPriority.BelowNormal,
            }.Start();
        }

        // ── Building ─────────────────────────────────────────────────────────

        /// <summary>Scans every root now, on the calling thread, and publishes the result.</summary>
        internal void Build()
        {
            if (Interlocked.Exchange(ref _building, 1) == 1) return;

            try
            {
                long started = Environment.TickCount64;

                // Changes that arrive during the scan are kept: the scan may already have passed
                // the folder they happened in. Only those from before it are settled by it.
                var addedBefore   = _added.Keys.ToList();
                var removedBefore = _removed.Keys.ToList();

                var folders = new List<string>(4096);
                var entries = new List<Entry>(16384);

                foreach (var root in _roots)
                {
                    if (entries.Count >= MaxEntries) break;
                    Scan(root, folders, entries);
                }

                _snapshot = new Snapshot(folders.ToArray(), entries.ToArray());

                foreach (var path in addedBefore)   _added.TryRemove(path, out _);
                foreach (var path in removedBefore) _removed.TryRemove(path, out _);

                Interlocked.Exchange(ref _lastBuiltAt, Environment.TickCount64);
                LogService.Debug($"File name index: {entries.Count:N0} names in {Environment.TickCount64 - started} ms" +
                                 (entries.Count >= MaxEntries ? " (limit reached)" : string.Empty));
            }
            finally
            {
                Interlocked.Exchange(ref _building, 0);
            }

            Rebuilt?.Invoke(this, EventArgs.Empty);
        }

        private static readonly EnumerationOptions ListOptions = new()
        {
            RecurseSubdirectories = false,
            IgnoreInaccessible    = true,
            AttributesToSkip      = FileAttributes.Hidden | FileAttributes.System,
            ReturnSpecialDirectories = false,
        };

        private static void Scan(string root, List<string> folders, List<Entry> entries)
        {
            var pending = new Stack<(string Path, int Depth)>();
            pending.Push((root, 0));

            while (pending.Count > 0 && entries.Count < MaxEntries)
            {
                var (dir, depth) = pending.Pop();
                int folder = folders.Count;
                folders.Add(dir);

                IEnumerable<FileSystemInfo> children;
                try   { children = new DirectoryInfo(dir).EnumerateFileSystemInfos("*", ListOptions); }
                catch { continue; }

                try
                {
                    foreach (var child in children)
                    {
                        if (entries.Count >= MaxEntries) break;

                        bool isFolder = (child.Attributes & FileAttributes.Directory) != 0;
                        if (isFolder && Skip(child)) continue;

                        entries.Add(new Entry(child.Name, folder, isFolder));
                        if (isFolder && depth < MaxDepth) pending.Push((child.FullName, depth + 1));
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // A folder that went away or locked us out mid-listing: keep what was read.
                }
            }
        }

        /// <summary>
        /// Folders left out: dot folders (.git, .vs, .venv…), the bulky ones in <see cref="SkippedFolders"/>,
        /// and links. A junction or symbolic link can point back up the tree; OneDrive's own
        /// placeholders are reparse points too, but have no link target, so they are kept.
        /// </summary>
        private static bool Skip(FileSystemInfo folder)
        {
            if (folder.Name.StartsWith('.') || SkippedFolders.Contains(folder.Name)) return true;

            if ((folder.Attributes & FileAttributes.ReparsePoint) == 0) return false;
            try   { return folder.LinkTarget is not null; }
            catch { return true; }
        }

        // ── Watching ─────────────────────────────────────────────────────────

        private void StartWatching()
        {
            foreach (var root in _roots)
            {
                try
                {
                    var watcher = new FileSystemWatcher(root)
                    {
                        IncludeSubdirectories = true,
                        NotifyFilter          = NotifyFilters.FileName | NotifyFilters.DirectoryName,
                        InternalBufferSize    = 64 * 1024,
                    };

                    watcher.Created += (_, e) => NoteAdded(e.FullPath);
                    watcher.Deleted += (_, e) => NoteRemoved(e.FullPath);
                    watcher.Renamed += (_, e) => { NoteRemoved(e.OldFullPath); NoteAdded(e.FullPath); };
                    watcher.Error   += (_, _) => ScheduleRebuild();

                    watcher.EnableRaisingEvents = true;
                    _watchers.Add(watcher);
                }
                catch (Exception ex)
                {
                    LogService.Debug($"File name index: cannot watch {root}: {ex.Message}");
                }
            }
        }

        private void StopWatching()
        {
            foreach (var watcher in _watchers) watcher.Dispose();
            _watchers.Clear();
        }

        internal void NoteAdded(string path)
        {
            if (!_enabled && _snapshot is null) return;
            if (IsHiddenPath(path)) return;

            _removed.TryRemove(path, out _);

            bool isFolder;
            try   { isFolder = Directory.Exists(path); }
            catch { isFolder = false; }

            _added[path] = isFolder;
            ScheduleRebuild();
        }

        internal void NoteRemoved(string path)
        {
            if (!_enabled && _snapshot is null) return;

            _added.TryRemove(path, out _);
            _removed[path] = 0;
            ScheduleRebuild();
        }

        /// <summary>Anything in or under a folder the scan leaves out stays out between rebuilds too.</summary>
        private bool IsHiddenPath(string path)
        {
            var root = _roots.FirstOrDefault(r => IsUnder(path, r));
            if (root is null) return true;

            foreach (var part in path[(root.Length + 1)..].Split(Path.DirectorySeparatorChar))
                if (part.StartsWith('.') || SkippedFolders.Contains(part)) return true;
            return false;
        }

        private void ScheduleRebuild()
        {
            lock (_gate)
                if (_enabled) _rebuild?.Change(QuietPeriod, Timeout.InfiniteTimeSpan);
        }

        // ── Searching ────────────────────────────────────────────────────────

        /// <summary>
        /// The best <paramref name="max"/> names matching <paramref name="query"/>, best first:
        /// the whole name, then the start of it, then the start of a word in it, then anywhere.
        /// Empty until the first scan has finished, or for a query under two characters, which
        /// would match half the disk.
        /// </summary>
        /// <param name="folders">True for folders only, false for files only, null for both.</param>
        public List<SearchResultItem> Search(string query, int max, bool? folders = null)
        {
            var results = new List<SearchResultItem>();
            var snapshot = _snapshot;
            query = query.Trim();

            if (snapshot is null || max <= 0 || query.Length < 2) return results;

            // The scan is a few hundred thousand IndexOf calls. Collecting is capped per tier, so
            // a common query does not go on to sort a hundred thousand matches, while a better
            // match late in the list still gets in.
            const int CollectPerTier = 2000;
            var tierCounts = new int[61];
            var found = new List<(string Name, string Path, bool IsFolder, int Score)>();

            foreach (var entry in snapshot.Entries)
            {
                if (folders is { } f && entry.IsFolder != f) continue;

                int score = Score(entry.Name, query);
                if (score < 0 || tierCounts[score]++ >= CollectPerTier) continue;

                var path = Path.Combine(snapshot.Folders[entry.Folder], entry.Name);
                found.Add((entry.Name, path, entry.IsFolder, score));
            }

            foreach (var (path, isFolder) in _added)
            {
                if (folders is { } f && isFolder != f) continue;

                var name  = Path.GetFileName(path);
                int score = Score(name, query);
                if (score >= 0) found.Add((name, path, isFolder, score));
            }

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var hit in found.OrderBy(h => h.Score)
                                     .ThenBy(h => h.Name.Length)
                                     .ThenBy(h => h.Path.Length)
                                     .ThenBy(h => h.Name, StringComparer.CurrentCultureIgnoreCase))
            {
                if (results.Count >= max) break;
                if (IsRemoved(hit.Path) || !seen.Add(hit.Path)) continue;

                results.Add(new SearchResultItem
                {
                    Name    = hit.Name,
                    Target  = hit.Path,
                    Kind    = hit.IsFolder ? SearchResultKind.Folder : SearchResultKind.File,
                    IconKey = hit.Path,
                });
            }

            return results;
        }

        /// <summary>Gone since the scan, itself or a folder it was in.</summary>
        private bool IsRemoved(string path)
        {
            if (_removed.IsEmpty) return false;
            if (_removed.ContainsKey(path)) return true;

            foreach (var gone in _removed.Keys)
                if (IsUnder(path, gone)) return true;
            return false;
        }

        /// <summary>Lower is better; -1 is no match. The extension does not stop a whole-name match.</summary>
        internal static int Score(string name, string query)
        {
            const StringComparison Ci = StringComparison.OrdinalIgnoreCase;

            int at = name.IndexOf(query, Ci);
            if (at < 0) return -1;

            if (at == 0)
            {
                if (name.Length == query.Length) return 0;
                if (Path.GetFileNameWithoutExtension(name).Length == query.Length) return 1;
                return 10;
            }

            // The start of a later word: "report" in "Q3 report.docx" or "final_report.pdf".
            for (int i = at; i >= 0 && i < name.Length; i = name.IndexOf(query, i + 1, Ci))
                if (name[i - 1] is ' ' or '-' or '_' or '.' or '(' or '[') return 20;

            return 60;
        }
    }
}
