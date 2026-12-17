using System;
using System.Globalization;
using System.Windows;
using System.Windows.Data;
using KanoAyuApfsMount.Core.Enums;

namespace KanoAyuApfsMount.App.Converters;

public sealed class BoolToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        bool flag = value is bool b && b;
        return flag ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => value is Visibility v && v == Visibility.Visible;
}

public sealed class InverseBoolToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        bool flag = value is bool b && b;
        return flag ? Visibility.Collapsed : Visibility.Visible;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => value is Visibility v && v != Visibility.Visible;
}

public sealed class ItemTypeToIconConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is not ApfsItemType type)
        {
            return "📄";
        }

        return type switch
        {
            ApfsItemType.Directory => "📁",
            ApfsItemType.SymbolicLink => "🔗",
            ApfsItemType.File => "📄",
            _ => "📦"
        };
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

public sealed class ByteSizeConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        ulong bytes = value switch
        {
            ulong u => u,
            long l when l > 0 => (ulong)l,
            int i when i > 0 => (ulong)i,
            _ => 0
        };

        return FormatBytes(bytes);
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();

    public static string FormatBytes(ulong bytes)
    {
        if (bytes == 0)
        {
            return "-";
        }

        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double val = bytes;
        int unitIdx = 0;

        while (val >= 1024.0 && unitIdx < units.Length - 1)
        {
            val /= 1024.0;
            unitIdx++;
        }

        return unitIdx == 0 ? $"{bytes:N0} B" : $"{val:F2} {units[unitIdx]}";
    }
}
