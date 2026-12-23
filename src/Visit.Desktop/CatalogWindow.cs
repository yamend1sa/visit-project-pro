using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using Visit.Application;
using Visit.Core;
using Visit.Infrastructure;

namespace Visit.Desktop;

public sealed class SpecRow(ParamInfo info, string value, string source)
{
    public ParamInfo Info => info;
    public string Name => Tr.Text(info.Name);
    public string Unit => Tr.Text(info.Unit);
    public string Value { get; set; } = value;
    public string Source { get; set; } = source;
}

/// <summary>Карточка модели: бренд, название, характеристики с источниками.</summary>
public sealed class SpecEditor : DockPanel
{
    private readonly ComboBox _brand = new() { IsEditable = true, ItemsSource = CatalogSeed.Brands, Width = 150 };
    private readonly TextBox _name = new(), _note = new();
    private readonly DataGrid _grid = new() { IsReadOnly = false, CanUserAddRows = false, CanUserDeleteRows = false, CanUserSortColumns = false, BorderThickness = new(1), BorderBrush = Theme.Get("Border") };
    private EquipmentModel? _model;

    public SpecEditor()
    {
        var head = new Grid { Margin = new(0, 0, 0, 8) };
        foreach (var w in new[] { GridLength.Auto, new GridLength(1, GridUnitType.Star) }) head.ColumnDefinitions.Add(new() { Width = w });
        for (int i = 0; i < 4; i++) head.RowDefinitions.Add(new() { Height = GridLength.Auto });
        void Put(UIElement e, int row, int column, int span = 1) { Grid.SetRow(e, row); Grid.SetColumn(e, column); Grid.SetColumnSpan(e, span); head.Children.Add(e); }
        Put(new TextBlock { Text = Tr.T("Бренд"), Margin = new(0, 0, 0, 3) }, 0, 0);
        Put(new TextBlock { Text = Tr.T("Модель"), Margin = new(8, 0, 0, 3) }, 0, 1);
        Put(_brand, 1, 0);
        _name.Margin = new(8, 0, 0, 0);
        Put(_name, 1, 1);
        Put(new TextBlock { Text = Tr.T("Примечание"), Margin = new(0, 8, 0, 3) }, 2, 0);
        Put(_note, 3, 0, 2);
        SetDock(head, Dock.Top);
        Children.Add(head);
        Binding To(string path) => new(path) { UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged };
        _grid.Columns.Add(new DataGridTextColumn { Header = Tr.T("Характеристика"), Width = 245, Binding = new Binding("Name") { Mode = BindingMode.OneWay }, IsReadOnly = true });
        _grid.Columns.Add(new DataGridTextColumn { Header = Tr.T("Значение"), Width = 95, Binding = To("Value") });
        _grid.Columns.Add(new DataGridTextColumn { Header = Tr.T("Ед."), Width = 64, Binding = new Binding("Unit") { Mode = BindingMode.OneWay }, IsReadOnly = true });
        _grid.Columns.Add(new DataGridTextColumn { Header = Tr.T("Источник"), Width = new DataGridLength(1, DataGridLengthUnitType.Star), MinWidth = 150, Binding = To("Source") });
        Children.Add(_grid);
    }

    /// <param name="locked">Карточку можно смотреть, но не править.</param>
    public void Load(EquipmentModel? m, bool locked = false)
    {
        _model = m;
        IsEnabled = m is not null;
        _brand.IsEnabled = !locked;
        _name.IsReadOnly = _note.IsReadOnly = _grid.IsReadOnly = locked;
        _brand.Text = m?.Brand ?? "";
        _name.Text = m?.Name ?? "";
        _note.Text = m?.Note ?? "";
        _grid.ItemsSource = m is null ? null : Params.For(m.Type).Select(p => new SpecRow(p, m.Text(p.Key) ?? "", m.SourceOf(p.Key))).ToList();
    }

