using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Shapes;
using Visit.Application;

namespace Visit.Desktop;

/// <summary>Команда ленты.</summary>
/// <param name="Title">Подпись — та же, что в меню; многоточие в конце на кнопке не показывается.</param>
/// <param name="Key">Имя команды из <see cref="HotKeys"/>, если у неё есть клавиши.</param>
/// <param name="On">Для переключателей: включено ли сейчас.</param>
public sealed record RibbonCommand(string Title, string Icon, Action Run, string? Key = null, string? About = null, Func<bool>? On = null, object? Tip = null)
{
    public string Label => Title.TrimEnd('…');
}

/// <summary>Лента команд: вкладки, под ними группы крупных и мелких кнопок с подписями. Двойной щелчок по вкладке сворачивает ленту.</summary>
/// <remarks>Когда окно узкое, группы справа по одной сворачиваются в кнопку, которая открывает их содержимое.</remarks>
public sealed class Ribbon : DockPanel
{
    private readonly StackPanel _heads = new() { Orientation = Orientation.Horizontal };
    private readonly Border _body = new() { BorderThickness = new(0, 0, 0, 1), Height = 93, ClipToBounds = true };
    private readonly List<(ToggleButton Button, Func<bool> On)> _toggles = [];
    private readonly List<(string Tab, RibbonCommand Command)> _commands = [];
    private readonly Icon _fold = new() { Kind = "up", Mono = true };

    /// <summary>Команда выполнена мышью.</summary>
    public event Action? Used;
    /// <summary>Ленту свернули или развернули.</summary>
    public event Action<bool>? Folded;

    public Ribbon()
    {
        LastChildFill = true;
        var fold = new Button { Content = _fold, VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 4, 0), ToolTip = Tr.T("Свернуть или развернуть ленту"), Focusable = false };
        fold.SetResourceReference(StyleProperty, "IconButton");
        AutomationProperties.SetName(fold, Tr.T("Свернуть или развернуть ленту"));
        fold.Click += (_, _) => Fold(!IsFolded);
        // Слева место кнопки программы.
        var top = new DockPanel { Height = 26 }.Use(BackgroundProperty, "Panel");
        _heads.Margin = new(54, 0, 0, 0);
        SetDock(fold, Dock.Right);
        top.Children.Add(fold);
        top.Children.Add(_heads);
        SetDock(top, Dock.Top);
        Children.Add(top);

