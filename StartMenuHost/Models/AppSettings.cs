namespace StartMenuHost.Models
{
    public class AppSettings
    {
        public bool   EnableReplacement { get; set; } = true;
        /// <summary>"Windows11" (centered) or "Windows10" (left-aligned)</summary>
        public string MenuStyle         { get; set; } = "Windows11";
        public string AccentColor       { get; set; } = "#0078D4";
        public bool   StartWithWindows  { get; set; } = false;
        public List<PinnedApp>   PinnedApps   { get; set; } = new();
        public List<PinnedGroup> PinnedGroups { get; set; } = new();
    }
}
