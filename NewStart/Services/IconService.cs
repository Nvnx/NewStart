using System.Collections.Concurrent;
using System.IO;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using NewStart.Interop;

namespace NewStart.Services
{
    /// <summary>
    /// Deduplicating, process-wide icon cache. Every extraction runs on <see cref="ShellWorker"/>
    /// and every handle it produces is released there, so the UI thread never touches GDI and the
    /// app cannot bleed GDI objects the way a naive SHGetFileInfo loop does.
    /// </summary>
    public static class IconService
    {
        /// <summary>One cached size for every consumer; 48px downscales cleanly to the 24px list.</summary>
        private const int IconSize = 48;

        private static readonly ConcurrentDictionary<string, Task<BitmapSource?>> Pending = new(StringComparer.OrdinalIgnoreCase);

        private static Dispatcher? _ui;

        public static void Initialize(Dispatcher uiDispatcher) => _ui = uiDispatcher;

        /// <summary>Returns the icon if it is already cached, without starting any work.</summary>
        public static BitmapSource? Peek(string key) =>
            Pending.TryGetValue(key, out var task) && task.IsCompletedSuccessfully ? task.Result : null;

        /// <summary>
        /// File types whose icon belongs to the individual file rather than to its type, so they are
        /// never shared by extension.
        /// </summary>
        private static readonly HashSet<string> PerFileExtensions = new(StringComparer.OrdinalIgnoreCase)
        {
            ".exe", ".lnk", ".ico", ".url", ".website", ".appref-ms", ".msc", ".cpl", ".scr", ".dll",
            ".library-ms",
        };

        /// <summary>
        /// Delivers the icon for <paramref name="key"/> — an AppsFolder id or a file path — to
        /// <paramref name="onLoaded"/> on the UI thread. Repeat calls for the same key share one
        /// extraction.
        /// </summary>
        /// <param name="shareByExtension">
        /// True when <paramref name="key"/> is known to be a document. Every .docx has the same icon,
        /// so one extraction and one cached bitmap serve them all, instead of one of each for every
        /// file a search or the Recommended strip has ever shown — the cache is never trimmed.
        /// </param>
        public static void Request(string key, Action<BitmapSource?> onLoaded, bool shareByExtension = false)
        {
            if (string.IsNullOrEmpty(key)) return;

            var cacheKey = CacheKey(key, shareByExtension);
            bool added   = false;

            var task = Pending.GetOrAdd(cacheKey, _ =>
            {
                added = true;
                return ShellWorker.Run(() => Load(key));
            });

            if (added) Remember(cacheKey);

            if (task.IsCompletedSuccessfully)
            {
                onLoaded(task.Result);
                return;
            }

            task.ContinueWith(t =>
            {
                if (t.IsFaulted && t.Exception is not null)
                    LogService.Error($"Icon extraction for '{key}'", t.Exception);

                var icon = t.IsCompletedSuccessfully ? t.Result : null;
                if (_ui is null || _ui.CheckAccess()) onLoaded(icon);
                else _ui.BeginInvoke(DispatcherPriority.Background, onLoaded, icon);
            }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }

        /// <summary>
        /// The most icons kept at once (about 9 KB each). Every file a search or Recommended shows
        /// with an icon of its own — an .exe, a shortcut — gets an entry, so without a bound the
        /// cache grew for as long as the app ran. The oldest go first; tiles already showing an
        /// evicted icon keep it, and anything asked for again is simply extracted again.
        /// </summary>
        private const int MaxCached = 1500;

        private static readonly ConcurrentQueue<string> Order = new();

        private static void Remember(string cacheKey)
        {
            Order.Enqueue(cacheKey);

            while (Pending.Count > MaxCached && Order.TryDequeue(out var oldest))
                Pending.TryRemove(oldest, out _);
        }

        public static void Clear()
        {
            Pending.Clear();
            Order.Clear();
        }

        private static string CacheKey(string key, bool shareByExtension)
        {
            // A network file is never loaded (see Load), so it must not stand in for its whole type.
            if (!shareByExtension || !Path.IsPathRooted(key) || IsNetworkPath(key)) return key;

            var extension = Path.GetExtension(key);
            return string.IsNullOrEmpty(extension) || PerFileExtensions.Contains(extension)
                ? key
                : "*" + extension;
        }

        /// <summary>
        /// True for a UNC path or a mapped network drive. Checking whether such a file exists can
        /// block for many seconds when the share is offline, and everything here runs on the one
        /// shell thread — so a single dead share in Recent Items stalled every icon behind it.
        /// </summary>
        public static bool IsNetworkPath(string path)
        {
            if (path.StartsWith(@"\\", StringComparison.Ordinal)) return true;

            try
            {
                var root = Path.GetPathRoot(path);
                return !string.IsNullOrEmpty(root) && new DriveInfo(root).DriveType == DriveType.Network;
            }
            catch { return false; }
        }

        // Runs on the shell worker.
        private static BitmapSource? Load(string key)
        {
            // A path on a share is left alone entirely. Asking the shell for its icon reaches out to
            // the server — stalling this thread, and every icon behind it, while an offline share
            // times out, and authenticating to whatever server a Recent item or jump list names.
            if (Path.IsPathRooted(key) && IsNetworkPath(key)) return null;

            // A rooted local path that still exists is cheapest to resolve directly.
            if (Path.IsPathRooted(key) && (File.Exists(key) || Directory.Exists(key)))
            {
                var direct = Shell.GetIcon(key, IconSize);
                if (direct is not null) return direct;
            }

            var viaAppsFolder = Shell.GetIcon($@"{Shell.AppsFolder}\{key}", IconSize);
            if (viaAppsFolder is not null) return viaAppsFolder;

            var last = Shell.GetIcon(key, IconSize);

            // A tile with no picture on it is the visible half of this; the log is the other half.
            if (last is null) LogService.Debug($"No icon found for '{key}'.");

            return last;
        }
    }
}
