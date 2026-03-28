using System.Data.OleDb;
using System.Text.RegularExpressions;
using System.Windows.Media.Imaging;

namespace StartMenuHost.Services
{
    public class SearchResultItem
    {
        public string       Name      { get; set; } = string.Empty;
        public string       Path      { get; set; } = string.Empty;
        public string       KindLabel { get; set; } = string.Empty;
        public BitmapSource? Icon     { get; set; }
    }

    public class WindowsSearchService
    {
        private const string ConnStr =
            "Provider=Search.CollatorDSO;Extended Properties=\"Application=Windows;\"";

        public Task<List<SearchResultItem>> SearchAsync(string query, CancellationToken ct) =>
            Task.Run(() => RunQuery(query, ct), ct);

        private static List<SearchResultItem> RunQuery(string query, CancellationToken ct)
        {
            var results = new List<SearchResultItem>();
            try
            {
                // Strip characters that affect FTS expression syntax to prevent injection
                var safe = Regex.Replace(query.Trim(), @"[""';\\\[\]{}()\-]", " ").Trim();
                if (safe.Length == 0) return results;

                var sql =
                    "SELECT TOP 30 System.ItemName, System.ItemPathDisplay, System.Kind " +
                    "FROM SystemIndex " +
                    "WHERE CONTAINS(System.ItemNameDisplay, '\"" + safe + "*\"') " +
                    "ORDER BY System.Search.Rank DESC";

                using var conn = new OleDbConnection(ConnStr);
                conn.Open();
                ct.ThrowIfCancellationRequested();

                using var cmd = new OleDbCommand(sql, conn);
                cmd.CommandTimeout = 5;
                using var rdr = cmd.ExecuteReader();

                while (rdr.Read() && !ct.IsCancellationRequested)
                {
                    var name = rdr[0] as string ?? string.Empty;
                    var path = rdr[1] as string ?? string.Empty;
                    var kind = rdr[2] as string ?? string.Empty;

                    if (string.IsNullOrEmpty(name)) continue;

                    results.Add(new SearchResultItem
                    {
                        Name      = name,
                        Path      = path,
                        KindLabel = KindToLabel(kind),
                        Icon      = string.IsNullOrEmpty(path)
                                        ? null
                                        : AppDiscoveryService.ExtractIcon(path),
                    });
                }
            }
            catch (OperationCanceledException) { throw; }
            catch { /* Windows Search index unavailable — return empty */ }

            return results;
        }

        private static string KindToLabel(string? kind)
        {
            var k = (kind ?? string.Empty).Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries)
                                          .FirstOrDefault() ?? string.Empty;
            return k.ToLowerInvariant() switch
            {
                "program"         => "App",
                "link"            => "App",
                "document"        => "Document",
                "folder"          => "Folder",
                "music"           => "Music",
                "picture"         => "Picture",
                "video"           => "Video",
                "email"           => "Email",
                "task"            => "Task",
                "contact"         => "Contact",
                "calendar"        => "Calendar",
                _                 => "File",
            };
        }
    }
}
