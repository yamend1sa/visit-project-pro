using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using Visit.Application;
using Visit.Core;

namespace Visit.Desktop;

/// <summary>Выбор одной строки из таблицы с пояснением к выделенной. Над длинной таблицей стоит поиск.</summary>
public static class PickDialog
{
    public sealed record Row<T>(T Item, string[] Cells);

    /// <param name="detail">Пояснение к выделенной строке.</param>
    /// <param name="select">Действие при выделении, например показ на плане.</param>
    /// <param name="low">Окно ставится внизу, чтобы не закрывать план.</param>
    public static T? Ask<T>(Window owner, string title, string note, (string Header, double Width)[] columns, IReadOnlyList<T> items, Func<T, string[]> cells, string ok,
        Func<T, string>? detail = null, Action<T>? select = null, bool low = false) where T : class
    {
        var rows = items.Select(x => new Row<T>(x, cells(x))).ToList();
        var search = new TextBox { Margin = new Thickness(0, 10, 0, 0), Visibility = rows.Count > 15 ? Visibility.Visible : Visibility.Collapsed };
        Paint.SetHint(search, Tr.T("Поиск"));
        AutomationProperties.SetName(search, Tr.T("Поиск"));
        var grid = new DataGrid { ItemsSource = rows, Height = low ? 170 : 260, Margin = new Thickness(0, 10, 0, 8), RowHeight = double.NaN };
        for (int i = 0; i < columns.Length; i++)
            grid.Columns.Add(new DataGridTextColumn { Header = columns[i].Header, Width = columns[i].Width, Binding = new Binding($"Cells[{i}]") { Mode = BindingMode.OneTime }, ElementStyle = Wrap });
        var text = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12), MinHeight = detail is null ? 0 : 66 };
        grid.SelectionChanged += (_, _) =>
        {
            if (grid.SelectedItem is not Row<T> r) return;
            if (detail is not null) text.Text = detail(r.Item);
            select?.Invoke(r.Item);
        };
        var panel = new StackPanel { Margin = new Thickness(18), Width = Math.Max(420, columns.Sum(c => c.Width) + 25), Children = { new TextBlock { Text = note, TextWrapping = TextWrapping.Wrap }, search, grid, text } };
        var window = InputDialog.Shell(owner, title, panel, ok);
        grid.MouseDoubleClick += (_, e) => { if (grid.SelectedItem is not null && e.OriginalSource is DependencyObject o && Ancestor<DataGridRow>(o) is not null) window.DialogResult = true; };
        grid.PreviewKeyDown += (_, e) => { if (e.Key == Key.Enter && grid.SelectedItem is not null) { e.Handled = true; window.DialogResult = true; } };
        List<string>? texts = null;
        search.TextChanged += (_, _) =>
        {
            texts ??= [.. rows.Select(r => Core.Search.Index(string.Join(' ', r.Cells)))];
            var fits = Core.Search.Query(search.Text);
            grid.ItemsSource = rows.Where((_, i) => fits(texts[i], "")).ToList();
            Move(-grid.Items.Count);
        };
        // Список листается, не покидая строки поиска.
        search.PreviewKeyDown += (_, e) => { if (e.Key is Key.Down or Key.Up or Key.PageDown or Key.PageUp) { e.Handled = true; Move(e.Key switch { Key.Down => 1, Key.Up => -1, Key.PageDown => 5, _ => -5 }); } };
        void Move(int by)
        {
            if (grid.Items.Count == 0) return;
            grid.SelectedIndex = Math.Clamp(grid.SelectedIndex + by, 0, grid.Items.Count - 1);
            grid.ScrollIntoView(grid.SelectedItem);
        }
        // Поиск ничего не нашёл: выбирать нечего, окно остаётся. Журнал закрывается всегда.
        window.Closing += (_, e) => e.Cancel = window.DialogResult == true && grid.SelectedItem is null && items.Count > 0 && ok != Tr.T("Закрыть");
        if (low) PlaceLow(window, owner);
        window.Loaded += (_, _) => { grid.SelectedIndex = items.Count > 0 ? 0 : -1; if (search.Visibility == Visibility.Visible) search.Focus(); else grid.Focus(); };
        return window.ShowDialog() == true && grid.SelectedItem is Row<T> row ? row.Item : null;
    }

    private static readonly Style Wrap = new(typeof(TextBlock)) { Setters = { new Setter(TextBlock.TextWrappingProperty, TextWrapping.Wrap), new Setter(FrameworkElement.MarginProperty, new Thickness(0, 4, 0, 4)) } };

    public static void PlaceLow(Window window, Window owner)
    {
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Loaded += (_, _) =>
        {
            var at = owner.PointToScreen(new Point(0, 0));
            window.Left = Math.Max(0, at.X + (owner.ActualWidth - window.ActualWidth) / 2);
            window.Top = Math.Max(0, at.Y + owner.ActualHeight - window.ActualHeight - 60);
        };
    }

    public static TItem? Ancestor<TItem>(DependencyObject? o) where TItem : DependencyObject
    {
        while (o is not null and not TItem) o = o is Visual ? VisualTreeHelper.GetParent(o) : LogicalTreeHelper.GetParent(o);
        return o as TItem;
    }
}