        _body.Use(Border.BorderBrushProperty, "Border").Use(Border.BackgroundProperty, "Surface");
        Children.Add(_body);
    }

    /// <summary>Все кнопки ленты и вкладки, на которых они стоят.</summary>
    public IReadOnlyList<(string Tab, RibbonCommand Command)> Commands => _commands;

    public bool IsFolded => _body.Visibility != Visibility.Visible;

    public void Fold(bool folded, bool tell = true)
    {
        _body.Visibility = folded ? Visibility.Collapsed : Visibility.Visible;
        _fold.Kind = folded ? "down" : "up";
        if (tell) Folded?.Invoke(folded);
    }

    public void Add(string title, params RibbonGroup[] groups)
    {
        var body = new RibbonRow();
        foreach (var g in groups) body.Children.Add(g);
        // Кнопки созданы раньше вкладки: те, что ещё без неё, относятся к этой.
        for (int i = _commands.Count - 1; i >= 0 && _commands[i].Tab.Length == 0; i--) _commands[i] = (title, _commands[i].Command);
        var head = new RadioButton { Content = title, GroupName = "ribbon" };
        head.SetResourceReference(StyleProperty, "Tab");
        head.Checked += (_, _) => _body.Child = body;
        head.Click += (_, _) => { if (IsFolded) Fold(false); };
        head.MouseDoubleClick += (_, e) => { if (e.ChangedButton == MouseButton.Left) Fold(true); };
        _heads.Children.Add(head);
        if (_heads.Children.Count == 1) head.IsChecked = true;
    }

    /// <param name="icon">Значок кнопки, в которую группа сворачивается.</param>
    public RibbonGroup Group(string title, string icon, params UIElement[] items)
    {
        var g = new RibbonGroup(title, icon, items);
        Used += g.Close;
        return g;
    }

    /// <summary>Крупная кнопка: значок и подпись под ним.</summary>
    public UIElement Big(RibbonCommand c) => Button(c, true);

    /// <summary>Крупный значок с подписью в одну-две строки.</summary>
    internal static StackPanel Face(string icon, string title) => new()
    {
        VerticalAlignment = VerticalAlignment.Top,
        Children =
        {
            new Icon { Kind = icon, Size = 32, HorizontalAlignment = HorizontalAlignment.Center },
            new TextBlock { Text = title, FontSize = 11.5, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, MaxWidth = Math.Max(88, TwoLines(title)), Margin = new(0, 2, 0, 0), LineHeight = 13, LineStackingStrategy = LineStackingStrategy.BlockLineHeight },
        },
    };

    // Наименьшая ширина, при которой подпись занимает не больше двух строк: третью закрыло бы название группы.
    private static double TwoLines(string title)
    {
        var words = title.Split(' ');
        return Enumerable.Range(1, words.Length).Min(n => Math.Max(Ui.Width(string.Join(' ', words[..n]), 11.5), Ui.Width(string.Join(' ', words[n..]), 11.5))) + 2;
    }

    /// <summary>Столбцы мелких кнопок, по три в каждом.</summary>
    public UIElement Small(params RibbonCommand[] commands)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var three in commands.Chunk(3))
        {
            var column = new StackPanel();
            foreach (var c in three) column.Children.Add(Button(c, false));
            row.Children.Add(column);
        }
        return row;
    }

    /// <summary>Подписанные поля столбцом, по три.</summary>
    public static UIElement Fields(params (string Title, FrameworkElement Field)[] fields)
    {
        var grid = new Grid { Margin = new(6, 0, 4, 0), VerticalAlignment = VerticalAlignment.Top };
        grid.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new());
        for (int i = 0; i < fields.Length; i++)
        {
            grid.RowDefinitions.Add(new() { Height = new(23) });
            var (title, field) = fields[i];
            var label = new TextBlock { Text = title, VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 7, 0) }.Use(TextBlock.ForegroundProperty, "Muted");
            field.VerticalAlignment = VerticalAlignment.Center;
            AutomationProperties.SetName(field, title);
            Grid.SetRow(label, i);
            Grid.SetRow(field, i);
            Grid.SetColumn(field, 1);
            grid.Children.Add(label);
            grid.Children.Add(field);
        }
        return grid;
    }

    private ButtonBase Button(RibbonCommand c, bool big)
    {
        _commands.Add(("", c));
        FrameworkElement content = big ? Face(c.Icon, c.Label) : new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Children = { new Icon { Kind = c.Icon }, new TextBlock { Text = c.Label, FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center, Margin = new(6, 0, 0, 0) } },
        };
        ButtonBase b = c.On is null ? new Button() : new ToggleButton();
        b.Content = content;
        b.SetResourceReference(StyleProperty, big ? "RibbonBig" : "RibbonSmall");
        b.ToolTip = c.Tip ?? Tools.Tip(c.Label, c.Key is { } k ? HotKeys.Of(k) : "", c.About);
        AutomationProperties.SetName(b, c.Label);
        b.Click += (_, _) => { c.Run(); Refresh(); Used?.Invoke(); };
        if (c.On is { } on) _toggles.Add(((ToggleButton)b, on));
        return b;
    }

    /// <summary>Обновляет нажатые кнопки: инструмент, вид и настройки меняются и без ленты.</summary>
    public void Refresh() { foreach (var (b, on) in _toggles) b.IsChecked = on(); }
}

/// <summary>Группа ленты: кнопки с названием внизу либо, когда не хватает места, одна кнопка, под которой они открываются.</summary>
public sealed class RibbonGroup : Panel
{
    private readonly DockPanel _full;
    private readonly ToggleButton _brief;
    private readonly Border _sheet = new() { BorderThickness = new(1) };
    private readonly Popup _popup;
    private double _width;

    public RibbonGroup(string title, string icon, IEnumerable<UIElement> items)
    {
        ClipToBounds = true;
        var name = new TextBlock { Text = title, FontSize = 11, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new(8, 0, 8, 0) }.Use(TextBlock.ForegroundProperty, "Muted");
        var foot = new Border { Height = 18, Child = name }.Use(Border.BackgroundProperty, "TotalRow");
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new(3, 3, 3, 2), VerticalAlignment = VerticalAlignment.Top };
        foreach (var i in items) row.Children.Add(i);
        DockPanel.SetDock(foot, Dock.Bottom);
        _full = new DockPanel { Children = { Line(), foot, row } };

