using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Media.Imaging;
using NewStart.Services;

namespace NewStart.Models
{
    /// <summary>A file in the "Recommended" strip. Icon loads lazily, same as <see cref="AppEntry"/>.</summary>
    public sealed class RecentFileEntry : INotifyPropertyChanged
    {
        private BitmapSource? _icon;
        private bool          _iconRequested;

        public required string   Name         { get; init; }
        public required string   Path         { get; init; }
        public required string   TargetPath   { get; init; }
        public          DateTime LastAccessed { get; init; }

        /// <summary>Overrides the relative-time subtitle for entries that are not files.</summary>
        public string? SubtitleOverride { get; init; }

        /// <summary>
        /// Set for a frequently used app standing in for a file. Its id is an AppsFolder name, not a
        /// path, so it has to be launched as an app — opening it as a path fails for every
        /// packaged app and for any Win32 one whose id is a known-folder name.
        /// </summary>
        public AppEntry? App { get; init; }

        /// <summary>Relative time shown under the file name, e.g. "2h ago".</summary>
        public string Subtitle => SubtitleOverride ?? Humanize(DateTime.Now - LastAccessed);

        /// <summary>For the hover preview: the folder a file is in, or what an app entry is.</summary>
        public string PreviewLocation => App is not null
            ? "App"
            : System.IO.Path.GetDirectoryName(TargetPath) is { Length: > 0 } folder ? folder : TargetPath;

        /// <summary>For the hover preview: when the file was last opened, in full.</summary>
        public string PreviewWhen => SubtitleOverride ?? $"Opened {LastAccessed:dddd d MMMM yyyy, h:mm tt}";

        public BitmapSource? Icon
        {
            get
            {
                if (!_iconRequested)
                {
                    _iconRequested = true;
                    IconService.Request(TargetPath, icon =>
                    {
                        if (icon is null) return;
                        _icon = icon;
                        OnPropertyChanged();
                    }, shareByExtension: App is null);
                }
                return _icon;
            }
        }

        private static string Humanize(TimeSpan age) => age switch
        {
            { TotalMinutes: < 1 }  => "Just now",
            { TotalMinutes: < 60 } => $"{(int)age.TotalMinutes}m ago",
            { TotalHours:   < 24 } => $"{(int)age.TotalHours}h ago",
            { TotalDays:    < 7 }  => $"{(int)age.TotalDays}d ago",
            _                      => "Recently",
        };

        public event PropertyChangedEventHandler? PropertyChanged;

        private void OnPropertyChanged([CallerMemberName] string? name = null) =>
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
