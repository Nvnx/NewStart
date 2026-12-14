using System.IO;
using Microsoft.Win32;

namespace NewStart.Services
{
    /// <summary>
    /// Brings forward what the app left behind under its old name.
    /// <para>
    /// The app used to be called StartMenuHost, and the name was not only on the window: it named
    /// the folder under %APPDATA% holding the settings, the pinned tiles and the logs, and it named
    /// the value under the Run key that starts the app at logon. Renaming without moving those
    /// would look exactly like the app losing every pin the user had arranged and quietly forgetting
    /// to start with Windows — with the old data still on disk, and a dead Run entry pointing at an
    /// executable that no longer exists.
    /// </para>
    /// <para>
    /// Runs before anything else, including the log, so it says what it did through its return value
    /// rather than by logging. Never throws: a failed migration must still leave a working app, one
    /// that has simply started fresh.
    /// </para>
    /// </summary>
    internal static class LegacyData
    {
        private const string OldName = "StartMenuHost";

        private static string OldDirectory => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), OldName);

        /// <summary>What was carried over, for the log to pick up once it exists. Null if nothing.</summary>
        public static string? Migrate()
        {
            var notes = new List<string>(2);

            if (MoveDataDirectory()) notes.Add($"settings and logs from %APPDATA%\\{OldName}");
            if (MoveRunEntry())      notes.Add("the start-with-Windows entry");

            return notes.Count == 0 ? null : $"Carried over {string.Join(" and ", notes)}.";
        }

        /// <summary>
        /// Moves the old folder wholesale, and only when there is nothing to overwrite: a new folder
        /// already in place means this has run before, or the app has been used under the new name,
        /// and in either case the newer data wins.
        /// </summary>
        private static bool MoveDataDirectory()
        {
            try
            {
                // The old name only ever lived under %APPDATA%, so that is where it moves to; a
                // portable copy picks it up from there like any other settings it finds.
                if (Directory.Exists(DataLocation.AppDataDirectory)) return false;
                if (!Directory.Exists(OldDirectory))                 return false;

                Directory.Move(OldDirectory, DataLocation.AppDataDirectory);
                return true;
            }
            catch { return false; }
        }

        /// <summary>
        /// Re-points the Run entry at this executable under the new name.
        /// <para>
        /// The path has to be rewritten, not just the value renamed: the old entry names an exe that
        /// the rename has taken away, so carrying it across verbatim would preserve nothing but a
        /// startup failure.
        /// </para>
        /// </summary>
        private static bool MoveRunEntry()
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(SettingsService.RunKeyPath, writable: true);
                if (key is null) return false;

                if (key.GetValue(OldName) is null) return false;

                key.DeleteValue(OldName, throwOnMissingValue: false);

                var exe = Environment.ProcessPath;
                if (string.IsNullOrEmpty(exe)) return false;

                key.SetValue(SettingsService.RunValueName, $"\"{exe}\"");
                return true;
            }
            catch { return false; }
        }
    }
}
