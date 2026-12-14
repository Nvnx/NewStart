using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Windows.Threading;
using Microsoft.Win32;
using NewStart.Models;

namespace NewStart.Services
{
    public sealed class SettingsService : IDisposable
    {
        /// <summary>
        /// Settings, logs and the app's other bookkeeping: beside the exe for a portable copy that
        /// can write there, %APPDATA%\NewStart otherwise. See <see cref="DataLocation"/>.
        /// </summary>
        public static string DataDirectory => DataLocation.Directory;

        /// <summary>Where Windows keeps per-user startup entries, and what ours is called there.</summary>
        public const string RunKeyPath   = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run";
        public const string RunValueName = "NewStart";

        private readonly string SettingsDir;
        private readonly string SettingsPath;

        public SettingsService() : this(DataDirectory) { }

        /// <summary>Settings kept in <paramref name="directory"/>; the tests use a folder of their own.</summary>
        internal SettingsService(string directory)
        {
            SettingsDir       = directory;
            SettingsPath      = Path.Combine(directory, "settings.json");
            ProfilesDirectory = Path.Combine(directory, "profiles");
        }

        private static readonly JsonSerializerOptions ReadOptions = new()
        {
            PropertyNameCaseInsensitive = true,
            ReadCommentHandling         = JsonCommentHandling.Skip,
            AllowTrailingCommas         = true,
        };

        private static readonly JsonSerializerOptions WriteOptions = new()
        {
            WriteIndented          = true,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        };

        private readonly object _gate = new();
        private Timer?          _deferred;

        /// <summary>
        /// The thread that owns <see cref="Settings"/>. Every mutation happens there, so the
        /// snapshot has to be taken there too; serialising from the timer thread used to race the
        /// UI rebuilding the pin lists, which either threw (losing the write) or caught a group
        /// mid-rebuild and wrote it to disk half empty.
        /// </summary>
        private readonly Dispatcher _owner = Dispatcher.CurrentDispatcher;

        /// <summary>Snapshots are numbered so a slow background write never lands over a newer one.</summary>
        private long _snapshotVersion;
        private long _writtenVersion;

        /// <summary>
        /// Nothing is written until <see cref="Load"/> has run. An exit before that point — --repair,
        /// a second copy standing down — would otherwise save a default-constructed settings object
        /// over the user's real one.
        /// </summary>
        private bool _loaded;

        public AppSettings Settings { get; private set; } = new();

        /// <summary>Raised after settings are saved, so open windows can re-apply them.</summary>
        public event EventHandler? Changed;

        public void Load()
        {
            _loaded = true;

            try
            {
                if (File.Exists(SettingsPath))
                    Settings = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(SettingsPath), ReadOptions)
                               ?? new AppSettings();
            }
            catch (Exception ex)
            {
                // The next save writes the defaults over this file, and with it every pin and
                // group. Keep the unreadable copy beside it so they can still be got back.
                Settings = new AppSettings();
                PreserveUnreadable(ex);
            }

            Normalize(Settings);
        }

        private void PreserveUnreadable(Exception ex)
        {
            try
            {
                var keep = Path.Combine(SettingsDir, $"settings.unreadable-{DateTime.Now:yyyyMMdd-HHmmss}.json");
                File.Copy(SettingsPath, keep, overwrite: true);
                LogService.Error($"Settings could not be read, so defaults are in use. The old file was kept as {keep}", ex);
            }
            catch (Exception copyEx)
            {
                LogService.Error("Settings could not be read, and the old file could not be kept", copyEx);
            }
        }

