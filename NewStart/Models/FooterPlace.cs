namespace NewStart.Models
{
    /// <summary>
    /// One of the places or tools the footer can carry, beside the account and Power.
    /// <para>
    /// Kept as plain data — a name, a glyph, what it opens — rather than as buttons, so the same
    /// list can be drawn another way: a row of icons in the footer now, and a column of labelled
    /// places beside the pins if the menu ever gets a second column.
    /// </para>
    /// </summary>
    /// <param name="Key">What the settings file stores. Never renamed once shipped.</param>
    /// <param name="Target">
    /// A shell moniker or a program. Monikers ("shell:Downloads") are handed to Explorer, which
    /// is the one thing certain to know what they mean.
    /// </param>
    public sealed record FooterPlace(string Key, string Label, string Glyph, string Target)
    {
        public bool IsShellFolder => Target.StartsWith("shell:", StringComparison.OrdinalIgnoreCase);

        /// <summary>A switch rather than a place: it flips something and the menu stays up.</summary>
        public bool IsToggle => Target.StartsWith("toggle:", StringComparison.OrdinalIgnoreCase);

        /// <summary>Every place on offer, in the order the footer shows them.</summary>
        public static readonly IReadOnlyList<FooterPlace> All = new FooterPlace[]
        {
            new("Explorer",     "File Explorer", "", "explorer.exe"),
            new("Home",         "Personal folder", "", "shell:Profile"),
            new("Documents",    "Documents",     "", "shell:Personal"),
            new("Downloads",    "Downloads",     "", "shell:Downloads"),
            new("Pictures",     "Pictures",      "", "shell:My Pictures"),
            new("Music",        "Music",         "", "shell:My Music"),
            new("Videos",       "Videos",        "", "shell:My Video"),
            new("Network",      "Network",       "", "shell:NetworkPlacesFolder"),
            new("RecycleBin",   "Recycle Bin",   "", "shell:RecycleBinFolder"),
            new("Terminal",     "Terminal",      "", "wt.exe"),
            new("TaskManager",  "Task Manager",  "", "taskmgr.exe"),
            new("ControlPanel", "Control Panel", "", "control.exe"),
            new("Settings",     "Settings",      "", "ms-settings:"),
            new("Wifi",          "Wi-Fi",          "", "toggle:wifi"),
            new("Bluetooth",     "Bluetooth",      "", "toggle:bluetooth"),
            new("Volume",        "Volume",         "", "toggle:volume"),
            new("DarkMode",      "Dark mode",      "", "toggle:theme"),
            new("QuickSettings", "Quick settings", "", "ms-actioncenter:controlcenter/&showFooter=true"),
        };

        /// <summary>What the footer carried before it could be changed, and still does by default.</summary>
        public static readonly string[] Defaults = { "Explorer", "RecycleBin", "Terminal", "Settings" };

        public static FooterPlace? Find(string key) =>
            All.FirstOrDefault(p => string.Equals(p.Key, key, StringComparison.OrdinalIgnoreCase));
    }
}
