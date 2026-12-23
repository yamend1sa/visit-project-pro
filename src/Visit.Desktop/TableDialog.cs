using System.Collections.Immutable;
using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using Visit.Application;
using Visit.Core;
using Visit.Infrastructure;

namespace Visit.Desktop;

/// <param name="Choices">Допустимые значения; null — свободный ввод.</param>
public sealed record Column(string Header, double Width, string[]? Choices = null, bool ReadOnly = false);

public sealed class EditRow(Guid? id, string[] cells)
{
    public Guid? Id => id;
    public string[] Cells => cells;
}

/// <summary>Правка справочника таблицей. Изменения попадают в проект одной операцией после проверки всех строк.</summary>
public static partial class TableDialog
{
    /// <param name="blank">Значения новой строки; null — состав строк не меняется.</param>
    /// <param name="apply">Разбирает строки и меняет проект. DomainException оставляет окно открытым.</param>
    /// <returns>Результат apply либо null при отмене.</returns>
    public static T? Ask<T>(Window owner, string title, string note, Column[] columns, IEnumerable<EditRow> rows, string[]? blank, Func<IReadOnlyList<EditRow>, T> apply) where T : class
    {
        columns = [.. columns.Select(c => c with { Width = Ui.Fit(c.Header, c.Width) })];
        var items = new ObservableCollection<EditRow>(rows);
        // Столбец расширяется под свои тексты, пока окно помещается на экран ноутбука.
        double spare = 1200 - columns.Sum(c => c.Width);
        for (int i = 0; i < columns.Length && spare > 0; i++)
        {
            double extra = Math.Min(spare, items.Select(r => r.Cells[i]).OrderByDescending(x => x.Length).Take(5).Select(x => Math.Min(380, Ui.Fit(x, 0))).DefaultIfEmpty().Max() - columns[i].Width);
            if (extra <= 0) continue;
            columns[i] = columns[i] with { Width = columns[i].Width + extra };
            spare -= extra;
        }
        var grid = new DataGrid { ItemsSource = items, IsReadOnly = false, CanUserAddRows = false, CanUserDeleteRows = false, CanUserSortColumns = false, SelectionUnit = DataGridSelectionUnit.FullRow, Height = 380, Margin = new Thickness(0, 10, 0, 8) };
        for (int i = 0; i < columns.Length; i++)
        {
            var c = columns[i];
            var binding = new Binding($"Cells[{i}]") { UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged };
            grid.Columns.Add(c.Choices is null ? new DataGridTextColumn { Header = c.Header, Width = c.Width, Binding = binding, IsReadOnly = c.ReadOnly }
                : new DataGridComboBoxColumn { Header = c.Header, Width = c.Width, ItemsSource = c.Choices, SelectedItemBinding = binding, EditingElementStyle = new Style(typeof(ComboBox), (Style)System.Windows.Application.Current.FindResource(typeof(ComboBox))) });
        }
        if (grid.Columns[^1] is DataGridTextColumn last) Titles.Stretch(last);
        var add = new Button { Content = Tr.T("Добавить строку") };
        add.Click += (_, _) => { var r = new EditRow(null, [.. blank!]); items.Add(r); grid.SelectedItem = r; grid.ScrollIntoView(r); };
        var remove = new Button { Content = Tr.T("Удалить строку") };
        remove.Click += (_, _) => { grid.CommitEdit(DataGridEditingUnit.Row, true); if (grid.SelectedItem is EditRow r) items.Remove(r); };
        var error = new TextBlock { Foreground = Glyphs.Selected, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) };
        var panel = new StackPanel
        {
            Margin = new Thickness(18), Width = columns.Sum(c => c.Width) + 40,
            Children = { new TextBlock { Text = note, TextWrapping = TextWrapping.Wrap }, grid, new StackPanel { Orientation = Orientation.Horizontal, Children = { add, remove }, Margin = new Thickness(0, 0, 0, 8), Visibility = blank is null ? Visibility.Collapsed : Visibility.Visible }, error },
        };
        T? result = null;
        var window = InputDialog.Shell(owner, title, panel, Tr.T("Применить"));
        window.Closing += (_, e) =>
        {
            if (window.DialogResult != true) return;
            grid.CommitEdit(DataGridEditingUnit.Row, true);
            try { result = apply(items); }
            catch (DomainException x) { error.Text = Tr.Text(x.Message); e.Cancel = true; }
        };
        window.ShowDialog();
        return result;
    }

    // ---------- Справочники ----------

    private static string F(double? v) => v?.ToString("0.###") ?? "";

    private static double Need(EditRow r, int i, string what, double min = double.Epsilon) =>
        NumberConverter.TryParse(r.Cells[i], out var v) && v >= min ? v : throw new DomainException(Tr.F($"«{r.Cells[0]}»: {what} — нужно {(min > 0 ? Tr.T("положительное") : Tr.T("неотрицательное"))} число."));

    private static double? Optional(EditRow r, int i, string what) => string.IsNullOrWhiteSpace(r.Cells[i]) ? null : Need(r, i, what, 0);

    private static string Name(EditRow r, HashSet<string> used)
    {
        string n = r.Cells[0].Trim();
        if (n.Length == 0) throw new DomainException(Tr.T("У каждой строки должно быть название."));
        return used.Add(n) ? n : throw new DomainException(Tr.F($"Название «{n}» повторяется."));
    }

    private static readonly Dictionary<string, CableMedium> Media = new() { [Tr.T("витая пара")] = CableMedium.Twisted, [Tr.T("оптика")] = CableMedium.Fiber, [Tr.T("коаксиал")] = CableMedium.Coax, [Tr.T("другое")] = CableMedium.Other };

    public static ProjectState? Cables(Window owner, ProjectState s) => Ask(owner, Tr.T("Типы кабеля"),
        Tr.T("Сечение — площадь по наружному диаметру, нужна для проверки лотков. Начальные значения типовые: уточните по паспорту кабеля."),
        [new(Tr.T("Кабель"), 170), new(Tr.T("Предел длины, м"), 110), new(Tr.T("Источник предела"), 190), new(Tr.T("Свой запас, %"), 95), new(Tr.T("Сечение, мм²"), 95), new(Tr.T("Цена, ₸/м"), 90), new(Tr.T("Среда"), 110, [.. Media.Keys])],
        s.CableTypes.Values.OrderBy(c => c.Order).Select(c => new EditRow(c.Id, [c.Name, F(c.MaxLength), c.LimitSource ?? "", F(c.Percent), F(c.Area), F(c.Price), Media.First(m => m.Value == c.Medium).Key])),
        ["", "", "", "", "", "", Tr.T("витая пара")], rows =>
        {
            var used = new HashSet<string>();
            var next = rows.Select((r, i) => new CableType(r.Id ?? Guid.NewGuid(), Name(r, used), Optional(r, 1, Tr.T("предел длины")), r.Cells[2].Trim() is { Length: > 0 } t ? t : null, Optional(r, 3, Tr.T("запас")), i + 1)
                { Area = Optional(r, 4, Tr.T("сечение")) is { } a ? a > 0 ? a : throw new DomainException(Tr.F($"«{r.Cells[0]}»: сечение должно быть больше нуля.")) : null, Price = Optional(r, 5, Tr.T("цена")), Medium = Media[r.Cells[6]] }).ToImmutableDictionary(c => c.Id);
            if (next.IsEmpty) throw new DomainException(Tr.T("Нужен хотя бы один тип кабеля."));
            if (s.Lines.Values.FirstOrDefault(l => !next.ContainsKey(l.CableTypeId)) is { } line) throw new DomainException(Tr.F($"Кабель «{s.CableTypes[line.CableTypeId].Name}» используется в линии {line.Name}. Сначала смените тип у линии."));
            return s with { CableTypes = next, Stock = s.Stock.RemoveRange(s.Stock.Values.Where(k => k.CableTypeId is { } c && !next.ContainsKey(c)).Select(k => k.Id)) };
        });

    public static ProjectState? Trays(Window owner, ProjectState s)
    {
        var kinds = Enum.GetValues<TrayKind>().ToDictionary(x => Tr.Text(TrayType.KindName(x)));
        return Ask(owner, Tr.T("Лотки, каналы и трубы"), Tr.T("Предел заполнения, шаг креплений и полезное сечение — типовые начальные значения. Уточните их по паспорту изделия и нормам вашего проекта."),
            [new(Tr.T("Название"), 160), new(Tr.T("Вид"), 120, [.. kinds.Keys]), new(Tr.T("Сечение, мм²"), 95), new(Tr.T("Предел, %"), 80), new(Tr.T("Шаг крепл., м"), 95), new(Tr.T("Длина изделия, м"), 115), new(Tr.T("Цена, ₸/м"), 90)],
            s.TrayTypes.Values.OrderBy(t => t.Order).Select(t => new EditRow(t.Id, [t.Name, Tr.Text(TrayType.KindName(t.Kind)), F(t.Section), F(t.FillLimit), F(t.SupportStep), F(t.PieceLength), F(t.Price)])),
            ["", Tr.T("Лоток"), "", "40", "1,5", "3", ""], rows =>
            {
                var used = new HashSet<string>();
                var next = rows.Select((r, i) => new TrayType(r.Id ?? Guid.NewGuid(), Name(r, used), kinds[r.Cells[1]], Need(r, 2, Tr.T("сечение")),
                    Need(r, 3, Tr.T("предел")) is var p && p <= 100 ? p : throw new DomainException(Tr.F($"«{r.Cells[0]}»: предел не больше 100 %.")), Need(r, 4, Tr.T("шаг"), 0.01), Need(r, 5, Tr.T("длина изделия"), 0.01), Optional(r, 6, Tr.T("цена")), i + 1)).ToImmutableDictionary(t => t.Id);
                if (s.Segments.Values.FirstOrDefault(x => x.TrayTypeId is { } t && !next.ContainsKey(t)) is { } x) throw new DomainException(Tr.F($"«{s.TrayTypes[x.TrayTypeId!.Value].Name}» используется на плане. Сначала смените тип у участков."));
                return s with { TrayTypes = next };
            });
    }

    public static ProjectState? Norms(Window owner, ProjectState s)
    {
        var bases = Enum.GetValues<NormBasis>().ToDictionary(x => Tr.Text(MaterialNorm.BasisName(x)));
        var devices = Enum.GetValues<DeviceType>().ToDictionary(x => Tr.Text(ProjectCommands.TypeName(x)));
        return Ask(owner, Tr.T("Нормы расхода"), Tr.T("Количество = основание × норма, с округлением вверх. Норма 0 отключает позицию. Столбец «Устройство» действует только для основания «устройство»."),
            [new(Tr.T("Материал"), 230), new(Tr.T("Ед."), 50), new(Tr.T("Основание"), 130, [.. bases.Keys]), new(Tr.T("Норма"), 70), new(Tr.T("Устройство"), 150, [Tr.T("любое"), .. devices.Keys]), new(Tr.T("Источник"), 230)],
            s.Norms.Values.OrderBy(n => n.Order).Select(n => new EditRow(n.Id, [n.Name, n.Unit, Tr.Text(MaterialNorm.BasisName(n.Basis)), F(n.Rate), n.Device is { } d ? Tr.Text(ProjectCommands.TypeName(d)) : Tr.T("любое"), n.Source])),
            ["", "шт", Tr.T("линия"), "1", Tr.T("любое"), ""], rows =>
            {
                var used = new HashSet<string>();
                return s with { Norms = rows.Select((r, i) => new MaterialNorm(r.Id ?? Guid.NewGuid(), Name(r, used), r.Cells[1].Trim(), bases[r.Cells[2]], Need(r, 3, Tr.T("норма"), 0),
                    devices.TryGetValue(r.Cells[4], out var d) ? d : null, r.Cells[5].Trim(), i + 1)).ToImmutableDictionary(n => n.Id) };
            });
    }

    public static ProjectState? Stock(Window owner, ProjectState s)
    {
        var cables = s.CableTypes.Values.OrderBy(c => c.Order).ToDictionary(c => c.Name);
        return Ask(owner, Tr.T("Бухты и отрезки проекта"), Tr.T("Отрезки действуют только в этом проекте. Отрезок заказчика не закупается и ему не выставляется. Пустое количество бухт — без ограничения. Чтобы запретить размер, удалите строку."),
            [new(Tr.T("Источник"), 130, [Tr.T("новая бухта"), Tr.T("свой отрезок"), Tr.T("отрезок заказчика")]), new(Tr.T("Кабель"), 180, [Tr.T("любой"), .. cables.Keys]), new(Tr.T("Длина, м"), 90), new(Tr.T("Количество"), 90), new(Tr.T("Примечание"), 200)],
            s.Stock.Values.OrderByDescending(k => k.IsNew).ThenBy(k => k.Length).Select(k => new EditRow(k.Id, [k.IsNew ? Tr.T("новая бухта") : k.Customer ? Tr.T("отрезок заказчика") : Tr.T("свой отрезок"), k.CableTypeId is { } c ? s.CableTypes[c].Name : Tr.T("любой"), F(k.Length), k.Quantity?.ToString() ?? "", k.Note])),
            [Tr.T("свой отрезок"), Tr.T("любой"), "", "1", ""], rows => s with
            {
                Stock = rows.Select(r =>
                {
                    bool own = r.Cells[0] != Tr.T("новая бухта");
                    if (own && r.Cells[1] == Tr.T("любой")) throw new DomainException(Tr.T("Для отрезка укажите тип кабеля."));
                    double? n = Optional(r, 3, Tr.T("количество"));
                    if (n is { } q && (q != Math.Floor(q) || q > 100000)) throw new DomainException(Tr.T("Количество — целое число."));
                    return new CableStock(r.Id ?? Guid.NewGuid(), !own, cables.TryGetValue(r.Cells[1], out var c) ? c.Id : null, Need(r, 2, Tr.T("длина"), 0.01), own ? (int)(n ?? 1) : (int?)n, r.Cells[4].Trim()) { Customer = r.Cells[0] == Tr.T("отрезок заказчика") };
                }).ToImmutableDictionary(k => k.Id),
            });
    }
}