/// <summary>Подбор и расстановка камер, исправление замечаний.</summary>
public static class PlannerDialogs
{
    private static string Price(double? p) => p is { } v ? $"{v:#,0.##}" : Tr.T("нет");

    /// <summary>Модели по расстоянию, освещению и назначению с обоснованием.</summary>
    public static ModelVerdict? Cameras(Window owner, MainViewModel vm, double distance, ViewLevel purpose, bool dark)
    {
        var levels = Enum.GetValues<ViewLevel>().Where(l => l != ViewLevel.None).ToList();
        var length = new TextBox { Text = distance.ToString("0.##"), Width = 70, Margin = new Thickness(6, 0, 16, 0) };
        var goal = new ComboBox { ItemsSource = levels.Select(l => $"{Tr.Text(Coverage.LevelName(l))}{(vm.State.Threshold(l) is { } t ? Tr.F($" — от {t:0.##} пикс./м") : "")}").ToList(), SelectedIndex = Math.Max(0, levels.IndexOf(purpose)), Margin = new Thickness(6, 0, 16, 0) };
        var night = new CheckBox { Content = Tr.T("без освещения"), IsChecked = dark, VerticalAlignment = VerticalAlignment.Center };
        TextBlock Label(string text) => new() { Text = text, VerticalAlignment = VerticalAlignment.Center };
        var panel = new StackPanel { Margin = new Thickness(18), Children = { new StackPanel { Orientation = Orientation.Horizontal, Children = { Label(Tr.T("Расстояние до объекта, м")), length, Label(Tr.T("Назначение")), goal, night } },
            new TextBlock { Text = Tr.F($"Пороги: {Tr.Text(vm.State.SourceOf(RuleKey.DoriDetection))}"), Foreground = Theme.Get("Muted"), Margin = new Thickness(0, 10, 0, 14), TextWrapping = TextWrapping.Wrap, MaxWidth = 640, HorizontalAlignment = HorizontalAlignment.Left } } };
        var ask = InputDialog.Shell(owner, Tr.T("Условия наблюдения"), panel, Tr.T("Подобрать"));
        if (ask.ShowDialog() != true) return null;
        if (!NumberConverter.TryParse(length.Text, out var d) || d <= 0) throw new DomainException(Tr.T("Расстояние до объекта должно быть больше нуля."));
        var level = levels[goal.SelectedIndex];
        var found = CameraPlanner.Evaluate(vm.State, vm.AllModels, level, d, night.IsChecked == true);
        return PickDialog.Ask(owner, Tr.T("Подбор камеры"), Tr.F($"{Tr.Text(Coverage.LevelName(level))} на {d:0.##} м, {(night.IsChecked == true ? Tr.T("без освещения") : Tr.T("зона освещена"))}. Подходящие модели сверху, затем модели с неполными данными."),
            [(Tr.T("Результат"), 90), (Tr.T("Модель"), 210), (Tr.T("Обоснование"), 420), (Tr.T("Не хватает"), 160), (Tr.T("Цена, ₸"), 80)], found,
            v => [v.Fits switch { true => Tr.T("подходит"), false => Tr.T("не подходит"), _ => Tr.T("неизвестно") }, v.Model.Title, string.Join("; ", Tr.Text(v.Reasons)), string.Join(", ", Tr.Text(v.Missing)), Price(v.Model[Param.PurchasePrice])], Tr.T("Выбрать"));
    }

    /// <summary>Варианты расстановки в зоне. Выделенный вариант виден на плане.</summary>
    public static LayoutVariant? Layout(Window owner, MainViewModel vm, PlanObject zone)
    {
        var a = InputDialog.Ask(owner, Tr.F($"Расстановка камер: {zone.Name}"), Tr.T("Рассчитать"), (Tr.T("Высота установки камер, м"), "3"), (Tr.T("Нужная доля зоны, %"), "95"), (Tr.T("Не больше камер"), "12"));
        if (a is null) return null;
        if (!NumberConverter.TryParse(a[0], out var height) || height <= 0 || !NumberConverter.TryParse(a[1], out var goal) || goal is <= 0 or > 100 || !int.TryParse(a[2], out var max) || max is < 1 or > 64)
            throw new DomainException(Tr.T("Проверьте условия: высота больше нуля, доля до 100 %, камер от 1 до 64."));
        var state = vm.State;
        var found = new List<LayoutVariant>();
        var skipped = new List<string>();
        try
        {
            Mouse.OverrideCursor = Cursors.Wait;
            var sight = new ZoneSight(state, zone, height);
            foreach (var m in vm.OwnModels.Where(m => m.Type == DeviceType.Camera).Concat(CameraPlanner.Cheapest(vm.Goods.Models)).DistinctBy(m => m.Id))
                try
                {
                    var v = CameraPlanner.Place(state, zone, m, height, goal, max, sight);
                    if (v.Cameras.Count > 0) found.Add(v); else skipped.Add(Tr.F($"{m.Title}: нужная плотность недостижима"));
                }
                catch (DomainException e) { skipped.Add(Tr.Text(e.Message)); }
        }
        finally { Mouse.OverrideCursor = null; }
        if (found.Count == 0) throw new DomainException(Tr.F($"Вариантов нет. {string.Join(" ", skipped.Take(3))}"));
        var ordered = found.OrderBy(v => v.EnoughPercent < goal - 1).ThenBy(v => v.Cameras.Count).ThenBy(v => v.Cost ?? double.MaxValue).ThenByDescending(v => v.EnoughPercent).ToList();
        var chosen = PickDialog.Ask(owner, Tr.T("Варианты расстановки"), Tr.F($"{zone.Name}, {zone.Area:0.##} м², {Tr.Text(Coverage.LevelName(zone.Purpose))}{(zone.Dark ? Tr.T(", без освещения") : "")}. Доли считаются по объединению видимых частей одной и той же зоны. Уже стоящие камеры не учитываются."),
            [(Tr.T("Модель"), 230), (Tr.T("Камер"), 55), (Tr.T("Видно, %"), 70), (Tr.T("С нужной плотностью, %"), 165), (Tr.T("Перекрытие, м²"), 105), (Tr.T("Слепая часть, м²"), 110), (Tr.T("Стоимость, ₸"), 170)], ordered,
            v => [v.Model.Title, $"{v.Cameras.Count}", $"{v.Map.Percent:0.#}", $"{v.EnoughPercent:0.#}", $"{v.Map.Overlap:0.#}", $"{v.Map.Blind:0.#}", v.Cost is { } c ? $"{c:#,0.##}" : Tr.T("нет цены, итог неполный")], Tr.T("Поставить камеры"),
            v => (v.EnoughPercent < goal - 1 ? Tr.F($"Цель {goal:0.#} % не достигнута при {max} камерах. ") : "") + (v.Missing.Count > 0 ? Tr.F($"Не хватает данных: {string.Join(", ", Tr.Text(v.Missing))}. ") : "") + Tr.T("Камеры появятся на плане после подтверждения; каждую можно переставить."),
            v => vm.Editor.Preview(_ => ProjectCommands.AddCameras(state, zone.FloorId, v)), low: true);
        vm.Editor.CancelPreview();
        return chosen;
    }

    /// <summary>Показывает исправления и их последствия. Проект не меняется.</summary>
    public static Fix? Fixing(Window owner, MainViewModel vm, Issue issue, IReadOnlyList<Fix> fixes)
    {
        var s = vm.State;
        int before = EngineeringCheck.Run(s).Count(i => i.Severity == Severity.Critical);
        return PickDialog.Ask(owner, Tr.T("Исправление замечания"), Tr.F($"{Shown.Object(issue)}: {Tr.Text(issue.Reason)}.\nФакт: {Tr.Text(issue.Fact)}. Предел: {Tr.Text(issue.Limit)}."), [(Tr.T("Исправление"), 330), (Tr.T("Что изменится"), 470)], fixes, f => [Tr.Text(f.Title), Tr.Text(f.Effect)], Tr.T("Применить"), f =>
        {
            try
            {
                var after = EngineeringCheck.Run(f.Apply(s));
                var rest = after.Where(i => i.Code == issue.Code && (i.Id == issue.Id || issue.Code == IssueCode.PortDeficit)).ToList();
                return Tr.F($"Критических замечаний: {before} → {after.Count(i => i.Severity == Severity.Critical)}. ") + (rest.Count == 0 ? Tr.T("Это замечание исчезнет.") : Tr.F($"Останется: {Tr.Text(rest[0].Reason)}.")) + Tr.T("\nПроект изменится после нажатия «Применить». Правку можно отменить (Ctrl+Z).");
            }
            catch (DomainException e) { return Tr.F($"Неприменимо: {Tr.Text(e.Message)}"); }
        });
    }
}
