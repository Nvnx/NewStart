using System.IO;
using NewStart.Models;
using NewStart.Services;

namespace NewStart.Tests
{
    public class QuickAnswerTests
    {
        [Theory]
        [InlineData("12*8",      "96")]
        [InlineData("12 × 8",    "96")]
        [InlineData("(1+2)*3",   "9")]
        [InlineData("2^10",      "1,024")]
        [InlineData("-2^2",      "-4")]
        [InlineData("2^3^2",     "512")]
        [InlineData("10/4",      "2.5")]
        [InlineData("sqrt(16)",  "4")]
        [InlineData("7 % 3",     "1")]
        public void Sums_are_answered(string text, string expected)
        {
            using var _ = new CultureScope("en-US");

            var answer = QuickAnswer.For(text);

            Assert.NotNull(answer);
            Assert.Equal(expected, answer.Value.Value);
            Assert.Equal($"{text.Trim()} = {expected}", answer.Value.Shown);
        }

        [Theory]
        [InlineData("5 km in mi",    "3.1068559612", "5 km = 3.1068559612 mi")]
        [InlineData("1 mi to km",    "1.609344",     "1 mi = 1.609344 km")]
        [InlineData("100 c in f",    "212",          "100 °C = 212 °F")]
        [InlineData("1 gb in mb",    "1,000",        "1 GB = 1,000 MB")]
        [InlineData("2 hours in min", "120",         "2 h = 120 min")]
        public void Conversions_are_answered(string text, string value, string shown)
        {
            using var _ = new CultureScope("en-US");

            var answer = QuickAnswer.For(text);

            Assert.NotNull(answer);
            Assert.Equal(value, answer.Value.Value);
            Assert.Equal(shown, answer.Value.Shown);
        }

        [Theory]
        [InlineData("")]
        [InlineData("notepad")]
        [InlineData("42")]
        [InlineData("1,000")]
        [InlineData("5 km in kg")]     // different quantities
        [InlineData("5 parsecs in m")] // unknown unit
        [InlineData("1/0")]            // infinity is not an answer
        [InlineData("12*")]
        public void Other_text_is_not_an_answer(string text)
        {
            using var _ = new CultureScope("en-US");
            Assert.Null(QuickAnswer.For(text));
        }

        [Fact]
        public void Deep_nesting_is_refused_rather_than_overflowing_the_stack()
        {
            var nested = new string('(', 120) + "1" + new string(')', 120);
            Assert.Null(QuickAnswer.For(nested));

            var huge = new string('(', 100_000);
            Assert.Null(QuickAnswer.For(huge));
        }

        [Fact]
        public void A_decimal_comma_is_read_where_the_culture_uses_one()
        {
            using var _ = new CultureScope("de-DE");

            var answer = QuickAnswer.For("1,5*2");

            Assert.NotNull(answer);
            Assert.Equal("3", answer.Value.Value);
        }
    }

    public class SearchQueryTests
    {
        [Theory]
        [InlineData("note",          SearchScope.All,      "note")]
        [InlineData("app: note",     SearchScope.Apps,     "note")]
        [InlineData("APPS:note",     SearchScope.Apps,     "note")]
        [InlineData("set: display",  SearchScope.Settings, "display")]
        [InlineData("file:report",   SearchScope.Files,    "report")]
        [InlineData("folders: pics", SearchScope.Folders,  "pics")]
        [InlineData("web: weather",  SearchScope.Web,      "weather")]
        [InlineData("  app:  ",      SearchScope.Apps,     "")]
        public void Prefix_sets_the_scope(string text, SearchScope scope, string term)
        {
            var query = SearchQuery.Parse(text);

            Assert.Equal(scope, query.Scope);
            Assert.Equal(term, query.Term);
        }

        [Fact]
        public void Changing_scope_keeps_the_term()
        {
            var query = SearchQuery.Parse("app: paint");

            Assert.Equal("file: paint", query.WithScope(SearchScope.Files));
            Assert.Equal("paint",       query.WithScope(SearchScope.All));
        }

        [Fact]
        public void Includes_follows_the_scope()
        {
            Assert.True(SearchQuery.Parse("x").Includes(SearchScope.Files));
            Assert.True(SearchQuery.Parse("file: x").Includes(SearchScope.Files));
            Assert.False(SearchQuery.Parse("app: x").Includes(SearchScope.Files));
        }
    }

    public class AppSearchTests
    {
        private static AppEntry App(string name, string? path = null) => new()
        {
            Id         = "id:" + name,
            Name       = name,
            FilePath   = path,
            IsShellApp = false, // keeps the first-seen store, and its file, out of it
        };

        private static AppIndexService IndexOf(params AppEntry[] apps)
        {
            var index = new AppIndexService();
            index.Publish(apps.ToList());
            return index;
        }

        private static readonly AppEntry[] Apps =
        {
            App("Notepad"),
            App("Notepad++"),
            App("Visual Studio Code"),
            App("Calculator"),
            App("Google Chrome"),
            App("OneNote"),
        };

        [Fact]
        public void Exact_and_prefix_matches_come_first()
        {
            var results = IndexOf(Apps).Search("note", 10);

            Assert.Equal(new[] { "Notepad", "Notepad++", "OneNote" }, results.Select(a => a.Name));
        }

        [Fact]
        public void Acronyms_and_loose_spellings_match()
        {
            var index = IndexOf(Apps);

            Assert.Equal("Visual Studio Code", index.Search("vsc", 1).Single().Name);
            Assert.Equal("Google Chrome",      index.Search("chrm", 1).Single().Name);
            Assert.Equal("Visual Studio Code", index.Search("studio", 1).Single().Name);
        }

