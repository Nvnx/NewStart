using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using WinForms = System.Windows.Forms;

namespace NewStart.Services
{
    /// <summary>
    /// Bug reports sent from inside the app to nvnx.dev, in the same form BotBar and Monifocus
    /// send theirs: <c>{ app, version, message, log, contact }</c> as JSON, answered with 201 and
    /// <c>{"ok": true}</c>, or an error status and <c>{"ok": false, "error": "text to show"}</c>.
    /// <para>
    /// Nothing leaves the machine until the user presses Send. The log is the end of this app's
    /// own log file, with the profile folder, account name and computer name taken out first.
    /// </para>
    /// <para>
    /// <c>NEWSTART_BUG_API</c> points it at another address, for testing against a fake server.
    /// </para>
    /// </summary>
    public static class BugReportService
    {
        public const int MessageMax = 4000;   // characters, as the server counts them
        public const int ContactMax = 200;
        private const int LogMax    = 60_000;
        private const int BodyMax   = 100_000; // bytes
        private const int VersionMax = 40;

        private const string LogMark = "--- log ---\n";

        public static string Endpoint =>
            Environment.GetEnvironmentVariable("NEWSTART_BUG_API") is { Length: > 0 } custom
                ? custom
                : "https://nvnx.dev/api/bug-report";

        public static string Version =>
            typeof(App).Assembly.GetName().Version?.ToString(3) ?? "dev";

        private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };

        // ── Building the report ─────────────────────────────────────────────

        /// <summary>App, Windows and display details, a few settings, then the end of the log.</summary>
        public static string BuildLog(string details)
        {
            var head = new StringBuilder();
            head.Append("NewStart ").Append(Version).Append(" (").Append(BuildKind()).Append(")\n");
            head.Append(WindowsVersion()).Append('\n');

            try
            {
                var screens = WinForms.Screen.AllScreens;
                head.Append("Monitors: ").Append(screens.Length).Append('\n');
                for (int i = 0; i < screens.Length; i++)
                {
                    var b = screens[i].Bounds;
                    head.Append("  ").Append(i + 1).Append(": ").Append(b.Width).Append('x').Append(b.Height)
                        .Append(" at ").Append(b.X).Append(',').Append(b.Y)
                        .Append(screens[i].Primary ? " (primary)" : "").Append('\n');
                }
            }
            catch { head.Append("Monitors: unknown\n"); }

            if (!string.IsNullOrWhiteSpace(details)) head.Append(details.TrimEnd()).Append('\n');
            head.Append('\n').Append(LogMark);

            string log;
            try
            {
                log = ReadShared(LogService.Path);
            }
            catch (FileNotFoundException) { log = ""; }
            catch (DirectoryNotFoundException) { log = ""; }
            catch (Exception) { log = "(the log could not be read)"; }

            // Names are hidden before trimming, so a cut cannot leave half a path unrecognised.
            log = HideNames(log);
            if (string.IsNullOrWhiteSpace(log)) log = "nothing logged";

            int room = Math.Max(0, LogMax - head.Length);
            if (log.Length > room) log = log[^room..];

            return head + log;
        }

