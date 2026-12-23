using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Visit.Application;
using Visit.Application.Assist;
using Visit.Core;

namespace Visit.Desktop;

/// <summary>
/// Проверка предложений на черновике. Черновик — отдельная копия в памяти: план и модель показывают её,
/// а проект меняется только после кнопки «Записать принятые» и одной правкой.
/// </summary>
public sealed class ReviewWindow : Window
{
    private sealed class Row(Suggestion item) : INotifyPropertyChanged
    {
        private Suggestion _item = item;
        public event PropertyChangedEventHandler? PropertyChanged;
        public Suggestion Item { get => _item; set { _item = value; PropertyChanged?.Invoke(this, new(null)); } }
        public string? Problem { get; set; }
        public string Mark => _item.Verdict switch { Verdict.Accepted => Tr.T("принято"), Verdict.Rejected => Tr.T("отклонено"), _ => Tr.T("ждёт") };
        public string Title => Shown.Title(_item) + (_item.Corrected ? Tr.T(" (исправлено)") : "");
        public string By => _item.Origin == Origin.Model ? Tr.T("модель") : Tr.T("правила");
        public string Why => Problem is { } p ? Tr.F($"Не подходит: {Tr.Text(p)} {Tr.Text(_item.Why)}") : Tr.Text(_item.Why);
    }

