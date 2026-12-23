using System.Globalization;
using System.Windows.Data;
using Visit.Core;

namespace Visit.Desktop;

/// <summary>Числа с запятой или точкой. Пустая строка — отсутствие значения для необязательных полей.</summary>
public sealed class NumberConverter : IValueConverter
{
    public static bool TryParse(string? text, out double value) => Numbers.TryParse(text, out value);
    public static bool TryParseLength(string? text, out double meters) => Numbers.TryParseLength(text, out meters);

    public object Convert(object? value, Type t, object p, CultureInfo c) => value is double d ? d.ToString("0.###", CultureInfo.GetCultureInfo("ru-RU")) : "";

    public object? ConvertBack(object? value, Type t, object p, CultureInfo c)
    {
        if (string.IsNullOrWhiteSpace(value as string) && t == typeof(double?)) return null;
        // UnsetValue отклоняет ввод: поле подсвечивается красным, проект не меняется.
        return TryParse(value as string, out var d) ? d : System.Windows.DependencyProperty.UnsetValue;
    }
}

public sealed class EqualsConverter : IValueConverter
{
    public object Convert(object? value, Type t, object? parameter, CultureInfo c) => Equals(value?.ToString(), parameter?.ToString());

    public object ConvertBack(object? value, Type t, object? parameter, CultureInfo c) => value is true ? Enum.Parse(t, parameter!.ToString()!) : Binding.DoNothing;
}

public sealed class NotVisibleConverter : IValueConverter
{
    public object Convert(object? value, Type t, object? parameter, CultureInfo c) => value is true ? System.Windows.Visibility.Collapsed : System.Windows.Visibility.Visible;
    public object ConvertBack(object? value, Type t, object? parameter, CultureInfo c) => Binding.DoNothing;
}
