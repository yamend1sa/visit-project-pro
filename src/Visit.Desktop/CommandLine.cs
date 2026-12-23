using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using Visit.Application;

namespace Visit.Desktop;

public sealed record CommandItem(string Title, string Place, string Keys, string? Icon, Action Run)
{
    public override string ToString() => Title;
}

/// <summary>Поле командной строки: по части названия находит инструмент или пункт меню и выполняет его клавишей Enter.</summary>
public sealed class CommandLine : Grid
{
    private const int Shown = 9;
    private readonly TextBox _box = new() { BorderThickness = new(0), Padding = new(3, 2, 5, 2) };
    private readonly TextBlock _keys = new() { Text = HotKeys.Of("command"), IsHitTestVisible = false, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 9, 0) };
    private readonly ListBox _list = new() { BorderThickness = new(0), MinWidth = 380, Focusable = false };
    private readonly TextBlock _none = new() { Text = Tr.T("Ничего не найдено."), MinWidth = 380, Margin = new(8, 5, 8, 5) };
    private readonly Popup _popup;
    private IReadOnlyList<CommandItem> _all = [];

    /// <summary>Список команд: читается при каждом вводе заново, чтобы клавиши и названия были свежими.</summary>
    public Func<IReadOnlyList<CommandItem>>? Source { get; set; }
    /// <summary>Работа со строкой закончена: клавиши возвращаются чертежу.</summary>
    public event Action? Done;

    public CommandLine()
    {
        AutomationProperties.SetName(_box, Tr.T("Командная строка"));
        Paint.SetHint(_box, Tr.T("Введите команду"));
        _box.Use(Control.BackgroundProperty, "Field");
        _keys.Use(TextBlock.ForegroundProperty, "Muted");
        var sign = new Icon { Kind = "terminal", Margin = new(8, 0, 2, 0), VerticalAlignment = VerticalAlignment.Center };
        ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        ColumnDefinitions.Add(new());
        SetColumn(_box, 1);
        SetColumn(_keys, 1);
        _list.Use(Control.BackgroundProperty, "Surface");
        _none.Use(TextBlock.ForegroundProperty, "Muted");
        var frame = new Border { Child = new Grid { Children = { _list, _none } }, BorderThickness = new(1), Padding = new(1) };
        frame.Use(Border.BackgroundProperty, "Surface").Use(Border.BorderBrushProperty, "ButtonEdge");
        _popup = new() { Child = frame, PlacementTarget = this, Placement = PlacementMode.Custom, CustomPopupPlacementCallback = Above, StaysOpen = false, Focusable = false };
        Children.Add(sign);
        Children.Add(_box);
        Children.Add(_keys);
        Children.Add(_popup);
        _box.TextChanged += (_, _) => Find();
        _box.GotKeyboardFocus += (_, _) => { _all = Source?.Invoke() ?? []; Find(); };
        _box.LostKeyboardFocus += (_, _) => _popup.IsOpen = false;
        _box.PreviewKeyDown += OnKey;
        _list.PreviewMouseLeftButtonUp += (_, e) => { if (PickDialog.Ancestor<ListBoxItem>(e.OriginalSource as DependencyObject)?.DataContext is CommandItem c) { e.Handled = true; Run(c); } };

        FrameworkElementFactory Cell(string path, string? color, Dock dock, double left)
        {
            var t = new FrameworkElementFactory(typeof(TextBlock));
            t.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding(path) { Mode = System.Windows.Data.BindingMode.OneWay });
            t.SetValue(DockPanel.DockProperty, dock);
            t.SetValue(MarginProperty, new Thickness(left, 0, 0, 0));
            if (color is not null) t.SetResourceReference(TextBlock.ForegroundProperty, color);
            return t;
        }
        var row = new FrameworkElementFactory(typeof(DockPanel));
        row.AppendChild(Cell(nameof(CommandItem.Keys), "Link", Dock.Right, 16));
        row.AppendChild(Cell(nameof(CommandItem.Place), "Muted", Dock.Right, 24));
        row.AppendChild(Cell(nameof(CommandItem.Title), null, Dock.Left, 0));
        _list.ItemTemplate = new() { VisualTree = row };
        _list.HorizontalContentAlignment = HorizontalAlignment.Stretch;
    }

    // Строка стоит у правого края окна: список шире неё и растёт влево.
    private static CustomPopupPlacement[] Above(Size popup, Size target, Point offset) => [new(new(target.Width - popup.Width, -popup.Height), PopupPrimaryAxis.None)];

    public void Begin() { _box.Focus(); _box.SelectAll(); }

    private void Find()
    {
        string text = _box.Text.Trim();
        _keys.Visibility = _box.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        var found = Search(_all, text);
        _list.ItemsSource = found;
        _list.SelectedIndex = found.Count > 0 ? 0 : -1;
        _list.Visibility = found.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        _none.Visibility = found.Count > 0 ? Visibility.Collapsed : Visibility.Visible;
        _popup.IsOpen = text.Length > 0 && _box.IsKeyboardFocused;
    }

    /// <summary>Сначала названия, которые начинаются с введённого, потом те, где есть все слова.</summary>
    private static List<CommandItem> Search(IReadOnlyList<CommandItem> all, string text)
    {
        var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return [.. all.Where(c => words.All(w => c.Title.Contains(w, StringComparison.CurrentCultureIgnoreCase))).DistinctBy(c => c.Title)
            .OrderBy(c => c.Title.StartsWith(text, StringComparison.CurrentCultureIgnoreCase) ? 0 : 1).ThenBy(c => c.Title.Length).Take(Shown)];
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Down or Key.Up when _list.Items.Count > 0:
                _list.SelectedIndex = Math.Clamp(_list.SelectedIndex + (e.Key == Key.Down ? 1 : -1), 0, _list.Items.Count - 1);
                e.Handled = true;
                break;
            case Key.Enter:
                e.Handled = true;
                if (_popup.IsOpen && _list.SelectedItem is CommandItem c) Run(c);
                break;
            case Key.Escape:
                e.Handled = true;
                Close();
                break;
        }
    }

    private void Close() { _box.Text = ""; _popup.IsOpen = false; Done?.Invoke(); }

    // Команда может открыть окно: строка сначала закрывается, иначе список остался бы висеть поверх.
    private void Run(CommandItem c) { Close(); Dispatcher.BeginInvoke(c.Run, DispatcherPriority.Background); }
}
