using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using NewStart.Models;
using NewStart.Services;
using Windows.Devices.Radios;

namespace NewStart
{
    /// <summary>
    /// Footer buttons that switch something rather than open something: Wi-Fi, Bluetooth, volume
    /// and the Windows theme. They take their place among the footer's other buttons, chosen in
    /// Settings and dragged about the same way, and show their state in colour. The menu stays up
    /// when one is clicked, so several can be flipped in a row.
    /// </summary>
    public partial class StartMenuWindow
    {
        private const int VolumeStep = 2;

        private readonly List<Func<Task>> _toggleRefreshers = new();

        /// <summary>The footer button for a switch, kept up to date by <see cref="RefreshFooterToggles"/>.</summary>
        private Button BuildToggleButton(FooterPlace place)
        {
            var glyph = new TextBlock
            {
                Style    = (Style)FindResource("GlyphStyle"),
                Text     = place.Glyph,
                FontSize = 16,
            };

            var button = new Button
            {
                Style   = (Style)FindResource("IconButtonStyle"),
                ToolTip = place.Label,
                Tag     = place,
                Content = glyph,
            };
            System.Windows.Automation.AutomationProperties.SetName(button, place.Label);

            void Show(bool? on, string tip)
            {
                button.ToolTip   = tip;
                button.IsEnabled = on is not null;
                glyph.Opacity    = on == false ? 0.55 : 1;

                if (on == true) glyph.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");
                else            glyph.ClearValue(TextBlock.ForegroundProperty);
            }

            void ShowRadio(bool? on) =>
                Show(on, on is null ? $"No {place.Label} on this PC" : $"{place.Label}: {(on.Value ? "on" : "off")}");

            switch (place.Key)
            {
                case "Wifi":
                case "Bluetooth":
                    var kind = place.Key == "Wifi" ? RadioKind.WiFi : RadioKind.Bluetooth;
                    button.Click += async (_, _) => ShowRadio(await QuickToggles.ToggleRadio(kind));
                    _toggleRefreshers.Add(async () => ShowRadio(await QuickToggles.RadioIsOn(kind)));
                    break;

                case "Volume":
                    void ShowVolume()
                    {
                        var volume = QuickToggles.ReadVolume();
                        glyph.Text = volume is { Muted: true } ? "" : place.Glyph;
                        Show(volume is null ? null : !volume.Value.Muted,
                             volume is null                ? "No audio output"
                             : volume.Value.Muted          ? "Volume: muted. Scroll to change."
                             : $"Volume: {volume.Value.Percent}%. Click to mute, scroll to change.");
                    }

                    button.Click += (_, _) => { QuickToggles.ToggleMute(); ShowVolume(); };
                    button.PreviewMouseWheel += (_, e) =>
                    {
                        QuickToggles.NudgeVolume(e.Delta > 0 ? VolumeStep : -VolumeStep);
                        ShowVolume();
                        e.Handled = true;
                    };
                    _toggleRefreshers.Add(() => { ShowVolume(); return Task.CompletedTask; });
                    break;

                case "DarkMode":
                    void ShowTheme()
                    {
                        bool dark = QuickToggles.IsDarkTheme();
                        glyph.Text = dark ? "" : "";
                        Show(dark, dark ? "Dark mode: on" : "Dark mode: off");
                    }

                    button.Click += (_, _) => { QuickToggles.ToggleTheme(); ShowTheme(); };
                    _toggleRefreshers.Add(() => { ShowTheme(); return Task.CompletedTask; });
                    break;
            }

            return button;
        }

        /// <summary>Reads each switch afresh, as anything may have changed them while the menu was away.</summary>
        private async void RefreshFooterToggles()
        {
            foreach (var refresh in _toggleRefreshers.ToList())
            {
                try   { await refresh(); }
                catch (Exception ex) { LogService.Debug($"Footer switch: {ex.Message}"); }
            }
        }

        /// <summary>The panel Windows opens from the taskbar's network and volume icons.</summary>
        private void OpenQuickSettings()
        {
            Dismiss(animated: true);
            _launcher.OpenUrl("ms-actioncenter:controlcenter/&showFooter=true");
        }
    }
}
