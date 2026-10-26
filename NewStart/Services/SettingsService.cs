using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows.Threading;
using Microsoft.Win32;
using NewStart.Models;

namespace NewStart.Services
{
    public sealed class SettingsService : IDisposable
    {
        /// <summary>%APPDATA%\NewStart — settings, logs and the app's other bookkeeping.</summary>
        public static readonly string DataDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "NewStart");

        /// <summary>Where Windows keeps per-user startup entries, and what ours is called there.</summary>
        public const string RunKeyPath   = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run";
        public const string RunValueName = "NewStart";

        private static readonly string SettingsDir = DataDirectory;

        private static readonly string SettingsPath = Path.Combine(SettingsDir, "settings.json");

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
            catch
            {
                Settings = new AppSettings();
            }

            Normalize();
        }

        private void Normalize()
        {
            Settings.PinnedColumns    = Math.Clamp(Settings.PinnedColumns, 4, 8);
            Settings.RecommendedCount = Math.Clamp(Settings.RecommendedCount, 0, 12);
            Settings.SearchEngineUrl ??= string.Empty;
            Settings.LaunchCounts   ??= new Dictionary<string, int>();
            Settings.PinnedApps     ??= new List<PinnedApp>();
            Settings.PinnedGroups   ??= new List<PinnedGroup>();

            Settings.FooterButtons       ??= FooterPlace.Defaults.ToList();
            Settings.CustomFooterButtons ??= new List<CustomFooterButton>();
            Settings.CustomFooterButtons.RemoveAll(c => c is null || string.IsNullOrWhiteSpace(c.Target));
            foreach (var custom in Settings.CustomFooterButtons)
                if (string.IsNullOrWhiteSpace(custom.Id)) custom.Id = Guid.NewGuid().ToString("N")[..8];

            // The one custom button earlier builds had becomes the first of the list.
            if (!string.IsNullOrWhiteSpace(Settings.CustomFooterTarget))
            {
                var carried = new CustomFooterButton
                {
                    Label  = Settings.CustomFooterLabel?.Trim() ?? string.Empty,
                    Target = Settings.CustomFooterTarget.Trim(),
                };
                Settings.CustomFooterButtons.Insert(0, carried);
                if (Settings.ShowCustomFooterButton == true) Settings.FooterButtons.Add(carried.Key);
            }
            Settings.ShowCustomFooterButton = null;
            Settings.CustomFooterTarget     = null;
            Settings.CustomFooterLabel      = null;

            // Unknown keys are dropped, not kept: a name a later version added means nothing here,
            // and a custom button that has been deleted leaves nothing to show.
            var customs = new HashSet<string>(Settings.CustomFooterButtons.Select(c => c.Key), StringComparer.OrdinalIgnoreCase);
            Settings.FooterButtons = Settings.FooterButtons
                .Where(key => FooterPlace.Find(key) is not null || customs.Contains(key))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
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
            error = string.Empty;
            AppSettings? imported;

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

            imported.StartWithWindows = Settings.StartWithWindows;

            Settings = imported;
            Normalize();
            Save();

            LogService.Info($"Settings restored from {path}.");
            return true;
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