        /// <summary>The JSON to send, as UTF-8. The oldest log text is dropped if it is too large.</summary>
        public static byte[] BuildBody(string message, string log, string contact)
        {
            string version = Version.Length > VersionMax ? Version[..VersionMax] : Version;

            while (true)
            {
                var bytes = JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, string>
                {
                    ["app"]     = "NewStart",
                    ["version"] = version,
                    ["message"] = message,
                    ["log"]     = log,
                    ["contact"] = contact,
                });

                if (bytes.Length <= BodyMax || log.Length == 0) return bytes;

                // A character is at most 6 bytes of JSON, so this never drops too much.
                int cut  = Math.Max(1, (bytes.Length - BodyMax) / 6);
                int at   = log.IndexOf(LogMark, StringComparison.Ordinal);
                int from = at >= 0 ? at + LogMark.Length : 0;

                if (log.Length - from > cut) log = log[..from] + log[(from + cut)..];
                else if (log.Length > cut)   log = log[cut..];
                else                         log = "";
            }
        }

        // ── Sending ─────────────────────────────────────────────────────────

        /// <summary>Null once the server has accepted the report, else text to show.</summary>
        public static async Task<string?> SendAsync(byte[] body)
        {
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, Endpoint)
                {
                    Content = new ByteArrayContent(body),
                };
                request.Content.Headers.ContentType = new("application/json") { CharSet = "utf-8" };
                request.Headers.UserAgent.ParseAdd($"NewStart/{Version}");

                using var response = await Http.SendAsync(request).ConfigureAwait(false);
                string text = await response.Content.ReadAsStringAsync().ConfigureAwait(false);

                (bool ok, string? said) = ReadReply(text);

                if ((int)response.StatusCode == 201 && ok) return null;
                if (said is not null) return said;

                return response.IsSuccessStatusCode
                    ? "The server didn't confirm that it received the report."
                    : $"The server couldn't take the report (error {(int)response.StatusCode}).";
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                LogService.Warn($"Bug report not sent: {ex.GetType().Name}: {ex.Message}");
                return "Couldn't reach the server. Check your internet connection.";
            }
            catch (Exception ex)
            {
                LogService.Error("Sending a bug report", ex);
                return "Something went wrong while sending the report.";
            }
        }

        private static (bool Ok, string? Error) ReadReply(string text)
        {
            try
            {
                using var doc = JsonDocument.Parse(text);
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object) return (false, null);

                bool ok = root.TryGetProperty("ok", out var o) && o.ValueKind == JsonValueKind.True;

                string? error = null;
                if (root.TryGetProperty("error", out var e) && e.ValueKind == JsonValueKind.String &&
                    e.GetString() is { } s && !string.IsNullOrWhiteSpace(s))
                {
                    error = s.Trim();
                    if (error.Length > 300) error = error[..300];
                }

                return (ok, error);
            }
            catch
            {
                return (false, null);
            }
        }

        // ── Pieces ──────────────────────────────────────────────────────────

        /// <summary>The log is held open by the writer thread; read it the way it is shared.</summary>
        private static string ReadShared(string path)
        {
            if (string.IsNullOrEmpty(path)) return "";
            LogService.Flush();

            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
                                              FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            return reader.ReadToEnd();
        }

        private static string BuildKind()
        {
            return UpdateService.Kind switch
            {
                UpdateService.CopyKind.Installed => "installed",
                UpdateService.CopyKind.Portable  => "portable exe",
                _ => AppContext.BaseDirectory.Contains(@"\bin\Debug\", StringComparison.OrdinalIgnoreCase)
                         ? "debug build"
                         : "folder build",
            };
        }

        private static string WindowsVersion()
        {
            var os = Environment.OSVersion.Version;
            try
            {
                using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
                string display = key?.GetValue("DisplayVersion") as string ?? "";
                object? ubr    = key?.GetValue("UBR");
                return $"Windows {(os.Build >= 22000 ? 11 : os.Major)} {display} (version {os.Major}.{os.Minor}.{os.Build}.{ubr})".Replace("  ", " ");
            }
            catch
            {
                return $"Windows (version {os})";
            }
        }

        /// <summary>Takes the profile path, account name and computer name out of text that leaves the PC.</summary>
        public static string HideNames(string text)
        {
            if (string.IsNullOrEmpty(text)) return text;

            var homes = new[]
                {
                    Environment.GetEnvironmentVariable("USERPROFILE"),
                    Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                }
                .Where(h => !string.IsNullOrEmpty(h) && h!.Length > 3)
                .Select(h => h!.TrimEnd('\\', '/'))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderByDescending(h => h.Length)
                .ToList();

            foreach (var home in homes)
            {
                // As written, with forward slashes, and with doubled backslashes as JSON writes it.
                foreach (var form in new[] { home, home.Replace('\\', '/'), home.Replace(@"\", @"\\") })
                    text = Regex.Replace(text, Regex.Escape(form), "<profile>", RegexOptions.IgnoreCase);
            }

            // Other spellings of a user folder, such as the short NAME~1 form.
            text = Regex.Replace(text, @"(?i)\b(users(?:\\{1,2}|/))[^\\/\r\n""'<>:]+", "$1<user>");

            var names = new List<(string Name, string As)>
            {
                (Environment.UserName, "<user>"),
            };
            names.AddRange(homes.Select(h => (Path.GetFileName(h), "<user>")));
            names.Add((Environment.MachineName, "<computer>"));
            names.Add((Environment.UserDomainName, "<computer>"));

            foreach (var (name, placeholder) in names)
            {
                if (string.IsNullOrEmpty(name) || name.Length <= 1) continue;
                text = Regex.Replace(text, @"(?<![^\W_])" + Regex.Escape(name) + @"(?![^\W_])",
                                     placeholder, RegexOptions.IgnoreCase);
            }

            return text;
        }
    }
}