        private static void Normalize(AppSettings s)
        {
            s.PinnedColumns    = Math.Clamp(s.PinnedColumns, 4, 8);
            s.RecommendedCount = Math.Clamp(s.RecommendedCount, 0, 12);
            s.MenuHeight       = double.IsFinite(s.MenuHeight) ? Math.Clamp(s.MenuHeight, 0, 4000) : 0;
            s.SearchEngineUrl ??= string.Empty;
            s.LaunchCounts   ??= new Dictionary<string, int>();
            s.PinnedApps     ??= new List<PinnedApp>();
            s.PinnedGroups   ??= new List<PinnedGroup>();

            // A hand-edited or damaged file can hold nulls where the menu expects values, and the
            // pinned grid is rebuilt on every opening: one null there was a menu that never opened.
            s.PinnedApps.RemoveAll(p => p is null);
            s.PinnedGroups.RemoveAll(g => g is null);
            foreach (var group in s.PinnedGroups)
            {
                group.Name ??= string.Empty;
                group.Apps ??= new List<PinnedApp>();
                CleanPins(group.Apps);
            }
            CleanPins(s.PinnedApps);

            s.WinXItems ??= WinXEntry.Defaults.ToList();
            var seenWinX = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            s.WinXItems.RemoveAll(k => k != WinXEntry.Divider && (WinXEntry.Find(k) is null || !seenWinX.Add(k)));

            s.FooterButtons       ??= FooterPlace.Defaults.ToList();
            s.CustomFooterButtons ??= new List<CustomFooterButton>();
            s.CustomFooterButtons.RemoveAll(c => c is null || string.IsNullOrWhiteSpace(c.Target));
            foreach (var custom in s.CustomFooterButtons)
                if (string.IsNullOrWhiteSpace(custom.Id)) custom.Id = Guid.NewGuid().ToString("N")[..8];

            // The one custom button earlier builds had becomes the first of the list.
            if (!string.IsNullOrWhiteSpace(s.CustomFooterTarget))
            {
                var carried = new CustomFooterButton
                {
                    Label  = s.CustomFooterLabel?.Trim() ?? string.Empty,
                    Target = s.CustomFooterTarget.Trim(),
                };
                s.CustomFooterButtons.Insert(0, carried);
                if (s.ShowCustomFooterButton == true) s.FooterButtons.Add(carried.Key);
            }
            s.ShowCustomFooterButton = null;
            s.CustomFooterTarget     = null;
            s.CustomFooterLabel      = null;

            // Unknown keys are dropped, not kept: a name a later version added means nothing here,
            // and a custom button that has been deleted leaves nothing to show.
            var customs = new HashSet<string>(s.CustomFooterButtons.Select(c => c.Key), StringComparer.OrdinalIgnoreCase);
            s.FooterButtons = s.FooterButtons
                .Where(key => FooterPlace.Find(key) is not null || customs.Contains(key))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        private static void CleanPins(List<PinnedApp> pins)
        {
            pins.RemoveAll(p => p is null);
            foreach (var pin in pins)
            {
                pin.Id   ??= string.Empty;
                pin.Name ??= string.Empty;
                pin.Path ??= string.Empty;
                if (pin.Items is not null) CleanPins(pin.Items);
            }
        }

        public void Save()
        {
            lock (_gate) CancelDeferred();

            if (TrySnapshot(out var json, out long version)) Write(json, version);

            Changed?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>
        /// Coalesces bookkeeping writes (launch tallies, pin reorders) into one disk hit a second
        /// later, so nothing user-visible ever waits on file I/O. The snapshot is taken back on the
        /// owning thread; only the write itself happens off it.
        /// </summary>
        public void SaveDeferred()
        {
            lock (_gate)
            {
                _deferred ??= new Timer(_ =>
                    _owner.InvokeAsync(FlushDeferred, DispatcherPriority.Background),
                    null, Timeout.Infinite, Timeout.Infinite);

                _deferred.Change(TimeSpan.FromSeconds(1), Timeout.InfiniteTimeSpan);
            }
        }

        private void FlushDeferred()
        {
            if (!TrySnapshot(out var json, out long version)) return;
            _ = Task.Run(() => Write(json, version));
        }

        private void CancelDeferred() => _deferred?.Change(Timeout.Infinite, Timeout.Infinite);

        /// <summary>Serialises the settings as they stand. Must run on the owning thread.</summary>
        private bool TrySnapshot(out string json, out long version)
        {
            json    = string.Empty;
            version = 0;

            if (!_loaded) return false;

            try
            {
                json    = JsonSerializer.Serialize(Settings, WriteOptions);
                version = Interlocked.Increment(ref _snapshotVersion);
                return true;
            }
            catch (Exception ex)
            {
                LogService.Error("Serialising settings", ex);
                return false;
            }
        }

        private void Write(string json, long version)
        {
            lock (_gate)
            {
                if (version <= _writtenVersion) return;

                try
                {
                    Directory.CreateDirectory(SettingsDir);

                    // Write-then-replace so a crash mid-write cannot leave a truncated settings file.
                    var temp = SettingsPath + ".tmp";
                    File.WriteAllText(temp, json);
                    File.Move(temp, SettingsPath, overwrite: true);

                    _writtenVersion = version;
                }
                catch (Exception ex)
                {
                    // Best-effort, but a settings file that silently stops updating is worth a line.
                    LogService.Warn($"Could not save settings: {ex.Message}");
                }
            }
        }

        // ── Backup ───────────────────────────────────────────────────────────

        /// <summary>
        /// Writes everything — settings, pins, groups, launch tallies — to <paramref name="path"/>
        /// as the same JSON the settings file holds. Must run on the owning thread.
        /// </summary>
        public void Export(string path)
        {
            if (!TrySnapshot(out var json, out _)) throw new InvalidOperationException("Settings could not be read.");
            File.WriteAllText(path, json);
        }

        /// <summary>
        /// Replaces the settings with a backup's, and saves them. Returns false, changing nothing,
        /// when the file is not a backup.
        /// <para>
        /// "Start when I sign in" is the one value kept from this machine rather than taken from
        /// the file: it is a registry entry naming where this copy of the exe lives, and a backup
        /// made somewhere else knows nothing about that.
        /// </para>
        /// </summary>
        public bool Import(string path, out string error)
        {
            if (!TryLoadBackup(path, out var imported, out error)) return false;

            Import(imported, path);
            return true;
        }

        /// <summary>
        /// Reads a backup without applying it, so what it would add can be shown first.
        /// False, with the reason, when the file is not one.
        /// </summary>
        public static bool TryLoadBackup(string path, [NotNullWhen(true)] out AppSettings? backup, out string error) =>
            TryRead(path, out backup, out error);

        /// <summary>Applies a backup read by <see cref="TryLoadBackup"/>.</summary>
        public void Import(AppSettings imported, string source)
        {
            imported.StartWithWindows = Settings.StartWithWindows;
            imported.CheckForUpdates  = Settings.CheckForUpdates;
            imported.ActiveProfile    = null;
            Replace(imported);

            LogService.Info($"Settings restored from {source}.");
        }

        /// <summary>Reads a backup or profile file. False, with the reason, when it is not one.</summary>
        private static bool TryRead(string path, [NotNullWhen(true)] out AppSettings? imported, out string error)
        {
            error    = string.Empty;
            imported = null;

            try
            {
                var json = File.ReadAllText(path);

                // Anything that parses as an object would pass as settings, every value defaulted;
                // a backup always has pins in it, so ask for those before trusting the rest.
                using (var doc = JsonDocument.Parse(json, new JsonDocumentOptions
                       {
                           CommentHandling     = JsonCommentHandling.Skip,
                           AllowTrailingCommas = true,
                       }))
                {
                    bool looksRight = doc.RootElement.ValueKind == JsonValueKind.Object &&
                                      doc.RootElement.EnumerateObject().Any(p =>
                                          p.Name.Equals(nameof(AppSettings.PinnedGroups), StringComparison.OrdinalIgnoreCase));
                    if (!looksRight)
                    {
                        error = "That file is not a NewStart backup.";
                        return false;
                    }
                }

                imported = JsonSerializer.Deserialize<AppSettings>(json, ReadOptions);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                error = ex is JsonException ? "That file is not a NewStart backup." : ex.Message;
                return false;
            }

            if (imported is null)
            {
                error = "That file is not a NewStart backup.";
                return false;
            }

            Normalize(imported);
            return true;
        }

        /// <summary>Swaps in a whole new settings object, saves it, and says so.</summary>
        private void Replace(AppSettings settings)
        {
            lock (_gate) CancelDeferred();

            Settings = settings;
            Save();
            Replaced?.Invoke(this, EventArgs.Empty);
        }

        // ── Profiles ─────────────────────────────────────────────────────────

        /// <summary>The data folder's profiles folder — one file per profile, in the backup format.</summary>
        public string ProfilesDirectory { get; }

        /// <summary>
        /// What belongs to this machine and its history rather than to a look: switching profile
        /// keeps these as they are, and a profile file leaves them out.
        /// </summary>
        private static readonly string[] MachineKeys =
        {
            nameof(AppSettings.StartWithWindows),
            nameof(AppSettings.CheckForUpdates),
            nameof(AppSettings.VerboseLogging),
            nameof(AppSettings.LaunchCounts),
            nameof(AppSettings.LaunchCountsTidiedOn),
            nameof(AppSettings.ActiveProfile),
        };

        /// <summary>Raised after the settings have been swapped wholesale — a restore or a profile switch.</summary>
        public event EventHandler? Replaced;

        /// <summary>The saved profiles' names, A to Z.</summary>
        public IReadOnlyList<string> ListProfiles()
        {
            try
            {
                if (!Directory.Exists(ProfilesDirectory)) return Array.Empty<string>();

                return Directory.GetFiles(ProfilesDirectory, "*.json")
                                .Select(Path.GetFileNameWithoutExtension)
                                .OfType<string>()
                                .OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase)
                                .ToList();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                LogService.Warn($"Could not list profiles: {ex.Message}");
                return Array.Empty<string>();
            }
        }

        /// <summary>The name as it will be saved, or null with the reason when it cannot be a file name.</summary>
        public static string? CleanProfileName(string name, out string error)
        {
            error = string.Empty;
            name  = name.Trim();

            if (name.Length == 0)                               error = "Give the profile a name first.";
            else if (name.Length > 60)                          error = "That name is too long.";
            else if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.EndsWith('.'))
                                                                error = "A name cannot use \\ / : * ? \" < > | or end with a dot.";

            return error.Length == 0 ? name : null;
        }

