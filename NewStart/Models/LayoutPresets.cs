namespace NewStart.Models
{
    /// <summary>
    /// What choosing a layout sets besides the layout itself. A preset is a starting point: it is
    /// applied when the layout is picked (or reset to), and everything it set can be changed
    /// afterwards. It never touches what is personal — pins, custom footer buttons, the hotkey,
    /// start-up and logging.
    /// </summary>
    public static class LayoutPresets
    {
        /// <summary>The footer's built-in places under the Compact preset, left to right.</summary>
        private static readonly string[] CompactFooter = { "Explorer", "RecycleBin", "Terminal", "Settings" };

        public static void ApplyCompact(AppSettings s)
        {
            s.Layout                 = MenuLayout.Compact;
            s.Theme                  = ThemeMode.System;
            s.Backdrop               = BackdropMode.Mica;
            s.ShowRecommended        = false;
            s.ShowWindowsStartButton = false;
            s.PinnedColumns          = 5;
            s.SearchWeb              = true;
            s.SearchPosition         = SearchPosition.Bottom;
            s.FooterButtons          = CompactFooterFor(s);
        }

        /// <summary>
        /// What differs from the Compact preset, as the names the settings page shows them by.
        /// Empty when the settings are the preset as it stands.
        /// </summary>
        public static List<string> CompactDifferences(AppSettings s)
        {
            var differs = new List<string>();

            if (s.Theme    != ThemeMode.System)       differs.Add("theme");
            if (s.Backdrop != BackdropMode.Mica)      differs.Add("backdrop");
            if (s.ShowRecommended)                    differs.Add("Recommended");
            if (s.ShowWindowsStartButton)             differs.Add("Windows Start button");
            if (s.PinnedColumns != 5)                 differs.Add("apps per row");
            if (!s.SearchWeb)                         differs.Add("web search");
            if (s.SearchPosition != SearchPosition.Bottom) differs.Add("search box");
            if (!s.FooterButtons.SequenceEqual(CompactFooterFor(s), StringComparer.OrdinalIgnoreCase))
                differs.Add("footer");

            return differs;
        }

        /// <summary>
        /// The preset's places, with any of the user's own buttons kept ahead of them, in their
        /// order: a custom button is theirs, not the preset's to take away.
        /// </summary>
        private static List<string> CompactFooterFor(AppSettings s)
        {
            var custom = s.FooterButtons.Where(k => FooterPlace.Find(k) is null).ToList();
            return custom.Concat(CompactFooter).ToList();
        }
    }
}
