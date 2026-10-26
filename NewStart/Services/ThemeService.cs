using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;
using NewStart.Models;

namespace NewStart.Services
{
    /// <summary>
    /// Owns the live colour palette. Every theme brush lives in the application resources under a
    /// fixed key and is swapped wholesale here; the XAML binds them with DynamicResource so a theme
    /// or accent change repaints without rebuilding any windows.
    /// </summary>
    public sealed class ThemeService : IDisposable
    {
        private const string PersonalizeKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Themes\Personalize";
        private const string AccentKey      = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\Accent";

        private static readonly Color FallbackAccent = Color.FromRgb(0x00, 0x78, 0xD4);

        private AppSettings? _settings;
        private bool         _listening;
        private bool         _backdropAvailable = true;

        public bool  IsDark { get; private set; } = true;
        public Color Accent { get; private set; } = FallbackAccent;

        /// <summary>
        /// The hairline DWM draws round the menu and its panel, as a COLORREF (0x00BBGGRR). Every
        /// shell flyout has one; without it a translucent edge simply dissolved into whatever was
        /// behind it, which is most of what made the menu look unfinished against a busy desktop.
        /// </summary>
        public uint WindowBorderColorRef => IsDark ? 0x00454545u : 0x00D4D4D4u;

        /// <summary>True when the window should ask DWM for a translucent backdrop.</summary>
        public bool WantsBackdrop => _settings?.Backdrop != BackdropMode.Solid;

        public event EventHandler? Changed;

        /// <summary>
        /// Told by the window whether DWM actually granted the backdrop. When it did not — an older
        /// Windows build, or composition off — the tint has to become fully opaque or the menu
        /// would render over bare glass.
        /// </summary>
        public void SetBackdropAvailable(bool available)
        {
            if (_backdropAvailable == available) return;
            _backdropAvailable = available;
            if (_settings is not null) { PushToResources(); Changed?.Invoke(this, EventArgs.Empty); }
        }

        // ── Application ──────────────────────────────────────────────────────

        public void Apply(AppSettings settings)
        {
            _settings = settings;

            IsDark = settings.Theme switch
            {
                ThemeMode.Dark  => true,
                ThemeMode.Light => false,
                _               => ReadSystemUsesDarkTheme(),
            };

            Accent = settings.UseSystemAccent
                ? ReadSystemAccent()
                : ParseColor(settings.AccentColor) ?? FallbackAccent;

            PushToResources();
            Changed?.Invoke(this, EventArgs.Empty);
        }

        private void PushToResources()
        {
            var res = Application.Current?.Resources;
            if (res is null) return;

            bool solid = _settings?.Backdrop == BackdropMode.Solid || !_backdropAvailable;

            // The window tint sits on top of whatever DWM composes behind it, so in backdrop mode
            // it is deliberately faint; in solid mode it has to carry the whole background itself.
            Color tint = IsDark
                ? (solid ? Rgb(0x20, 0x20, 0x20) : Argb(0x9C, 0x1C, 0x1C, 0x1C))
                : (solid ? Rgb(0xF3, 0xF3, 0xF3) : Argb(0x99, 0xF8, 0xF8, 0xF8));

            Set(res, "WindowTintBrush",  tint);
            Set(res, "SurfaceBrush",     IsDark ? Rgb(0x2C, 0x2C, 0x2C) : Rgb(0xFB, 0xFB, 0xFB));
            Set(res, "SubtleFillBrush",  IsDark ? Argb(0x14, 0xFF, 0xFF, 0xFF) : Argb(0x0A, 0x00, 0x00, 0x00));
            Set(res, "HoverBrush",       IsDark ? Argb(0x1F, 0xFF, 0xFF, 0xFF) : Argb(0x0F, 0x00, 0x00, 0x00));
            Set(res, "PressedBrush",     IsDark ? Argb(0x12, 0xFF, 0xFF, 0xFF) : Argb(0x08, 0x00, 0x00, 0x00));
            Set(res, "ForegroundBrush",  IsDark ? Rgb(0xFF, 0xFF, 0xFF) : Rgb(0x1A, 0x1A, 0x1A));
            Set(res, "SubtextBrush",     IsDark ? Rgb(0xA6, 0xA6, 0xA6) : Rgb(0x5D, 0x5D, 0x5D));
            Set(res, "SeparatorBrush",   IsDark ? Argb(0x18, 0xFF, 0xFF, 0xFF) : Argb(0x14, 0x00, 0x00, 0x00));
            Set(res, "BorderBrushSoft",  IsDark ? Argb(0x24, 0xFF, 0xFF, 0xFF) : Argb(0x1A, 0x00, 0x00, 0x00));
            Set(res, "CardBrush",        IsDark ? Argb(0x0D, 0xFF, 0xFF, 0xFF) : Argb(0xB3, 0xFF, 0xFF, 0xFF));

            // The footer band sits a shade below the body, as the shell's does, rather than above it.
            Set(res, "FooterBrush",      IsDark ? Argb(0x33, 0x00, 0x00, 0x00) : Argb(0x0D, 0x00, 0x00, 0x00));

            var accent = IsDark ? Lighten(Accent, 0.25) : Darken(Accent, 0.08);
            Set(res, "AccentBrush",          accent);
            Set(res, "AccentHoverBrush",     IsDark ? Lighten(accent, 0.12) : Darken(accent, 0.10));
            Set(res, "AccentSubtleBrush",    WithAlpha(accent, 0x33));
            Set(res, "SelectionBrush",       WithAlpha(accent, 0x2E));
            Set(res, "OnAccentBrush",        IsDark ? Rgb(0x00, 0x00, 0x00) : Rgb(0xFF, 0xFF, 0xFF));

            res["IsDarkTheme"] = IsDark;
        }

