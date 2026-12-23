using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media.Imaging;
using Visit.Application;
using Visit.Core;

namespace Visit.Desktop;

/// <summary>Каталог в левой панели: поиск, фото и выбор модели для установки на план.</summary>
public sealed class CatalogPanel : DockPanel
{
    private sealed record Row(EquipmentModel Model, MainViewModel Vm)
    {
        public DeviceType Type => Model.Type;
        public string Title => Model.Title;
        public string Kind => Tr.Text(EquipmentEditor.TypeName(Model.Type));
        // Привязка запрашивает фото только у видимых строк.
        public BitmapSource? Photo => (Vm.Catalog.Photo(Model) ?? (Model.PhotoId is { } p ? Vm.State.Attachments.GetValueOrDefault(p) : null)) is { Data: { } data } ? CatalogWindow.Bitmap(data) : null;
        public Visibility NoPhoto => Model.PhotoFile is null && Model.PhotoId is null ? Visibility.Visible : Visibility.Collapsed;
        public override string ToString() => $"{Kind}: {Title}";
    }

    private MainViewModel _vm = null!;
    private readonly TextBox _search = new() { ToolTip = Tr.T("Марка, модель или тип") };
    private readonly ListBox _list = new() { BorderThickness = new(0) };
    private readonly TextBlock _note = new() { TextWrapping = TextWrapping.Wrap, Margin = new(8, 4, 8, 6) };

    public CatalogPanel()
    {
        var top = new StackPanel { Margin = new(8, 4, 8, 4), Children = { new TextBlock { Text = Tr.T("Поиск"), Margin = new(0, 0, 0, 3) }.Use(TextBlock.ForegroundProperty, "Muted"), _search } };
        SetDock(top, Dock.Top);
        _note.Use(TextBlock.ForegroundProperty, "Muted");
        SetDock(_note, Dock.Bottom);
        Children.Add(top);
        Children.Add(_note);
        Children.Add(_list);
        _list.Use(Control.BackgroundProperty, "Panel");
        ScrollViewer.SetHorizontalScrollBarVisibility(_list, ScrollBarVisibility.Disabled);
        System.Windows.Automation.AutomationProperties.SetName(_search, Tr.T("Поиск в каталоге"));
        System.Windows.Automation.AutomationProperties.SetName(_list, Tr.T("Модели каталога"));

        var icon = new FrameworkElementFactory(typeof(DeviceIcon));
        icon.SetBinding(DeviceIcon.TypeProperty, new Binding(nameof(Row.Type)) { Mode = BindingMode.OneWay });
        icon.SetBinding(VisibilityProperty, new Binding(nameof(Row.NoPhoto)) { Mode = BindingMode.OneWay });
        var photo = new FrameworkElementFactory(typeof(Image));
        photo.SetBinding(Image.SourceProperty, new Binding(nameof(Row.Photo)) { Mode = BindingMode.OneWay });
        var picture = new FrameworkElementFactory(typeof(Grid));
        picture.SetValue(WidthProperty, 40.0);
        picture.SetValue(HeightProperty, 40.0);
        picture.SetValue(MarginProperty, new Thickness(0, 2, 8, 2));
        picture.SetValue(DockProperty, Dock.Left);
        picture.AppendChild(icon);
        picture.AppendChild(photo);
        FrameworkElementFactory Line(string path, string color)
        {
            var t = new FrameworkElementFactory(typeof(TextBlock));
            t.SetBinding(TextBlock.TextProperty, new Binding(path) { Mode = BindingMode.OneWay });
            t.SetValue(TextBlock.TextWrappingProperty, TextWrapping.Wrap);
            t.SetResourceReference(TextBlock.ForegroundProperty, color);
            return t;
        }
        var text = new FrameworkElementFactory(typeof(StackPanel));
        text.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        text.AppendChild(Line(nameof(Row.Title), "Ink"));
        text.AppendChild(Line(nameof(Row.Kind), "Muted"));
        var row = new FrameworkElementFactory(typeof(DockPanel));
        row.AppendChild(picture);
        row.AppendChild(text);
        _list.ItemTemplate = new DataTemplate { VisualTree = row };

        _search.TextChanged += (_, _) => Fill();
        _list.SelectionChanged += (_, _) => { if (_list.SelectedItem is Row r) Choose(r.Model); };
        IsVisibleChanged += (_, _) => { if (IsVisible) Fill(); };
    }

    public void Bind(MainViewModel vm)
    {
        _vm = vm;
        // Инструмент сменили: ту же модель должно быть можно выбрать снова.
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainViewModel.Tool) && _list.SelectedItem is Row r && vm.Tool.ToString() != r.Type.ToString()) _list.SelectedItem = null;
        };
    }

    /// <summary>Перечитывает каталог: он мог измениться в своём окне.</summary>
    public void Fill()
    {
        var words = _search.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var all = _vm.AllModels.Where(m => Enum.TryParse<Tool>(m.Type.ToString(), out _)).ToList();
        List<Row> rows = [.. all.Select(m => new Row(m, _vm)).Where(r => words.All(w => r.ToString().Contains(w, StringComparison.CurrentCultureIgnoreCase)))
            .OrderBy(r => r.Type).ThenBy(r => r.Title, StringComparer.CurrentCulture)];
        _list.ItemsSource = rows;
        _note.Text = all.Count == 0 ? Tr.T("Каталог пуст. Добавьте модели: «Оборудование → Каталог…».") : rows.Count == 0 ? Tr.T("Ничего не найдено.") : Tr.F($"Моделей: {rows.Count}. Выберите модель и щёлкните место на плане.");
    }

    private void Choose(EquipmentModel m)
    {
        _vm.View = CenterView.Plan;
        _vm.LastModels[m.Type] = m;
        _vm.Tool = Enum.Parse<Tool>(m.Type.ToString());
        _vm.Status = Tr.F($"{m.Title}: щёлкните место установки. Esc — закончить.");
    }
}
