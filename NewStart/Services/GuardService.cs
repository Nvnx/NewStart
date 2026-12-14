using System.Diagnostics;
using System.IO;

namespace NewStart.Services
{
    /// <summary>
    /// A second, idle copy of the app that waits for the running one to end.
    /// <para>
    /// A run that is killed or crashes takes the Windows key with it: the key stays claimed by a
    /// process that is gone, and the shell's own Start window stays hidden, so nothing opens at
    /// all. Nor does the run leave a trace of why: a process ended from outside never gets to
    /// write its log. The guard is outside it. It records how the run ended (the exit code, and
    /// what was started just before), and brings the menu back by starting the app again,
    /// which hands the shell back what the dead run had taken.
    /// </para>
    /// </summary>
    internal static class GuardService
    {
        public const string Switch = "--guard";

        /// <summary>A run that ends sooner than this is left down: the safe mode counts those, not the guard.</summary>
        private static readonly TimeSpan RestartAfter = RecoveryService.HealthyAfter;

        /// <summary>A pause before restarting, so a kill aimed at every copy at once takes the guard too.</summary>
        private static readonly TimeSpan RestartDelay = TimeSpan.FromSeconds(3);

        private static string LogsFolder => Path.Combine(DataLocation.Directory, "logs");

        /// <summary>Starts a guard for this process. Never throws: the guard is a safety net, not a dependency.</summary>
        public static void Launch()
        {
            try
            {
                var exe = Environment.ProcessPath;
                if (string.IsNullOrEmpty(exe)) return;

                Process.Start(new ProcessStartInfo(exe, $"{Switch} {Environment.ProcessId}")
                {
                    UseShellExecute = false,
                    CreateNoWindow  = true,
                });
            }
            catch (Exception ex)
            {
                LogService.Warn($"Could not start the guard: {ex.Message}");
            }
        }

        /// <summary>The guard's whole life: wait for the run, then record and repair. Returns when there is nothing left to do.</summary>
        public static void Watch(string[] args)
        {
            int at = Array.FindIndex(args, a => a.Equals(Switch, StringComparison.OrdinalIgnoreCase));
            if (at < 0 || at + 1 >= args.Length || !int.TryParse(args[at + 1], out int pid)) return;

            Process run;
            DateTime started;

            try
            {
                run = Process.GetProcessById(pid);
                _ = run.Handle;   // opened now: once the process is gone there is no reading its exit code
                started = run.StartTime;
            }
            catch { return; }   // already gone, or not ours to watch

            run.WaitForExit();

            int code;
            try { code = run.ExitCode; } catch { return; }

            var lived = DateTime.Now - started;

            // A clean exit: the tray's Exit, the setup closing it, a restart for an update.
            if (code == 0) return;

            var lines = new List<string>
            {
                $"The run (pid {pid}) ended after {Format(lived)} with exit code {code} (0x{code:X8}): {Meaning(code)}",
            };

            var recent = RecentlyStarted(TimeSpan.FromSeconds(90));
            lines.Add(recent.Count == 0
                ? "No other program had started in the 90 seconds before."
                : "Started in the 90 seconds before: " + string.Join(", ", recent) + ".");

            bool restart = lived >= RestartAfter;
            lines.Add(restart
                ? "Starting NewStart again so the Windows key works."
                : $"Not restarting: it ended within {RestartAfter.TotalSeconds:0}s of starting, which the safe mode looks after.");

            Record(lines);

            if (!restart) return;

            Thread.Sleep(RestartDelay);

            // Someone may have started it again already: its single-instance lock says so, which
            // only a running copy holds (guards never take it). One copy is enough.
            if (Mutex.TryOpenExisting(App.InstanceMutexName, out var held))
            {
                held.Dispose();
                Record(new[] { "NewStart is already running again; leaving it." });
                return;
            }

            try
            {
                Process.Start(new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                Record(new[] { $"Could not start NewStart again: {ex.Message}" });
            }
        }

        private static string Meaning(int code) => unchecked((uint)code) switch
        {
            0xC0000005 => "a memory access fault (a crash in native code)",
            0xC00000FD => "a stack overflow",
            0xE0434352 => "an unhandled .NET exception",
            0xC0000409 => "a fail-fast (the process stopped itself on a fatal error)",
            0x80131623 => "a .NET fail-fast",
            0xC000013A => "the session ending (sign-out or shutdown)",
            0x40010004 => "ended by another program or a debugger",
            0xFFFFFFFF => "ended by another program (taskkill /f, Stop-Process, a game's anti-cheat and the like)",
            1          => "ended by another program (Task Manager's End task uses this code)",
            _          => "no known meaning; most likely ended by another program",
        };

        /// <summary>Programs whose process started within <paramref name="window"/>, newest first.</summary>
        private static List<string> RecentlyStarted(TimeSpan window)
        {
            var since = DateTime.Now - window;
            var names = new List<(DateTime At, string Name)>();

            foreach (var p in Process.GetProcesses())
            {
                try
                {
                    if (p.Id == Environment.ProcessId) continue;
                    var at = p.StartTime;
                    if (at >= since) names.Add((at, $"{p.ProcessName} ({at:HH:mm:ss})"));
                }
                catch { /* other users' and protected processes cannot be asked */ }
                finally { p.Dispose(); }
            }

            return names.OrderByDescending(n => n.At).Select(n => n.Name).Distinct().Take(15).ToList();
        }

        private static string Format(TimeSpan t) =>
            t.TotalHours >= 1 ? $"{(int)t.TotalHours}h {t.Minutes}m" :
            t.TotalMinutes >= 1 ? $"{t.Minutes}m {t.Seconds}s" : $"{t.TotalSeconds:0}s";

        /// <summary>
        /// Into a log of its own, and the app's log as well, so the run's last lines and how it
        /// ended read together. The run is gone by now, so nothing else is writing to either.
        /// </summary>
        private static void Record(IEnumerable<string> lines)
        {
            try
            {
                Directory.CreateDirectory(LogsFolder);
                var stamped = lines.Select(l => $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [GUARD] {l}").ToList();

                File.AppendAllLines(Path.Combine(LogsFolder, "guard.log"), stamped);
                File.AppendAllLines(Path.Combine(LogsFolder, "newstart.log"), stamped);
            }
            catch { /* nowhere left to say so */ }
        }
    }
}
