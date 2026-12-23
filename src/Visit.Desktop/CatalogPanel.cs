using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using Visit.Application;
using Visit.Core;

namespace Visit.Desktop;

/// <summary>Каталог в левой панели: полки с разделами поставщика и своими моделями, поиск, фото, цены и выбор модели для плана.</summary>
public sealed class CatalogPanel : DockPanel
{
    private MainViewModel _vm = null!;
    private readonly TextBox _search = new() { Margin = new(8) };
    private readonly TextBlock _where = new() { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeights.SemiBold, Margin = new(3, 5, 6, 5) };
    private readonly Border _head;
    private readonly ListBox _list = new();
    private readonly TextBlock _price = new() { FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap }, _note = new() { TextWrapping = TextWrapping.Wrap };
    private readonly WrapPanel _actions = new() { Margin = new(0, 6, 0, -4) };

    /// <summary>Открытые полки от верхней к нижней. Пусто — показаны все.</summary>
    private readonly List<Shelf> _path = [];
    private GoodsCatalog? _catalog;

    /// <summary>Добавить товар в смету.</summary>
    public Action<Goods>? EstimateRequested { get; set; }
    /// <summary>Открыть большое окно каталога на этом товаре.</summary>
    public Action<Goods>? DetailsRequested { get; set; }

    public CatalogPanel()
    {
        var back = new Button { Content = new Icon { Kind = "back", Mono = true }, Margin = new(4, 0, 0, 0), ToolTip = Tr.T("На уровень выше (Backspace)") };
        back.SetResourceReference(StyleProperty, "IconButton");
        AutomationProperties.SetName(back, Tr.T("На уровень выше"));
        back.Click += (_, _) => Up();
        _head = new Border { Child = new DockPanel { Children = { back, _where } }, BorderThickness = new(0, 1, 0, 0) }.Use(Border.BackgroundProperty, "TotalRow").Use(Border.BorderBrushProperty, "Border");
        var top = new Border { Child = new StackPanel { Children = { _search, _head } }, BorderThickness = new(0, 0, 0, 1) }.Use(Border.BorderBrushProperty, "Border");
        SetDock(top, Dock.Top);
        _note.Use(TextBlock.ForegroundProperty, "Muted");
        void Action(string text, Action<Goods> run)
        {
            var b = new Button { Content = text, Margin = new(0, 0, 4, 4) };
            b.Click += (_, _) => { if (_list.SelectedItem is GoodsRow { Goods: { } g }) run(g); };
            _actions.Children.Add(b);
        }
        Action(Tr.T("В смету…"), g => EstimateRequested?.Invoke(g));
        Action(Tr.T("Подробнее…"), g => DetailsRequested?.Invoke(g));
        var foot = new Border { Child = new StackPanel { Margin = new(9, 6, 9, 7), Children = { _price, _note, _actions } }, BorderThickness = new(0, 1, 0, 0) }.Use(Border.BorderBrushProperty, "Border");
        SetDock(foot, Dock.Bottom);
        Children.Add(top);
        Children.Add(foot);
        Children.Add(_list);
        _list.SetResourceReference(StyleProperty, "PaletteList");
        // Строки разной высоты: прокрутка по точкам не скачет.
        VirtualizingPanel.SetScrollUnit(_list, ScrollUnit.Pixel);
        _list.FocusVisualStyle = null;
        AutomationProperties.SetName(_search, Tr.T("Поиск в каталоге"));
        AutomationProperties.SetName(_list, Tr.T("Разделы и товары каталога"));

        _search.TextChanged += (_, _) => Fill();
        _list.SelectionChanged += (_, _) => { if (_list.SelectedItem is GoodsRow r) Choose(r); ShowChosen(); };
        _list.PreviewMouseLeftButtonUp += (_, e) => { if (PickDialog.Ancestor<ListBoxItem>(e.OriginalSource as DependencyObject)?.Content is Shelf s) Open(s); };
        _list.MouseDoubleClick += (_, e) => { if (PickDialog.Ancestor<ListBoxItem>(e.OriginalSource as DependencyObject)?.Content is GoodsRow { Goods: { } g }) DetailsRequested?.Invoke(g); };
        _list.KeyDown += (_, e) =>
        {
            if (!Takes(e.Key)) return;
            e.Handled = true;
            if (e.Key == Key.Enter) Open((Shelf)_list.SelectedItem); else Up();
        };
        IsVisibleChanged += (_, _) => { if (IsVisible) Fill(); };
    }

