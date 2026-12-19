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

    /// <summary>Where Recommended sits: under the pinned apps, or in a column of its own beside them.</summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum RecommendedPlacement { Below, Side }

    /// <summary>What the taskbar's Start button shows: the Windows logo, or this app's in colour or in cream.</summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum StartLogoStyle { Windows, NewStart, Cream }

    public class AppSettings
    {
        /// <summary>Intercept the Windows key and show this menu instead of the shell's.</summary>
        public bool EnableReplacement { get; set; } = true;

        /// <summary>Also intercept clicks on the taskbar's Start button.</summary>
        public bool ReplaceStartButton { get; set; } = true;

        /// <summary>The logo on the taskbar's Start button.</summary>
        public StartLogoStyle StartLogo { get; set; } = StartLogoStyle.Windows;

        /// <summary>
        /// A key combination that opens the shell's own Start menu, as text ("Ctrl+Shift+Space").
        /// With the Windows key claimed for this menu, this is what is left to reach the built-in
        /// one by keyboard.
        /// </summary>
        public string Hotkey { get; set; } = string.Empty;

        /// <summary>Write a log of errors and hook activity to the logs folder beside the settings.</summary>
        public bool VerboseLogging { get; set; }

        /// <summary>"Windows11" (centred over the taskbar) or "Windows10" (pinned to the corner).</summary>
        public string MenuStyle { get; set; } = "Windows11";

        public ThemeMode    Theme    { get; set; } = ThemeMode.System;
        public BackdropMode Backdrop { get; set; } = BackdropMode.Acrylic;

        /// <summary>Follow the Windows accent colour instead of <see cref="AccentColor"/>.</summary>
        public bool   UseSystemAccent { get; set; } = true;
        public string AccentColor     { get; set; } = "#0078D4";

        public bool StartWithWindows { get; set; }

        /// <summary>Look for a newer release on GitHub shortly after start-up and once a day.</summary>
        public bool CheckForUpdates { get; set; } = true;

        /// <summary>Show the "Recommended" strip of recently opened files.</summary>
        public bool ShowRecommended  { get; set; } = true;
        public int  RecommendedCount { get; set; } = 6;

        public RecommendedPlacement RecommendedPlacement { get; set; } = RecommendedPlacement.Below;

        /// <summary>Pointing at a Recommended item shows where it is and when it was opened.</summary>
        public bool RecommendedPreview { get; set; } = true;

        /// <summary>Turn through the pinned apps a page at a time, with dots, instead of scrolling.</summary>
        public bool PinnedPages { get; set; } = true;

        /// <summary>
        /// The height the menu was dragged to, in device-independent units; 0 to fit it to the pins
        /// each time it opens.
        /// </summary>
        public double MenuHeight { get; set; }

        /// <summary>Show the footer button that opens the built-in Windows Start menu.</summary>
        public bool ShowWindowsStartButton { get; set; } = true;

        /// <summary>
        /// The Start button's right-click menu, top to bottom: <see cref="WinXEntry.Key"/>s, with
        /// <see cref="WinXEntry.Divider"/> for a line between groups.
        /// </summary>
        public List<string> WinXItems { get; set; } = WinXEntry.Defaults.ToList();

        /// <summary>Standard layout only: the account at the left of the footer. Off, the buttons spread across it.</summary>
        public bool ShowAccount { get; set; } = true;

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

        /// <summary>
        /// Keep the names of the files in the user's own folders in memory, so they show in search
        /// as the name is typed. Names only, never written anywhere.
        /// </summary>
        public bool IndexFileNames { get; set; } = true;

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

        /// <summary>
        /// When <see cref="LaunchCounts"/> were last tidied: halved, so apps used a lot long ago
        /// fade behind the ones used now, and cleared of apps no longer installed. Null until the
        /// first tidy-up is due to be counted from.
        /// </summary>
        public DateTime? LaunchCountsTidiedOn { get; set; }

        /// <summary>Legacy flat pin list; migrated into <see cref="PinnedGroups"/> on first run.</summary>
        public List<PinnedApp>   PinnedApps   { get; set; } = new();
        public List<PinnedGroup> PinnedGroups { get; set; } = new();

        /// <summary>The profile last switched to or saved, or null when none has been.</summary>
        public string? ActiveProfile { get; set; }
    }
}
