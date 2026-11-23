using System.Data.OleDb;
using System.IO;
using System.Text;
using NewStart.Models;

namespace NewStart.Services
{
    /// <summary>
    /// Queries the Windows Search index for files and folders. Results are secondary to the local
    /// app index, so this runs off the UI thread and merges in whenever it happens to finish.
    /// </summary>
    public sealed class WindowsSearchService
    {
        private const string ConnectionString =
            "Provider=Search.CollatorDSO;Extended Properties=\"Application=Windows;\"";

        /// <summary>
        /// When the provider last failed. Searches skip it for <see cref="RetryAfter"/> rather than
        /// for the rest of the session: one error — the indexer restarting, a query it did not
        /// like — used to switch file search off until the app was restarted.
        /// </summary>
        private long _unavailableUntil;

        private static readonly TimeSpan RetryAfter = TimeSpan.FromMinutes(1);

        private bool Unavailable => Environment.TickCount64 < Interlocked.Read(ref _unavailableUntil);

        private void MarkUnavailable(Exception ex)
        {
            Interlocked.Exchange(ref _unavailableUntil, Environment.TickCount64 + (long)RetryAfter.TotalMilliseconds);
            LogService.Debug($"Windows Search unavailable for {RetryAfter.TotalSeconds:0}s: {ex.Message}");
        }

        /// <param name="folders">
        /// True for folders only, false for files only, null for both. Filtered in the query rather
        /// than afterwards, so a search for folders is not twelve files and nothing to show.
        /// </param>
        public Task<List<SearchResultItem>> SearchAsync(string query, int max, CancellationToken ct, bool? folders = null)
        {
            if (Unavailable || string.IsNullOrWhiteSpace(query))
                return Task.FromResult(new List<SearchResultItem>());

            return Task.Run(() => RunQuery(query, max, folders, ct), ct);
        }

        private List<SearchResultItem> RunQuery(string query, int max, bool? folders, CancellationToken ct)
        {
            var results = new List<SearchResultItem>();

            var term = BuildContainsTerm(query);
            if (term is null) return results;

            var sql = new StringBuilder()
                .Append("SELECT TOP ").Append(max).Append(' ')
                .Append("System.ItemNameDisplay, System.ItemPathDisplay, System.ItemType ")
                .Append("FROM SystemIndex ")
                // Files and folders only: the index also holds mail, contacts and other items
                // whose "path" is nothing the shell can open.
                .Append("WHERE SCOPE='file:' ")
                .Append("AND CONTAINS(System.ItemNameDisplay, '").Append(term).Append("') ")
                .Append(folders switch
                {
                    true  => "AND System.ItemType = 'Directory' ",
                    false => "AND System.ItemType <> 'Directory' ",
                    null  => string.Empty,
                })
                .Append("ORDER BY System.Search.Rank DESC")
                .ToString();

            try
            {
                using var connection = new OleDbConnection(ConnectionString);
                connection.Open();
                ct.ThrowIfCancellationRequested();

                using var command = new OleDbCommand(sql, connection) { CommandTimeout = 4 };
                using var reader  = command.ExecuteReader();

                while (reader.Read())
                {
                    ct.ThrowIfCancellationRequested();

                    var name = reader[0] as string;
                    var path = reader[1] as string;
                    if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(path)) continue;

                    // The index already says which it is; asking the disk again for every row
                    // cost a file system call per result, and a slow one on a share.
                    var type      = reader[2] as string ?? string.Empty;
                    bool isFolder = type.Equals("Directory", StringComparison.OrdinalIgnoreCase);

                    results.Add(new SearchResultItem
                    {
                        Name    = name,
                        Target  = path,
                        Kind    = isFolder ? SearchResultKind.Folder : SearchResultKind.File,
                        IconKey = path,
                    });
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (InvalidOperationException ex) { MarkUnavailable(ex); }
            catch (OleDbException ex)            { MarkUnavailable(ex); }
            catch { /* a malformed row should not take the whole search down */ }

            return results;
        }

        /// <summary>
        /// Turns user input into a safe CONTAINS phrase. The predicate is a single-quoted SQL
        /// literal wrapping a double-quoted full-text phrase, so both quote characters have to go
        /// and the wildcard is appended for prefix matching.
        /// </summary>
        private static string? BuildContainsTerm(string query)
        {
            var cleaned = new StringBuilder(query.Length + 4);

            foreach (char c in query.Trim())
            {
                if (c is '\'' or '"' or '*' or '\\' || char.IsControl(c)) continue;
                cleaned.Append(c);
            }

            var text = cleaned.ToString().Trim();
            return text.Length == 0 ? null : $"\"{text}*\"";
        }
    }
}
