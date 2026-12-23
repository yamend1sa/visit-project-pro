using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using Visit.Application;
using Visit.Core;
using Visit.Infrastructure;

namespace Visit.Desktop;

/// <param name="Choices">Допустимые значения; null — свободный ввод.</param>
/// <param name="Lines">Высота поля в строках.</param>
public sealed record Field(string Label, string Value, string[]? Choices = null, int Lines = 1);

/// <summary>Форма из подписанных полей. Ошибка проверки показывается в окне и не закрывает его.</summary>
public static class FormDialog
{
    public static T? Ask<T>(Window owner, string title, string note, string ok, Field[] fields, Func<string[], T> apply, int width = 460) where T : class
    {
        var grid = new StackPanel();
        var read = new List<Func<string>>();
        FrameworkElement? first = null;
        foreach (var f in fields)
        {
            var row = new DockPanel { Margin = new(0, 0, 0, 7) };
            var label = new TextBlock { Text = f.Label, Width = 200, TextWrapping = TextWrapping.Wrap, VerticalAlignment = f.Lines > 1 ? VerticalAlignment.Top : VerticalAlignment.Center, Margin = new(0, 0, 8, 0) };
            FrameworkElement input;
            if (f.Choices is null)
            {
                var box = new TextBox { Text = f.Value, AcceptsReturn = f.Lines > 1, TextWrapping = f.Lines > 1 ? TextWrapping.Wrap : TextWrapping.NoWrap, Height = f.Lines > 1 ? f.Lines * 19 : double.NaN, VerticalScrollBarVisibility = f.Lines > 1 ? ScrollBarVisibility.Auto : ScrollBarVisibility.Hidden };
                read.Add(() => box.Text.Trim());
                input = box;
            }
            else
            {
                var box = new ComboBox { ItemsSource = f.Choices, SelectedItem = f.Choices.Contains(f.Value) ? f.Value : f.Choices.FirstOrDefault() };
                read.Add(() => (string?)box.SelectedItem ?? "");
                input = box;
            }
            first ??= input;
            row.Children.Add(label);
            row.Children.Add(input);
            grid.Children.Add(row);
        }
        var error = new TextBlock { Foreground = Glyphs.Selected, TextWrapping = TextWrapping.Wrap, Margin = new(0, 2, 0, 8) };
        var panel = new StackPanel { Margin = new(18), Width = width, Children = { new TextBlock { Text = note, TextWrapping = TextWrapping.Wrap, Margin = new(0, 0, 0, note.Length > 0 ? 12 : 0) }, new ScrollViewer { Content = grid, MaxHeight = 520, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }, error } };
        T? result = null;
        var window = InputDialog.Shell(owner, title, panel, ok);
        window.Loaded += (_, _) => first?.Focus();
        window.Closing += (_, e) =>
        {
            if (window.DialogResult != true) return;
            try { result = apply([.. read.Select(r => r())]); }
            catch (DomainException x) { error.Text = Tr.Text(x.Message); e.Cancel = true; }
        };
        window.ShowDialog();
        return result;
    }
}

