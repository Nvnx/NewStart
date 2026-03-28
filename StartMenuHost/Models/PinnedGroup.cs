namespace StartMenuHost.Models
{
    public class PinnedGroup
    {
        public string         Name  { get; set; } = string.Empty;
        public int            Order { get; set; }
        public List<PinnedApp> Apps  { get; set; } = new();
    }
}
