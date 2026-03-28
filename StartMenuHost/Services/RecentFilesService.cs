using System.IO;
using System.Windows.Media.Imaging;

namespace StartMenuHost.Services
{
    public class RecentFileEntry
    {
        public string        Name         { get; set; } = string.Empty;
        public string        Path         { get; set; } = string.Empty;
        public BitmapSource? Icon         { get; set; }
        public DateTime      LastAccessed { get; set; }
    }

    public class RecentFilesService
    {
        private static readonly string RecentPath =
            Environment.GetFolderPath(Environment.SpecialFolder.Recent);

        private readonly AppDiscoveryService _icons = new();

        public List<RecentFileEntry> GetRecentFiles(int max = 8)
        {
            var result = new List<RecentFileEntry>();
            if (!Directory.Exists(RecentPath)) return result;

            var files = Directory.EnumerateFiles(RecentPath, "*.lnk")
                .Select(f => new FileInfo(f))
                .OrderByDescending(f => f.LastWriteTime)
                .Take(max);

            foreach (var fi in files)
            {
                result.Add(new RecentFileEntry
                {
                    Name         = System.IO.Path.GetFileNameWithoutExtension(fi.Name),
                    Path         = fi.FullName,
                    Icon         = AppDiscoveryService.ExtractIcon(fi.FullName),
                    LastAccessed = fi.LastWriteTime
                });
            }

            return result;
        }
    }
}