/// <summary>Окна сметы: импорт прайса, подбор цен, сравнение редакций, условия работ и выпуск документов.</summary>
public static class EstimateDialogs
{
    private static TextBlock Label(string text) => new() { Text = text, VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 6, 0) };
    private static StackPanel Line(params UIElement[] items) { var p = new StackPanel { Orientation = Orientation.Horizontal, Margin = new(0, 0, 0, 8) }; foreach (var i in items) p.Children.Add(i); return p; }
    private static DataGridTextColumn Col(string header, string path, double width, string? format = null) => new() { Header = header, Width = width, Binding = new Binding(path) { Mode = BindingMode.OneWay, StringFormat = format, TargetNullValue = "—" } };
    private static string D(DateOnly? d) => d?.ToString("dd.MM.yyyy") ?? Tr.T("не проверялось");

    /// <summary>Соответствие столбцов и предварительный просмотр. Прайс записывается только после подтверждения.</summary>
    public static IReadOnlyList<SupplierItem>? Import(Window owner, IReadOnlyList<IReadOnlyList<string>> sheet, string file)
    {
        var (header, map) = Pricing.Guess(sheet);
        if (header < 0) header = 0;
        int width = sheet.Count == 0 ? 0 : sheet.Max(r => r.Count);
        var supplier = new TextBox { Width = 190, Margin = new(0, 0, 14, 0) };
        var currency = new ComboBox { ItemsSource = new[] { "KZT", "USD", "EUR", "RUB", "CNY" }, SelectedIndex = 0, Margin = new(0, 0, 14, 0) };
        var date = new TextBox { Text = DateTime.Today.ToString("dd.MM.yyyy"), Width = 90, Margin = new(0, 0, 14, 0) };
        var start = new TextBox { Text = $"{header + 1}", Width = 40 };
        var columns = new WrapPanel { Margin = new(0, 0, 0, 6) };
        var boxes = new Dictionary<PriceField, ComboBox>();
        void Titles()
        {
            List<string> names = [Tr.T("нет"), .. Enumerable.Range(0, width).Select(i => $"{i + 1}. {(header < sheet.Count && i < sheet[header].Count ? sheet[header][i] : "")}")];
            foreach (var (field, box) in boxes) { int at = box.SelectedIndex; box.ItemsSource = names; box.SelectedIndex = at >= 0 ? at : map.TryGetValue(field, out int c) ? c + 1 : 0; }
        }
        foreach (var (field, name, _) in Pricing.Fields)
        {
            var box = new ComboBox { Width = 165, HorizontalAlignment = HorizontalAlignment.Left };
            boxes[field] = box;
            columns.Children.Add(new StackPanel { Width = 175, Margin = new(0, 0, 4, 6), Children = { new TextBlock { Text = name, Margin = new(0, 0, 0, 2) }, box } });
        }
        Titles();
        var grid = new DataGrid { Height = 250, Margin = new(0, 0, 0, 8), Columns = { Col(Tr.T("Строка"), "Number", 60), Col(Tr.T("Результат"), "State", 330), Col(Tr.T("Производитель"), "Item.Brand", 112), Col(Tr.T("Артикул"), "Item.Article", 160), Col(Tr.T("Наименование"), "Item.Name", 172), Col(Tr.T("Опт"), "Item.Wholesale", 62, "0.##"), Col(Tr.T("Дилер"), "Item.Dealer", 62, "0.##"),
            Col(Tr.T("Валюта"), "Item.Currency", 64), Col(Tr.T("Наличие"), "Item.Availability", 84), Col(Tr.T("Дата"), "Item.PriceDate", 86, "dd.MM.yyyy") } };
        Desktop.Titles.Stretch(grid.Columns[1]);
        var text = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new(0, 0, 0, 10), MinHeight = 18 };
        IReadOnlyList<PriceLine>? lines = null;
        void Show()
        {
            lines = null;
            try
            {
                if (!Pricing.TryDate(date.Text, out var day)) throw new DomainException(Tr.T("Укажите дату прайса: 22.12.2026."));
                if (int.TryParse(start.Text, out int row) && row >= 1 && row <= sheet.Count && row - 1 != header) { header = row - 1; Titles(); }
                lines = Pricing.Preview(sheet, header, boxes.Where(b => b.Value.SelectedIndex > 0).ToDictionary(b => b.Key, b => b.Value.SelectedIndex - 1), supplier.Text, (string)currency.SelectedItem, day, file);
                text.Text = Tr.F($"Загрузится строк: {lines.Count(l => l.Item is not null)}, с ошибкой: {lines.Count(l => l.Item is null)}, требуют внимания: {lines.Count(l => l.Warning is not null)}. Цены проекта загрузка не меняет.");
            }
            catch (DomainException e) { text.Text = Tr.Text(e.Message); }
            grid.ItemsSource = lines;
        }
        foreach (var b in boxes.Values.Append(currency)) b.SelectionChanged += (_, _) => { if (b.IsLoaded) Show(); };
        foreach (var b in new[] { supplier, date, start }) b.TextChanged += (_, _) => Show();
        var panel = new StackPanel { Margin = new(18), Width = 1200, Children = { Line(Label(Tr.T("Поставщик")), supplier, Label(Tr.T("Валюта по умолчанию")), currency, Label(Tr.T("Дата прайса")), date, Label(Tr.T("Строка заголовков")), start), columns, grid, text } };
        var window = InputDialog.Shell(owner, Tr.F($"Прайс: {file}"), panel, Tr.T("Загрузить"));
        window.Loaded += (_, _) => { Show(); supplier.Focus(); };
        window.Closing += (_, e) => { if (window.DialogResult == true && (lines is null || lines.All(l => l.Item is null))) e.Cancel = true; };
        return window.ShowDialog() == true ? [.. lines!.Select(l => l.Item).OfType<SupplierItem>()] : null;
    }

    private sealed class MatchRow(PriceMatch m) : System.ComponentModel.INotifyPropertyChanged
    {
        public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
        public PriceMatch M => m;
        public PriceOffer? Offer { get; private set; } = m.Auto;
        public string State => Offer is { } o ? $"{o.Item.Supplier}: {(o.Tenge is { } t ? $"{t:#,0.##} ₸" : Tr.F($"нет курса {o.Item.Currency}"))}{(o.Analog ? Tr.T(", аналог") : "")}" : Tr.Text(M.State);
        public void Choose(PriceOffer? o) { Offer = o; PropertyChanged?.Invoke(this, new(nameof(State))); }
    }

    private sealed record OfferRow(PriceOffer O, PriceBook Book)
    {
        public string Price => O.Item.Currency == Pricing.Tenge ? "" : O.Rate is null ? Tr.F($"нет курса {O.Item.Currency}") : $"{O.Rate.Text}, {O.Rate.Date:dd.MM.yyyy}";
        public string Kind => O.Analog ? Tr.T("аналог") : Tr.T("совпадает");
        public string Checked => D(O.Item.CheckedAt);
        public string History => string.Join("; ", Book.History(O.Item).Skip(1).Take(3).Select(h => $"{h.PriceDate:dd.MM.yy}: {h.Wholesale ?? h.Dealer:0.##}"));
    }

    /// <summary>Предложения поставщиков по позициям сметы. Единственное точное совпадение отмечено заранее, остальное выбирает инженер.</summary>
    public static IReadOnlyList<(PriceTarget Target, PriceOffer Offer)>? Match(Window owner, PriceBook book, IReadOnlyList<PriceTarget> targets)
    {
        var kind = new ComboBox { ItemsSource = new[] { Tr.T("оптовая"), Tr.T("дилерская") }, SelectedIndex = 0 };
        var top = new DataGrid { Height = 210, Margin = new(0, 0, 0, 8), Columns = { Col(Tr.T("Позиция"), "M.Target.Title", 400), Col(Tr.T("Сейчас, ₸"), "M.Target.Current", 95, "#,0.##"), Col(Tr.T("Предложений"), "M.Offers.Count", 90), Col(Tr.T("Будет взято"), "State", 380) } };
        var bottom = new DataGrid { Height = 190, Margin = new(0, 0, 0, 8), Columns = { Col(Tr.T("Поставщик"), "O.Item.Supplier", 110), Col(Tr.T("Производитель"), "O.Item.Brand", 95), Col(Tr.T("Артикул"), "O.Item.Article", 165), Col(Tr.T("Наименование"), "O.Item.Name", 145), Col("", "Kind", 75), Col(Tr.T("Цена"), "O.Price", 70, "0.##"), Col(Tr.T("Валюта"), "O.Item.Currency", 55),
            Col(Tr.T("В тенге"), "O.Tenge", 80, "#,0.##"), Col(Tr.T("Дата цены"), "O.Item.PriceDate", 78, "dd.MM.yyyy"), Col(Tr.T("Наличие"), "O.Item.Availability", 80), Col(Tr.T("Проверено"), "Checked", 90), Col(Tr.T("Курс"), "Price", 170), Col(Tr.T("Прежние цены"), "History", 170) } };
        bool filling = false;
        void Fill() { top.ItemsSource = Pricing.Match(book, targets, kind.SelectedIndex == 1, DateOnly.FromDateTime(DateTime.Today)).OrderByDescending(m => m.Offers.Count > 0).Select(m => new MatchRow(m)).ToList(); top.SelectedIndex = 0; }
        top.SelectionChanged += (_, _) =>
        {
            filling = true;
            bottom.ItemsSource = (top.SelectedItem as MatchRow)?.M.Offers.Select(o => new OfferRow(o, book)).ToList();
            bottom.SelectedIndex = top.SelectedItem is MatchRow { Offer: { } o } r ? Array.IndexOf([.. r.M.Offers], o) : -1;
            filling = false;
        };
        bottom.SelectionChanged += (_, _) => { if (!filling && top.SelectedItem is MatchRow r && bottom.SelectedItem is OfferRow o) r.Choose(o.O); };
        kind.SelectionChanged += (_, _) => { if (kind.IsLoaded) Fill(); };
        var clear = new Button { Content = Tr.T("Не менять эту цену"), Margin = new(14, 0, 0, 0) };
        clear.Click += (_, _) => { bottom.SelectedIndex = -1; (top.SelectedItem as MatchRow)?.Choose(null); };
        var error = new TextBlock { Foreground = Glyphs.Selected, TextWrapping = TextWrapping.Wrap, Margin = new(0, 0, 0, 8) };
        var panel = new StackPanel { Margin = new(18), Width = 1080, Children = { Line(Label(Tr.T("Цена")), kind, clear), top, Label(Tr.T("Предложения для выделенной позиции. Щёлкните нужное:")), bottom, error } };
        var window = InputDialog.Shell(owner, Tr.T("Цены поставщиков"), panel, Tr.T("Перенести в смету"));
        window.Loaded += (_, _) => Fill();
        IReadOnlyList<(PriceTarget, PriceOffer)> chosen = [];
        window.Closing += (_, e) =>
        {
            if (window.DialogResult != true) return;
            chosen = [.. ((IEnumerable<MatchRow>)top.ItemsSource).Where(r => r.Offer is not null).Select(r => (r.M.Target, r.Offer!))];
            if (chosen.FirstOrDefault(c => c.Item2.Tenge is null) is { Item1: { } t }) { error.Text = Tr.F($"«{t.Title}»: нет курса. Введите курс или снимите выбор."); e.Cancel = true; }
            else if (chosen.Count == 0) { error.Text = Tr.T("Ни одна цена не выбрана."); e.Cancel = true; }
        };
        return window.ShowDialog() == true ? chosen : null;
    }

    /// <summary>Строки, которые различаются в двух вариантах или редакциях.</summary>
    public static void Compare(Window owner, MainViewModel vm)
    {
        var names = vm.Editions;
        EstimateResult Of(Guid id) => vm.State.Revisions.TryGetValue(id, out var r) ? r.Result : Estimator.Calculate(vm.State, vm.State.Estimates[id]);
        ComboBox Box(int i) => new() { ItemsSource = names, DisplayMemberPath = "Text", SelectedIndex = i, MinWidth = 330, Margin = new(0, 0, 14, 0) };
        var (a, b) = (Box(names.Count > 1 ? 1 : 0), Box(0));
        var grid = new DataGrid { Height = 330, Margin = new(0, 0, 0, 8), Columns = { new DataGridTextColumn { Header = Tr.T("Система"), Width = 130, Binding = new Binding("System") { Mode = BindingMode.OneWay, Converter = CoreText.Converter } }, Col(Tr.T("Позиция"), "Name", 290), Col(Tr.T("Ед."), "Unit", 40), Col(Tr.T("Было"), "QuantityBefore", 65, "0.##"), Col(Tr.T("Стало"), "QuantityAfter", 65, "0.##"), Col(Tr.T("Цена была"), "PriceBefore", 85, "#,0.##"), Col(Tr.T("Цена стала"), "PriceAfter", 85, "#,0.##"),
            Col(Tr.T("Сумма была"), "AmountBefore", 100, "#,0.00"), Col(Tr.T("Сумма стала"), "AmountAfter", 100, "#,0.00"), Col(Tr.T("Разница"), "Delta", 100, "+#,0.00;−#,0.00;0") } };
        var text = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new(0, 0, 0, 10) };
        void Show()
        {
            if (a.SelectedItem is not Choice<Guid> m || b.SelectedItem is not Choice<Guid> n) return;
            var (x, y) = (Of(m.Value), Of(n.Value));
            grid.ItemsSource = EstimateEditor.Compare(x, y);
            text.Text = Tr.F($"Всего: {Money.Show(x.Finance.Total)} → {Money.Show(y.Finance.Total)}, разница {Money.Show(y.Finance.Total - x.Finance.Total)}. Прибыль: {Money.Show(x.Finance.Profit)} → {Money.Show(y.Finance.Profit)}.")
                + (y.Provided.IsEmpty && x.Provided.IsEmpty ? "" : Tr.F($"\nПредоставляет заказчик: {Given(x)} → {Given(y)}."));
        }
        static string Given(EstimateResult r) => r.Provided.IsEmpty ? Tr.T("ничего") : string.Join(", ", r.Provided.Select(p => $"{p.Name} {p.Quantity:0.##} {p.Unit}"));
        foreach (var box in new[] { a, b }) box.SelectionChanged += (_, _) => { if (box.IsLoaded) Show(); };
        var window = InputDialog.Shell(owner, Tr.T("Сравнение вариантов и редакций"), new StackPanel { Margin = new(18), Width = 1095, Children = { Line(Label(Tr.T("Было")), a, Label(Tr.T("Стало")), b), grid, text } }, Tr.T("Закрыть"));
        window.Loaded += (_, _) => Show();
        window.ShowDialog();
    }

    /// <summary>Условия сложности для выделенного объекта, этажа или всего проекта.</summary>
    public static ProjectState? Conditions(Window owner, MainViewModel vm, EstimateVariant v, string? selected, IReadOnlyList<Guid> elements)
    {
        var s = vm.State;
        var scopes = new List<(string Name, IReadOnlyList<Guid> Ids)>();
        if (elements.Count > 0) scopes.Add((selected!, elements));
        scopes.Add((Tr.F($"Этаж: {s.FloorTitle(vm.FloorId)}"), [vm.FloorId]));
        scopes.Add((Tr.T("Весь проект"), [s.Id]));
        var scope = new ComboBox { ItemsSource = scopes.Select(x => x.Name).ToList(), SelectedIndex = 0, Margin = new(0, 0, 0, 12) };
        var list = new StackPanel();
        var boxes = new List<(IGrouping<string, WorkCondition> Group, ComboBox Box, int Was)>();
        void Fill()
        {
            list.Children.Clear();
            boxes.Clear();
            var ids = scopes[scope.SelectedIndex].Ids;
            foreach (var g in v.Conditions.GroupBy(c => c.Group))
            {
                // Отметка показана, если она одинакова у всех выделенных участков.
                var rules = g.ToList();
                var common = rules.FindIndex(c => ids.All(id => s.Marks.Values.Any(m => m.ElementId == id && m.ConditionId == c.Id)));
                var box = new ComboBox { ItemsSource = new[] { Tr.T("не указано") }.Concat(rules.Select(c => $"{c.Name} × {c.Factor:0.###}")).ToList(), SelectedIndex = common + 1, Width = 260 };
                boxes.Add((g, box, common + 1));
                list.Children.Add(Line(new TextBlock { Text = g.Key, Width = 150, VerticalAlignment = VerticalAlignment.Center }, box));
            }
        }
        scope.SelectionChanged += (_, _) => Fill();
        Fill();
        var note = new TextBlock { Text = Tr.T("Отметка на объекте важнее отметки этажа, та — отметки проекта. Высота без отметки берётся из проекта. Из одной группы действует одно условие."), TextWrapping = TextWrapping.Wrap, Margin = new(0, 0, 0, 12), Foreground = Theme.Get("Muted") };
        var window = InputDialog.Shell(owner, Tr.T("Условия работ"), new StackPanel { Margin = new(18), Width = 430, Children = { scope, note, list } }, Tr.T("Применить"));
        if (window.ShowDialog() != true) return null;
        var target = scopes[scope.SelectedIndex].Ids;
        foreach (var (g, box, was) in boxes.Where(b => b.Box.SelectedIndex != b.Was))
        {
            var rules = g.ToList();
            if (box.SelectedIndex > 0) s = EstimateEditor.Mark(s, target, rules[box.SelectedIndex - 1], true, v.Conditions);
            else foreach (var c in rules) s = EstimateEditor.Mark(s, target, c, false, v.Conditions);
        }
        return s;
    }

    public sealed record ReleaseChoice(int Document, IReadOnlyList<ReportFormat> Formats, string? System, bool Each);

    /// <summary>Что выпустить и в каких форматах.</summary>
    public static ReleaseChoice? Release(Window owner, EstimateResult r, int document, string note)
    {
        var kind = new ComboBox { ItemsSource = new[] { Tr.T("Коммерческое предложение для заказчика"), Tr.T("Внутренняя смета"), Tr.T("Сравнение вариантов для заказчика") }, SelectedIndex = document, Margin = new(0, 0, 0, 10) };
        var system = new ComboBox { ItemsSource = new[] { Tr.T("Весь объект"), Tr.T("Свод и каждая система отдельно") }.Concat(r.Systems.Select(x => x.System)).ToList(), SelectedIndex = 0, Margin = new(0, 0, 0, 10) };
        var boxes = Enum.GetValues<ReportFormat>().Select(f => (f, Box: new CheckBox { Content = f switch { ReportFormat.Xlsx => "Excel (XLSX)", ReportFormat.Docx => "Word (DOCX)", _ => "PDF" }, IsChecked = true, Margin = new(0, 0, 16, 0) })).ToList();
        kind.SelectionChanged += (_, _) => system.IsEnabled = kind.SelectedIndex == 0;
        system.IsEnabled = document == 0;
        var formats = Line([.. boxes.Select(b => b.Box)]);
        var panel = new StackPanel { Margin = new(18), Width = 430, Children = { new TextBlock { Text = note + SetDialog.RussianOnly, TextWrapping = TextWrapping.Wrap, Margin = new(0, 0, 0, 12) }, kind, system, formats } };
        var window = InputDialog.Shell(owner, Tr.T("Выпуск документов"), panel, Tr.T("Выбрать папку…"));
        window.Closing += (_, e) => { if (window.DialogResult == true && boxes.All(b => b.Box.IsChecked != true)) e.Cancel = true; };
        return window.ShowDialog() == true ? new(kind.SelectedIndex, [.. boxes.Where(b => b.Box.IsChecked == true).Select(b => b.f)], kind.SelectedIndex == 0 && system.SelectedIndex > 1 ? r.Systems[system.SelectedIndex - 2].System : null, kind.SelectedIndex == 0 && system.SelectedIndex == 1) : null;
    }
}
