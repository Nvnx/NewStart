using System.IO;
using NewStart.Services;

namespace NewStart.Models
{
    /// <summary>
    /// A folder on disk pinned to open in Start, as an app folder does, rather than in File
    /// Explorer. Its tile shows the first few things in it and opens to show them all; what it
    /// holds is read from disk, never saved, so it is current each time it is looked at.
    /// Tiles carry one of these in their Tag beside <see cref="AppEntry"/> and <see cref="AppFolder"/>.
    /// </summary>
    public sealed class LiveFolder
    {
        /// <summary>The most a live folder shows; a folder bigger than that is cut short.</summary>
        public const int Limit = 64;

        private string? _signature;

        public required string Path { get; init; }

        public string Name { get; set; } = string.Empty;

        /// <summary>What the folder held when last read: folders first, then files, each A to Z.</summary>
        public IReadOnlyList<PinnedLink> Items { get; private set; } = Array.Empty<PinnedLink>();

        /// <summary>False when the folder was not there when last read: a drive not plugged in, say.</summary>
        public bool Found { get; private set; }

        /// <summary>Reads the folder again. True when what it holds has changed since the last read.</summary>
        public bool Refresh()
        {
            var items = Read(Path, out bool found);
            var signature = found ? string.Join("\n", items.Select(i => i.Target)) : "\0missing";

            bool changed = signature != _signature;
            _signature = signature;
            Items      = items;
            Found      = found;
            return changed;
        }

        /// <summary>
        /// Hidden and system entries (desktop.ini, thumbnail caches) are left out, as Explorer
        /// leaves them out, and a shortcut is named for what it opens: no ".lnk" or ".url".
        /// </summary>
        private static List<PinnedLink> Read(string folder, out bool found)
        {
            var links = new List<PinnedLink>();
            found = false;

            try
            {
                var directory = new DirectoryInfo(folder);
                if (!directory.Exists) return links;
                found = true;

                var visible = directory.EnumerateFileSystemInfos()
                    .Where(e => (e.Attributes & (FileAttributes.Hidden | FileAttributes.System)) == 0)
                    .OrderBy(e => e is FileInfo)
                    .ThenBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase)
                    .Take(Limit);

                foreach (var entry in visible)
                {
                    bool isFile = entry is FileInfo;

                    string name = isFile && entry.Extension.ToLowerInvariant() is ".lnk" or ".url"
                        ? System.IO.Path.GetFileNameWithoutExtension(entry.Name)
                        : entry.Name;

                    links.Add(new PinnedLink
                    {
                        Name     = name,
                        Target   = entry.FullName,
                        Kind     = isFile ? PinKind.File : PinKind.Directory,
                        InMirror = true,
                    });
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                LogService.Warn($"Could not read the live folder {folder}: {ex.Message}");
            }

            return links;
        }

        /// <summary>The name a folder goes by on its own: its last part, or the whole path for a drive.</summary>
        public static string LabelFor(string folder)
        {
            var name = System.IO.Path.GetFileName(folder.TrimEnd('\\', '/'));
            return string.IsNullOrEmpty(name) ? folder : name;
        }
    }
}
