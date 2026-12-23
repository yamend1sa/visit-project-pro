using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using Visit.Application;

namespace Visit.Desktop;

/// <summary>Панели, тема и горячие клавиши главного окна.</summary>
public partial class MainWindow
{
    // ---------- Панели ----------

    private const double PlanWidth = 300, PlanHeight = 150;
    private bool _wide;

    /// <summary>Расставляет панели по настройкам. Развёрнутая таблица на время закрывает остальное и настроек не меняет.</summary>
    private void ApplyPanels()
    {
        var p = _settings.Place;
        bool left = p.Left && !_wide, right = p.Right && !_wide, bottom = p.Bottom || _wide;
        void Column(ColumnDefinition c, GridSplitter splitter, bool shown, double width, double least)
        {
            c.MinWidth = shown ? least : 0;
            c.Width = new(shown ? Math.Clamp(width, least, 900) : 0);
            splitter.Visibility = shown ? Visibility.Visible : Visibility.Collapsed;
        }
        Column(ToolColumn, ToolSplitter, left, p.LeftWidth, 150);
        Column(PropertyColumn, PropertySplitter, right, p.RightWidth, 200);
        PlanRow.MinHeight = _wide ? 0 : PlanHeight;
        PlanRow.Height = _wide ? new(0) : new(1, GridUnitType.Star);
        TableRow.MinHeight = bottom ? 100 : 0;
        TableRow.Height = _wide ? new(1, GridUnitType.Star) : new(bottom ? Math.Clamp(p.BottomHeight, 100, 2000) : 0);
        TableSplitter.Visibility = bottom && !_wide ? Visibility.Visible : Visibility.Collapsed;
        // Итоги видны всегда: под таблицами, а без них — в строке состояния.
        TotalsLine.Visibility = bottom ? Visibility.Collapsed : Visibility.Visible;
        TablePanel.Visibility = bottom ? Visibility.Visible : Visibility.Collapsed;
        HostFound(right);
        WideButton.ToolTip = _wide ? Tr.T("Показать план (F6)") : Tr.T("Скрыть план и показать таблицу на всё окно (F6)");
        WideIcon.Kind = _wide ? "down" : "wide";
        LimitPanels();
        MainRibbon.Refresh();
    }

    // В узком окне панели уступают место плану; выбранная ширина возвращается вместе с местом.
    private void LimitPanels()
    {
        if (Panels.ActualWidth <= 0) return;
        double side = Math.Max(200, (Panels.ActualWidth - PlanWidth - 10) / 2);
        ToolColumn.MaxWidth = PropertyColumn.MaxWidth = side;
        TableRow.MaxHeight = _wide ? double.PositiveInfinity : Math.Max(100, Panels.ActualHeight - PlanHeight - 3);
    }

    // Найденное проверяют в колонке свойств. Если она скрыта, панель встаёт поверх плана.
    private void HostFound(bool docked)
    {
        var (to, from) = docked ? (FoundDock, FoundFloat) : (FoundFloat, FoundDock);
        if (to.Child == _found) return;
        from.Child = null;
        to.Child = _found;
        _found.Docked = docked;
    }

    private void OnPanelsSize(object sender, SizeChangedEventArgs e) => LimitPanels();

    /// <summary>Запоминает размеры, заданные мышью.</summary>
    private void KeepPanels()
    {
        if (_wide) return;
        var p = _settings.Place;
        _settings = _settings with
        {
            Panels = p with
            {
                LeftWidth = p.Left ? ToolColumn.Width.Value : p.LeftWidth, RightWidth = p.Right ? PropertyColumn.Width.Value : p.RightWidth, BottomHeight = p.Bottom ? TableRow.Height.Value : p.BottomHeight,
            },
        };
    }

    private void ChangePanels(Func<Layout, Layout> change)
    {
        App.CommitFocusedInput();
        KeepPanels();
        _wide = false;
        _settings = _settings with { Panels = change(_settings.Place) };
        ApplyPanels();
        SaveSettings();
    }

    private void OnLeftPanel(object sender, RoutedEventArgs e) => ChangePanels(p => p with { Left = !p.Left });
    private void OnRightPanel(object sender, RoutedEventArgs e) => ChangePanels(p => p with { Right = !p.Right });
    private void OnBottomPanel(object sender, RoutedEventArgs e) => ChangePanels(p => p with { Bottom = !p.Bottom });
    private void OnResetPanels(object sender, RoutedEventArgs e) { ChangePanels(_ => new()); _vm.Status = Tr.T("Расположение панелей возвращено."); }
    private void OnWideTable(object sender, RoutedEventArgs e) { KeepPanels(); _wide = !_wide; ApplyPanels(); }

