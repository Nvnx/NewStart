using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace NewStart.Services
{
    /// <summary>
    /// New versions come from the project's GitHub releases, the way BotBar and Monifocus get
    /// theirs.
    /// <para>
    /// A copy the setup installed updates by downloading <c>NewStart-Setup.exe</c> and running it
    /// silently; a loose copy of the exe (the portable download) downloads the new
    /// <c>NewStart.exe</c> and swaps it in over itself. Either way the file must come from this
    /// repository's own release downloads, be a Windows program, and match the SHA-256 checksum
    /// GitHub publishes for it. A build run from source cannot update itself and is sent to the
    /// release page instead.
    /// </para>
    /// <para>
    /// <c>NEWSTART_RELEASE_API</c> points the check at another address, for testing with a fake
    /// release.
    /// </para>
    /// </summary>
    public static class UpdateService
    {
        public const string Repository = "Nvnx/NewStart";

        public static readonly string ReleasePage = $"https://github.com/{Repository}/releases/latest";

        private static readonly string DownloadRoot = $"https://github.com/{Repository}/releases/download/";

        private static string ReleaseApi =>
            Environment.GetEnvironmentVariable("NEWSTART_RELEASE_API") is { Length: > 0 } custom
                ? custom
                : $"https://api.github.com/repos/{Repository}/releases/latest";

        public const string PortableAsset = "NewStart.exe";
        public const string SetupAsset    = "NewStart-Setup.exe";

        /// <summary>The setup's switches when the app runs it: no wizard, no questions.</summary>
        public const string SetupArguments = "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART";

        private const long MaxDownloadBytes = 300L * 1024 * 1024;

        private const string TempPrefix = "NewStart-update-";

        private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(5) };

        public static Version CurrentVersion =>
            typeof(App).Assembly.GetName().Version is { } v ? new Version(v.Major, v.Minor, Math.Max(0, v.Build)) : new Version(0, 0, 0);

        public sealed record Release(string Version, string Page, string? DownloadUrl, string? Sha256);

        // ── What kind of copy this is ───────────────────────────────────────

        public enum CopyKind { Installed, Portable, Source }

        /// <summary>
        /// Whether this is the published single-file exe. The empty assembly path the analyser
        /// warns about (IL3000) is exactly the sign being asked for.
        /// </summary>
#pragma warning disable IL3000
        public static bool IsSingleFile => string.IsNullOrEmpty(typeof(App).Assembly.Location);
#pragma warning restore IL3000

        public static CopyKind Kind
        {
            get
            {
                // Only the published single file is a release; anything else is a build from source.
                if (!IsSingleFile) return CopyKind.Source;

                string? exe = Environment.ProcessPath;
                if (string.IsNullOrEmpty(exe)) return CopyKind.Source;

                // The setup leaves its uninstaller beside the exe it installed.
                return File.Exists(Path.Combine(Path.GetDirectoryName(exe)!, "unins000.exe"))
                    ? CopyKind.Installed
                    : CopyKind.Portable;
            }
        }

        private static string? WantedAsset => Kind switch
        {
            CopyKind.Installed => SetupAsset,
            CopyKind.Portable  => PortableAsset,
            _                  => null,
        };

        /// <summary>Whether this copy can install <paramref name="release"/> by itself.</summary>
        public static bool CanInstall(Release release) =>
            WantedAsset is not null && release.DownloadUrl is not null && release.Sha256 is not null;

        // ── Checking ─────────────────────────────────────────────────────────

        /// <summary>The latest release when it is newer than this copy, else null. Throws when the check fails.</summary>
        public static async Task<Release?> CheckAsync()
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, ReleaseApi);
            request.Headers.UserAgent.ParseAdd($"NewStart/{CurrentVersion.ToString(3)}");
            request.Headers.Accept.ParseAdd("application/vnd.github+json");

            using var response = await Http.SendAsync(request).ConfigureAwait(false);

            // Nothing published yet.
            if (response.StatusCode == HttpStatusCode.NotFound) return null;
            response.EnsureSuccessStatusCode();

            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync().ConfigureAwait(false));
            var root = doc.RootElement;

            string tag = Text(root, "tag_name");
            if (ParseVersion(tag) is not { } latest || latest <= CurrentVersion) return null;

            string page = Text(root, "html_url");
            if (!page.StartsWith($"https://github.com/{Repository}/releases/", StringComparison.Ordinal)) page = ReleasePage;

            string? url = null, sha = null;
            if (WantedAsset is { } wanted && root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
            {
                foreach (var asset in assets.EnumerateArray())
                {
                    if (Text(asset, "name") != wanted) continue;

                    string link   = Text(asset, "browser_download_url");
                    var    digest = Regex.Match(Text(asset, "digest"), "^sha256:([0-9a-fA-F]{64})$");

                    if (digest.Success && link.StartsWith(DownloadRoot, StringComparison.Ordinal))
                    {
                        url = link;
                        sha = digest.Groups[1].Value.ToLowerInvariant();
                    }
                }
            }

            return new Release(latest.ToString(3), page, url, sha);
        }

        /// <summary>"v1.2" → 1.2.0, or null when it is not a plain version number.</summary>
        public static Version? ParseVersion(string? text)
        {
            var m = Regex.Match(text?.Trim() ?? "", @"^[vV]?(\d+)(?:\.(\d+))?(?:\.(\d+))?$");
            if (!m.Success) return null;

            static int Part(Group g) => g.Success ? int.Parse(g.Value) : 0;
            return new Version(Part(m.Groups[1]), Part(m.Groups[2]), Part(m.Groups[3]));
        }

        private static string Text(JsonElement e, string name) =>
            e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
                ? v.GetString() ?? ""
                : "";

        // ── Installing ───────────────────────────────────────────────────────

        /// <summary>What to start once this copy has exited, to finish an update.</summary>
        public sealed record Handover(string Program, string Arguments);

        /// <summary>
        /// Downloads and checks the update, and puts it in place as far as this copy can while it
        /// is still running: the portable exe is swapped in now (a running exe can be renamed,
        /// not overwritten); the setup is left ready to run. Throws with a message fit to show.
        /// </summary>
        public static async Task<Handover> PrepareAsync(Release release)
        {
            if (!CanInstall(release)) throw new InvalidOperationException("This copy of NewStart can't update itself.");

            string exe = Environment.ProcessPath!;

            if (Kind == CopyKind.Installed)
            {
                string folder = Path.Combine(Path.GetTempPath(), TempPrefix + Guid.NewGuid().ToString("N")[..8]);
                Directory.CreateDirectory(folder);
                string setup = Path.Combine(folder, SetupAsset);

                try
                {
                    await DownloadVerifiedAsync(release.DownloadUrl!, release.Sha256!, setup).ConfigureAwait(false);
                }
                catch
                {
                    TryDeleteFolder(folder);
                    throw;
                }

                return new Handover(setup, SetupArguments);
            }

            string download = exe + ".download", old = exe + ".old";
            try
            {
                await DownloadVerifiedAsync(release.DownloadUrl!, release.Sha256!, download).ConfigureAwait(false);

                File.Delete(old);
                File.Move(exe, old);
                try
                {
                    File.Move(download, exe);
                }
                catch
                {
                    File.Move(old, exe);   // put the working copy back
                    throw;
                }
            }
            finally
            {
                TryDelete(download);       // already gone after a successful swap
            }

            return new Handover(exe, App.RestartedSwitch);
        }

        private static async Task DownloadVerifiedAsync(string url, string sha256, string destination)
        {
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, url);
                request.Headers.UserAgent.ParseAdd($"NewStart/{CurrentVersion.ToString(3)}");

                using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
                response.EnsureSuccessStatusCode();

                // GitHub hands the file over from its own CDN; the address it ends at is not ours to
                // check, but the checksum below is, and it is what the release published.
                using var source = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
                using var hash   = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

                long   size = 0;
                byte[] head = Array.Empty<byte>();

                await using (var file = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    var buffer = new byte[81920];
                    int read;
                    while ((read = await source.ReadAsync(buffer).ConfigureAwait(false)) > 0)
                    {
                        size += read;
                        if (size > MaxDownloadBytes) throw new InvalidDataException("The download is far too large.");
                        if (head.Length == 0) head = buffer[..Math.Min(2, read)];

                        hash.AppendData(buffer, 0, read);
                        await file.WriteAsync(buffer.AsMemory(0, read)).ConfigureAwait(false);
                    }
                }

                if (head is not [(byte)'M', (byte)'Z'])
                    throw new InvalidDataException("The download isn't a Windows program.");

                if (!Convert.ToHexString(hash.GetHashAndReset()).Equals(sha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("The download doesn't match its published checksum.");
            }
            catch
            {
                TryDelete(destination);
                throw;
            }
        }

        // ── Leftovers ────────────────────────────────────────────────────────

        /// <summary>
        /// The exe an update replaced, and setups downloaded for earlier updates. The old exe stays
        /// locked until the copy that ran it has fully exited, so this keeps trying for a while.
        /// </summary>
        public static void RemoveLeftovers()
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    foreach (var folder in Directory.GetDirectories(Path.GetTempPath(), TempPrefix + "*"))
                        TryDeleteFolder(folder);
                }
                catch { /* nothing to tidy */ }

                if (Environment.ProcessPath is not { } exe) return;

                for (int attempt = 0; attempt < 10; attempt++)
                {
                    bool left = false;
                    foreach (var path in new[] { exe + ".old", exe + ".download" })
                    {
                        if (!File.Exists(path)) continue;
                        try   { File.Delete(path); }
                        catch { left = true; }
                    }

                    if (!left) return;
                    await Task.Delay(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
                }
            });
        }

        private static void TryDelete(string path)
        {
            try { File.Delete(path); } catch { }
        }

        private static void TryDeleteFolder(string folder)
        {
            try { Directory.Delete(folder, recursive: true); } catch { }
        }
    }
}
