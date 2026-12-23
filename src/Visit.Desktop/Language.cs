global using Visit.Application.Language;

using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Markup;
using Visit.Core;

namespace Visit.Desktop;

/// <summary>Текст окна в разметке: Text="{l:T 'Смета'}".</summary>
public sealed class T(string text) : MarkupExtension
{
    public override object ProvideValue(IServiceProvider services) => Tr.T(text);
}

/// <summary>Готовый текст расчётного ядра в таблицах и свойствах: замечание, состояние, единица. Данные пользователя так не показываются.</summary>
public sealed class CoreText : IValueConverter
{
    public static readonly CoreText Converter = new();

    public object? Convert(object? value, Type t, object? parameter, CultureInfo c) => value is string s ? Tr.Text(s) : value;
    public object ConvertBack(object? value, Type t, object? parameter, CultureInfo c) => Binding.DoNothing;
}

/// <summary>Подписи, в которых текст программы соседствует с названиями из проекта: переводится только первое.</summary>
public static class Shown
{
    /// <summary>Замечание относится к устройству или зоне — стоит их название, иначе текст программы: «Линия Л5», «Смета …».</summary>
    public static string Object(Issue i) => i.Target is IssueTarget.Device or IssueTarget.PlanObject ? i.Object : Tr.Text(i.Object);

    // В итогах по этажам ядро ставит рядом с названиями этажей свою строку для стояков.
    private const string Shafts = "Переходы";
    public static string Floor(string name) => name == Shafts ? Tr.Text(name) : name;

    public static string Name(SceneItem i, ProjectState s) => i.Kind is SceneKind.Device or SceneKind.RackItem or SceneKind.PlanObject || i.Kind == SceneKind.Segment && s.TrayTypes.Values.Any(t => i.Name.StartsWith(t.Name, StringComparison.Ordinal)) ? i.Name : Tr.Text(i.Name);
}

public sealed class IssueObject : IValueConverter
{
    public static readonly IssueObject Converter = new();

    public object? Convert(object? value, Type t, object? parameter, CultureInfo c) => value is Issue i ? Shown.Object(i) : "";
    public object ConvertBack(object? value, Type t, object? parameter, CultureInfo c) => Binding.DoNothing;
}

/// <summary>Ширина столбцов подобрана под русские заголовки. На других языках длинный заголовок переносится, а столбец не уже его самого длинного слова.</summary>
public static class Titles
{
    public static readonly DependencyProperty FitProperty = DependencyProperty.RegisterAttached("Fit", typeof(bool), typeof(Titles), new(false, (d, _) =>
    {
        var grid = (DataGrid)d;
        if (!Tr.IsRussian) grid.Loaded += (s, _) => Widen((DataGrid)s);
        foreach (var c in grid.Columns) Dots(c);
        grid.Columns.CollectionChanged += (_, e) => { foreach (DataGridColumn c in e.NewItems ?? Array.Empty<DataGridColumn>()) Dots(c); };
    }));
    public static bool GetFit(DependencyObject d) => (bool)d.GetValue(FitProperty);
    public static void SetFit(DependencyObject d, bool value) => d.SetValue(FitProperty, value);

    // Текст, которому не хватило ширины столбца, кончается многоточием и читается целиком в подсказке.
    private static readonly Style Cut = new(typeof(TextBlock)) { Setters = { new Setter(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis) } };

    /// <summary>Столбец занимает всё свободное место таблицы, но не уже своей ширины.</summary>
    public static void Stretch(DataGridColumn column)
    {
        column.MinWidth = column.Width.Value;
        column.Width = new DataGridLength(1, DataGridLengthUnitType.Star);
    }

    private static void Dots(DataGridColumn column)
    {
        if (column is DataGridTextColumn c && c.ReadLocalValue(DataGridBoundColumn.ElementStyleProperty) == DependencyProperty.UnsetValue) c.ElementStyle = Cut;
    }

    static Titles() => EventManager.RegisterClassHandler(typeof(DataGridCell), UIElement.MouseEnterEvent, new MouseEventHandler((s, _) =>
    {
        if (s is not DataGridCell { Content: TextBlock { ToolTip: null, TextWrapping: TextWrapping.NoWrap } t } cell) return;
        var whole = new TextBlock { Text = t.Text, FontFamily = t.FontFamily, FontSize = t.FontSize, FontWeight = t.FontWeight };
        whole.Measure(new(double.PositiveInfinity, double.PositiveInfinity));
        cell.ToolTip = whole.DesiredSize.Width > t.ActualWidth + 0.5 ? t.Text : null;
    }));

    private static void Widen(DataGrid grid)
    {
        var wrap = new FrameworkElementFactory(typeof(TextBlock));
        wrap.SetBinding(TextBlock.TextProperty, new Binding());
        wrap.SetValue(TextBlock.TextWrappingProperty, TextWrapping.Wrap);
        var template = new DataTemplate { VisualTree = wrap };
        foreach (var c in grid.Columns)
        {
            if (c.Header is not string { Length: > 0 } title) continue;
            var word = new TextBlock { Text = title.Replace(' ', '\n'), FontFamily = grid.FontFamily, FontSize = grid.FontSize };
            word.Measure(new(double.PositiveInfinity, double.PositiveInfinity));
            double least = word.DesiredSize.Width + 24;
            c.MinWidth = Math.Max(c.MinWidth, least);
            if (c.Width.IsAbsolute && c.Width.Value < least) c.Width = least;
            if (c.Width.IsAbsolute || c.Width.IsStar) c.HeaderTemplate = template;
        }
    }
}