    private void OnLeftTab(object sender, RoutedEventArgs e)
    {
        if (CatalogList is null || LayerList is null) return;
        bool catalog = CatalogTab.IsChecked == true;
        CatalogList.Visibility = catalog ? Visibility.Visible : Visibility.Collapsed;
        LayerList.Visibility = catalog ? Visibility.Collapsed : Visibility.Visible;
    }

    private void OnViewMenu(object sender, RoutedEventArgs e)
    {
        var p = _settings.Place;
        (LightItem.IsChecked, DarkItem.IsChecked) = (!Theme.IsDark, Theme.IsDark);
        (LeftItem.IsChecked, RightItem.IsChecked, BottomItem.IsChecked) = (p.Left && !_wide, p.Right && !_wide, p.Bottom || _wide);
        var d = _settings.Draw;
        (GridItem.IsChecked, RulersItem.IsChecked, CrossItem.IsChecked, OrthoItem.IsChecked, SheetItem.IsChecked) = (d.Grid, d.Rulers, d.Cross, d.Ortho, d.DarkSheet);
    }

    // ---------- Поле чертежа ----------

    private void BindPlanField()
    {
        TopRuler.Bind(PlanArea);
        SideRuler.Bind(PlanArea);
        Cross.Bind(PlanArea);
        PlanArea.MouseMove += (_, e) => { var w = PlanArea.WorldAt(e.GetPosition(PlanArea)); Coordinates.Text = $"X {w.X:0.00}   Y {w.Y:0.00}"; };
        PlanArea.MouseLeave += (_, _) => Coordinates.Text = "";
        // На экране 96 точек на дюйм: масштаб 1:N — как у листа, приложенного к экрану.
        PlanArea.PlaceChanged += () => { double n = 96 / 0.0254 / PlanArea.Place.Scale; ViewScale.Text = n >= 10 ? $"1:{n:0}" : $"1:{n:0.#}"; };
        _vm.Revealed += PlanArea.Reveal;
        _vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(MainViewModel.View)) ShowDrafting(); };
        ShowDrafting();
    }

    private void ShowDrafting()
    {
        var d = _settings.Draw;
        (PlanArea.Grid, PlanArea.OrthoMode, PlanArea.DarkSheet) = (d.Grid, d.Ortho, d.DarkSheet);
        TopRuler.Visibility = SideRuler.Visibility = RulerCorner.Visibility = d.Rulers && _vm.IsPlan ? Visibility.Visible : Visibility.Collapsed;
        Cross.Visibility = d.Cross && _vm.IsPlan ? Visibility.Visible : Visibility.Collapsed;
        (GridToggle.IsChecked, RulersToggle.IsChecked, CrossToggle.IsChecked, OrthoToggle.IsChecked) = (d.Grid, d.Rulers, d.Cross, d.Ortho);
        MainRibbon.Refresh();
        TopRuler.InvalidateVisual();
        SideRuler.InvalidateVisual();
    }

    private void ChangeDrafting(Func<Drafting, Drafting> change) { _settings = _settings with { Drafting = change(_settings.Draw) }; ShowDrafting(); SaveSettings(); }

    private void OnGrid(object sender, RoutedEventArgs e) => ChangeDrafting(d => d with { Grid = !d.Grid });
    private void OnRulers(object sender, RoutedEventArgs e) => ChangeDrafting(d => d with { Rulers = !d.Rulers });
    private void OnCross(object sender, RoutedEventArgs e) => ChangeDrafting(d => d with { Cross = !d.Cross });
    private void OnDarkSheet(object sender, RoutedEventArgs e) => ChangeDrafting(d => d with { DarkSheet = !d.DarkSheet });
    private void OnOrtho(object sender, RoutedEventArgs e)
    {
        ChangeDrafting(d => d with { Ortho = !d.Ortho });
        _vm.Status = _settings.Draw.Ortho ? Tr.T("Орто включено: рисование и перемещение строго по осям. С клавишей Shift — свободно.") : Tr.T("Орто выключено. Строго по осям — с клавишей Shift.");
    }

    private void OnZoomIn(object sender, RoutedEventArgs e) => PlanArea.Zoom(1.25);
    private void OnZoomOut(object sender, RoutedEventArgs e) => PlanArea.Zoom(0.8);
    private void OnOutline(object sender, SelectionChangedEventArgs e) { if (OutlineList.SelectedItem is { } row) OutlineList.ScrollIntoView(row); }

    // ---------- Тема ----------

    private void OnLightTheme(object sender, RoutedEventArgs e) => SetTheme(false);
    private void OnDarkTheme(object sender, RoutedEventArgs e) => SetTheme(true);

    private void SetTheme(bool dark)
    {
        if (dark == Theme.IsDark) return;
        App.CommitFocusedInput();
        Theme.Apply(dark);
        _settings = _settings with { Dark = dark };
        if (SaveSettings()) _vm.Status = dark ? Tr.T("Тёмная тема. Печать и чертежи остаются светлыми.") : Tr.T("Светлая тема.");
    }

    // ---------- Буфер и выделение ----------

    private void OnCopy(object sender, RoutedEventArgs e) => _vm.Copy();
    private void OnCut(object sender, RoutedEventArgs e) { if (!_vm.IsCamera) _vm.Cut(); }
    private void OnDuplicate(object sender, RoutedEventArgs e) => _vm.Duplicate();
    private void OnSelectAll(object sender, RoutedEventArgs e) => _vm.SelectAll();
    private void OnPaste(object sender, RoutedEventArgs e)
    {
        PlanArea.Reset();
        // Группа из другого проекта может оказаться за краем листа: тогда она встаёт в середину видимого места.
        _vm.Paste(_vm.Clip is { } c && c.ProjectId != _vm.State.Id && !PlanArea.Shows(c.Center) ? PlanArea.Middle : null);
    }

    // ---------- Горячие клавиши ----------

    private readonly List<(Key Key, ModifierKeys Modifiers, bool InField, Action Run)> _keys = [];

    /// <summary>На плане проверяют найденные стены: Enter добавляет их, Esc закрывает предложение.</summary>
    private bool Reviewing => _vm is { Tool: Tool.Select, IsPlan: true, ShownFound: not null };

    private void BindKeys()
    {
        var none = new RoutedEventArgs();
        var actions = new Dictionary<string, Action>
        {
            ["new"] = () => OnNew(this, none), ["open"] = () => OnOpen(this, none), ["save"] = () => Save(false), ["saveAs"] = () => Save(true), ["print"] = () => OnPrint(this, none),
            ["nextProject"] = () => Step(1), ["prevProject"] = () => Step(-1), ["closeProject"] = () => CloseTab(_tab),
            ["undo"] = () => OnUndo(this, none), ["redo"] = () => OnRedo(this, none), ["copy"] = () => OnCopy(this, none), ["cut"] = () => OnCut(this, none), ["paste"] = () => OnPaste(this, none),
            ["duplicate"] = () => OnDuplicate(this, none), ["selectAll"] = () => OnSelectAll(this, none),
            // В расчётном виде объекты не выделяются, поэтому и не удаляются.
            ["delete"] = () => { if (!_vm.IsCamera) _vm.DeleteSelected(); },
            ["cancel"] = () =>
            {
                if (PlanArea.Reset()) return;
                if (_vm.Tool != Tool.Select) _vm.Tool = Tool.Select;
                else if (Reviewing) _vm.CancelFound();
                else _vm.Selection = default;
            },
            ["finish"] = () => { if (Reviewing) _vm.AcceptFound(); else PlanArea.Finish(); }, ["backPoint"] = PlanArea.RemoveLastPoint,
            ["fit"] = FitView, ["model"] = () => OnToggleModel(this, none), ["camera"] = () => OnCameraView(this, none), ["wide"] = () => OnWideTable(this, none),
            ["grid"] = () => OnGrid(this, none), ["rulers"] = () => OnRulers(this, none), ["ortho"] = () => OnOrtho(this, none),
            ["leftPanel"] = () => OnLeftPanel(this, none), ["rightPanel"] = () => OnRightPanel(this, none), ["bottomPanel"] = () => OnBottomPanel(this, none),
            ["import"] = () => OnImport(this, none), ["findWalls"] = () => OnFindWalls(this, none), ["catalog"] = () => OnGoods(this, none), ["check"] = () => OnCheckProject(this, none), ["help"] = () => OnHotKeys(this, none), ["command"] = Commands.Begin,
        };
        foreach (var k in HotKeys.All)
        {
            var parts = k.Keys.Split('+');
            var modifiers = (parts.Contains("Ctrl") ? ModifierKeys.Control : 0) | (parts.Contains("Shift") ? ModifierKeys.Shift : 0);
            var key = parts[^1] switch { "Esc" => Key.Escape, "Del" => Key.Delete, "Backspace" => Key.Back, [>= '0' and <= '9'] d => Enum.Parse<Key>($"D{d}"), var x => Enum.Parse<Key>(x) };
            var run = k.Id.StartsWith("tool.") ? Enum.Parse<Tool>(k.Id[5..]) is var tool ? () => _vm.Tool = tool : null! : actions[k.Id];
            _keys.Add((key, modifiers, k.InField, run));
        }
        void Label(ItemsControl menu)
        {
            foreach (var i in menu.Items.OfType<MenuItem>()) { if (i.Tag is string id) i.InputGestureText = HotKeys.Of(id); Label(i); }
        }
        Label(MainMenu);
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        // Раскрытый список и меню сами обрабатывают стрелки, Enter и буквы.
        if (Keyboard.FocusedElement is ComboBoxItem or ComboBox { IsDropDownOpen: true } or MenuItem || CatalogList.Takes(e.Key)) return;
        var focus = Keyboard.FocusedElement;
        if (focus is TextBox box && e.Key == Key.Escape)
        {
            e.Handled = true;
            box.GetBindingExpression(TextBox.TextProperty)?.UpdateTarget();
            PlanArea.Focus();
            return;
        }
        bool typing = focus is TextBoxBase or PasswordBox;
        var found = _keys.FirstOrDefault(k => k.Key == e.Key && k.Modifiers == Keyboard.Modifiers);
        // Ввод уже записан клавишей Enter: Ctrl+Z и Ctrl+Y отменяют правку проекта, а не набранный текст.
        bool written = Keyboard.Modifiers == ModifierKeys.Control && e.Key is Key.Z or Key.Y && focus is TextBox field && field.GetBindingExpression(TextBox.TextProperty) is { IsDirty: false };
        if (found.Run is null || typing && !found.InField && !written) return;
        // Кнопка нажимается клавишей Enter; таблица сама копирует и выделяет строки.
        if (e.Key == Key.Enter && _vm.Tool == Tool.Select && !(Reviewing && (PlanArea.IsKeyboardFocused || _found.IsKeyboardFocusWithin && focus is not ButtonBase))) return;
        if (Keyboard.Modifiers == ModifierKeys.Control && e.Key is Key.C or Key.A && focus is DependencyObject at && InTable(at)) return;
        e.Handled = true;
        found.Run();
    }

    private static bool InTable(DependencyObject at)
    {
        for (var x = at; x is System.Windows.Media.Visual; x = System.Windows.Media.VisualTreeHelper.GetParent(x)) if (x is DataGrid) return true;
        return false;
    }

    private void OnHotKeys(object sender, RoutedEventArgs e)
    {
        var columns = new StackPanel { Orientation = Orientation.Horizontal };
        var places = new[] { 370, 390, 290 }.Select((w, i) => new StackPanel { Width = w, Margin = new(i == 0 ? 0 : 24, 0, 0, 0) }).ToList();
        foreach (var p in places) columns.Children.Add(p);
        void Section(StackPanel to, string title, IEnumerable<(string Keys, string Text)> rows, double width)
        {
            to.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, Margin = new(0, to.Children.Count == 0 ? 0 : 12, 0, 4) });
            foreach (var (keys, text) in rows)
            {
                var row = new DockPanel { Margin = new(0, 2, 0, 2) };
                row.Children.Add(new TextBlock { Text = Tr.Text(keys), Width = width, TextWrapping = TextWrapping.Wrap, Foreground = Theme.Get("Link"), Margin = new(0, 0, 8, 0) });
                row.Children.Add(new TextBlock { Text = Tr.Text(text), TextWrapping = TextWrapping.Wrap });
                to.Children.Add(row);
            }
        }
        // «Вид» — это и столбец таблиц (тип), и раздел меню: для раздела берётся перевод из меню.
        static string Name(string section) => section is "Вид" ? Tr.T("_Вид").TrimStart('_') : Tr.Text(section);
        foreach (var g in HotKeys.All.GroupBy(k => k.Section)) Section(places[g.Key is "Окна" or "Инструменты" ? 2 : g.Key is "Вид" ? 1 : 0], Name(g.Key), g.GroupBy(k => k.Id).Select(k => (string.Join(", ", k.Select(x => x.Keys)), k.First().Text)), 110);
        Section(places[1], Tr.T("Мышь на плане"), HotKeys.Mouse, 170);
        var body = new StackPanel { Children = { columns, new TextBlock { Text = Tr.F($"Пока курсор стоит в поле ввода, клавиши относятся к тексту. Работают только сочетания раздела «Проекты» и {string.Join(", ", HotKeys.All.Where(k => k.InField && k.Section != "Проекты").Select(k => k.Keys))}. После Enter Ctrl+Z и Ctrl+Y относятся к проекту."), TextWrapping = TextWrapping.Wrap, MaxWidth = 1090, HorizontalAlignment = HorizontalAlignment.Left, Foreground = Theme.Get("Muted"), Margin = new(0, 14, 0, 14) } } };
        var panel = new StackPanel { Margin = new(18), Children = { new ScrollViewer { Content = body, MaxHeight = 660, VerticalScrollBarVisibility = ScrollBarVisibility.Auto } } };
        InputDialog.Shell(this, Tr.T("Горячие клавиши"), panel, Tr.T("Закрыть")).ShowDialog();
    }
}
