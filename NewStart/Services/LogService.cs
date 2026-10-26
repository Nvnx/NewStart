using System.IO;
using System.Text;

namespace NewStart.Services
{
    public enum LogLevel { Debug, Info, Warn, Error }

    /// <summary>
    /// Process-wide log, written next to the settings file.
    /// <para>
    /// A Start menu replacement fails in places the user cannot see: hooks that refuse to install,
    /// shell calls that come back empty, a drag that throws halfway through rearranging the grid.
    /// Everything of that kind goes here so a report can start from what actually happened rather
    /// than from a message box that has already been dismissed.
    /// </para>
    /// <para>
    /// Never throws: a logger that can take the app down with it is worse than no logger at all.
    /// </para>
    /// </summary>
    public static class LogService
    {
        private const long MaxBytes = 1024 * 1024;   // rolls to .1 past this

        private static readonly object Gate = new();

        private static string? _path;
        private static bool    _failed;
        private static long    _written;

        public static string Directory { get; private set; } = string.Empty;

        /// <summary>Full path of the current log file, or empty until <see cref="Start"/> runs.</summary>
        public static string Path => _path ?? string.Empty;

        /// <summary>Recorded for everything; Debug is written only when this is true.</summary>
        public static bool Verbose { get; set; }

        public static void Start(string appName, string version)
        {
            try
            {
                Directory = System.IO.Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), appName, "logs");

                System.IO.Directory.CreateDirectory(Directory);

                // Named for the app; it was still "startmenuhost.log" after the rename.
                _path = System.IO.Path.Combine(Directory, appName.ToLowerInvariant() + ".log");

                var existing = new FileInfo(_path);
                _written = existing.Exists ? existing.Length : 0;

                Roll();

                Write(LogLevel.Info,
                      $"──── {appName} {version} started · " +
                      $"Windows {Environment.OSVersion.Version} · " +
                      $"{(Environment.Is64BitProcess ? "x64" : "x86")} · pid {Environment.ProcessId}");
            }
            catch
            {
                _failed = true;
            }
        }

        public static void Debug(string message)
        {
            if (Verbose) Write(LogLevel.Debug, message);
        }

        public static void Info(string message) => Write(LogLevel.Info, message);
        public static void Warn(string message) => Write(LogLevel.Warn, message);

        public static void Error(string message) => Write(LogLevel.Error, message);

        /// <summary>Logs an exception with the operation that was under way when it escaped.</summary>
        public static void Error(string what, Exception ex)
        {
            var text = new StringBuilder()
                .Append(what)
                .Append(" — ")
                .Append(ex.GetType().Name)
                .Append(": ")
                .Append(ex.Message);

            for (var inner = ex.InnerException; inner is not null; inner = inner.InnerException)
                text.Append(" ← ").Append(inner.GetType().Name).Append(": ").Append(inner.Message);

            if (!string.IsNullOrWhiteSpace(ex.StackTrace))
                text.Append(Environment.NewLine).Append(Indent(ex.StackTrace));

            Write(LogLevel.Error, text.ToString());
        }

        /// <summary>
        /// Runs <paramref name="action"/>, logging anything it throws instead of letting it reach
        /// the dispatcher. For work where failing one item should not abandon the rest.
        /// </summary>
        public static bool Try(string what, Action action)
        {
            try
            {
                action();
                return true;
            }
            catch (Exception ex)
            {
                Error(what, ex);
                return false;
            }
        }

        /// <summary>Sets a stack trace off from the message it belongs to.</summary>
        private static string Indent(string text) =>
            string.Join(Environment.NewLine,
                        text.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries)
                            .Select(line => "        " + line.Trim()));

        private static void Write(LogLevel level, string message)
        {
            if (_failed || _path is null) return;

            string line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{level.ToString().ToUpperInvariant(),-5}] {message}";

            lock (Gate)
            {
                try
                {
                    File.AppendAllText(_path, line + Environment.NewLine, Encoding.UTF8);

                    // Checked on every write, not only at start-up: one runaway loop can put
                    // megabytes through here inside a single session, and a log that only rolls
                    // when the app restarts is no protection against exactly that.
                    _written += line.Length + Environment.NewLine.Length;
                    if (_written >= MaxBytes) Roll();
                }
                catch { _failed = true; }
            }
        }

        /// <summary>Keeps one previous log around, so a crash loop cannot bury the first failure.</summary>
        private static void Roll()
        {
            if (_path is null) return;

            try
            {
                var current = new FileInfo(_path);
                if (!current.Exists || current.Length < MaxBytes) return;

                string previous = _path + ".1";
                File.Delete(previous);
                File.Move(_path, previous);
            }
            catch { /* a log that cannot roll is still a log */ }
            finally { _written = 0; }
        }
    }
}
