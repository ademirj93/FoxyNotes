using System.Globalization;
using Avalonia.Data.Converters;
using Avalonia.Media;

namespace FoxyNotes.UI.Converters;

public sealed class HexToBrushConverter : IValueConverter
{
    public static readonly HexToBrushConverter Instance = new();

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is string hex && Color.TryParse(hex, out Color color))
        {
            return new SolidColorBrush(color);
        }

        return new SolidColorBrush(Color.FromRgb(99, 102, 241));
    }

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public sealed class EnumEqualsConverter : IValueConverter
{
    public static readonly EnumEqualsConverter Instance = new();

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is null || parameter is null)
        {
            return false;
        }

        return string.Equals(value.ToString(), parameter.ToString(), StringComparison.OrdinalIgnoreCase);
    }

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is bool isChecked && isChecked && parameter is not null && targetType.IsEnum)
        {
            return Enum.Parse(targetType, parameter.ToString()!, ignoreCase: true);
        }

        return Avalonia.Data.BindingOperations.DoNothing;
    }
}

public sealed class ByteSizeFormatConverter : IValueConverter
{
    public static readonly ByteSizeFormatConverter Instance = new();

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not long bytes)
        {
            return "0 B";
        }

        string[] suffixes = ["B", "KB", "MB", "GB"];
        double size = bytes;
        int index = 0;
        while (size >= 1024 && index < suffixes.Length - 1)
        {
            size /= 1024;
            index++;
        }

        return index == 0 ? $"{bytes} B" : $"{size:0.##} {suffixes[index]}";
    }

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public sealed class DateTimeOffsetDisplayConverter : IValueConverter
{
    public static readonly DateTimeOffsetDisplayConverter Instance = new();

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not DateTimeOffset timestamp)
        {
            return string.Empty;
        }

        DateTimeOffset local = timestamp.ToLocalTime();
        DateTime today = DateTime.Now.Date;

        if (local.Date == today)
        {
            return $"Hoje, {local:HH:mm}";
        }

        if (local.Date == today.AddDays(-1))
        {
            return $"Ontem, {local:HH:mm}";
        }

        return local.ToString("dd/MM/yyyy HH:mm", CultureInfo.CurrentCulture);
    }

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
