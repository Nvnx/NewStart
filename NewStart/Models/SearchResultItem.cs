using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Media.Imaging;
using NewStart.Services;

namespace NewStart.Models
{
    public enum SearchResultKind { App, Setting, File, Folder, Web, Answer }

    /// <summary>A row in the search results list, from any of the merged providers.</summary>
    public sealed class SearchResultItem : INotifyPropertyChanged
    {
        private BitmapSource? _icon;
        private bool          _iconRequested;

        public required string           Name   { get; init; }
        public required string           Target { get; init; }
        public          SearchResultKind Kind   { get; init; }

        /// <summary>The app this row stands for, when it came from the local index.</summary>
        public AppEntry? App { get; init; }

        /// <summary>Cache key for the icon; null uses a glyph placeholder instead.</summary>
        public string? IconKey { get; init; }

        /// <summary>Segoe Fluent glyph shown when there is no extractable icon.</summary>
        public string Glyph => Kind switch
        {
            SearchResultKind.Setting => "\uE713",
            SearchResultKind.Folder  => "\uE8B7",
            SearchResultKind.Web     => "\uE774",
            SearchResultKind.Answer  => "\uE8EF",
            _                        => "\uE7C3",
        };

        public string KindLabel => Kind switch
        {
            SearchResultKind.App     => "App",
            SearchResultKind.Setting => "System setting",
            SearchResultKind.Folder  => "Folder",
            SearchResultKind.Web     => "Search the web",
            SearchResultKind.Answer  => "Press Enter to copy the answer",
            _                        => "File",
        };

        public BitmapSource? Icon
        {
            get
            {
                if (!_iconRequested && IconKey is not null)
                {
                    _iconRequested = true;
                    IconService.Request(IconKey, icon =>
                    {
                        if (icon is null) return;
                        _icon = icon;
                        OnPropertyChanged();
                        OnPropertyChanged(nameof(HasIcon));
                    }, shareByExtension: Kind == SearchResultKind.File);
                }
                return _icon;
            }
        }

        public bool HasIcon => Icon is not null;

        private bool _isPinned;

        /// <summary>Whether this is on the pinned grid, for the row's pin button. Kept by the menu.</summary>
        public bool IsPinned
        {
            get => _isPinned;
            set
            {
                if (_isPinned == value) return;
                _isPinned = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(PinGlyph));
                OnPropertyChanged(nameof(PinTip));
            }
        }

        /// <summary>Apps, files, folders and Settings pages can be pinned; a web search cannot.</summary>
        public bool CanPin => Kind is not (SearchResultKind.Web or SearchResultKind.Answer);

        public string PinGlyph => IsPinned ? "" : "";
        public string PinTip   => IsPinned ? "Unpin from Start (Ctrl+P)" : "Pin to Start (Ctrl+P)";

        public event PropertyChangedEventHandler? PropertyChanged;

        private void OnPropertyChanged([CallerMemberName] string? name = null) =>
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
