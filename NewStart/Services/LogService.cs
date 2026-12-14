using System.Collections.Concurrent;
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
    /// Logging never touches the disk on the caller's thread. Lines are queued and a writer thread
    /// of its own puts them in the file: the keyboard and mouse hooks log from inside their
    /// callbacks, and every keystroke in the system waits on those — a file open, append and close
    /// there, behind a lock the UI thread also takes, was input lag everywhere with verbose logging
    /// on, and a step towards Windows silently removing the hook.
    /// </para>
    /// <para>
    /// Never throws: a logger that can take the app down with it is worse than no logger at all.
    /// </para>
    /// </summary>
    public static class LogService
    {
        private const long MaxBytes = 1024 * 1024;   // rolls to .1 past this

        private static readonly object Gate = new();

        private static readonly ConcurrentQueue<string> Queue  = new();
        private static readonly AutoResetEvent          Signal = new(false);

        private static string?       _path;
        private static volatile bool _failed;
        private static long          _written;
        private static StreamWriter? _stream;     // under Gate

        public static string Directory { get; private set; } = string.Empty;

        /// <summary>Full path of the current log file, or empty until <see cref="Start"/> runs.</summary>
        public static string Path => _path ?? string.Empty;

        /// <summary>Recorded for everything; Debug is written only when this is true.</summary>
        public static bool Verbose { get; set; }

        public static void Start(string appName, string version)
        {
            try
            {
                // Beside the settings, wherever they are: a portable copy keeps its log with it.
                Directory = System.IO.Path.Combine(DataLocation.Directory, "logs");

                System.IO.Directory.CreateDirectory(Directory);

                // Named for the app; it was still "startmenuhost.log" after the rename.
                _path = System.IO.Path.Combine(Directory, appName.ToLowerInvariant() + ".log");

                var existing = new FileInfo(_path);
                _written = existing.Exists ? existing.Length : 0;

                Roll();

                new Thread(WriterLoop)
                {
                    IsBackground = true,
                    Name         = "LogWriter",
                    Priority     = ThreadPriority.BelowNormal,
                }.Start();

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

        /// <summary>
        /// Writes out everything queued, on the calling thread, before returning. For the exit
        /// path and for a crash, where the writer thread may not get another turn.
        /// </summary>
        public static void Flush()
        {
            Drain();

            lock (Gate)
            {
                try   { _stream?.Dispose(); }
                catch { /* nothing left to tell anyone */ }
                _stream = null;
            }
        }

        /// <summary>Sets a stack trace off from the message it belongs to.</summary>
        private static string Indent(string text) =>
            string.Join(Environment.NewLine,
                        text.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries)
                            .Select(line => "        " + line.Trim()));

        // Any thread. Formats and queues; nothing here waits on anything.
        private static void Write(LogLevel level, string message)
        {
            if (_failed || _path is null) return;

            Queue.Enqueue($"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{level.ToString().ToUpperInvariant(),-5}] {message}");
            Signal.Set();
        }

        private static void WriterLoop()
        {
            while (!_failed)
            {
                Signal.WaitOne();
                Drain();
            }
        }

        private static void Drain()
        {
            if (_path is null) return;

            lock (Gate)
            {
                if (_failed) return;

                try
                {
                    while (Queue.TryDequeue(out var line))
                    {
                        // Shared for reading, so the log can be opened while the app runs.
                        _stream ??= new StreamWriter(
                            new FileStream(_path, FileMode.Append, FileAccess.Write,
                                           FileShare.ReadWrite | FileShare.Delete),
                            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

                        _stream.WriteLine(line);

                        // Checked on every write, not only at start-up: one runaway loop can put
                        // megabytes through here inside a single session, and a log that only rolls
                        // when the app restarts is no protection against exactly that.
                        _written += line.Length + Environment.NewLine.Length;
                        if (_written >= MaxBytes)
                        {
                            _stream.Dispose();
                            _stream = null;
                            Roll();
                        }
                    }

                    // Once per batch rather than per line, but before going back to sleep, so a
                    // crash loses at most what arrived while this batch was being written.
                    _stream?.Flush();
                }
                catch
                {
                    _failed = true;
                    try { _stream?.Dispose(); } catch { }
                    _stream = null;
                }
            }
        }

        /// <summary>Keeps one previous log around, so a crash loop cannot bury the first failure.</summary>
        private static void Roll()
        {
            if (_path is null) return;

            try
            {
                var current = new FileInfo(_path);
                if (!current.Exists || current.Length < MaxBytes)
                {
                    // The running count is in characters; the file knows its real size.
                    _written = current.Exists ? current.Length : 0;
                    return;
                }

                string previous = _path + ".1";
                File.Delete(previous);
                File.Move(_path, previous);
                _written = 0;
            }
            catch
            {
                // A log that cannot roll is still a log; just do not retry on every line.
                _written = 0;
            }
        }
    }
}