        private string ProfilePath(string name) => Path.Combine(ProfilesDirectory, name + ".json");

        /// <summary>
        /// A profile name that is safe to turn into a path: one file directly in the profiles
        /// folder, never a route out of it. The names offered come from listing that folder, but
        /// nothing about the methods taking them says so.
        /// </summary>
        private static bool IsSafeProfileName(string name) =>
            !string.IsNullOrWhiteSpace(name) &&
            name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 &&
            name.Trim('.').Length > 0;

        /// <summary>Saves the settings and pins as they stand under <paramref name="name"/>, replacing any profile of that name.</summary>
        public bool SaveProfile(string name, out string error)
        {
            if (CleanProfileName(name, out error) is not { } clean) return false;

            // Keep the spelling of an existing profile when only the case differs.
            clean = ListProfiles().FirstOrDefault(n => string.Equals(n, clean, StringComparison.OrdinalIgnoreCase)) ?? clean;

            try
            {
                Directory.CreateDirectory(ProfilesDirectory);
                File.WriteAllText(ProfilePath(clean), Canonical(Settings, indented: true));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                error = $"Could not save the profile: {ex.Message}";
                return false;
            }

            Settings.ActiveProfile = clean;
            Save();

            LogService.Info($"Saved profile {clean}.");
            return true;
        }

