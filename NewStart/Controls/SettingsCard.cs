using System.Windows;
using System.Windows.Controls;

namespace NewStart.Controls
{
    /// <summary>
    /// One row of the settings window, laid out as Windows 11's own Settings lays them: an icon,
    /// a title with a line of explanation under it, the control that changes it at the far right,
    /// and room beneath for anything that only matters once that control is set a certain way.
    /// The look lives in the settings window's resources; this is only the shape.
    /// </summary>
    public class SettingsCard : ContentControl
    {
        public static readonly DependencyProperty GlyphProperty =
            DependencyProperty.Register(nameof(Glyph), typeof(string), typeof(SettingsCard));

        public static readonly DependencyProperty HeaderProperty =
            DependencyProperty.Register(nameof(Header), typeof(string), typeof(SettingsCard));

        public static readonly DependencyProperty DescriptionProperty =
            DependencyProperty.Register(nameof(Description), typeof(string), typeof(SettingsCard));

        public static readonly DependencyProperty DetailsProperty =
            DependencyProperty.Register(nameof(Details), typeof(object), typeof(SettingsCard));

        public static readonly DependencyProperty ShowDetailsProperty =
            DependencyProperty.Register(nameof(ShowDetails), typeof(bool), typeof(SettingsCard),
                                        new PropertyMetadata(true));

        /// <summary>A Segoe Fluent Icons character.</summary>
        public string? Glyph
        {
            get => (string?)GetValue(GlyphProperty);
            set => SetValue(GlyphProperty, value);
        }

        public string? Header
        {
            get => (string?)GetValue(HeaderProperty);
            set => SetValue(HeaderProperty, value);
        }

        public string? Description
        {
            get => (string?)GetValue(DescriptionProperty);
            set => SetValue(DescriptionProperty, value);
        }

        /// <summary>Shown below the row, set apart by a rule — the options a choice above opens up.</summary>
        public object? Details
        {
            get => GetValue(DetailsProperty);
            set => SetValue(DetailsProperty, value);
        }

        /// <summary>Whether <see cref="Details"/> is on show at the moment.</summary>
        public bool ShowDetails
        {
            get => (bool)GetValue(ShowDetailsProperty);
            set => SetValue(ShowDetailsProperty, value);
        }
    }
}
