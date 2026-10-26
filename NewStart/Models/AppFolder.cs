using System.Collections.ObjectModel;

namespace NewStart.Models
{
    /// <summary>
    /// A folder of pinned apps as the grid holds it in memory. Tiles carry either an
    /// <see cref="AppEntry"/> or one of these in their Tag; both are written back out as a
    /// <see cref="PinnedApp"/> when the grid is saved.
    /// </summary>
    public sealed class AppFolder
    {
        public const string DefaultName = "Folder";

        public string Name { get; set; } = DefaultName;

        public ObservableCollection<AppEntry> Apps { get; } = new();
    }
}
