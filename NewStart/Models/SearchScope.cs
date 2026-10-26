namespace NewStart.Models
{
    /// <summary>What a search is limited to: everything, or one kind of result.</summary>
    public enum SearchScope { All, Apps, Settings, Files, Folders, Web }

    /// <summary>
    /// The search box's text taken apart into the scope it names and the term to look for.
    /// <para>
    /// The text is the one source of truth. A filter chip writes its prefix into the box rather
    /// than holding a state of its own, so what is typed and what is selected can never disagree,
    /// and a scope can be typed as fast as it can be clicked.
    /// </para>
    /// </summary>
    public readonly record struct SearchQuery(SearchScope Scope, string Term)
    {
        private static readonly (string Prefix, SearchScope Scope)[] Prefixes =
        {
            ("apps:",     SearchScope.Apps),
            ("app:",      SearchScope.Apps),
            ("settings:", SearchScope.Settings),
            ("set:",      SearchScope.Settings),
            ("files:",    SearchScope.Files),
            ("file:",     SearchScope.Files),
            ("folders:",  SearchScope.Folders),
            ("folder:",   SearchScope.Folders),
            ("web:",      SearchScope.Web),
        };

        /// <summary>The scopes in the order the chips show them, which is also the Tab order.</summary>
        public static readonly SearchScope[] Order =
        {
            SearchScope.All, SearchScope.Apps, SearchScope.Settings,
            SearchScope.Files, SearchScope.Folders, SearchScope.Web,
        };

        public bool IsEmpty => Term.Length == 0;

        public bool Includes(SearchScope scope) => Scope == SearchScope.All || Scope == scope;

        public static SearchQuery Parse(string? text)
        {
            var trimmed = (text ?? string.Empty).TrimStart();

            foreach (var (prefix, scope) in Prefixes)
                if (trimmed.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    return new SearchQuery(scope, trimmed[prefix.Length..].Trim());

            return new SearchQuery(SearchScope.All, trimmed.Trim());
        }

        /// <summary>What a chip writes in front of the term; nothing for All.</summary>
        public static string PrefixFor(SearchScope scope) => scope switch
        {
            SearchScope.Apps     => "app: ",
            SearchScope.Settings => "set: ",
            SearchScope.Files    => "file: ",
            SearchScope.Folders  => "folder: ",
            SearchScope.Web      => "web: ",
            _                    => string.Empty,
        };

        /// <summary>The search box text for <paramref name="scope"/> with this query's term.</summary>
        public string WithScope(SearchScope scope) => PrefixFor(scope) + Term;

        public static string DisplayName(SearchScope scope) => scope switch
        {
            SearchScope.Apps     => "Apps",
            SearchScope.Settings => "Settings",
            SearchScope.Files    => "Files",
            SearchScope.Folders  => "Folders",
            SearchScope.Web      => "Web",
            _                    => "All",
        };
    }
}
