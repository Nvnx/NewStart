using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace NewStart.Resources
{
    /// <summary>Visible when the bound value is null — used to fall back to a glyph placeholder.</summary>
    public sealed class NullToVisibleConverter : IValueConverter
    {
        public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
            value is null ? Visibility.Visible : Visibility.Collapsed;

        public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
            Binding.DoNothing;
    }

    /// <summary>Collapses the element when the bound bool is false.</summary>
    public sealed class BoolToVisibleConverter : IValueConverter
    {
        public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        {
            bool flag = value is true;
            if (parameter is string s && s.Equals("invert", StringComparison.OrdinalIgnoreCase)) flag = !flag;
            return flag ? Visibility.Visible : Visibility.Collapsed;
        }

        public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
            Binding.DoNothing;
    }

    /// <summary>
    /// A search row's pin button, from (can pin, is pinned, row hovered, row selected): gone where
    /// there is nothing to pin, on show for what is pinned or the row in hand, and otherwise
    /// hidden — still taking its space, so names do not re-trim as the pointer moves down the list.
    /// </summary>
    public sealed class PinButtonVisibilityConverter : IMultiValueConverter
    {
        public object Convert(object?[] values, Type targetType, object? parameter, CultureInfo culture)
        {
            if (values.Length < 4 || values[0] is not true) return Visibility.Collapsed;
            return values[1] is true || values[2] is true || values[3] is true ? Visibility.Visible : Visibility.Hidden;
        }

        public object[] ConvertBack(object? value, Type[] targetTypes, object? parameter, CultureInfo culture) =>
            throw new NotSupportedException();
    }

    /// <summary>Collapses the element when the bound collection is empty or null.</summary>
    public sealed class CountToVisibleConverter : IValueConverter
    {
        public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
            value is int count && count > 0 ? Visibility.Visible : Visibility.Collapsed;

        public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
            Binding.DoNothing;
    }
}
