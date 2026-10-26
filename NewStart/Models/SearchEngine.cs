using System.Text.Json.Serialization;

namespace NewStart.Models
{
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum SearchEngine { Bing, Google, DuckDuckGo, Brave, Ecosia, Custom }

    /// <summary>
    /// Where the menu's "search the web" result sends a query.
    /// <para>
    /// The built-in engines are here rather than in settings so that an old settings file gets the
    /// current URL for its chosen engine when one changes; only <see cref="SearchEngine.Custom"/>
    /// keeps its address in the settings file, because only that one is the user's to write.
    /// </para>
    /// </summary>
    public static class SearchEngines
    {
        /// <summary>Stands in for the search term inside a custom address.</summary>
        public const string QueryToken = "{q}";

        /// <summary>
        /// What an unconfigured install searches with, and what anything unusable falls back to.
        /// Named rather than taken from the enum's first member, so the order of the list on the
        /// settings screen stays a presentation decision.
        /// </summary>
        public const SearchEngine Default = SearchEngine.Google;

        /// <summary>Every engine, in the order the settings screen offers them.</summary>
        public static readonly SearchEngine[] All =
        {
            SearchEngine.Google,
            SearchEngine.Bing,
            SearchEngine.DuckDuckGo,
            SearchEngine.Brave,
            SearchEngine.Ecosia,
            SearchEngine.Custom,
        };

        public static string DisplayName(SearchEngine engine) => engine switch
        {
            SearchEngine.Bing       => "Bing",
            SearchEngine.Google     => "Google",
            SearchEngine.DuckDuckGo => "DuckDuckGo",
            SearchEngine.Brave      => "Brave Search",
            SearchEngine.Ecosia     => "Ecosia",

            // Named for what the result says, not for the setting: "Search the web for …" is what
            // the menu showed before any of this was configurable, and there is no name to use.
            _                       => "the web",
        };

        private static string? Template(SearchEngine engine) => engine switch
        {
            SearchEngine.Bing       => "https://www.bing.com/search?q=" + QueryToken,
            SearchEngine.Google     => "https://www.google.com/search?q=" + QueryToken,
            SearchEngine.DuckDuckGo => "https://duckduckgo.com/?q=" + QueryToken,
            SearchEngine.Brave      => "https://search.brave.com/search?q=" + QueryToken,
            SearchEngine.Ecosia     => "https://www.ecosia.org/search?q=" + QueryToken,
            _                       => null,
        };

        /// <summary>
        /// The address to open for <paramref name="query"/>, or null when the settings do not
        /// describe a usable one — an empty custom address, or one that is not a web address at all.
        /// </summary>
        public static string? UrlFor(SearchEngine engine, string? customTemplate, string query)
        {
            var template = engine == SearchEngine.Custom ? customTemplate?.Trim() : Template(engine);

            if (string.IsNullOrWhiteSpace(template) || string.IsNullOrWhiteSpace(query)) return null;

            var term = Uri.EscapeDataString(query.Trim());

            // A custom address without the token still works: the term goes on the end, which is
            // what someone pasting a search URL straight out of their address bar will have meant.
            var url = template.Contains(QueryToken, StringComparison.Ordinal)
                ? template.Replace(QueryToken, term)
                : template + term;

            // Launching goes through the shell, which will open anything with a registered handler.
            // A custom address is free text, so nothing but http and https gets that far.
            if (!Uri.TryCreate(url, UriKind.Absolute, out var parsed))                 return null;
            if (parsed.Scheme != Uri.UriSchemeHttp && parsed.Scheme != Uri.UriSchemeHttps) return null;

            return url;
        }

        /// <summary>Whether a custom address would produce something openable. For the settings screen.</summary>
        public static bool IsUsableCustom(string? template) =>
            UrlFor(SearchEngine.Custom, template, "test") is not null;
    }
}
