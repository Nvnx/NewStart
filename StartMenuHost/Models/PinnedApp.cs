namespace StartMenuHost.Models
{
    public class PinnedApp
    {
        public string Name  { get; set; } = string.Empty;
        public string Path  { get; set; } = string.Empty;
        public int    Order { get; set; }
    }
}
