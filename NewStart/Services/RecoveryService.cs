using System.IO;

namespace NewStart.Services
{
    /// <summary>
    /// The last line of defence for a Start menu the user cannot reach.
    /// <para>
    /// This app claims the Windows key and Ctrl+Esc, the only two keys the shell offers for Start.
    /// While it is healthy that is the whole point of it; when it is not, it has taken away the one
    /// control the desktop cannot do without — and it starts at logon, so a fault that kills it on
    /// startup would take Start with it on every boot, with no way in to switch the thing off.
    /// </para>
    /// <para>
    /// So each run is recorded as it begins and struck off once it has lasted long enough to call
    /// healthy. A run that never gets that far leaves its mark behind; after
    /// <see cref="FailuresBeforeSafeMode"/> of those in a row the next run installs no hooks at all,
    /// and the Windows key goes back to the shell's own menu until the fault is dealt with.
    /// </para>
    /// </summary>
    internal static class RecoveryService
    {
        /// <summary>Consecutive runs that died young before a run stands aside.</summary>
        private const int FailuresBeforeSafeMode = 2;

        /// <summary>
        /// How long a run must last to count. Long enough to clear the hooks going in, the index
        /// building and the first menu opening — the places a startup fault would show — and short
        /// enough that a crash an hour into the day is never mistaken for one.
        /// </summary>
        public static readonly TimeSpan HealthyAfter = TimeSpan.FromSeconds(30);

        private static string StatePath => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "NewStart", "run-state.txt");

        /// <summary>
        /// Opens a run and says whether it should stay out of the way. Called before the hooks go
        /// in — its answer is only useful ahead of them.
        /// </summary>
        public static bool BeginRun()
        {
            int failures = Read();

            if (failures >= FailuresBeforeSafeMode)
            {
                LogService.Warn($"Safe mode: {failures} runs in a row ended within " +
                                $"{HealthyAfter.TotalSeconds:0}s. Leaving the Windows key alone.");
                return true;
            }

            Write(failures + 1);
            return false;
        }

        /// <summary>
        /// Marks the run as one that worked, after <see cref="HealthyAfter"/>. Safe mode does this
        /// too: standing aside is how the count clears itself, so a fault the user has since fixed
        /// does not leave the app permanently declawed.
        /// </summary>
        public static void MarkHealthy()
        {
            if (Read() == 0) return;

            LogService.Debug("Run is healthy.");
            Write(0);
        }

        /// <summary>Closes the run. Anything that skips this — a crash, a kill — is a failure.</summary>
        public static void EndRun() => Write(0);

        private static int Read()
        {
            try
            {
                return File.Exists(StatePath) && int.TryParse(File.ReadAllText(StatePath).Trim(), out int n)
                     ? n
                     : 0;
            }
            catch { return 0; }
        }

        private static void Write(int failures)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(StatePath)!);
                File.WriteAllText(StatePath, failures.ToString());
            }
            catch (Exception ex)
            {
                // Not fatal, but it costs the user the safety net, so it goes in the log.
                LogService.Warn($"Could not record the run state: {ex.Message}");
            }
        }
    }
}