/// <summary>Выбор варианта автоматической трассы. Выделенный вариант сразу виден на плане.</summary>
public static class RouteDialog
{
    private sealed record Row(RouteVariant V)
    {
        public string Mode => Tr.Text(AutoRoute.ModeName(V.Mode));
        public string Notes => string.Join(" ", Tr.Text(V.Notes));
    }

    public static RouteVariant? Ask(Window owner, MainViewModel vm, Guid from, Guid to)
    {
        var state = vm.State;
        RouteSearch Find(Guid tray) => AutoRoute.Find(state, from, to, vm.CableTypeId, vm.RouteHeight, tray == default ? null : tray);
        var found = Find(vm.TrayTypeId);
        if (found.Variants.Count == 0)
        {
            vm.Conflicts = found.Obstacles.Select(o => o.Id).ToHashSet();
            if (found.Obstacles.Count > 0) vm.FloorId = found.Obstacles[0].FloorId;
            vm.Selection = default;
            Message.Tell(owner, Tr.T("Автотрасса"), Tr.F($"Допустимого пути нет. Мешают: {string.Join(", ", found.Obstacles.Select(o => $"«{o.Name}»"))}.\n\nОни выделены на плане красным. Если кабель там разрешён, начертите проход (инструмент «Проход») и повторите построение. Линия не создана."), true);
            return null;
        }
        vm.Conflicts = new HashSet<Guid>();

        var grid = new DataGrid { Height = 150, Margin = new Thickness(0, 10, 0, 8) };
        void Col(string header, string path, double width, string? format = null) =>
            grid.Columns.Add(new DataGridTextColumn { Header = header, Width = width, Binding = new Binding(path) { Mode = BindingMode.OneWay, StringFormat = format } });
        Col(Tr.T("Режим"), "Mode", 180); Col(Tr.T("Длина, м"), "V.Length", 75, "0.##"); Col(Tr.T("Новая трасса, м"), "V.NewLength", 115, "0.##"); Col(Tr.T("Цена, ₸"), "V.Cost", 85, "#,0.##");
        Col(Tr.T("Стен"), "V.Walls", 45); Col(Tr.T("Перекрытий"), "V.Slabs", 95); Col(Tr.T("Примечание"), "Notes", 390);
        var prices = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = Theme.Get("Muted"), Margin = new Thickness(0, 0, 0, 10) };
        var trays = new ComboBox { ItemsSource = vm.TrayTypes, SelectedValuePath = "Value", DisplayMemberPath = "Text", SelectedValue = vm.TrayTypeId, MinWidth = 170 };
        void Fill()
        {
            grid.ItemsSource = found.Variants.Select(v => new Row(v)).ToList();
            prices.Text = Tr.Text(found.Prices);
            grid.SelectedIndex = 0;
            grid.Focus();
        }
        grid.SelectionChanged += (_, _) =>
        {
            if (grid.SelectedItem is not Row r) return;
            vm.Editor.Preview(_ => r.V.State);
            vm.Selection = new(SelectionKind.Line, r.V.LineId);
        };
        trays.SelectionChanged += (_, _) => { if (trays.SelectedValue is Guid t) { found = Find(t); Fill(); } };
        var panel = new StackPanel
        {
            Margin = new Thickness(18), Width = 1015,
            Children =
            {
                new StackPanel { Orientation = Orientation.Horizontal, Children = { new TextBlock { Text = Tr.F($"{state.Devices[from].Name} → {state.Devices[to].Name}.   Новые участки: "), VerticalAlignment = VerticalAlignment.Center }, trays } },
                grid, prices,
            },
        };
        var window = InputDialog.Shell(owner, Tr.T("Варианты трассы"), panel, Tr.T("Построить"));
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Loaded += (_, _) =>
        {
            // Окно ставится внизу, чтобы не закрывать план.
            var at = owner.PointToScreen(new Point(0, 0));
            window.Left = Math.Max(0, at.X + (owner.ActualWidth - window.ActualWidth) / 2);
            window.Top = Math.Max(0, at.Y + owner.ActualHeight - window.ActualHeight - 60);
            Fill();
        };
        var chosen = window.ShowDialog() == true && grid.SelectedItem is Row x ? x.V : null;
        vm.Editor.CancelPreview();
        return chosen;
    }
}

