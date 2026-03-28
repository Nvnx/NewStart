using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace StartMenuHost
{
    public partial class SettingsWindow : Window
    {
        private readonly Services.SettingsService _svc;

        public SettingsWindow()
        {
            InitializeComponent();
            _svc = ((App)Application.Current).SettingsService;
            PopulateControls();
        }

        // ── Load current settings into controls ──────────────────────────────
        private void PopulateControls()
        {
            var s = _svc.Settings;
            EnableReplacementCheck.IsChecked = s.EnableReplacement;
            StartWithWindowsCheck.IsChecked  = s.StartWithWindows;
            Style11Radio.IsChecked = s.MenuStyle == "Windows11";
            Style10Radio.IsChecked = s.MenuStyle != "Windows11";
            AccentColorBox.Text    = s.AccentColor;
            SetColorPreview(s.AccentColor);
        }

        // ── Color preview ────────────────────────────────────────────────────
        private void SetColorPreview(string hex)
        {
            try
            {
                var color = (Color)ColorConverter.ConvertFromString(hex);
                ColorPreview.Background = new SolidColorBrush(color);
            }
            catch { /* leave preview unchanged for invalid hex */ }
        }

        private void AccentColorBox_TextChanged(object sender, TextChangedEventArgs e)
            => SetColorPreview(AccentColorBox.Text);

        private void ColorPreset_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.Tag is string hex)
                AccentColorBox.Text = hex;
        }

        // ── Save ─────────────────────────────────────────────────────────────
        private void Save_Click(object sender, RoutedEventArgs e)
        {
            var s = _svc.Settings;

            bool oldStartWithWindows = s.StartWithWindows;

            s.EnableReplacement = EnableReplacementCheck.IsChecked ?? true;
            s.StartWithWindows  = StartWithWindowsCheck.IsChecked  ?? false;
            s.MenuStyle         = Style11Radio.IsChecked == true ? "Windows11" : "Windows10";
            s.AccentColor       = AccentColorBox.Text.Trim();

            _svc.Save();

            // Update Run registry key only if value changed
            if (s.StartWithWindows != oldStartWithWindows)
                _svc.ApplyStartWithWindows(s.StartWithWindows);

            // Reload the Win-key hook (enables or disables based on new setting)
            ((App)Application.Current).ReloadHook();

            MessageBox.Show("Settings saved. Some changes take effect on next open.",
                "Start Menu Host", MessageBoxButton.OK, MessageBoxImage.Information);
        }

        private void Close_Click(object sender, RoutedEventArgs e) => Close();
    }
}
