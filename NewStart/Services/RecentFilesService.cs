using System.IO;
using NewStart.Interop;
using NewStart.Models;

namespace NewStart.Services
{
    /// <summary>Feeds the "Recommended" strip from the shell's Recent Items folder.</summary>
    public sealed class RecentFilesService
    {
        private static readonly string RecentPath =
            Environment.GetFolderPath(Environment.SpecialFolder.Recent);

        /// <summary>
        /// Reads the recent-items shortcuts off the UI thread. Shortcut targets are resolved so the
        /// icon reflects the document rather than the .lnk, and dead links are dropped.
        /// </summary>
        public Task<List<RecentFileEntry>> GetRecentFilesAsync(int max) =>
            ShellWorker.Run(() => GetRecentFiles(max));

        private static List<RecentFileEntry> GetRecentFiles(int max)
        {
            var result = new List<RecentFileEntry>();
            if (max <= 0 || !Directory.Exists(RecentPath)) return result;

            IEnumerable<FileInfo> shortcuts;
            try
            {
                shortcuts = new DirectoryInfo(RecentPath)
                    .EnumerateFiles("*.lnk")
                    .OrderByDescending(f => f.LastWriteTime)
                    .Take(max * 3); // over-fetch: some will resolve to files that no longer exist
            }
            catch { return result; }

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var shortcut in shortcuts)
            {
                if (result.Count >= max) break;

                var target = Shell.ResolveLnkTarget(shortcut.FullName);
                if (string.IsNullOrEmpty(target)) continue;

                // Taken on trust when it lives on a share: asking an offline one whether the file
                // exists blocks this thread — and every icon queued behind it — for many seconds.
                if (!IconService.IsNetworkPath(target) && !File.Exists(target)) continue;
                if (!seen.Add(target)) continue;

                result.Add(new RecentFileEntry
                {
                    Name         = Path.GetFileNameWithoutExtension(target),
                    Path         = shortcut.FullName,
                    TargetPath   = target,
                    LastAccessed = shortcut.LastWriteTime,
                });
            }

            return result;
        }
    }
}