public static class CadDialog
{
    /// <summary>Показывает размеры, слои и потери до импорта. Возвращает null, если импорт отменён.</summary>
    public static CadDrawing? Ask(Window owner, byte[] data, string fileName)
    {
        var d = CadImport.Read(data);
        (string Name, double K)[] units = [(Tr.T("миллиметры"), 0.001), (Tr.T("сантиметры"), 0.01), (Tr.T("метры"), 1), (Tr.T("дюймы"), 0.0254), (Tr.T("футы"), 0.3048)];
        var box = new ComboBox { ItemsSource = units.Select(u => u.Name).ToList(), SelectedIndex = Math.Max(0, Array.FindIndex(units, u => u.K == d.MetersPerUnit)), MinWidth = 130 };
        var size = new TextBlock { Margin = new Thickness(0, 6, 0, 10), TextWrapping = TextWrapping.Wrap };
        void Show() => size.Text = Tr.F($"Размер чертежа: {d.Width:0.###} × {d.Height:0.###} м. Единицы: {Tr.Text(d.UnitsNote)}.");
        box.SelectionChanged += (_, _) => { d = CadImport.Read(data, units[box.SelectedIndex].K); Show(); };
        Show();
        UIElement List(string title, IEnumerable<string> lines, bool warn) => new StackPanel
        {
            Children =
            {
                new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 4, 0, 4), Foreground = warn ? Glyphs.Error : Glyphs.Ink, TextWrapping = TextWrapping.Wrap },
                new ListBox { ItemsSource = lines.ToList(), Height = 110, Margin = new Thickness(0, 0, 0, 8) },
            },
        };
        var panel = new StackPanel
        {
            Margin = new Thickness(18), Width = 520,
            Children =
            {
                new TextBlock { Text = fileName, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) },
                new StackPanel { Orientation = Orientation.Horizontal, Children = { new TextBlock { Text = Tr.T("Единицы чертежа  "), VerticalAlignment = VerticalAlignment.Center }, box } },
                size,
                List(Tr.F($"Будет импортировано: линий {d.Paths.Count}, подписей {d.Texts.Count}, слоёв {d.Layers.Count}"), d.Layers.Select(l => $"{l.Name} — {l.Count}"), false),
                d.Losses.Count == 0 ? new TextBlock { Text = Tr.T("Потерь нет."), Margin = new Thickness(0, 4, 0, 12) } : List(Tr.T("Не попадёт на план"), d.Losses.Select(l => $"{Tr.Text(l.What)} — {l.Count}"), true),
                new TextBlock { Text = Tr.T("Чертёж станет подложкой. Стены, двери и окна программа найдёт и предложит. В расчёт они войдут, когда вы их добавите. Помещения отметьте сами."), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12) },
            },
        };
        return InputDialog.Shell(owner, Tr.T("Импорт чертежа"), panel, Tr.T("Импортировать")).ShowDialog() == true ? d : null;
    }
}
