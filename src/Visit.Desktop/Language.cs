global using Visit.Application.Language;

using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Markup;
using Visit.Application.Assist;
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

    public static string Title(Suggestion i) => i is ObjectSuggestion { Name.Length: > 0 } o ? $"{Tr.Text(PlanObject.KindName(o.Kind))}: {o.Name}" : Tr.Text(i.Title);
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
        if (!Tr.IsRussian) ((DataGrid)d).Loaded += (s, _) => Widen((DataGrid)s);
    }));
    public static bool GetFit(DependencyObject d) => (bool)d.GetValue(FitProperty);
    public static void SetFit(DependencyObject d, bool value) => d.SetValue(FitProperty, value);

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
