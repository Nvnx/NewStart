using System.Diagnostics;
using System.IO;
using NewStart.Services;

namespace NewStart.Interop
{
    /// <summary>
    /// What counts as the shell's own Start menu window, and the bookkeeping that guarantees one is
    /// never left hidden.
    /// <para>
    /// Intercepting the taskbar's Start button means taking WS_VISIBLE off a window this process
    /// does not own and the shell keeps for the lifetime of the session. Hand it back and the
    /// built-in menu works again; fail to, and it opens, takes the foreground and paints nothing
    /// for as long as the user stays logged in — a fault that outlives this process, survives
    /// reinstalling it, and looks from the desktop exactly like Start being dead.
    /// </para>
    /// <para>
    /// Ordinary shutdown restores them from <see cref="NewStart.Hooks.StartButtonWatcher"/>.
    /// A crash, a kill from Task Manager or a debugger stop does not run that code at all, so every
    /// window taken is also written to disk the moment it is taken, and read back on the next start.
    /// </para>
    /// </summary>
    internal static class ShellStartWindows
    {
        /// <summary>The class every Windows-hosted Start/Search surface uses.</summary>
        public const string WindowClass = "Windows.UI.Core.CoreWindow";

        /// <summary>
        /// Every process known to host the shell's Start menu. StartMenuExperienceHost owned it
        /// through Windows 10 and early Windows 11; current builds open SearchHost's window
        /// alongside it, and both are uncloaked by a single press of the Windows key.
        /// </summary>
        public static readonly string[] HostProcesses =
        {
            "StartMenuExperienceHost",
            "SearchHost",
        };

        public static bool IsHostProcess(string processName) =>
            HostProcesses.Any(name => processName.Equals(name, StringComparison.OrdinalIgnoreCase));

        // ── The record on disk ───────────────────────────────────────────────

        /// <summary>
        /// A window handle alone would not be safe to act on next time: handles are recycled, and
        /// one belonging to a shell process today can belong to anything after a reboot. Each entry
        /// therefore carries the owning process's id and start time, and is only ever honoured when
        /// all three still agree — and even then only for a window of the right class.
        /// </summary>
        private readonly record struct Entry(IntPtr Window, uint ProcessId, long ProcessStartUtcTicks);

        private static string RecordPath => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "NewStart", "hidden-shell-windows.txt");

        /// <summary>Records the windows currently held hidden. Never throws.</summary>
        public static void Remember(IEnumerable<IntPtr> windows)
        {
            try
            {
                // Copied before anything else runs. Reading the process table and writing the file
                // both block, and a blocking wait on this STA thread pumps messages — which lets
                // another WinEvent in, which hides another window, which adds to the very set being
                // enumerated. That threw, and the throw cost us the record recovery depends on.
                var lines = windows.ToArray().Select(Describe).Where(line => line is not null).ToArray();

                if (lines.Length == 0)
                {
                    Forget();
                    return;
                }

                Directory.CreateDirectory(Path.GetDirectoryName(RecordPath)!);
                File.WriteAllLines(RecordPath, lines!);
            }
            catch (Exception ex)
            {
                LogService.Warn($"Could not record the hidden shell windows: {ex.Message}");
            }
        }

        /// <summary>Notes that nothing is held any more. Never throws.</summary>
        public static void Forget()
        {
            try
            {
                if (File.Exists(RecordPath)) File.Delete(RecordPath);
            }
            catch { /* the next run's validation rejects a stale record anyway */ }
        }

        /// <summary>
        /// Gives back WS_VISIBLE to any shell window a previous run left hidden, and returns how
        /// many needed it. Called before the hooks go in, so a run that ended badly cannot leave
        /// the built-in Start menu invisible for the rest of the session.
        /// </summary>
        public static int RestoreOrphans()
        {
            string[] lines;

            try
            {
                if (!File.Exists(RecordPath)) return 0;
                lines = File.ReadAllLines(RecordPath);
            }
            catch (Exception ex)
            {
                LogService.Warn($"Could not read the hidden-window record: {ex.Message}");
                return 0;
            }

            int restored = 0;

            foreach (var line in lines)
            {
                if (!TryParse(line, out var entry)) continue;
                if (!StillTheSameWindow(entry)) continue;
                if (NativeMethods.IsWindowVisible(entry.Window)) continue;

                NativeMethods.ShowWindow(entry.Window, NativeMethods.SW_SHOWNA);
                LogService.Info($"Gave back a shell window a previous run left hidden: 0x{entry.Window:X}.");
                restored++;
            }

            Forget();
            return restored;
        }

        /// <summary>
        /// True when the handle still names the very window that was hidden — same class, same
        /// process, same instance of that process. Anything less and we would be un-hiding a
        /// stranger's window on the strength of a recycled number.
        /// </summary>
        private static bool StillTheSameWindow(Entry entry)
        {
            if (!NativeMethods.IsWindow(entry.Window)) return false;
            if (!NativeMethods.GetWindowClass(entry.Window).Equals(WindowClass, StringComparison.Ordinal)) return false;

            NativeMethods.GetWindowThreadProcessId(entry.Window, out uint pid);
            if (pid != entry.ProcessId) return false;

            try
            {
                using var process = Process.GetProcessById((int)pid);

                return IsHostProcess(process.ProcessName) &&
                       process.StartTime.ToUniversalTime().Ticks == entry.ProcessStartUtcTicks;
            }
            catch { return false; }
        }

        private static string? Describe(IntPtr window)
        {
            NativeMethods.GetWindowThreadProcessId(window, out uint pid);
            if (pid == 0) return null;

            try
            {
                using var process = Process.GetProcessById((int)pid);
                return $"{(long)window:X},{pid},{process.StartTime.ToUniversalTime().Ticks}";
            }
            catch { return null; }
        }

        private static bool TryParse(string line, out Entry entry)
        {
            entry = default;

            var parts = line.Split(',');
            if (parts.Length != 3) return false;

            if (!long.TryParse(parts[0], System.Globalization.NumberStyles.HexNumber, null, out long handle)) return false;
            if (!uint.TryParse(parts[1], out uint pid)) return false;
            if (!long.TryParse(parts[2], out long started)) return false;

            entry = new Entry(new IntPtr(handle), pid, started);
            return true;
        }
    }
}
