using System.IO;
using WinForms = System.Windows.Forms;

namespace NewStart.Models
{
    /// <summary>
    /// One thing the Start button's right-click menu can offer. Plain data, as
    /// <see cref="FooterPlace"/> is, so the menu and Settings work from the same list.
    /// </summary>
    /// <param name="Key">What the settings file stores. Never renamed once shipped.</param>
    /// <param name="Target">What to open; empty for the two entries the menu handles itself.</param>
    public sealed record WinXEntry(string Key, string Label, string Target = "", string? Arguments = null)
    {
        /// <summary>Stands in the saved list for a line between two groups of entries.</summary>
        public const string Divider = "-";

        // Shell folders that, opened, do what the Win+X entries of the same name do.
        private const string RunDialog     = "shell:::{2559a1f3-21d7-11d4-bdaf-00c04f60b9f0}";
        private const string SearchWindow  = "shell:::{2559a1f8-21d7-11d4-bdaf-00c04f60b9f0}";
        private const string ToggleDesktop = "shell:::{3080F90D-D7AD-11D9-BD98-0000947B0257}";

        /// <summary>Everything on offer: Windows' own entries, then a few more.</summary>
        public static readonly IReadOnlyList<WinXEntry> All = new WinXEntry[]
        {
            new("InstalledApps", "Installed apps", "ms-settings:appsfeatures"),
            new("Mobility",      "Mobility Center", "mblctr.exe"),
            new("Power",         "Power Options", "ms-settings:powersleep"),
            new("EventViewer",   "Event Viewer", "eventvwr.msc"),
            new("System",        "System", "ms-settings:about"),
            new("DeviceManager", "Device Manager", "devmgmt.msc"),
            new("Network",       "Network Connections", "ms-settings:network"),
            new("Disks",         "Disk Management", "diskmgmt.msc"),
            new("Computer",      "Computer Management", "compmgmt.msc"),
            new("Terminal",      "Terminal"),
            new("TerminalAdmin", "Terminal (Admin)"),
            new("TaskManager",   "Task Manager", "taskmgr.exe"),
            new("Settings",      "Settings", "ms-settings:"),
            new("Explorer",      "File Explorer", "explorer.exe"),
            new("Search",        "Search", "explorer.exe", SearchWindow),
            new("Run",           "Run", "explorer.exe", RunDialog),
            new("Desktop",       "Desktop", "explorer.exe", ToggleDesktop),

            new("ControlPanel",  "Control Panel", "control.exe"),
            new("Downloads",     "Downloads", "explorer.exe", "shell:Downloads"),
            new("RecycleBin",    "Recycle Bin", "explorer.exe", "shell:RecycleBinFolder"),
            new("Snip",          "Take a screenshot", "ms-screenclip:"),
            new("Lock",          "Lock", "rundll32.exe", "user32.dll,LockWorkStation"),
            new("NewStart",      "NewStart settings"),
        };

        /// <summary>What Windows shows, in its order, less "Shut down or sign out".</summary>
        public static readonly string[] Defaults =
        {
            "InstalledApps", "Mobility", "Power", "EventViewer", "System", "DeviceManager", "Network",
            "Disks", "Computer", "Terminal", "TerminalAdmin", Divider,
            "TaskManager", "Settings", "Explorer", "Search", "Run", Divider,
            "Desktop",
        };

        /// <summary>Windows lists Mobility Center only on a machine with a battery.</summary>
        public bool IsAvailable => Key != "Mobility" ||
            (WinForms.SystemInformation.PowerStatus.BatteryChargeStatus != WinForms.BatteryChargeStatus.NoSystemBattery &&
             File.Exists(Path.Combine(Environment.SystemDirectory, Target)));

        public static WinXEntry? Find(string key) =>
            All.FirstOrDefault(e => string.Equals(e.Key, key, StringComparison.OrdinalIgnoreCase));
    }
}
