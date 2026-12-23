using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace Visit.Desktop;

/// <summary>Таблица свойств: слева название, справа значение, остальное — во всю ширину.</summary>
/// <remarks>Название отмечено свойством <see cref="IsNameProperty"/>, его значение — следующий элемент. Вложенные таблицы делят ширину так же, поэтому столбцы совпадают.</remarks>
public sealed class Pairs : Panel
{
    private const double Share = 0.49, Least = 24, Side = 10;

    public static readonly DependencyProperty IsNameProperty = DependencyProperty.RegisterAttached("IsName", typeof(bool), typeof(Pairs), new(false));
    public static bool GetIsName(DependencyObject d) => (bool)d.GetValue(IsNameProperty);
    public static void SetIsName(DependencyObject d, bool value) => d.SetValue(IsNameProperty, value);

    public static readonly DependencyProperty LineProperty = DependencyProperty.Register(nameof(Line), typeof(Brush), typeof(Pairs), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty CellProperty = DependencyProperty.Register(nameof(Cell), typeof(Brush), typeof(Pairs), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
    /// <summary>Линии между строками и столбцами.</summary>
    public Brush? Line { get => (Brush?)GetValue(LineProperty); set => SetValue(LineProperty, value); }
    /// <summary>Фон значения.</summary>
    public Brush? Cell { get => (Brush?)GetValue(CellProperty); set => SetValue(CellProperty, value); }

    private readonly List<(UIElement? Name, UIElement Value, double Height)> _rows = [];

    protected override Size MeasureOverride(Size available)
    {
        double width = double.IsInfinity(available.Width) ? 280 : available.Width, left = Math.Round(width * Share), height = 0;
        _rows.Clear();
        UIElement? name = null;
        void Row(UIElement? title, UIElement value)
        {
            double side = Inset(value);
            // Чтец экрана называет поле его подписью слева.
            if (title is not null && AutomationProperties.GetLabeledBy(value) is null) AutomationProperties.SetLabeledBy(value, title);
            title?.Measure(new(left, double.PositiveInfinity));
            value.Measure(new(Math.Max(0, title is null ? width - 2 * side : width - left - 1), double.PositiveInfinity));
            double h = title is null ? value.DesiredSize.Height : Math.Max(Least, Math.Ceiling(Math.Max(title.DesiredSize.Height, value.DesiredSize.Height)) + 1);
            _rows.Add((title, value, h));
            height += h;
        }
        foreach (UIElement c in InternalChildren)
        {
            if (c.Visibility == Visibility.Collapsed) { c.Measure(default); continue; }
            if (name is null && GetIsName(c)) { name = c; continue; }
            Row(name, c);
            name = null;
        }
        if (name is not null) Row(null, name);
        return new(width, height);
    }

    protected override Size ArrangeOverride(Size final)
    {
        double left = Math.Round(final.Width * Share), y = 0;
        foreach (var (name, value, h) in _rows)
        {
            if (name is null) { double side = Inset(value); value.Arrange(new(side, y, Math.Max(0, final.Width - 2 * side), h)); }
            else
            {
                name.Arrange(new(0, y, left, h - 1));
                value.Arrange(new(left + 1, y, Math.Max(0, final.Width - left - 1), h - 1));
            }
            y += h;
        }
        return final;
    }

    protected override void OnRender(DrawingContext dc)
    {
        double left = Math.Round(RenderSize.Width * Share), y = 0;
        foreach (var (name, _, h) in _rows)
        {
            if (name is not null)
            {
                if (Cell is { } cell) dc.DrawRectangle(cell, null, new(left + 1, y, Math.Max(0, RenderSize.Width - left - 1), h - 1));
                if (Line is { } line)
                {
                    dc.DrawRectangle(line, null, new(0, y + h - 1, RenderSize.Width, 1));
                    dc.DrawRectangle(line, null, new(left, y, 1, h));
                }
            }
            y += h;
        }
    }

    private static double Inset(UIElement e) => e is Pairs or Expander ? 0 : Side;
}