        var face = Ribbon.Face(icon, title);
        face.Children.Add(new Path { Data = System.Windows.Media.Geometry.Parse("M0,0 L3.5,4 L7,0 Z"), HorizontalAlignment = HorizontalAlignment.Center, Margin = new(0, 4, 0, 0) }.Use(Shape.FillProperty, "Muted"));
        _brief = new ToggleButton { Content = face, Height = 88, Margin = new(3, 2, 3, 2), VerticalAlignment = VerticalAlignment.Top };
        _brief.SetResourceReference(StyleProperty, "RibbonBig");
        AutomationProperties.SetName(_brief, title);
        Children.Add(_full);
        Children.Add(new DockPanel { Children = { Line(), _brief } });

        _sheet.Use(Border.BackgroundProperty, "Surface").Use(Border.BorderBrushProperty, "ButtonEdge");
        _popup = new() { Child = _sheet, PlacementTarget = this, Placement = PlacementMode.Bottom, StaysOpen = false, Focusable = false };
        // Кнопки всегда одни и те же: на время показа они переходят из ленты в окошко.
        _brief.Checked += (_, _) => { Children.Remove(_full); _sheet.Child = _full; _popup.IsOpen = true; };
        _popup.Closed += (_, _) => { _sheet.Child = null; if (!Children.Contains(_full)) Children.Insert(0, _full); _brief.IsChecked = false; };
        // Щелчок по нажатой кнопке закрывает окошко, а не открывает его снова.
        _brief.PreviewMouseLeftButtonDown += (_, e) => { if (_popup.IsOpen) { e.Handled = true; Close(); } };

        static Rectangle Line()
        {
            var line = new Rectangle { Width = 1 }.Use(Shape.FillProperty, "Border");
            DockPanel.SetDock(line, Dock.Right);
            return line;
        }
    }

    public bool Folded { get; private set; }

    public void Fold(bool folded)
    {
        if (Folded == folded) return;
        Folded = folded;
        KeyboardNavigation.SetTabNavigation(_full, folded ? KeyboardNavigationMode.None : KeyboardNavigationMode.Continue);
        InvalidateMeasure();
    }

    public void Close() => _popup.IsOpen = false;

    private UIElement Brief => Children[^1];

    protected override Size MeasureOverride(Size available)
    {
        var any = new Size(double.PositiveInfinity, available.Height);
        if (Children.Contains(_full)) { _full.Measure(any); _width = _full.DesiredSize.Width; }
        Brief.Measure(any);
        return new(Folded ? Brief.DesiredSize.Width : _width, Math.Max(_full.DesiredSize.Height, Brief.DesiredSize.Height));
    }

    protected override Size ArrangeOverride(Size final)
    {
        // Скрытая половина стоит за краем: так её не нужно убирать из дерева при каждом изменении ширины окна.
        const double away = -20000;
        if (Children.Contains(_full)) _full.Arrange(new(Folded ? away : 0, 0, _width, final.Height));
        Brief.Arrange(new(Folded ? 0 : away, 0, Brief.DesiredSize.Width, final.Height));
        return final;
    }
}

/// <summary>Группы одной вкладки. Не помещаются все — сворачиваются по одной, начиная справа.</summary>
public sealed class RibbonRow : Panel
{
    protected override Size MeasureOverride(Size available)
    {
        double total = 0, height = 0;
        var groups = Children.OfType<RibbonGroup>().ToList();
        foreach (var g in groups) { g.Fold(false); g.Measure(new(double.PositiveInfinity, available.Height)); total += g.DesiredSize.Width; }
        for (int i = groups.Count - 1; i >= 0 && total > available.Width; i--)
        {
            total -= groups[i].DesiredSize.Width;
            groups[i].Fold(true);
            groups[i].Measure(new(double.PositiveInfinity, available.Height));
            total += groups[i].DesiredSize.Width;
        }
        foreach (var g in groups) height = Math.Max(height, g.DesiredSize.Height);
        return new(double.IsInfinity(available.Width) ? total : Math.Min(total, available.Width), height);
    }

    protected override Size ArrangeOverride(Size final)
    {
        double x = 0;
        foreach (UIElement g in Children) { g.Arrange(new(x, 0, g.DesiredSize.Width, final.Height)); x += g.DesiredSize.Width; }
        return final;
    }
}