        [Fact]
        public void More_used_apps_win_a_tie()
        {
            var counts = new Dictionary<string, int> { ["id:Notepad++"] = 12 };

            var results = IndexOf(Apps).Search("notep", 2, counts);

            Assert.Equal("Notepad++", results[0].Name);
        }

        [Fact]
        public void Max_and_empty_queries_are_respected()
        {
            var index = IndexOf(Apps);

            Assert.Single(index.Search("o", 1));
            Assert.Empty(index.Search("   ", 10));
            Assert.Empty(index.Search("zzz", 10));
        }

        [Fact]
        public void A_pin_resolves_by_id_then_by_its_old_path()
        {
            var calc  = App("Calculator", @"C:\Tools\calc.lnk");
            var index = IndexOf(calc, App("Notepad"));

            Assert.Same(calc, index.Resolve(new PinnedApp { Id = "id:Calculator" }));
            Assert.Same(calc, index.Resolve(new PinnedApp { Id = "gone", Path = @"c:\tools\CALC.lnk" }));
            Assert.Null(index.Resolve(new PinnedApp { Id = "gone", Path = @"C:\nowhere.lnk" }));
        }
    }

    public class FileNameIndexTests : IDisposable
    {
        private readonly TempFolder _root = new();

        public void Dispose() => _root.Dispose();

        private FileNameIndex Built()
        {
            var index = new FileNameIndex(new[] { _root.Path });
            index.Build();
            return index;
        }

        [Fact]
        public void Files_are_found_by_name_best_match_first()
        {
            _root.File(@"Docs\Q3 report.docx");
            _root.File(@"Docs\final_report.pdf");
            _root.File(@"report.txt");
            _root.File(@"reporting\notes.md");
            _root.File(@"misreported.log");

            var names = Built().Search("report", 10).Select(r => r.Name).ToList();

            Assert.Equal("report.txt", names[0]);                 // the whole name, bar the extension
            Assert.Equal("reporting", names[1]);                  // the start of the name
            Assert.Contains("Q3 report.docx", names.Skip(2).Take(2));
            Assert.Contains("final_report.pdf", names.Skip(2).Take(2));
            Assert.Equal("misreported.log", names[^1]);           // inside a word, last
        }

        [Fact]
        public void Results_carry_the_full_path_and_kind()
        {
            var file   = _root.File(@"Projects\budget.xlsx");
            var folder = _root.Folder(@"Budgets");

            var results = Built().Search("budget", 10);

            var hit = Assert.Single(results, r => r.Target == file);
            Assert.Equal(SearchResultKind.File, hit.Kind);
            Assert.Equal(file, hit.IconKey);
            Assert.Equal(SearchResultKind.Folder, Assert.Single(results, r => r.Target == folder).Kind);
        }

        [Fact]
        public void Files_and_folders_can_be_asked_for_alone()
        {
            _root.File(@"photos.zip");
            _root.Folder(@"Photos");

            var index = Built();

            Assert.Equal(SearchResultKind.Folder, Assert.Single(index.Search("photo", 10, folders: true)).Kind);
            Assert.Equal(SearchResultKind.File,   Assert.Single(index.Search("photo", 10, folders: false)).Kind);
        }

        [Fact]
        public void Hidden_dot_and_bulky_folders_are_left_out()
        {
            _root.File(@".git\secretname.txt");
            _root.File(@"web\node_modules\secretname.js");
            var hidden = _root.File(@"secretname-hidden.txt");
            File.SetAttributes(hidden, FileAttributes.Hidden);
            _root.File(@"web\secretname.html");

            var results = Built().Search("secretname", 10);

            Assert.Equal("secretname.html", Assert.Single(results).Name);
        }

        [Fact]
        public void Short_queries_and_an_unbuilt_index_return_nothing()
        {
            _root.File("a.txt");

            Assert.Empty(new FileNameIndex(new[] { _root.Path }).Search("a.txt", 10));
            Assert.Empty(Built().Search("a", 10));
        }

        [Fact]
        public void Changes_show_before_the_next_rebuild()
        {
            var old   = _root.File(@"old-plan.txt");
            var index = Built();

            var added = _root.File(@"new-plan.txt");
            index.NoteAdded(added);
            index.NoteRemoved(old);

            Assert.Equal(new[] { "new-plan.txt" }, index.Search("plan", 10).Select(r => r.Name));

            // A rebuild settles both, and keeps the answer the same.
            File.Delete(old);
            index.Build();
            Assert.Equal(new[] { "new-plan.txt" }, index.Search("plan", 10).Select(r => r.Name));
        }

        [Fact]
        public void A_removed_folder_takes_its_contents_with_it()
        {
            var folder = _root.Folder("Trip");
            _root.File(@"Trip\itinerary.pdf");
            var index = Built();

            index.NoteRemoved(folder);

            Assert.Empty(index.Search("itinerary", 10));
        }

        [Fact]
        public void Nested_roots_are_scanned_once()
        {
            _root.File(@"Inner\unique-file.txt");

            var index = new FileNameIndex(new[] { _root.Path, Path.Combine(_root.Path, "Inner") });
            index.Build();

            Assert.Single(index.Search("unique-file", 10));
        }

        [Theory]
        [InlineData("report.txt",      "report.txt", 0)]
        [InlineData("report.txt",      "report",     1)]
        [InlineData("reporting.txt",   "report",     10)]
        [InlineData("Q3 report.txt",   "report",     20)]
        [InlineData("misreported.txt", "report",     60)]
        [InlineData("budget.xlsx",     "report",     -1)]
        public void Score_ranks_the_kind_of_match(string name, string query, int expected) =>
            Assert.Equal(expected, FileNameIndex.Score(name, query));
    }
}