        private static void Set(ResourceDictionary res, string key, Color color)
        {
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            res[key] = brush;
        }

        // ── System values ────────────────────────────────────────────────────

        private static bool ReadSystemUsesDarkTheme()
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(PersonalizeKey);
                return key?.GetValue("AppsUseLightTheme") is int light && light == 0;
            }
            catch { return true; }
        }

        private static Color ReadSystemAccent()
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(AccentKey);

                // AccentColorMenu is stored as 0xAABBGGRR.
                if (key?.GetValue("AccentColorMenu") is int packed)
                {
                    uint v = unchecked((uint)packed);
                    return Color.FromRgb((byte)(v & 0xFF), (byte)((v >> 8) & 0xFF), (byte)((v >> 16) & 0xFF));
                }
            }
            catch { /* fall through */ }

            return FallbackAccent;
        }

        public static Color? ParseColor(string? hex)
        {
            if (string.IsNullOrWhiteSpace(hex)) return null;
            try   { return (Color)ColorConverter.ConvertFromString(hex.Trim()); }
            catch { return null; }
        }

        // ── Live updates ─────────────────────────────────────────────────────

        /// <summary>Re-applies the palette when Windows switches theme or accent colour.</summary>
        public void StartListening()
        {
            if (_listening) return;
            _listening = true;
            SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
        }

        private void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
        {
            if (e.Category is not (UserPreferenceCategory.General or UserPreferenceCategory.Color
                                   or UserPreferenceCategory.VisualStyle))
                return;

            if (_settings is null) return;

            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher is null) return;

            var settings = _settings;
            dispatcher.InvokeAsync(() =>
            {
                // "General" fires for every WM_SETTINGCHANGE any app broadcasts — environment
                // edits, policy refreshes, tray restarts — and re-applying swaps every brush in the
                // app and re-asks DWM for the backdrop. Only a real change is worth that.
                bool dark   = settings.Theme == ThemeMode.System ? ReadSystemUsesDarkTheme() : IsDark;
                var  accent = settings.UseSystemAccent           ? ReadSystemAccent()        : Accent;

                if (dark == IsDark && accent == Accent) return;

                Apply(settings);
            });
        }

        public void Dispose()
        {
            if (!_listening) return;
            SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
            _listening = false;
        }

        // ── Colour maths ─────────────────────────────────────────────────────

        private static Color Rgb(byte r, byte g, byte b)                => Color.FromRgb(r, g, b);
        private static Color Argb(byte a, byte r, byte g, byte b)       => Color.FromArgb(a, r, g, b);
        private static Color WithAlpha(Color c, byte alpha)             => Color.FromArgb(alpha, c.R, c.G, c.B);

        private static Color Lighten(Color c, double amount) => Color.FromArgb(
            c.A,
            (byte)Math.Clamp(c.R + (255 - c.R) * amount, 0, 255),
            (byte)Math.Clamp(c.G + (255 - c.G) * amount, 0, 255),
            (byte)Math.Clamp(c.B + (255 - c.B) * amount, 0, 255));

        private static Color Darken(Color c, double amount) => Color.FromArgb(
            c.A,
            (byte)Math.Clamp(c.R * (1 - amount), 0, 255),
            (byte)Math.Clamp(c.G * (1 - amount), 0, 255),
            (byte)Math.Clamp(c.B * (1 - amount), 0, 255));
    }
}
