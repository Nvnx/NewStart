using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using StartMenuHost.Interop;

namespace StartMenuHost.Services
{
    public class AppEntry
    {
        public string        Name { get; set; } = string.Empty;
        public string        Path { get; set; } = string.Empty;
        public BitmapSource? Icon { get; set; }

        /// <summary>First letter (upper-case) used for alphabetical group headers.</summary>
        public string FirstLetter =>
            Name.Length > 0 && char.IsLetter(Name[0])
                ? Name[0].ToString().ToUpper()
                : "#";
    }

    public class AppDiscoveryService
    {
        private static readonly string[] StartMenuRoots =
        {
            Environment.GetFolderPath(Environment.SpecialFolder.StartMenu),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu),
        };

        public List<AppEntry> GetAllApps()
        {
            var apps = new List<AppEntry>();

            foreach (var root in StartMenuRoots)
            {
                if (!Directory.Exists(root)) continue;

                foreach (var file in Directory.EnumerateFiles(root, "*.lnk", SearchOption.AllDirectories))
                {
                    apps.Add(new AppEntry
                    {
                        Name = System.IO.Path.GetFileNameWithoutExtension(file),
                        Path = file,
                        Icon = ExtractIcon(file)
                    });
                }
            }

            return apps.OrderBy(a => a.Name).ToList();
        }

        public IEnumerable<AppEntry> Search(string query, IEnumerable<AppEntry> source)
        {
            if (string.IsNullOrWhiteSpace(query)) return source;

            var q = query.Trim();
            return source
                .Select(a => (App: a, Score: ScoreMatch(a.Name, q)))
                .Where(x => x.Score >= 0)
                .OrderBy(x => x.Score)
                .ThenBy(x => x.App.Name)
                .Select(x => x.App);
        }

        private static int ScoreMatch(string name, string query)
        {
            if (name.Equals(query, StringComparison.OrdinalIgnoreCase))                       return 0;
            if (name.StartsWith(query, StringComparison.OrdinalIgnoreCase))                   return 1;
            if (name.Split(' ', '-', '_').Any(
                    w => w.StartsWith(query, StringComparison.OrdinalIgnoreCase)))             return 2;
            if (name.Contains(query, StringComparison.OrdinalIgnoreCase))                     return 3;
            return -1;
        }

        public static BitmapSource? ExtractIcon(string filePath)
        {
            try
            {
                // Resolve .lnk to its target so the icon has no shortcut-arrow overlay
                string iconSource = filePath;
                if (System.IO.Path.GetExtension(filePath).Equals(".lnk", StringComparison.OrdinalIgnoreCase))
                {
                    var target = NativeMethods.ResolveLnkTarget(filePath);
                    if (target is not null && File.Exists(target))
                        iconSource = target;
                }

                var shfi = new NativeMethods.SHFILEINFO();
                var result = NativeMethods.SHGetFileInfo(
                    iconSource, 0, ref shfi,
                    (uint)Marshal.SizeOf(shfi),
                    NativeMethods.SHGFI_ICON | NativeMethods.SHGFI_LARGEICON);

                if (result == IntPtr.Zero || shfi.hIcon == IntPtr.Zero) return null;

                using var icon   = Icon.FromHandle(shfi.hIcon);
                using var bitmap = icon.ToBitmap();

                var bitmapSource = Imaging.CreateBitmapSourceFromHBitmap(
                    bitmap.GetHbitmap(),
                    IntPtr.Zero,
                    Int32Rect.Empty,
                    BitmapSizeOptions.FromEmptyOptions());

                bitmapSource.Freeze();
                return bitmapSource;
            }
            catch
            {
                return null;
            }
        }
    }
}
