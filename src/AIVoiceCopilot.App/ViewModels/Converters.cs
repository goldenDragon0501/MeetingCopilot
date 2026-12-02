using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace AIVoiceCopilot.App.ViewModels;

public sealed class InverseBoolToVisibility : IValueConverter
{
    public static InverseBoolToVisibility Instance { get; } = new();
    public object Convert(object value, Type t, object p, CultureInfo c) => value is true ? Visibility.Collapsed : Visibility.Visible;
    public object ConvertBack(object value, Type t, object p, CultureInfo c) => throw new NotSupportedException();
}

public sealed class ZeroToVisibility : IValueConverter
{
    public static ZeroToVisibility Instance { get; } = new();
    public object Convert(object value, Type t, object p, CultureInfo c) => value is 0 ? Visibility.Visible : Visibility.Collapsed;
    public object ConvertBack(object value, Type t, object p, CultureInfo c) => throw new NotSupportedException();
}

/// <summary>Comfortable reading line height (1.45×) for the large response text.</summary>
public sealed class LineHeightConverter : IValueConverter
{
    public static LineHeightConverter Instance { get; } = new();
    public object Convert(object value, Type t, object p, CultureInfo c) => value is double d ? Math.Round(d * 1.45) : 30.0;
    public object ConvertBack(object value, Type t, object p, CultureInfo c) => throw new NotSupportedException();
}
