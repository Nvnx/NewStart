using System.IO;

namespace NewStart.Services
{
    /// <summary>
    /// Where settings, profiles, logs and the rest of the app's bookkeeping live.
    /// <para>
    /// A portable copy keeps them in a <c>NewStart data</c> folder beside the exe, so the exe and
    /// everything it remembers travel together on a stick or a synced folder. That only works where
    /// the exe's folder can be written to; anywhere else — Program Files, a read-only share — it
    /// falls back to <c>%APPDATA%\NewStart</c>, as before.
    /// </para>
    /// <para>
    /// An installed copy always uses %APPDATA%: the setup puts it in %LOCALAPPDATA%\Programs, which
    /// is writable, and switching it to its own folder would look like every pin vanishing — and
    /// the uninstaller would take them with it. A build run from source uses %APPDATA% too, so a
    /// developer's bin folder does not start a second, empty set of settings.
    /// </para>
    /// <para>Decided once per process, on first use, and never changes while it runs.</para>
    /// </summary>
    public static class DataLocation
    {
        public const string PortableFolderName = "NewStart data";

        /// <summary>%APPDATA%\NewStart, the usual home, and the fallback.</summary>
        public static readonly string AppDataDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "NewStart");

        private static readonly Lazy<(string Directory, bool Portable)> Resolved = new(Resolve);

        /// <summary>The folder everything is kept in.</summary>
        public static string Directory => Resolved.Value.Directory;

        /// <summary>True when that folder is the one beside the exe.</summary>
        public static bool IsPortable => Resolved.Value.Portable;

        private static (string, bool) Resolve()
        {
            if (UpdateService.Kind != UpdateService.CopyKind.Portable) return (AppDataDirectory, false);

            var exeDir = Path.GetDirectoryName(Environment.ProcessPath);
            if (string.IsNullOrEmpty(exeDir)) return (AppDataDirectory, false);

            var portable = Path.Combine(exeDir, PortableFolderName);
            return CanWriteTo(exeDir, portable) ? (portable, true) : (AppDataDirectory, false);
        }

        /// <summary>
        /// Whether the data folder can be made (or is already there) and written to. Asked by
        /// trying, not by reading the ACL: a read-only medium, a redirected folder and controlled
        /// folder access all say no only when a write is attempted.
        /// </summary>
        public static bool CanWriteTo(string exeDir, string dataDir)
        {
            try
            {
                bool existed = System.IO.Directory.Exists(dataDir);
                System.IO.Directory.CreateDirectory(dataDir);

                var probe = Path.Combine(dataDir, $".write-test-{Environment.ProcessId}");
                try
                {
                    File.WriteAllText(probe, string.Empty);
                    File.Delete(probe);
                    return true;
                }
                catch
                {
                    // Leave nothing behind for a folder that turned out to be unusable.
                    if (!existed) try { System.IO.Directory.Delete(dataDir); } catch { }
                    return false;
                }
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// The first time a portable copy finds its folder empty, it starts from what is in
        /// %APPDATA%\NewStart, if anything: someone who has been running this exe from the same
        /// place before portable mode existed keeps their pins. A copy, not a move, so an installed
        /// copy on the same PC keeps its own. Logs stay behind; they belong to the earlier runs.
        /// Returns what it did, for the log. Never throws.
        /// </summary>
        public static string? CarryOverToPortable()
        {
            if (!IsPortable) return null;

            try
            {
                if (File.Exists(Path.Combine(Directory, "settings.json"))) return null;
                if (!File.Exists(Path.Combine(AppDataDirectory, "settings.json"))) return null;

                CopyTree(AppDataDirectory, Directory, skip: "logs");
                return $"Portable mode: started from the settings in {AppDataDirectory}.";
            }
            catch (Exception ex)
            {
                return $"Portable mode: could not copy the settings from {AppDataDirectory}: {ex.Message}";
            }
        }

        private static void CopyTree(string from, string to, string skip)
        {
            System.IO.Directory.CreateDirectory(to);

            foreach (var file in System.IO.Directory.GetFiles(from))
                File.Copy(file, Path.Combine(to, Path.GetFileName(file)), overwrite: false);

            foreach (var dir in System.IO.Directory.GetDirectories(from))
            {
                var name = Path.GetFileName(dir);
                if (name.Equals(skip, StringComparison.OrdinalIgnoreCase)) continue;
                CopyTree(dir, Path.Combine(to, name), skip);
            }
        }
    }
}
