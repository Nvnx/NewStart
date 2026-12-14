using System.Text.Json.Serialization;

namespace NewStart.Models
{
    /// <summary>What a pin opens: an installed app, or something reached by a path or an address.</summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum PinKind { App, File, Directory, Web, Setting }

    /// <summary>How many grid cells a tile covers: one, two side by side, or a two-by-two block.</summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum TileSpan { Small, Wide, Large }

    public class PinnedApp
    {
        /// <summary>
        /// AppsFolder parsing name — an AppUserModelID for packaged apps, a shortcut path for
        /// Win32 ones. This is the stable identity; <see cref="Path"/> is only a fallback for
        /// settings files written before packaged apps were indexed.
        /// <para>Empty on a folder tile, which has no launch target of its own, and on a link.</para>
        /// </summary>
        public string Id { get; set; } = string.Empty;

        public string Name  { get; set; } = string.Empty;

        /// <summary>For an app, its file path where it has one. For any other kind, what it opens.</summary>
        public string Path  { get; set; } = string.Empty;
        public int    Order { get; set; }

        /// <summary>
        /// Left out of the file for an app, which is what every pin was before there were other
        /// kinds, so settings written either side of the change read the same.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public PinKind Kind { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public TileSpan Size { get; set; }

        /// <summary>
        /// A pinned folder that opens in Start, showing what is in it, rather than in File Explorer.
        /// Only for <see cref="PinKind.Directory"/>. A build from before this reads it as an
        /// ordinary folder pin, which is what it falls back to.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public bool OpenInStart { get; set; }

        /// <summary>
        /// Non-null when this entry is a folder rather than an app, in which case it holds the
        /// apps inside and <see cref="Name"/> is the folder's label. Left out of the settings file
        /// entirely for ordinary pins, so files written before folders existed still load.
        /// </summary>
        public List<PinnedApp>? Items { get; set; }

        [JsonIgnore]
        public bool IsFolder => Items is not null;

        [JsonIgnore]
        public bool IsLink => Kind != PinKind.App && !IsFolder;
    }
}