        /// <summary>Replaces the settings and pins with the profile's, keeping what belongs to this machine.</summary>
        public bool SwitchToProfile(string name, out string error)
        {
            if (!IsSafeProfileName(name))
            {
                error = $"There is no profile called {name}.";
                return false;
            }

            var path = ProfilePath(name);
            if (!File.Exists(path))
            {
                error = $"There is no profile called {name} any more.";
                return false;
            }

            if (!TryRead(path, out var profile, out error))
            {
                error = $"The profile {name} could not be read. {error}";
                return false;
            }

            profile.StartWithWindows = Settings.StartWithWindows;
            profile.CheckForUpdates  = Settings.CheckForUpdates;
            profile.VerboseLogging   = Settings.VerboseLogging;
            profile.LaunchCounts     = Settings.LaunchCounts;
            profile.LaunchCountsTidiedOn = Settings.LaunchCountsTidiedOn;
            profile.ActiveProfile    = name;
            Replace(profile);

            LogService.Info($"Switched to profile {name}.");
            return true;
        }

        public bool DeleteProfile(string name, out string error)
        {
            error = string.Empty;

            if (!IsSafeProfileName(name))
            {
                error = $"There is no profile called {name}.";
                return false;
            }

            try
            {
                File.Delete(ProfilePath(name));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                error = $"Could not delete the profile: {ex.Message}";
                return false;
            }

            if (string.Equals(Settings.ActiveProfile, name, StringComparison.OrdinalIgnoreCase))
            {
                Settings.ActiveProfile = null;
                Save();
            }

            return true;
        }

        /// <summary>Whether the settings and pins are still exactly what the profile holds.</summary>
        public bool MatchesProfile(string name)
        {
            if (!IsSafeProfileName(name) || !TryRead(ProfilePath(name), out var profile, out _)) return false;

            try
            {
                return Canonical(profile, indented: false) == Canonical(Settings, indented: false);
            }
            catch (Exception ex)
            {
                LogService.Error("Comparing with a profile", ex);
                return false;
            }
        }

        /// <summary>The settings as a profile file holds them: everything but <see cref="MachineKeys"/>.</summary>
        private static string Canonical(AppSettings settings, bool indented)
        {
            var node = JsonSerializer.SerializeToNode(settings, WriteOptions)!.AsObject();
            foreach (var key in MachineKeys) node.Remove(key);

            return node.ToJsonString(new JsonSerializerOptions { WriteIndented = indented });
        }

        /// <summary>
        /// Whether the Run entry is there. It is the truth the setting only mirrors: the setup
        /// writes it for "Start NewStart when I sign in" and the uninstaller removes it, neither
        /// of them through this app.
        /// </summary>
        public static bool IsStartWithWindowsRegistered()
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath);
                return key?.GetValue(RunValueName) is string { Length: > 0 };
            }
            catch { return false; }
        }

        public void ApplyStartWithWindows(bool enable)
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true);
                if (key is null) return;

                if (enable)
                {
                    var exe = Environment.ProcessPath;
                    if (!string.IsNullOrEmpty(exe)) key.SetValue(RunValueName, $"\"{exe}\"");
                }
                else
                {
                    key.DeleteValue(RunValueName, throwOnMissingValue: false);
                }
            }
            catch { /* the user can still start the app manually */ }
        }

        /// <summary>Flushes whatever is pending, synchronously. Call on the owning thread.</summary>
        public void Dispose()
        {
            lock (_gate)
            {
                CancelDeferred();
                _deferred?.Dispose();
                _deferred = null;
            }

            if (TrySnapshot(out var json, out long version)) Write(json, version);
        }
    }
}