    /// <exception cref="DomainException">Значение не распознано или нет источника.</exception>
    public EquipmentModel? Read()
    {
        if (_model is not { } m) return null;
        _grid.CommitEdit(DataGridEditingUnit.Row, true);
        if (_name.Text.Trim().Length == 0) throw new DomainException(Tr.T("Укажите название модели."));
        m = m with { Brand = _brand.Text.Trim(), Name = _name.Text.Trim(), Note = _note.Text.Trim() };
        foreach (SpecRow r in _grid.ItemsSource)
        {
            string value = r.Value.Trim(), source = r.Source.Trim();
            // Нетронутое значение сохраняется без округления.
            if (value == (m.Text(r.Info.Key) ?? "") && (value.Length == 0 || source == m.SourceOf(r.Info.Key))) continue;
            if (value.Length > 0 && source.Length == 0) throw new DomainException(Tr.F($"«{r.Name}»: укажите источник значения, например паспорт изделия."));
            if (r.Info.Text) { m = m.With(r.Info.Key, value, source); continue; }
            if (value.Length == 0) { m = m.With(r.Info.Key, (double?)null, ""); continue; }
            bool signed = r.Info.Key is Param.TxPowerDbm or Param.GainDbi;
            if (!NumberConverter.TryParse(value, out var v) || v < 0 && !signed) throw new DomainException(Tr.F($"«{r.Name}»: нужно {(signed ? "" : Tr.T("неотрицательное "))}число."));
            m = m.With(r.Info.Key, v, source);
        }
        return m;
    }
}

/// <summary>Карточки моделей: свои с правкой и поставщика для выбора и копирования.</summary>
public sealed class CatalogWindow : Window
{
    private static readonly string AllBrands = Tr.T("Все бренды");
    private static readonly string[] Sources = [Tr.T("Все модели"), Tr.T("Мои модели"), "INTANT"];
    private sealed record Row(EquipmentModel M, bool Supplier)
    {
        public string Price => M[Param.PurchasePrice] is { } p ? $"{p:#,0.##}" : "";
        public string From => Supplier ? "INTANT" : Tr.T("моя");
    }

    private readonly MainViewModel _vm;
    private readonly List<DeviceType> _types;
    private readonly ComboBox _type = new() { Width = 170 }, _from = new() { Width = 115, Margin = new(6, 0, 0, 0), ItemsSource = Sources }, _brand = new() { Width = 130, Margin = new(6, 0, 0, 0) };
    private readonly Button _save = new() { Content = Tr.T("Сохранить карточку"), HorizontalAlignment = HorizontalAlignment.Left };
    private readonly List<Button> _edits = [];
    private readonly Button _copy;
    private readonly TextBox _search = new() { Width = 190, Margin = new(6, 0, 0, 0), ToolTip = Tr.T("Поиск по бренду и модели") };
    private readonly DataGrid _list = new();
    private readonly SpecEditor _editor = new();
    private readonly Image _photo = new() { Height = 96, HorizontalAlignment = HorizontalAlignment.Left, Margin = new(0, 8, 0, 0) };
    private readonly TextBlock _error = new() { Foreground = Glyphs.Error, TextWrapping = TextWrapping.Wrap, Margin = new(0, 6, 0, 0) };
    private EquipmentModel? _current;
    private bool _loading;

    public EquipmentModel? Chosen { get; private set; }

    private CatalogWindow(Window owner, MainViewModel vm, DeviceType? type, bool pick)
    {
        _vm = vm;
        (Owner, Title, Width, Height, MinWidth, MinHeight) = (owner, pick ? Tr.F($"Выбор модели: {Tr.Low(EquipmentEditor.TypeName(type!.Value))}") : Tr.T("Мои модели"), 1180, 720, 900, 480);
        this.Dress();
        (WindowStartupLocation, ShowInTaskbar, Background) = (WindowStartupLocation.CenterOwner, false, Theme.Get("Panel"));
        _types = [.. Enum.GetValues<DeviceType>().Where(t => Params.For(t).Any(p => p.Key is not (Param.PurchasePrice or Param.SalePrice)))];
        _type.ItemsSource = _types.Select(x => Tr.Text(EquipmentEditor.TypeName(x))).ToList();
        _type.SelectedIndex = Math.Max(0, _types.IndexOf(type ?? DeviceType.Camera));
        _type.IsEnabled = !pick;
        // Для установки выбирают из всего, а правят только свои карточки.
        _from.SelectedIndex = pick ? 0 : 1;
        if (vm.Goods.Models.Count == 0) _from.Visibility = Visibility.Collapsed;
        // Поле получает фокус при открытии: подсказка по клавиатуре закрывала бы список.
        ToolTipService.SetShowsToolTipOnKeyboardFocus(_search, false);
        void Col(string header, string path, double width) => _list.Columns.Add(new DataGridTextColumn { Header = header, Width = width, Binding = new Binding(path) { Mode = BindingMode.OneWay } });
        Col(Tr.T("Бренд"), "M.Brand", 84); Col(Tr.T("Модель"), "M.Name", 268); Col(Tr.T("Закупка, ₸"), "Price", 82); Col(Tr.T("Источник"), "From", 72);

        var root = new DockPanel { Margin = new(14) };
        var filter = new StackPanel { Orientation = Orientation.Horizontal, Margin = new(0, 0, 0, 10), Children = { _type, _from, _brand, _search } };
        DockPanel.SetDock(filter, Dock.Top);
        root.Children.Add(filter);
        var bottom = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new(0, 10, 0, 0) };
        DockPanel.SetDock(bottom, Dock.Bottom);
        if (pick)
        {
            var choose = new Button { Content = Tr.T("Выбрать"), MinWidth = 90, IsDefault = true };
            choose.Click += (_, _) => { if (Leave() && _current is not null) { Chosen = _current; DialogResult = true; } };
            bottom.Children.Add(choose);
        }
        bottom.Children.Add(new Button { Content = pick ? Tr.T("Отмена") : Tr.T("Закрыть"), MinWidth = 90, IsCancel = true, Margin = new(6, 0, 0, 0) });
        root.Children.Add(bottom);