    private readonly ProjectState _base;
    private readonly SuggestionSet _set;
    private readonly List<Row> _rows;
    private readonly MainViewModel _draft = new();
    private readonly PlanView _plan = new();
    private readonly SceneArea _scene = new();
    private readonly DataGrid _grid;
    private readonly StackPanel _fields = new();
    private readonly TextBlock _count = new() { VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap }, _message = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(10, 6, 10, 6) };
    private readonly Button _write;
    private readonly IReadOnlyList<EquipmentModel> _models;
    private bool _building;

    private ReviewWindow(Window owner, MainViewModel vm, SuggestionSet set)
    {
        (_base, _set, _models) = (vm.State, set, vm.AllModels);
        _rows = [.. set.Items.Select(i => new Row(i))];
        Title = Tr.F($"{Tr.Text(set.Title)} — проверка черновика");
        Owner = owner;
        (Width, Height, MinWidth, MinHeight) = (Math.Min(1240, SystemParameters.WorkArea.Width - 40), Math.Min(800, SystemParameters.WorkArea.Height - 40), 900, 560);
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        (FontFamily, FontSize) = (new("Segoe UI"), 13);
        Background = Brush("Panel");

        _draft.Confirm = _ => false;
        _draft.LightScene = vm.LightScene;
        _draft.ShowUnderlay = vm.ShowUnderlay;
        _plan.Bind(_draft);
        _scene.Bind(_draft);

        _grid = new DataGrid { SelectionMode = DataGridSelectionMode.Extended, RowHeight = double.NaN, Margin = new Thickness(0, 6, 0, 6) };
        void Column(string header, string path, double width) => _grid.Columns.Add(new DataGridTextColumn
        {
            Header = header, Width = width, Binding = new Binding(path) { Mode = BindingMode.OneWay },
            ElementStyle = new Style(typeof(TextBlock)) { Setters = { new Setter(TextBlock.TextWrappingProperty, TextWrapping.Wrap), new Setter(MarginProperty, new Thickness(2, 3, 2, 3)) } },
        });
        Column(Tr.T("Решение"), nameof(Row.Mark), 74);
        Column(Tr.T("Предложение"), nameof(Row.Title), 145);
        Column(Tr.T("Источник"), nameof(Row.By), 70);
        Column(Tr.T("Основание"), nameof(Row.Why), 160);
        _grid.ItemsSource = _rows;
        _grid.SelectionChanged += (_, _) => Follow();
        _grid.PreviewKeyDown += (_, e) => { if (e.Key == Key.Delete) { Decide(Verdict.Rejected); e.Handled = true; } };

        var kinds = _rows.Select(r => Group(r.Item)).Distinct().ToList();
        var filter = new ComboBox { ItemsSource = kinds.Prepend(Tr.T("Все предложения")), SelectedIndex = 0, MinWidth = 190, HorizontalAlignment = HorizontalAlignment.Left };
        filter.SelectionChanged += (_, _) =>
        {
            string kind = (string)filter.SelectedItem;
            CollectionViewSource.GetDefaultView(_rows).Filter = filter.SelectedIndex == 0 ? null : o => Group(((Row)o).Item) == kind;
        };

        Button Make(string text, Action click, string tip) { var b = new Button { Content = text, Margin = new Thickness(0, 0, 6, 6), ToolTip = tip }; b.Click += (_, _) => click(); return b; }
        var decide = new WrapPanel
        {
            Children =
            {
                Make(Tr.T("Принять выделенные"), () => Decide(Verdict.Accepted), Tr.T("Можно выделить несколько строк с Shift или Ctrl")), Make(Tr.T("Отклонить выделенные"), () => Decide(Verdict.Rejected), "Delete"),
                Make(Tr.T("Принять показанные без решения"), () => { foreach (Row r in CollectionViewSource.GetDefaultView(_rows)) if (r.Item.Verdict == Verdict.Pending) r.Item = r.Item with { Verdict = Verdict.Accepted }; Rebuild(); }, Tr.T("Сначала просмотрите их на плане и в модели")),
            },
        };
        var notes = new TextBlock { Text = string.Join("\n", Tr.Text(set.Notes)), TextWrapping = TextWrapping.Wrap, Foreground = Brush("Muted") };
        var left = new DockPanel { Margin = new Thickness(12) };
        void Dock(UIElement e, Dock at) { DockPanel.SetDock(e, at); left.Children.Add(e); }
        Dock(filter, System.Windows.Controls.Dock.Top);
        if (set.Notes.Length > 0) Dock(new Expander { Header = Tr.F($"Не распознано и требует внимания: {set.Notes.Length}"), IsExpanded = set.Notes.Length <= 3, Content = new ScrollViewer { Content = notes, MaxHeight = 110, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }, Margin = new Thickness(0, 6, 0, 0) }, System.Windows.Controls.Dock.Top);
        Dock(new Border { Child = _fields, MinHeight = 96, BorderBrush = Brush("Border"), BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(0, 8, 0, 0) }, System.Windows.Controls.Dock.Bottom);
        Dock(decide, System.Windows.Controls.Dock.Bottom);
        left.Children.Add(_grid);

        RadioButton View(string text, CenterView view, bool on)
        {
            var b = new RadioButton { Content = text, IsChecked = on, Style = (Style)FindResource("Tool"), GroupName = "draft" };
            b.Checked += (_, _) => { _draft.View = view; (_plan.Visibility, _scene.Visibility) = view == CenterView.Plan ? (Visibility.Visible, Visibility.Collapsed) : (Visibility.Collapsed, Visibility.Visible); };
            return b;
        }
        var floors = new ComboBox { MinWidth = 120, DisplayMemberPath = "Text", SelectedValuePath = "Value", DataContext = _draft, Margin = new Thickness(12, 0, 0, 0) };
        floors.SetBinding(ItemsControl.ItemsSourceProperty, nameof(MainViewModel.Floors));
        floors.SetBinding(System.Windows.Controls.Primitives.Selector.SelectedValueProperty, new Binding(nameof(MainViewModel.FloorId)) { Mode = BindingMode.TwoWay });
        var fit = new Button { Content = Tr.T("Показать целиком"), Margin = new Thickness(12, 0, 0, 0) };
        fit.Click += (_, _) => { if (_draft.IsPlan) _plan.Fit(); else _scene.Fit(); };
        var bar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(8, 6, 8, 6), Children = { View(Tr.T("План черновика"), CenterView.Plan, true), View(Tr.T("Черновик 3D"), CenterView.Model, false), floors, fit } };
        _scene.Visibility = Visibility.Collapsed;
        var right = new DockPanel();
        DockPanel.SetDock(bar, System.Windows.Controls.Dock.Top);
        DockPanel.SetDock(_message, System.Windows.Controls.Dock.Bottom);
        right.Children.Add(bar);
        right.Children.Add(_message);
        right.Children.Add(new Grid { Background = Theme.Get("Surface"), Children = { _plan, _scene } });

        _write = new Button { MinWidth = 150 };
        _write.Click += (_, _) => Finish();
        var cancel = new Button { Content = Tr.T("Закрыть без записи"), IsCancel = true, Margin = new Thickness(6, 0, 0, 0) };
        var bottom = new DockPanel { Margin = new Thickness(12, 8, 12, 10) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Children = { _write, cancel } };
        DockPanel.SetDock(buttons, System.Windows.Controls.Dock.Right);
        bottom.Children.Add(buttons);
        bottom.Children.Add(_count);

        var root = new Grid { ColumnDefinitions = { new() { Width = new GridLength(500), MinWidth = 380 }, new() { Width = GridLength.Auto }, new() { MinWidth = 300 } }, RowDefinitions = { new(), new() { Height = GridLength.Auto } } };
        void Put(UIElement e, int column, int row, int span = 1) { Grid.SetColumn(e, column); Grid.SetRow(e, row); Grid.SetColumnSpan(e, span); root.Children.Add(e); }
        Put(left, 0, 0);
        Put(new GridSplitter { Width = 5, HorizontalAlignment = HorizontalAlignment.Center, Background = Brush("Border") }, 1, 0);
        Put(right, 2, 0);
        Put(new Border { Child = bottom, Background = Theme.Get("Surface"), BorderBrush = Brush("Border"), BorderThickness = new Thickness(0, 1, 0, 0) }, 0, 1, 3);
        Content = root;

        var floor = set.Items.Select(FloorOf).FirstOrDefault(f => f is not null) ?? vm.FloorId;
        Rebuild(floor);
        _draft.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(MainViewModel.Selection) && !_building) Pick(_draft.Selection.Id); };
        Loaded += (_, _) => { _plan.Fit(); _grid.Focus(); };
        // Сцена и движок просмотра освобождаются вместе с окном.
        Closed += (_, _) => _draft.View = CenterView.Plan;
    }

    /// <summary>Набор с решениями инженера или null, если окно закрыто без записи.</summary>
    public static SuggestionSet? Ask(Window owner, MainViewModel vm, SuggestionSet set)
    {
        var w = new ReviewWindow(owner, vm, set);
        return w.ShowDialog() == true ? w.Decided : null;
    }

    private SuggestionSet Decided => _set with { Items = [.. _rows.Select(r => r.Item)] };
    private static Brush Brush(string key) => Theme.Get(key);

    private static string Group(Suggestion s) => s switch
    {
        ScaleSuggestion or CheckSuggestion => Tr.T("Размеры и масштаб"), ObjectSuggestion o => Tr.Text(PlanObject.KindName(o.Kind)), DeviceSuggestion d => Tr.Text(EquipmentEditor.TypeName(d.Type)), _ => Tr.T("Правки проекта"),
    };

    private static Guid? FloorOf(Suggestion s) => s switch
    {
        ScaleSuggestion x => x.FloorId, CheckSuggestion x => x.FloorId, ObjectSuggestion x => x.FloorId, DeviceSuggestion x => x.FloorId, _ => null,
    };

    // ---------- Черновик ----------

    /// <summary>Черновик собирается заново из проекта и всех не отклонённых предложений.</summary>
    private void Rebuild(Guid? floor = null)
    {
        _building = true;
        try
        {
            var (view, at, selected) = (_draft.View, floor ?? _draft.FloorId, _draft.Selection);
            var (state, failed) = SuggestionSet.Apply(_base, _rows.Select(r => r.Item).Where(i => i.Verdict != Verdict.Rejected));
            foreach (var r in _rows) { r.Problem = failed.Where(f => f.Item.Id == r.Item.Id).Select(f => Tr.Text(f.Reason)).FirstOrDefault(); r.Item = r.Item; }
            _draft.Editor.Changed -= Edited;
            _draft.Attach(new ProjectEditor(state));
            _draft.Editor.Changed += Edited;
            if (state.Floors.ContainsKey(at)) _draft.FloorId = at;
            _draft.Selection = selected;
            if (_draft.View != view) _draft.View = view;
        }
        finally { _building = false; }
        int accepted = _rows.Count(r => r.Item.Verdict == Verdict.Accepted), waiting = _rows.Count(r => r.Item.Verdict == Verdict.Pending);
        _count.Text = Tr.F($"Принято {accepted}, отклонено {_rows.Count - accepted - waiting}, без решения {waiting}. Черновик показывает всё, кроме отклонённого; проект пока не изменён.");
        _write.Content = Tr.F($"Записать принятые: {accepted}");
        _write.IsEnabled = accepted > 0;
        // Смена черновика не должна отбирать масштаб: он обновляется только при новой калибровке.
        var scale = _draft.State.PlanOf(_draft.FloorId)?.MetersPerUnit;
        if (scale != _scale) { _scale = scale; Dispatcher.BeginInvoke(_plan.Fit, DispatcherPriority.Loaded); }
        Fields();
    }

    private double? _scale;

    /// <summary>Инженер передвинул объект на черновике: новое положение переносится в предложение.</summary>
    private void Edited()
    {
        if (_building || _draft.Editor.IsPreview) return;
        bool mine = false;
        var s = _draft.State;
        foreach (var r in _rows)
            switch (r.Item)
            {
                case DeviceSuggestion d when s.Devices.TryGetValue(d.Id, out var x) && (d.At.DistanceTo(new(x.X, x.Y)) > 1e-6 || Math.Abs(d.Z - x.Z) > 1e-6 || Math.Abs(d.RotationDeg - x.RotationDeg) > 1e-6):
                    r.Item = d with { At = new(x.X, x.Y), Z = x.Z, RotationDeg = x.RotationDeg, Corrected = true };
                    mine = true;
                    break;
                case ObjectSuggestion o when s.PlanObjects.TryGetValue(o.Id, out var x) && s.PlanOf(o.FloorId) is { } plan:
                    var points = x.Points.Select(plan.ToPlan).ToList();
                    if (points.Count == o.Points.Length && points.Zip(o.Points).All(p => p.First.DistanceTo(p.Second) * plan.MetersPerUnit < 1e-6)) break;
                    r.Item = o with { Points = [.. points], Corrected = true };
                    mine = true;
                    break;
            }
        _message.Text = mine ? Tr.T("Положение предложения исправлено на черновике.") : Tr.T("В черновике правятся только предложения. Остальные объекты меняйте в проекте.");
        // Перестройка откладывается: сейчас выполняется правка самого черновика.
        Dispatcher.BeginInvoke(() => Rebuild());
    }

    // ---------- Решения ----------

    private void Decide(Verdict v)
    {
        var chosen = _grid.SelectedItems.Cast<Row>().ToList();
        foreach (var r in chosen) r.Item = r.Item with { Verdict = v };
        Rebuild();
        // Следующая строка без решения: длинный список проходится без мыши.
        if (chosen.Count == 1 && CollectionViewSource.GetDefaultView(_rows).Cast<Row>().SkipWhile(r => r != chosen[0]).FirstOrDefault(r => r.Item.Verdict == Verdict.Pending) is { } next) { _grid.SelectedItem = next; _grid.ScrollIntoView(next); }
    }

    private void Follow()
    {
        Fields();
        if (_grid.SelectedItem is not Row r) return;
        _building = true;
        if (FloorOf(r.Item) is { } f && _draft.State.Floors.ContainsKey(f)) _draft.FloorId = f;
        _draft.Selection = r.Item switch
        {
            DeviceSuggestion d when _draft.State.Devices.ContainsKey(d.Id) => new(SelectionKind.Device, d.Id),
            ObjectSuggestion o when _draft.State.PlanObjects.ContainsKey(o.Id) => new(SelectionKind.PlanObject, o.Id),
            _ => default,
        };
        _building = false;
        _message.Text = r.Problem is { } p ? Tr.F($"Не подходит к проекту: {Tr.Text(p)}") : r.Item.Why;
    }

    private void Pick(Guid id)
    {
        if (_rows.FirstOrDefault(r => r.Item.Id == id) is not { } row || row == _grid.SelectedItem) return;
        _grid.SelectedItem = row;
        _grid.ScrollIntoView(row);
    }

    private void Finish()
    {
        int waiting = _rows.Count(r => r.Item.Verdict == Verdict.Pending);
        if (waiting > 0 && !Message.Agree(this, App.ProductName, Tr.F($"Без решения осталось: {waiting}. В проект они не попадут.\n\nЗаписать только принятые?"), Tr.T("Записать"))) return;
        if (_rows.FirstOrDefault(r => r.Item.Verdict == Verdict.Accepted && r.Problem is not null) is { } bad)
        {
            _grid.SelectedItem = bad;
            _message.Text = Tr.F($"«{bad.Title}» нельзя записать: {Tr.Text(bad.Problem)} Исправьте или отклоните это предложение.");
            return;
        }
        DialogResult = true;
    }

    // ---------- Исправление ----------

    private void Fields()
    {
        _fields.Children.Clear();
        if (_grid.SelectedItems.Count != 1 || _grid.SelectedItem is not Row row)
        {
            _fields.Children.Add(new TextBlock { Text = _grid.SelectedItems.Count > 1 ? Tr.F($"Выделено: {_grid.SelectedItems.Count}") : Tr.T("Выделите предложение, чтобы исправить его. Объект можно передвинуть и на черновике."), Foreground = Brush("Muted"), TextWrapping = TextWrapping.Wrap });
            return;
        }
        var boxes = new List<TextBox>();
        var line = new WrapPanel();
        void Field(string label, string value, double width = 62)
        {
            var box = new TextBox { Text = value, Width = width, Margin = new Thickness(4, 0, 12, 6) };
            boxes.Add(box);
            line.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Children = { new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 0, 6) }, box } });
        }
        static string N(double v) => v.ToString("0.###");
        double Read(int i) => NumberConverter.TryParse(boxes[i].Text, out var v) ? v : throw new DomainException(Tr.F($"Не число: «{boxes[i].Text}»."));
        Func<Suggestion>? apply = null;
        ComboBox? models = null;
        switch (row.Item)
        {
            case ScaleSuggestion x:
                Field(Tr.T("Размер, м"), N(x.Meters));
                apply = () => x.WithMeters(Read(0));
                break;
            case CheckSuggestion x:
                Field(Tr.T("Размер, м"), N(x.Meters));
                apply = () => x.WithMeters(Read(0));
                break;
            case ObjectSuggestion o when _base.PlanOf(o.FloorId) is not null:
                // Координаты показаны в масштабе черновика.
                var plan = _draft.State.PlanOf(o.FloorId)!;
                bool named = o.Kind is PlanObjectKind.Room or PlanObjectKind.Zone, two = o.Points.Length == 2;
                var shown = _draft.State.PlanObjects.GetValueOrDefault(o.Id);
                if (named) Field(Tr.T("Название"), o.Name, 190);
                Field(Tr.T("Высота, м"), N(o.Height ?? shown?.Height ?? 3));
                if (two) for (int i = 0; i < 2; i++) { var p = plan.ToWorld(o.Points[i]); Field($"X{i + 1}", N(p.X), 56); Field($"Y{i + 1}", N(p.Y), 56); }
                if (o.Kind == PlanObjectKind.Wall) Field(Tr.T("Толщина, м"), N(shown?.Size ?? (o.Thickness ?? 0) * plan.MetersPerUnit), 50);
                apply = () =>
                {
                    int i = 0;
                    var next = named ? o.Rename(boxes[i++].Text) : o with { Corrected = true };
                    double h = Read(i++);
                    if (h <= 0) throw new DomainException(Tr.T("Высота должна быть больше нуля."));
                    if (h != (o.Height ?? shown?.Height ?? 3)) next = next with { Height = h };
                    if (two) { next = next with { Points = [plan.ToPlan(new(Read(i), Read(i + 1))), plan.ToPlan(new(Read(i + 2), Read(i + 3)))] }; i += 4; }
                    if (o.Kind == PlanObjectKind.Wall) next = next with { Thickness = Read(i) > 0 ? Read(i) / plan.MetersPerUnit : throw new DomainException(Tr.T("Толщина должна быть больше нуля.")) };
                    return next;
                };
                break;
            case DeviceSuggestion d:
                Field(Tr.T("X, м"), N(d.At.X)); Field(Tr.T("Y, м"), N(d.At.Y)); Field(Tr.T("Высота, м"), N(d.Z), 50); Field(Tr.T("Поворот, °"), N(d.RotationDeg), 50);
                var list = _models.Where(m => m.Type == d.Type).OrderBy(m => m.Title, StringComparer.CurrentCulture).Select(m => new Choice<EquipmentModel?>(m, m.Title)).Prepend(new(null, Tr.T("Модель не выбрана"))).ToList();
                models = new ComboBox { ItemsSource = list, DisplayMemberPath = "Text", MinWidth = 260, Margin = new Thickness(0, 0, 0, 6), SelectedIndex = Math.Max(0, list.FindIndex(m => m.Value?.Id == d.Model?.Id)) };
                line.Children.Add(models);
                apply = () =>
                {
                    double z = Read(2);
                    if (z is < 0 or > 100) throw new DomainException(Tr.T("Высота должна быть от 0 до 100 м."));
                    var model = ((Choice<EquipmentModel?>)models.SelectedItem).Value;
                    var next = d with { At = new(Read(0), Read(1)), Z = z, RotationDeg = Read(3), Model = model, Corrected = true };
                    // Расчётный объектив относится к прежней модели.
                    return model?.Id == d.Model?.Id ? next : next with { FocalMm = null };
                };
                break;
            default:
                _fields.Children.Add(new TextBlock { Text = Tr.T("Эту правку можно принять или отклонить. Чтобы изменить её, дайте команду ещё раз с другими числами."), Foreground = Brush("Muted"), TextWrapping = TextWrapping.Wrap });
                return;
        }
        var error = new TextBlock { Foreground = Theme.Get("Error"), TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        var button = new Button { Content = Tr.T("Исправить"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 10, 0) };
        void Correct()
        {
            try { row.Item = apply!(); Rebuild(); _message.Text = Tr.T("Предложение исправлено. Примите его, если всё верно."); }
            catch (DomainException e) { error.Text = Tr.Text(e.Message); }
        }
        button.Click += (_, _) => Correct();
        foreach (var b in boxes) b.PreviewKeyDown += (_, e) => { if (e.Key == Key.Enter) { Correct(); e.Handled = true; } };
        _fields.Children.Add(line);
        _fields.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Children = { button, error } });
    }
}
