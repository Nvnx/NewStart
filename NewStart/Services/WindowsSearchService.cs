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

        /// <summary>Set once the provider proves unavailable, so we stop paying for failed connects.</summary>
        private bool _unavailable;

        /// <param name="folders">
        /// True for folders only, false for files only, null for both. Filtered in the query rather
        /// than afterwards, so a search for folders is not twelve files and nothing to show.
        /// </param>
        public Task<List<SearchResultItem>> SearchAsync(string query, int max, CancellationToken ct, bool? folders = null)
        {
            if (_unavailable || string.IsNullOrWhiteSpace(query))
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

                    var type     = reader[2] as string ?? string.Empty;
                    bool isFolder = type.Equals("Directory", StringComparison.OrdinalIgnoreCase) ||
                                    Directory.Exists(path);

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
            catch (InvalidOperationException)  { _unavailable = true; }
            catch (OleDbException)             { _unavailable = true; }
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
