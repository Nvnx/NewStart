using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows.Media.Imaging;
using NewStart.Services;

namespace NewStart.Models
{
    /// <summary>
    /// A pinned tile that is not an installed app: a file, a folder, a website or a Settings page.
    /// Tiles carry one of these in their Tag beside <see cref="AppEntry"/> and <see cref="AppFolder"/>.
    /// The icon loads lazily, the same as an app's; a website and a Settings page have none to
    /// load and show a glyph.
    /// </summary>
    public sealed class PinnedLink : INotifyPropertyChanged
    {
        private BitmapSource? _icon;
        private bool          _iconRequested;

        public required string  Name   { get; init; }
        public required string  Target { get; init; }
        public required PinKind Kind   { get; init; }

        /// <summary>
        /// Shown because it is in a live folder on disk, not because it was pinned: it cannot be
        /// dragged, unpinned or resized, and it does not count as pinned anywhere else.
        /// </summary>
        public bool InMirror { get; init; }

        public bool IsPath => Kind is PinKind.File or PinKind.Directory;

        public string Glyph => Kind switch
        {
            PinKind.Directory => "",
            PinKind.Web       => "",
            PinKind.Setting   => "",
            _                 => "",
        };

        public BitmapSource? Icon
        {
            get
            {
                if (!_iconRequested && IsPath)
                {
                    _iconRequested = true;
                    IconService.Request(Target, icon =>
                    {
                        if (icon is null) return;
                        _icon = icon;
                        OnPropertyChanged();
                    }, shareByExtension: Kind == PinKind.File);
                }
                return _icon;
            }
        }

        public bool Matches(PinnedLink other) =>
            Kind == other.Kind && string.Equals(Target, other.Target, StringComparison.OrdinalIgnoreCase);

        /// <summary>A link for a path, named the way Explorer would name it.</summary>
        public static PinnedLink ForPath(string path, string? name = null) => new()
        {
            Name   = string.IsNullOrWhiteSpace(name) ? NameOf(path) : name,
            Target = path,
            Kind   = Directory.Exists(path) ? PinKind.Directory : PinKind.File,
        };

        /// <summary>
        /// A link for a website, from whatever was typed: a bare "github.com" gets https:// in
        /// front. Null when it still is not an http or https address after that.
        /// </summary>
        public static PinnedLink? ForWebsite(string typed)
        {
            var text = typed.Trim();
            if (text.Length == 0) return null;

            if (!text.Contains("://", StringComparison.Ordinal)) text = "https://" + text;

            if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) ||
                (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) ||
                !uri.Host.Contains('.'))
                return null;

            var host = uri.Host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? uri.Host[4..] : uri.Host;

            return new PinnedLink { Name = host, Target = uri.AbsoluteUri, Kind = PinKind.Web };
        }

        private static string NameOf(string path)
        {
            var trimmed = path.TrimEnd('\\', '/');
            var name    = System.IO.Path.GetFileName(trimmed);

            // A drive root has no file name of its own.
            return string.IsNullOrEmpty(name) ? path : name;
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        private void OnPropertyChanged([CallerMemberName] string? name = null) =>
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
