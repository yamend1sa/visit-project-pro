using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Visit.Desktop;

/// <summary>Общее для всех окон.</summary>
public static class Ui
{
    /// <summary>Шрифт программы лежит в ней самой, поэтому окна одинаковы на любом компьютере. Segoe UI — запасной для знаков, которых в нём нет.</summary>
    public static FontFamily Font { get; } = new(new Uri("pack://application:,,,/"), "./Fonts/#Inter, Segoe UI");
    /// <summary>Размер текста во всех окнах.</summary>
    public const double Size = 12;

    /// <summary>Общий вид окна: шрифт, размер и чёткие буквы, которые встают на точки экрана.</summary>
    public static T Dress<T>(this T window) where T : Window
    {
        (window.FontFamily, window.FontSize) = (Font, Size);
        TextOptions.SetTextFormattingMode(window, TextFormattingMode.Display);
        return window;
    }

    /// <summary>Содержимое окна над полосой действий: главные кнопки справа, дополнительные слева.</summary>
    public static StackPanel Above(this UIElement body, UIElement actions, UIElement? aside = null)
    {
        var row = new DockPanel { LastChildFill = false };
        DockPanel.SetDock(actions, Dock.Right);
        row.Children.Add(actions);
        if (aside is not null) row.Children.Add(aside);
        var bar = new Border { Child = row, Padding = new(18, 9, 18, 9), BorderThickness = new(0, 1, 0, 0) }.Use(Border.BackgroundProperty, "Panel").Use(Border.BorderBrushProperty, "Border");
        return new() { Children = { body, bar } };
    }

    /// <summary>Ширина столбца не меньше заданной и такая, чтобы в нём поместился текст, например заголовок на любом языке.</summary>
    public static double Fit(string value, double width) => Math.Max(width, Width(value) + 17); // поля ячейки и черта справа

    public static double Width(string text, double size = Size) =>
        Math.Ceiling(new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface(Font, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal), size, Brushes.Black, 1).Width);

    /// <summary>Не даёт столбцам таблицы обрезать свои заголовки.</summary>
    public static void FitHeaders(DataGrid grid)
    {
        foreach (var c in grid.Columns) if (c.Header is string h && c.Width.IsAbsolute) c.MinWidth = Fit(h, c.MinWidth);
    }
}