        var body = new Grid();
        body.ColumnDefinitions.Add(new() { Width = new(540) });
        body.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
        var left = new DockPanel { Margin = new(0, 0, 14, 0) };
        var buttons = new WrapPanel { Margin = new(0, 8, 0, 0) };
        Button Add(string text, Action run) { var b = new Button { Content = text }; b.Click += (_, _) => run(); buttons.Children.Add(b); return b; }
        Add(Tr.T("Новая модель"), New); _copy = Add(Tr.T("Копия"), Copy); _edits.AddRange([Add(Tr.T("Удалить"), Delete), Add(Tr.T("Фото…"), Photo), _save]);
        DockPanel.SetDock(buttons, Dock.Bottom);
        left.Children.Add(buttons);
        _list.BorderThickness = new(1);
        _list.BorderBrush = Theme.Get("Border");
        left.Children.Add(_list);
        body.Children.Add(left);
        var right = new DockPanel();
        _save.Click += (_, _) => Commit();
        var note = new TextBlock { Text = Tr.T("В проекте остаётся снимок выбранной карточки: правка каталога его не меняет."), Foreground = Theme.Get("Muted"), Margin = new(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
        DockPanel.SetDock(_save, Dock.Left);
        var under = new StackPanel { Children = { _photo, _error, new DockPanel { Margin = new(0, 8, 0, 0), Children = { _save, note } } } };
        DockPanel.SetDock(under, Dock.Bottom);
        right.Children.Add(under);
        right.Children.Add(_editor);
        Grid.SetColumn(right, 1);
        body.Children.Add(right);
        root.Children.Add(body);
        Content = root;

        _type.SelectionChanged += (_, _) => { if (!_loading && Leave()) Fill(); };
        _from.SelectionChanged += (_, _) => { if (!_loading && Leave()) Fill(); };
        _brand.SelectionChanged += (_, _) => { if (!_loading && Leave()) Fill(keepBrand: true); };
        _search.TextChanged += (_, _) => { if (!_loading && Leave()) Fill(keepBrand: true); };
        _list.SelectionChanged += (_, _) =>
        {
            if (_loading || _list.SelectedItem is not Row r || r.M.Id == _current?.Id) return;
            if (Leave()) Show(r.M); else Select(_current);
        };
        _list.MouseDoubleClick += (_, e) => { if (pick && PickDialog.Ancestor<DataGridRow>(e.OriginalSource as DependencyObject) is not null && Leave() && _current is not null) { Chosen = _current; DialogResult = true; } };
        Closing += (_, e) => { if (Chosen is null && !Leave()) e.Cancel = true; };
        Loaded += (_, _) => { Fill(); _search.Focus(); };
    }

    private DeviceType Type => _types[_type.SelectedIndex];

    private void Fill(bool keepBrand = false, Guid? select = null)
    {
        _loading = true;
        string brand = keepBrand && _brand.SelectedItem is string b ? b : AllBrands;
        int from = _from.SelectedIndex;
        var all = _vm.Catalog.Models.Where(_ => from != 2).Concat(_vm.Goods.Models.Where(_ => from != 1)).Where(m => m.Type == Type).ToList();
        List<string> brands = [AllBrands, .. CatalogSeed.Brands.Concat(all.Select(m => m.Brand)).Where(x => x.Length > 0).Distinct().Order(StringComparer.CurrentCulture)];
        _brand.ItemsSource = brands;
        _brand.SelectedItem = brands.Contains(brand) ? brand : AllBrands;
        var rows = all.Where(m => (brand == AllBrands || m.Brand == brand) && Core.Search.Has($"{m.Title} {m.Note}", _search.Text)).OrderBy(m => m.Brand, StringComparer.CurrentCulture).ThenBy(m => m[Param.Ports] ?? m[Param.Units] ?? m[Param.CapacityTb] ?? 0).ThenBy(m => m.Name, StringComparer.CurrentCulture).Select(m => new Row(m, Supplied(m))).ToList();
        _list.ItemsSource = rows;
        var row = rows.FirstOrDefault(r => r.M.Id == (select ?? _current?.Id)) ?? rows.FirstOrDefault();
        _list.SelectedItem = row;
        if (row is not null) _list.ScrollIntoView(row);
        _loading = false;
        Show(row?.M);
    }

    private void Select(EquipmentModel? m)
    {
        _loading = true;
        _list.SelectedItem = (_list.ItemsSource as IEnumerable<Row>)?.FirstOrDefault(r => r.M.Id == m?.Id);
        _loading = false;
    }

    private void Show(EquipmentModel? m)
    {
        _current = m;
        bool locked = m is not null && Supplied(m);
        _editor.Load(m, locked);
        foreach (var button in _edits) button.IsEnabled = m is not null && !locked;
        _copy.IsEnabled = m is not null;
        bool filtered = _search.Text.Trim().Length > 0 || _brand.SelectedItem is string brand && brand != AllBrands;
        _error.Foreground = locked || m is null ? Theme.Get("Muted") : Glyphs.Error;
        _error.Text = m is null ? filtered ? Tr.T("Ничего не найдено.") : Tr.T("В этом разделе карточек нет. Нажмите «Новая модель».") : locked ? Tr.T("Карточка из каталога INTANT. Чтобы изменить её, сделайте копию.") : "";
        _photo.Source = m is not null && _vm.Photo(m) is { Data: { } data } ? Bitmap(data) : null;
    }

    private void Fail(string text) => (_error.Foreground, _error.Text) = (Glyphs.Error, text);
    private bool Supplied(EquipmentModel m) => _vm.Goods.Of(m.Id) is not null;

    public static BitmapSource? Bitmap(byte[] data)
    {
        try
        {
            var b = new BitmapImage();
            b.BeginInit();
            b.CacheOption = BitmapCacheOption.OnLoad;
            b.DecodePixelHeight = 192;
            b.StreamSource = new MemoryStream(data);
            b.EndInit();
            b.Freeze();
            return b;
        }
        catch (Exception e) when (e is NotSupportedException or IOException or FileFormatException or ArgumentException) { return null; }
    }

    /// <summary>Перед уходом с карточки несохранённые правки предлагается сохранить.</summary>
    private bool Leave()
    {
        try
        {
            if (_current is null || Supplied(_current) || _editor.Read() is not { } m || Same(m, _current)) return true;
        }
        catch (DomainException) { }
        return Message.YesNo(this, Title, Tr.F($"Сохранить изменения карточки «{_current!.Title}»?"), Tr.T("Сохранить"), Tr.T("Не сохранять")) switch
        {
            true => Commit(), false => Revert(), _ => false,
        };
    }

    private bool Revert() { _editor.Load(_current); return true; }
    private static bool Same(EquipmentModel a, EquipmentModel b) => a.Brand == b.Brand && a.Name == b.Name && a.Note == b.Note && a.PhotoFile == b.PhotoFile && a.Specs.SequenceEqual(b.Specs);

    private bool Commit()
    {
        try
        {
            if (_editor.Read() is not { } m) return false;
            if (_vm.Catalog.Models.Any(x => x.Id != m.Id && x.Type == m.Type && string.Equals(x.Title, m.Title, StringComparison.CurrentCultureIgnoreCase))) throw new DomainException(Tr.F($"Модель «{m.Title}» уже есть."));
            Store([.. _vm.Catalog.Models.Where(x => x.Id != m.Id), m]);
            _current = m;
            Fill(keepBrand: true, m.Id);
            return true;
        }
        catch (Exception e) when (e is DomainException or VisitFileException) { Fail(Tr.Text(e.Message)); return false; }
    }

    private void Store(IReadOnlyList<EquipmentModel> models) => _vm.Catalog.Save(models);

    private void New() => Insert(EquipmentModel.Create(Type, _brand.SelectedItem is string b && b != AllBrands ? b : "", "Новая модель", ""));
    private void Copy()
    {
        if (_current is not { } m) return;
        var copy = m with { Id = Guid.NewGuid(), Name = m.Name + " — копия" };
        // Фотография поставщика лежит в его каталоге: своей карточке нужна своя.
        try { if (Supplied(m)) copy = copy with { PhotoFile = _vm.Photo(m) is { Data: { } data } photo ? _vm.Catalog.AddPhoto(data, Path.GetExtension(photo.FileName)) : null }; }
        catch (VisitFileException e) { Fail(Tr.Text(e.Message)); return; }
        Insert(copy);
    }

    private void Insert(EquipmentModel m)
    {
        if (!Leave()) return;
        for (int n = 2; _vm.Catalog.Models.Any(x => x.Type == m.Type && x.Title == m.Title); n++) m = m with { Name = $"{m.Name.Split(" №")[0]} №{n}" };
        try { Store([.. _vm.Catalog.Models, m]); }
        catch (VisitFileException e) { Fail(Tr.Text(e.Message)); return; }
        _current = m;
        _loading = true;
        _search.Text = "";
        if (_from.SelectedIndex == 2) _from.SelectedIndex = 1;
        _loading = false;
        Fill(keepBrand: true, m.Id);
    }

    private void Delete()
    {
        if (_current is not { } m || !Message.Agree(this, Title, Tr.F($"Удалить карточку «{m.Title}» из каталога? В проектах снимок сохранится."), Tr.T("Удалить"))) return;
        try { Store([.. _vm.Catalog.Models.Where(x => x.Id != m.Id)]); }
        catch (VisitFileException e) { Fail(Tr.Text(e.Message)); return; }
        _current = null;
        Fill(keepBrand: true);
    }

    private void Photo()
    {
        if (_current is null || !Leave()) return;
        var d = new OpenFileDialog { Filter = Tr.T("Изображения|*.jpg;*.jpeg;*.png"), Title = Tr.T("Фотография модели") };
        if (d.ShowDialog(this) != true) return;
        try
        {
            var data = File.ReadAllBytes(d.FileName);
            if (data.LongLength > 5 << 20 || Bitmap(data) is null) throw new DomainException(Tr.T("Нужен файл JPG или PNG размером до 5 МБ."));
            var m = _current with { PhotoFile = _vm.Catalog.AddPhoto(data, Path.GetExtension(d.FileName)) };
            Store([.. _vm.Catalog.Models.Where(x => x.Id != m.Id), m]);
            Fill(keepBrand: true, m.Id);
        }
        catch (Exception e) when (e is DomainException or VisitFileException or IOException or UnauthorizedAccessException) { Fail(Tr.Text(e.Message)); }
    }

    public static void Browse(Window owner, MainViewModel vm) => new CatalogWindow(owner, vm, null, false).ShowDialog();
    public static EquipmentModel? Pick(Window owner, MainViewModel vm, DeviceType type) => new CatalogWindow(owner, vm, type, true) is var w && w.ShowDialog() == true ? w.Chosen : null;

    /// <summary>Правка снимка модели в проекте. Правка действует на все устройства с этим снимком.</summary>
    public static EquipmentModel? Edit(Window owner, EquipmentModel m, int devices)
    {
        var editor = new SpecEditor { Width = 640, Height = 430 };
        editor.Load(m);
        var error = new TextBlock { Foreground = Glyphs.Error, TextWrapping = TextWrapping.Wrap, Margin = new(0, 6, 0, 8), Width = 640, HorizontalAlignment = HorizontalAlignment.Left };
        var panel = new StackPanel { Margin = new(18), Children = { new TextBlock { Text = Tr.F($"Снимок модели в проекте. Устройств с ним: {devices}. Каталог не меняется."), Margin = new(0, 0, 0, 10) }, editor, error } };
        var window = InputDialog.Shell(owner, Tr.T("Характеристики модели"), panel, Tr.T("Применить"));
        EquipmentModel? result = null;
        window.Closing += (_, e) =>
        {
            if (window.DialogResult != true) return;
            try { result = editor.Read(); } catch (DomainException x) { error.Text = Tr.Text(x.Message); e.Cancel = true; }
        };
        window.ShowDialog();
        return result;
    }
}
