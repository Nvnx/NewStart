using System.Text.Json.Serialization;

namespace NewStart.Models
{
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum ThemeMode { System, Dark, Light }

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum BackdropMode { Acrylic, Mica, Solid }

    /// <summary>
    /// Compact: no account in the footer, its buttons spread across it, and All apps as a grid of
    /// tiles in place of Pinned. Standard: the account on the left, and All apps wherever
    /// <see cref="AppSettings.AllAppsStyle"/> says.
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum MenuLayout { Compact, Standard }

    /// <summary>Where "All apps" opens: a panel beside the menu, or in place of the pinned grid.</summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum AllAppsMode { Flyout, Page }

    /// <summary>Where the search box sits: under the top edge, or just above the footer.</summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum SearchPosition { Top, Bottom }

    public class AppSettings
    {
        /// <summary>Intercept the Windows key and show this menu instead of the shell's.</summary>
        public bool EnableReplacement { get; set; } = true;

        /// <summary>Also intercept clicks on the taskbar's Start button.</summary>
        public bool ReplaceStartButton { get; set; } = true;

        /// <summary>
        /// A key combination that opens the shell's own Start menu, as text ("Ctrl+Shift+Space").
        /// With the Windows key claimed for this menu, this is what is left to reach the built-in
        /// one by keyboard.
        /// </summary>
        public string Hotkey { get; set; } = string.Empty;

        /// <summary>Write a log of errors and hook activity to %APPDATA%\NewStart\logs.</summary>
        public bool VerboseLogging { get; set; }

        /// <summary>"Windows11" (centred over the taskbar) or "Windows10" (pinned to the corner).</summary>
        public string MenuStyle { get; set; } = "Windows11";

        public ThemeMode    Theme    { get; set; } = ThemeMode.System;
        public BackdropMode Backdrop { get; set; } = BackdropMode.Acrylic;

        /// <summary>Follow the Windows accent colour instead of <see cref="AccentColor"/>.</summary>
        public bool   UseSystemAccent { get; set; } = true;
        public string AccentColor     { get; set; } = "#0078D4";

        public bool StartWithWindows { get; set; }

        /// <summary>Show the "Recommended" strip of recently opened files.</summary>
        public bool ShowRecommended  { get; set; } = true;
        public int  RecommendedCount { get; set; } = 6;

        /// <summary>Show the footer button that opens the built-in Windows Start menu.</summary>
        public bool ShowWindowsStartButton { get; set; } = true;

        /// <summary>
        /// What the footer shows between the Windows Start button and Power, left to right: a
        /// <see cref="FooterPlace.Key"/> for a built-in place, a <see cref="CustomFooterButton.Key"/>
        /// for one of the user's own. Dragging in the footer reorders this.
        /// </summary>
        public List<string> FooterButtons { get; set; } = FooterPlace.Defaults.ToList();

        /// <summary>The footer buttons the user made. Shown only while their key is in <see cref="FooterButtons"/>.</summary>
        public List<CustomFooterButton> CustomFooterButtons { get; set; } = new();

        // The single custom button of earlier builds, read once and moved into the list above.
        public bool?   ShowCustomFooterButton { get; set; }
        public string? CustomFooterTarget     { get; set; }
        public string? CustomFooterLabel      { get; set; }

        public MenuLayout Layout { get; set; } = MenuLayout.Compact;

        /// <summary>Standard layout only; Compact always shows All apps as a grid of tiles.</summary>
        public AllAppsMode AllAppsStyle { get; set; } = AllAppsMode.Flyout;

        /// <summary>Standard layout only: the newest apps above the A–Z list.</summary>
        public bool ShowRecentlyAdded { get; set; } = true;

        public SearchPosition SearchPosition { get; set; } = SearchPosition.Top;

        /// <summary>Tiles per row in the pinned grid, which also sets the width of the menu.</summary>
        public int PinnedColumns { get; set; } = 5;

        /// <summary>Offer a "search the web" result when nothing local matches well.</summary>
        public bool SearchWeb { get; set; } = true;

        /// <summary>Which engine that result opens.</summary>
        public SearchEngine SearchEngine { get; set; } = SearchEngines.Default;

        /// <summary>
        /// The address behind <see cref="Models.SearchEngine.Custom"/>, with <c>{q}</c> where the
        /// search term goes. Ignored for every other engine, but kept, so switching away and back
        /// does not lose what the user typed.
        /// </summary>
        public string SearchEngineUrl { get; set; } = string.Empty;

        /// <summary>Launch tallies keyed by app id, used to rank search results.</summary>
        public Dictionary<string, int> LaunchCounts { get; set; } = new();

        /// <summary>Legacy flat pin list; migrated into <see cref="PinnedGroups"/> on first run.</summary>
        public List<PinnedApp>   PinnedApps   { get; set; } = new();
        public List<PinnedGroup> PinnedGroups { get; set; } = new();
    }
}
