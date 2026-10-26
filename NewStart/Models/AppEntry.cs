using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Media.Imaging;
using NewStart.Services;

namespace NewStart.Models
{
    /// <summary>
    /// One launchable item. The icon is deliberately not populated at index time: pulling a few
    /// hundred icons out of the shell up front is the single biggest source of start-up stall, so
    /// the first read of <see cref="Icon"/> queues the work and raises a change notification when
    /// the bitmap arrives.
    /// </summary>
    public sealed class AppEntry : INotifyPropertyChanged
    {
        private BitmapSource? _icon;
        private bool          _iconRequested;

        /// <summary>AppsFolder parsing name; also the launch target via shell:AppsFolder\{Id}.</summary>
        public required string Id { get; init; }

        public required string Name { get; init; }

        /// <summary>File system path when the app has one; null for packaged apps.</summary>
        public string? FilePath { get; init; }

        /// <summary>True when this came from AppsFolder rather than a Start Menu shortcut scan.</summary>
        public bool IsShellApp { get; init; } = true;

        public BitmapSource? Icon
        {
            get
            {
                if (!_iconRequested)
                {
                    _iconRequested = true;
                    IconService.Request(Id, icon =>
                    {
                        if (icon is null) return;
                        _icon = icon;
                        OnPropertyChanged();
                    });
                }
                return _icon;
            }
        }

        /// <summary>Upper-case initial used for the alphabetical headers in the all-apps list.</summary>
        public string FirstLetter =>
            Name.Length > 0 && char.IsLetter(Name[0])
                ? char.ToUpperInvariant(Name[0]).ToString()
                : "#";

        /// <summary>
        /// A section of its own to list this under instead of its letter. Set only on the copies
        /// <see cref="AsRecentlyAdded"/> makes, so the app also keeps its place under its letter.
        /// </summary>
        public string? Heading { get; init; }

        /// <summary>What the All apps list groups by.</summary>
        public string Group => Heading ?? FirstLetter;

        public const string RecentlyAddedHeading = "Recently added";

        /// <summary>
        /// The same app, again, for the Recently added section. A copy rather than the same object
        /// because a list cannot hold one item twice; its icon is the same cached bitmap.
        /// </summary>
        public AppEntry AsRecentlyAdded() => new()
        {
            Id         = Id,
            Name       = Name,
            FilePath   = FilePath,
            IsShellApp = IsShellApp,
            Heading    = RecentlyAddedHeading,
        };

        public event PropertyChangedEventHandler? PropertyChanged;

        private void OnPropertyChanged([CallerMemberName] string? name = null) =>
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
