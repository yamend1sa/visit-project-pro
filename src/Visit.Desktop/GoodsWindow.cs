using System.ComponentModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using Visit.Application;
using Visit.Core;
using Visit.Infrastructure;

namespace Visit.Desktop;

/// <summary>Каталог поставщика целиком: разделы деревом, товары с фотографиями и ценами, карточка выбранного.</summary>
public sealed class GoodsWindow : Window
{
    /// <summary>Что было открыто: в следующий раз каталог откроется там же.</summary>
    private sealed record Place(int? Section, string Search, string Brand, bool Sale, bool Plan, string? Article);
    private static Place _last = new(null, "", "", false, false, null);

    private readonly MainViewModel _vm;
    private readonly Func<Window, Goods, string?> _toEstimate;
    private readonly TextBox _search = new() { Width = 300 };
    private readonly ComboBox _brand = new() { Width = 150, Margin = new(8, 0, 0, 0) };
    private readonly CheckBox _sale = new() { Content = Tr.T("Распродажа"), Margin = new(14, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly CheckBox _plan = new() { Content = Tr.T("Ставится на план"), Margin = new(14, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _found = new() { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right };
    private readonly TreeView _tree = new() { BorderThickness = new(1) };
    private readonly DataGrid _list = new() { BorderThickness = new(1), RowHeight = double.NaN, MinRowHeight = 48 };
    private readonly StackPanel _card = new() { Margin = new(14, 12, 14, 12) };
    private readonly TextBlock _message = new() { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, Margin = new(14, 0, 14, 0) };
    private readonly Button _discount = new() { Margin = new(6, 0, 0, 0) }, _load = new(), _put = new() { MinWidth = 90 }, _add = new() { MinWidth = 90, Margin = new(6, 0, 0, 0) };
    private readonly Dictionary<int, (TreeViewItem Item, TextBlock Count)> _nodes = [];
    private (TreeViewItem Item, TextBlock Count) _all;
    private GoodsBook _book = GoodsBook.Empty;
    private int? _section;
    private bool _filling;

    /// <summary>Модель, которую решено поставить на план.</summary>
    public EquipmentModel? Chosen { get; private set; }

    /// <param name="at">Товар, на котором каталог открывается; null — там, где его закрыли.</param>
    /// <param name="toEstimate">Добавляет товар в смету и сообщает, что сделано.</param>
    public GoodsWindow(Window owner, MainViewModel vm, Goods? at, Func<Window, Goods, string?> toEstimate)
    {
        (_vm, _toEstimate) = (vm, toEstimate);
        (Owner, Title, Width, Height, MinWidth, MinHeight) = (owner, Tr.T("Каталог INTANT"), 1320, 800, 980, 520);
        this.Dress();
        (WindowStartupLocation, ShowInTaskbar, Background) = (WindowStartupLocation.CenterOwner, false, Theme.Get("Panel"));
        Paint.SetHint(_search, Tr.T("Название, модель, артикул или код АГСК"));
        AutomationProperties.SetName(_search, Tr.T("Поиск в каталоге"));
        AutomationProperties.SetName(_brand, Tr.T("Бренд"));
        AutomationProperties.SetName(_tree, Tr.T("Разделы каталога"));
        AutomationProperties.SetName(_list, Tr.T("Товары"));
        ScrollViewer.SetHorizontalScrollBarVisibility(_tree, ScrollBarVisibility.Disabled);
        _tree.BorderBrush = _list.BorderBrush = Theme.Get("Border");
        _found.Use(TextBlock.ForegroundProperty, "Muted");

        var wrap = new Style(typeof(TextBlock)) { Setters = { new Setter(TextBlock.TextWrappingProperty, TextWrapping.Wrap), new Setter(MarginProperty, new Thickness(0, 5, 0, 5)), new Setter(VerticalAlignmentProperty, VerticalAlignment.Center) } };
        var number = new Style(typeof(TextBlock)) { Setters = { new Setter(HorizontalAlignmentProperty, HorizontalAlignment.Right), new Setter(VerticalAlignmentProperty, VerticalAlignment.Center) } };
        var middle = new Style(typeof(TextBlock)) { Setters = { new Setter(VerticalAlignmentProperty, VerticalAlignment.Center) } };
        DataGridTextColumn Column(string header, string path, DataGridLength width, Style style, string? format = null) =>
            new() { Header = header, Width = width, ElementStyle = style, Binding = new Binding(path) { Mode = BindingMode.OneTime, StringFormat = format, TargetNullValue = Tr.T("по запросу") } };
        _list.Columns.Add(new DataGridTemplateColumn { Width = 56, CellTemplate = (DataTemplate)System.Windows.Application.Current.FindResource("GoodsPhoto") });
        _list.Columns.Add(Column(Tr.T("Наименование"), "Goods.Name", new(1, DataGridLengthUnitType.Star), wrap));
        _list.Columns.Add(Column(Tr.T("Артикул"), "Goods.Article", 126, middle));
        _list.Columns.Add(Column(Tr.T("Ед."), "Goods.Unit", 42, middle));
        _list.Columns.Add(Column(Tr.T("Цена, ₸"), "Cost", Ui.Fit(Tr.T("по запросу"), 98), number, "#,0.##"));

        var filter = new DockPanel { Margin = new(0, 0, 0, 10) };
        var left = new StackPanel { Orientation = Orientation.Horizontal, Children = { _search, _brand, _sale, _plan } };
        DockPanel.SetDock(left, Dock.Left);
        filter.Children.Add(left);
        filter.Children.Add(_found);

        var body = new Grid();
        foreach (var w in new[] { new GridLength(292), new GridLength(1, GridUnitType.Star), new GridLength(340) }) body.ColumnDefinitions.Add(new() { Width = w });
        _list.Margin = new(10, 0, 10, 0);
        var card = new Border { BorderThickness = new(1), Child = new ScrollViewer { Content = _card, VerticalScrollBarVisibility = ScrollBarVisibility.Auto } }.Use(Border.BorderBrushProperty, "Border").Use(Border.BackgroundProperty, "Surface");
        Grid.SetColumn(_list, 1);
        Grid.SetColumn(card, 2);
        body.Children.Add(_tree);
        body.Children.Add(_list);
        body.Children.Add(card);

        _put.Content = Tr.T("Поставить на план");
        _put.IsDefault = true;
        _add.Content = Tr.T("В смету…");
        var close = new Button { Content = Tr.T("Закрыть"), MinWidth = 90, IsCancel = true, Margin = new(6, 0, 0, 0) };
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Children = { _put, _add, close } };
        var service = new StackPanel { Orientation = Orientation.Horizontal, Children = { _load, _discount } };
        DockPanel.SetDock(actions, Dock.Right);
        DockPanel.SetDock(service, Dock.Left);
        var bottom = new DockPanel { Margin = new(0, 10, 0, 0), Children = { service, actions, _message } };
        DockPanel.SetDock(filter, Dock.Top);
        DockPanel.SetDock(bottom, Dock.Bottom);
        Content = new DockPanel { Margin = new(14), Children = { filter, bottom, body } };

        _search.TextChanged += (_, _) => Fill();
        _brand.SelectionChanged += (_, _) => Fill();
        _sale.Click += (_, _) => Fill();
        _plan.Click += (_, _) => Fill();
        _tree.SelectedItemChanged += (_, e) => { if (e.NewValue is TreeViewItem t) { _section = t.Tag as int?; Fill(); } };
        _list.SelectionChanged += (_, _) => Show(_list.SelectedItem as GoodsRow);
        _list.MouseDoubleClick += (_, e) => { if (PickDialog.Ancestor<DataGridRow>(e.OriginalSource as DependencyObject) is not null) Put(); };
        _put.Click += (_, _) => Put();
        _add.Click += (_, _) => { if (_list.SelectedItem is GoodsRow { Goods: { } g }) Run(() => { if (_toEstimate(this, g) is { } done) Say(done); }); };
        _load.Click += Import;
        _discount.Click += (_, _) => Run(SetDiscount);
        Closing += (_, e) => e.Cancel = !IsEnabled;
        Closed += (_, _) => _last = new(_section, _search.Text, _brand.SelectedIndex > 0 ? (string)_brand.SelectedItem : "", _sale.IsChecked == true, _plan.IsChecked == true, (_list.SelectedItem as GoodsRow)?.Goods!.Article);
        Loaded += (_, _) =>
        {
            Read(at is null ? _last : new(at.Section, "", "", false, false, at.Article));
            if (_vm.GoodsWarning is { } w) Say(Tr.Text(w), true);
            _search.Focus();
        };
    }

    /// <summary>Показывает каталог заново: при открытии, после загрузки прайса и смены скидки.</summary>
    private void Read(Place place)
    {
        _book = _vm.Goods;
        bool any = _book.Catalog.Items.Count > 0;
        _filling = true;
        _load.Content = any ? Tr.T("Загрузить новый прайс…") : Tr.T("Загрузить прайс-лист…");
        _discount.Content = Tr.F($"Скидка: {_book.Discount:0.##} %…");
        _discount.IsEnabled = any;
        _list.Columns[^1].Header = _book.Discount > 0 ? Tr.T("Со скидкой, ₸") : Tr.T("Цена, ₸");
        string every = Tr.T("Все бренды");
        List<string> brands = [every, .. _book.Catalog.Items.Select(g => GoodsCatalog.Brand(g.Name)).Where(b => b.Length > 0).Distinct().Order(StringComparer.CurrentCulture)];
        _brand.ItemsSource = brands;
        _brand.SelectedItem = brands.Contains(place.Brand) ? place.Brand : every;
        (_search.Text, _sale.IsChecked, _plan.IsChecked) = (place.Search, place.Sale, place.Plan);

        _tree.Items.Clear();
        _nodes.Clear();
        _all = Node(Tr.T("Все товары"), null, true);
        _tree.Items.Add(_all.Item);
        void Branch(ItemsControl parent, int? section)
        {
            foreach (var s in _book.Children(section))
            {
                var node = _nodes[s.Id] = Node(s.Name, s.Id, section is null);
                parent.Items.Add(node.Item);
                Branch(node.Item, s.Id);
            }
        }
        Branch(_tree, null);
        _section = place.Section is { } id && _nodes.ContainsKey(id) ? id : null;
        var chosen = _section is { } c ? _nodes[c].Item : _all.Item;
        for (var up = chosen.Parent as TreeViewItem; up is not null; up = up.Parent as TreeViewItem) up.IsExpanded = true;
        chosen.IsSelected = true;
        chosen.BringIntoView();
        _filling = false;
        Fill(place.Article);
    }

    private static (TreeViewItem, TextBlock) Node(string name, int? section, bool top)
    {
        var count = new TextBlock { Margin = new(8, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center }.Use(TextBlock.ForegroundProperty, "Muted");
        var title = new TextBlock { Text = name, TextWrapping = TextWrapping.Wrap, FontWeight = top ? FontWeights.SemiBold : FontWeights.Normal };
        DockPanel.SetDock(count, Dock.Right);
        var item = new TreeViewItem { Header = new DockPanel { Children = { count, title } }, Tag = section, HorizontalContentAlignment = HorizontalAlignment.Stretch };
        AutomationProperties.SetName(item, name);
        return (item, count);
    }

    /// <summary>Отбирает товары. Дерево показывает, сколько нашлось в каждом разделе, пустые разделы скрываются.</summary>
    private void Fill(string? article = null)
    {
        if (_filling) return;
        article ??= (_list.SelectedItem as GoodsRow)?.Goods!.Article;
        string brand = _brand.SelectedIndex > 0 ? (string)_brand.SelectedItem : "";
        var found = _book.Find(null, _search.Text).Where(g => (brand.Length == 0 || GoodsCatalog.Brand(g.Name) == brand) && (_sale.IsChecked != true || g.Sale) && (_plan.IsChecked != true || MainViewModel.ToolFor(_book.Model(g)) is not null)).ToList();
        var counts = _book.Counts(found);
        _all.Count.Text = $"{found.Count}";
        // Нашлось в немногих разделах: дерево сразу показывает, в каких.
        bool open = found.Count < _book.Catalog.Items.Count && counts.Count <= 24;
        foreach (var (id, node) in _nodes)
        {
            int n = counts.GetValueOrDefault(id);
            node.Count.Text = $"{n}";
            // Открытый раздел остаётся на месте, даже когда в нём ничего не нашлось.
            node.Item.Visibility = n > 0 || id == _section ? Visibility.Visible : Visibility.Collapsed;
            if (open && n > 0) node.Item.IsExpanded = true;
        }
        var rows = found.Where(g => _section is not { } s || _book.Inside(g, s)).Select(g => new GoodsRow(_vm, g, _book.Model(g))).ToList();
        // Порядок, выбранный щелчком по заголовку, действует и для нового списка.
        var sort = _list.Items.SortDescriptions.ToList();
        var arrows = _list.Columns.Select(c => c.SortDirection).ToList();
        _list.ItemsSource = rows;
        foreach (var d in sort) _list.Items.SortDescriptions.Add(d);
        for (int i = 0; i < arrows.Count; i++) _list.Columns[i].SortDirection = arrows[i];
        var row = rows.FirstOrDefault(r => r.Goods!.Article == article) ?? _list.Items.OfType<GoodsRow>().FirstOrDefault();
        _list.SelectedItem = row;
        if (row is not null) _list.ScrollIntoView(row);
        else Show(null);
        int total = _book.Catalog.Items.Count;
        _found.Text = total == 0 ? "" : Tr.F($"Прайс от {_book.Catalog.Date:dd.MM.yyyy}. Показано {rows.Count} из {total}");
    }

    private void Show(GoodsRow? r)
    {
        _card.Children.Clear();
        _add.IsEnabled = r is not null;
        _put.IsEnabled = MainViewModel.ToolFor(r?.Model) is not null;
        _put.ToolTip = _put.IsEnabled ? null : Tr.T("Этот товар на план не ставится, его добавляют в смету.");
        ToolTipService.SetShowOnDisabled(_put, true);
        void Text(string text, FontWeight? weight = null, string color = "Ink", double top = 0, double size = Ui.Size) =>
            _card.Children.Add(new TextBox { Text = text, IsReadOnly = true, BorderThickness = new(0), Background = Brushes.Transparent, Padding = new(0), MinHeight = 0, TextWrapping = TextWrapping.Wrap, FontWeight = weight ?? FontWeights.Normal, FontSize = size, Margin = new(-2, top, 0, 0) }.Use(ForegroundProperty, color));
        if (r?.Goods is not { } g)
        {
            Text(_book.Catalog.Items.Count == 0 ? Tr.T("Каталог INTANT не загружен. Нажмите «Загрузить прайс-лист…» и выберите книгу Excel с прайсом INTANT.") : _found.Text.Length > 0 && _all.Count.Text != "0" ? Tr.F($"В этом разделе ничего не найдено. Во всём каталоге найдено: {_all.Count.Text}.") : Tr.T("Ничего не найдено."), color: "Muted");
            return;
        }
        if (r.Photo is { } photo)
        {
            var image = new Image { Source = photo, MaxHeight = 190, Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly };
            RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
            var frame = new Border { CornerRadius = new(4), Padding = new(8), Child = image, Margin = new(0, 0, 0, 10) };
            frame.SetResourceReference(Border.BackgroundProperty, "Photo");
            _card.Children.Add(frame);
        }
        Text(g.Name, FontWeights.SemiBold, size: 13);
        Text(g.Price is null ? Tr.T("Цена по запросу") : Tr.F($"{GoodsRow.Show(_book.Cost(g)!.Value)} за {g.Unit}"), FontWeights.SemiBold, "Link", 8, 16);
        if (g.Price is { } list && _book.Discount > 0) Text(Tr.F($"По прайсу {GoodsRow.Show(list)}, скидка {_book.Discount:0.##} %"), color: "Muted", top: 2);
        if (g.Sale) Text(Tr.T("Распродажа"), color: "Warning", top: 2);

        var facts = new Pairs { Margin = new(0, 12, 0, 0) };
        void Fact(string name, string value)
        {
            if (value.Length == 0) return;
            var title = new TextBlock { Text = name };
            title.SetResourceReference(StyleProperty, "Name");
            var text = new TextBlock { Text = value };
            text.SetResourceReference(StyleProperty, "Value");
            facts.Children.Add(title);
            facts.Children.Add(text);
        }
        Fact(Tr.T("Артикул"), g.Article);
        Fact(Tr.T("Код АГСК"), g.Agsk);
        if (r.Model is { } m)
        {
            Fact(Tr.T("Вид"), Tr.Text(EquipmentEditor.TypeName(m.Type)));
            foreach (var p in Params.For(m.Type)) if (p.Key is not (Param.PurchasePrice or Param.SalePrice) && m.Text(p.Key) is { Length: > 0 } value) Fact(Tr.Text(p.Name), $"{value} {Tr.Text(p.Unit)}".Trim());
        }
        _card.Children.Add(new Border { Child = facts, BorderThickness = new(0) });
        Text(string.Join(" / ", _book.Path(g)), color: "Muted", top: 12);
        if (g.Text.Length > 0) Text(g.Text, top: 8);
    }

    private void Put()
    {
        if (_list.SelectedItem is not GoodsRow { Model: { } m } || MainViewModel.ToolFor(m) is null) return;
        Chosen = m;
        DialogResult = true;
    }

    private async void Import(object sender, RoutedEventArgs e)
    {
        var d = new OpenFileDialog { Filter = Tr.T("Книга Excel (*.xlsx)|*.xlsx"), Title = Tr.T("Прайс-лист INTANT") };
        if (d.ShowDialog(this) != true) return;
        // Прайс с фотографиями читается несколько секунд: окно в это время живое, но занятое.
        (IsEnabled, Mouse.OverrideCursor) = (false, Cursors.Wait);
        Say(Tr.T("Читаю прайс-лист…"));
        try { await Task.Run(() => _vm.ImportGoods(d.FileName)); }
        catch (VisitFileException x) { Say(Tr.Text(x.Message), true); return; }
        finally { (IsEnabled, Mouse.OverrideCursor) = (true, null); }
        Read(new(null, "", "", false, false, null));
        Say(Tr.F($"Каталог обновлён: прайс от {_book.Catalog.Date:dd.MM.yyyy}, товаров {_book.Catalog.Items.Count}, с ценой {_book.Catalog.Items.Count(g => g.Price is not null)}. Цены в открытых проектах не изменились."));
    }

    private void SetDiscount()
    {
        if (InputDialog.Ask(this, Tr.T("Скидка INTANT"), Tr.T("Применить"), (Tr.T("Ваша скидка от цены прайса, %"), $"{_book.Discount:0.##}")) is not { } a) return;
        var place = new Place(_section, _search.Text, _brand.SelectedIndex > 0 ? (string)_brand.SelectedItem : "", _sale.IsChecked == true, _plan.IsChecked == true, (_list.SelectedItem as GoodsRow)?.Goods!.Article);
        _vm.SetGoodsDiscount(TableDialog.Dec(a[0], Tr.T("Скидка"), 0, 99) ?? 0);
        Read(place);
        Say(Tr.T("Скидка действует для новых моделей и строк сметы. Уже добавленное не изменилось."));
    }

    private void Run(Action action)
    {
        try { action(); }
        catch (Exception e) when (e is DomainException or VisitFileException) { Say(Tr.Text(e.Message), true); }
    }

    private void Say(string text, bool error = false) => _message.Use(TextBlock.ForegroundProperty, error ? "Warning" : "Muted").Text = text;
}