    public void Bind(MainViewModel vm)
    {
        _vm = vm;
        // Инструмент сменили: ту же модель должно быть можно выбрать снова.
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainViewModel.Tool) && _list.SelectedItem is GoodsRow r && MainViewModel.ToolFor(r.Model) is { } t && t != vm.Tool) _list.SelectedItem = null;
        };
    }

    /// <summary>Перечитывает каталог: он мог измениться в своём окне.</summary>
    public void Fill()
    {
        var book = _vm.Goods;
        if (!ReferenceEquals(book.Catalog, _catalog)) { _path.Clear(); _catalog = book.Catalog; }
        var at = _path.LastOrDefault();
        string text = _search.Text.Trim();
        var own = _vm.OwnModels.Where(m => MainViewModel.ToolFor(m) is not null && book.Of(m.Id) is null).Select(m => new GoodsRow(_vm, null, m)).ToList();

        var rows = new List<object>();
        if (text.Length == 0 && at is null)
        {
            if (own.Count > 0) rows.Add(new Shelf(Tr.T("Мои модели"), "model", own.Count, null, Own: true));
            if (book.Catalog.Items.Count(g => g.Sale) is > 0 and int sale) rows.Add(new Shelf(Tr.T("Распродажа"), "prices", sale, null));
        }
        if (text.Length == 0 && at is null or { Section: not null }) rows.AddRange(book.Children(at?.Section).Select(s => new Shelf(s.Name, Shelf.IconOf(s.Name, at is null), book.Count(s.Id), s.Id)));
        if (text.Length > 0 || rows.Count == 0)
        {
            if (at is null or { Own: true }) rows.AddRange(own.Where(r => Core.Search.Has($"{r.Title} {r.About}", text)).OrderBy(r => r.Type).ThenBy(r => r.Title, StringComparer.CurrentCulture));
            if (at is not { Own: true }) rows.AddRange(book.Find(at?.Section, text).Where(g => at is null or { Section: not null } || g.Sale).Select(g => new GoodsRow(_vm, g, book.Model(g))));
        }
        _list.ItemsSource = rows;
        if (rows.Count > 0) _list.ScrollIntoView(rows[0]);
        _head.Visibility = at is null ? Visibility.Collapsed : Visibility.Visible;
        _where.Text = at?.Name ?? "";
        _where.ToolTip = string.Join(" / ", _path.Select(s => s.Name));
        Paint.SetHint(_search, at is null ? Tr.T("Модель, артикул или раздел") : Tr.T("Искать в этом разделе"));
        ShowChosen();
    }

    /// <summary>Клавиша нужна самому списку: Enter открывает раздел, Backspace возвращает на уровень выше.</summary>
    public bool Takes(Key key) => _list.IsKeyboardFocusWithin && (key == Key.Back ? _path.Count > 0 : key == Key.Enter && _list.SelectedItem is Shelf);

    private void Open(Shelf s) { _path.Add(s); Fill(); _list.Focus(); }

    private void Up()
    {
        if (_path.Count == 0) return;
        var left = _path[^1];
        _path.RemoveAt(_path.Count - 1);
        if (_search.Text.Length > 0) _search.Clear(); else Fill();
        // Курсор остаётся на разделе, из которого вышли.
        if (_list.Items.OfType<Shelf>().FirstOrDefault(s => s.Section == left.Section && s.Name == left.Name) is not { } row) return;
        _list.SelectedItem = row;
        _list.ScrollIntoView(row);
        _list.UpdateLayout();
        if (_list.ItemContainerGenerator.ContainerFromItem(row) is ListBoxItem item) item.Focus(); else _list.Focus();
    }

    private void Choose(GoodsRow r)
    {
        if (MainViewModel.ToolFor(r.Model) is not null) { _vm.StartPlacing(r.Model!); return; }
        // Прежний инструмент поставил бы не то, что выбрано.
        _vm.Tool = Tool.Select;
        _vm.Status = Tr.F($"{r.Title}: на план не ставится, его добавляют в смету.");
    }

    private void ShowChosen()
    {
        var r = _list.SelectedItem as GoodsRow;
        _actions.Visibility = r?.Goods is null ? Visibility.Collapsed : Visibility.Visible;
        _price.Visibility = r is null ? Visibility.Collapsed : Visibility.Visible;
        var book = _vm.Goods;
        if (r is null)
        {
            var goods = _list.Items.OfType<GoodsRow>().ToList();
            _note.Text = _list.Items.Count == 0 ? Tr.T("Ничего не найдено.") : goods.Any(x => MainViewModel.ToolFor(x.Model) is not null) ? Tr.F($"Найдено: {goods.Count}. Выберите модель и щёлкните место на плане.")
                : goods.Count > 0 ? Tr.F($"Найдено: {goods.Count}. Выберите товар, чтобы добавить его в смету.")
                : book.Catalog.Items.Count == 0 ? Tr.T("Каталог INTANT не загружен: «Оборудование → Каталог INTANT…».") : Tr.F($"INTANT, прайс от {book.Catalog.Date:dd.MM.yyyy}: товаров {book.Catalog.Items.Count}.");
            return;
        }
        _price.Text = r.Goods is { Unit.Length: > 0 } u && r.Cost is not null ? Tr.F($"{r.Price} за {u.Unit}") : r.Price.Length > 0 ? r.Price : Tr.T("цена не задана");
        string place = MainViewModel.ToolFor(r.Model) is not null ? Tr.T("Щёлкните место на плане.") : Tr.T("На план не ставится.");
        _note.Text = r.Goods is { } g ? Tr.F($"Арт. {g.Article}. {place}") : place;
    }
}
