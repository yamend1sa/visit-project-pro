using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Shapes;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using Visit.Application;
using Visit.Core;
using Visit.Infrastructure;

namespace Visit.Desktop;

/// <summary>Стены, двери и окна, найденные на подложке и ждущие решения инженера.</summary>
public sealed partial class MainViewModel
{
    [ObservableProperty] public partial FoundPlan? Found { get; private set; }

    /// <summary>Предложение для показанного плана.</summary>
    public FoundPlan? ShownFound => Found is { } f && IsPlan && f.Plan.FloorId == FloorId ? f : null;

    /// <summary>Предложение появилось, изменилось или закрыто.</summary>
    public event Action? FoundChanged;

    partial void OnFoundChanged(FoundPlan? value) => FoundMoved();

    /// <summary>Предложение показано или скрыто: сменился этаж, вид или само предложение.</summary>
    private void FoundMoved()
    {
        OnPropertyChanged(nameof(ShownFound));
        FoundChanged?.Invoke();
        Redraw?.Invoke();
    }

    /// <summary>Показывает предложение. Начатое на плане рисование не прерывается.</summary>
    public void Offer(FoundPlan f, bool keepTool)
    {
        FloorId = f.Plan.FloorId;
        View = CenterView.Plan;
        if (!keepTool) Tool = Tool.Select;
        Selection = default;
        Found = f;
        Status = !f.Items.Any(f.Taken) ? Tr.T("Уверенно узнать стены, двери и окна не удалось. Сомнительные показаны пунктиром: щёлкните верные или уменьшите строгость отбора справа.")
            : Tr.F($"Найдено на подложке: {Say(f, k => f.Count(k).Taken)}. Щелчок убирает или возвращает предмет, Enter — добавить на план, Esc — отменить.");
    }

    public void EditFound(Action<FoundPlan> change)
    {
        if (Found is not { } f) return;
        change(f);
        FoundChanged?.Invoke();
        Redraw?.Invoke();
    }

    /// <summary>Проект изменился: начерченное вручную больше не предлагается, а предложение по другой подложке теряет смысл.</summary>
    private void FollowFound()
    {
        if (Found is not { } f) return;
        if (f.Fits(State)) { f.Compare(State); FoundChanged?.Invoke(); }
        else Found = null;
    }

    public void AcceptFound()
    {
        if (Found is not { } f) return;
        string counts = Say(f, k => f.Count(k).Taken);
        if (!Try(Tr.T("Стены, двери и окна с подложки"), s => f.Apply(s).State, movesPins: f.Straighten)) return;
        Found = null;
        Status = Tr.F($"Добавлено на план: {counts}. Отменить — Ctrl+Z.");
    }

    public void CancelFound()
    {
        Found = null;
        Status = Tr.T("Найденное не добавлено, проект не изменён.");
    }

    private static string Say(FoundPlan f, Func<PlanObjectKind, int> count) =>
        Tr.F($"стен {count(PlanObjectKind.Wall)}, дверей {count(PlanObjectKind.Door)}, окон {count(PlanObjectKind.Window)}");
}

/// <summary>Панель проверки найденного: что добавить, насколько строго отбирать и какой высоты стены.</summary>
public sealed class FoundPanel : Border
{
    private readonly (PlanObjectKind Kind, CheckBox On, TextBlock Count, Rectangle Color)[] _kinds;
    private readonly Slider _trust = new() { Minimum = 0, Maximum = 0.9, SmallChange = 0.05, LargeChange = 0.15, TickFrequency = 0.05, IsSnapToTickEnabled = true, Margin = new(0, 2, 0, 0) };
    private readonly TextBlock _strict = new() { HorizontalAlignment = HorizontalAlignment.Right }, _drawn = new() { Margin = new(0, 6, 0, 0), TextWrapping = TextWrapping.Wrap };
    private readonly TextBox _height = new() { Width = 64 };
    private readonly CheckBox _straight = new() { Margin = new(0, 9, 0, 0) };
    private readonly Button _accept = new() { MinHeight = 24 };
    private MainViewModel _vm = null!;
    private bool _filling;

    /// <summary>Стоит в колонке свойств, а не поверх плана.</summary>
    public bool Docked
    {
        set
        {
            Width = value ? double.NaN : 268;
            BorderThickness = value ? new(0, 0, 0, 1) : new(1);
            Margin = value ? new(0) : new(0, 10, 10, 10);
            (HorizontalAlignment, VerticalAlignment) = value ? (HorizontalAlignment.Stretch, VerticalAlignment.Stretch) : (HorizontalAlignment.Right, VerticalAlignment.Top);
            this.Use(BorderBrushProperty, value ? "Border" : "ButtonEdge");
        }
    }

    public FoundPanel()
    {
        (SnapsToDevicePixels, Visibility) = (true, Visibility.Collapsed);
        this.Use(BackgroundProperty, "Surface");

        var rows = new StackPanel { Margin = new(10, 8, 10, 11) };
        (PlanObjectKind, CheckBox, TextBlock, Rectangle) Kind(PlanObjectKind kind, string title, Action<FoundPlan, bool> set)
        {
            var box = new CheckBox { Content = title };
            var count = new TextBlock { VerticalAlignment = VerticalAlignment.Center };
            var color = new Rectangle { Width = 14, Height = 8, Margin = new(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
            box.Click += (_, _) => _vm.EditFound(f => set(f, box.IsChecked == true));
            DockPanel.SetDock(count, Dock.Right);
            DockPanel.SetDock(color, Dock.Left);
            rows.Children.Add(new DockPanel { Margin = new(0, 2, 0, 3), Children = { count, color, box } });
            return (kind, box, count, color);
        }
        _kinds = [Kind(PlanObjectKind.Wall, Tr.T("Стены"), (f, on) => f.Walls = on), Kind(PlanObjectKind.Door, Tr.T("Двери"), (f, on) => f.Doors = on), Kind(PlanObjectKind.Window, Tr.T("Окна"), (f, on) => f.Windows = on)];
        rows.Children.Add(_drawn.Use(TextBlock.ForegroundProperty, "Muted"));

        string strict = Tr.T("Строгость отбора");
        rows.Children.Add(new Grid { Margin = new(0, 9, 0, 0), Children = { new TextBlock { Text = strict }, _strict.Use(TextBlock.ForegroundProperty, "Muted") } });
        _trust.ToolTip = Tr.T("Левее — больше находок, правее — только уверенные. Выбранное щелчком не меняется.");
        AutomationProperties.SetName(_trust, strict);
        _trust.ValueChanged += (_, e) => { if (!_filling) _vm.EditFound(f => f.Trust = Math.Round(e.NewValue, 2)); };
        rows.Children.Add(_trust);

        string height = Tr.T("Высота стен, м");
        AutomationProperties.SetName(_height, height);
        DockPanel.SetDock(_height, Dock.Right);
        _height.LostKeyboardFocus += (_, _) => TakeHeight();
        _height.KeyDown += (_, e) => { if (e.Key == Key.Enter) TakeHeight(); };
        rows.Children.Add(new DockPanel { Margin = new(0, 7, 0, 0), Children = { _height, new TextBlock { Text = height, VerticalAlignment = VerticalAlignment.Center } } });
        _straight.ToolTip = Tr.T("Подложка и всё, что на ней стоит, повернутся: стены пойдут строго по горизонтали и вертикали.");
        _straight.Click += (_, _) => _vm.EditFound(f => f.Straighten = _straight.IsChecked == true);
        rows.Children.Add(_straight);
        rows.Children.Add(new TextBlock
        {
            Text = Tr.T("Щелчок по предмету убирает или возвращает его. Рамка с Shift убирает всё внутри, с Ctrl — возвращает. Правая кнопка меняет дверь на окно."),
            TextWrapping = TextWrapping.Wrap, FontSize = 11, Margin = new(0, 9, 0, 0),
        }.Use(TextBlock.ForegroundProperty, "Muted"));

        var cancel = new Button { Content = Tr.T("Отменить"), MinWidth = 84, Margin = new(6, 0, 0, 0) };
        _accept.SetResourceReference(StyleProperty, "Flat");
        _accept.Use(Control.BackgroundProperty, "Accent").Use(Control.ForegroundProperty, "OnAccent");
        Paint.SetSolid(_accept, true);
        _accept.Click += (_, _) => { TakeHeight(); _vm.AcceptFound(); };
        cancel.Click += (_, _) => _vm.CancelFound();
        var title = new TextBlock { Text = Tr.T("Найдено на подложке") };
        title.SetResourceReference(StyleProperty, "Section");
        var head = new Border { Child = title };
        head.SetResourceReference(StyleProperty, "Strip");
        DockPanel.SetDock(cancel, Dock.Right);
        rows.Children.Add(new DockPanel { Margin = new(0, 11, 0, 0), Children = { cancel, _accept } });
        Child = new StackPanel { Children = { head, rows } };
    }

    public void Bind(MainViewModel vm)
    {
        _vm = vm;
        vm.FoundChanged += Fill;
        Theme.Changed += Fill;
    }

    private void TakeHeight()
    {
        if (_vm.ShownFound is not { } f) return;
        if (NumberConverter.TryParse(_height.Text, out var h) && h is >= 0.1 and <= 100) f.WallHeight = h;
        else _vm.Status = Tr.T("Высота стен не изменена: введите число от 0,1 до 100 м.");
        _height.Text = f.WallHeight.ToString("0.###");
    }

    private void Fill()
    {
        var f = _vm.ShownFound;
        Visibility = f is null ? Visibility.Collapsed : Visibility.Visible;
        if (f is null) return;
        _filling = true;
        int taken = 0;
        foreach (var (kind, on, count, color) in _kinds)
        {
            var (some, all) = f.Count(kind);
            taken += some;
            (on.IsChecked, on.IsEnabled) = (kind switch { PlanObjectKind.Wall => f.Walls, PlanObjectKind.Door => f.Doors, _ => f.Windows }, all > 0);
            count.Text = Tr.F($"{some} из {all}");
            color.Fill = Theme.Frozen(Palette.Readable(PlanView.FoundColor(kind), Palette.Get("Surface", Theme.IsDark)));
        }
        int drawn = f.Items.Count(i => i.Drawn);
        _drawn.Visibility = drawn > 0 ? Visibility.Visible : Visibility.Collapsed;
        _drawn.Text = Tr.F($"Уже есть на плане и не повторяется: {drawn}");
        _trust.Value = f.Trust;
        _strict.Text = $"{f.Trust * 100:0} %";
        if (!_height.IsKeyboardFocused) _height.Text = f.WallHeight.ToString("0.###");
        _straight.Visibility = f.TurnDeg == 0 ? Visibility.Collapsed : Visibility.Visible;
        _straight.IsChecked = f.Straighten;
        _straight.Content = Tr.F($"Повернуть план ровно, на {Math.Abs(f.TurnDeg):0.#}°");
        _accept.Content = Tr.F($"Добавить: {taken}");
        _accept.IsEnabled = taken > 0;
        _filling = false;
    }
}

/// <summary>Поиск стен, дверей и окон на подложке.</summary>
public partial class MainWindow
{
    private readonly FoundPanel _found = new();
    private bool _finding;

    private void OnFindWalls(object sender, RoutedEventArgs e)
    {
        if (_vm.Plan is not { } plan) { _vm.Status = Tr.T("Сначала загрузите план."); return; }
        if (plan.Calibration is null)
        {
            _vm.Tool = Tool.Calibrate;
            _vm.Status = Tr.T("Для поиска стен нужен масштаб. Щёлкните два конца известного размера — поиск начнётся сам.");
            return;
        }
        FindWalls(asked: true);
    }

    /// <summary>Сразу после задания масштаба ищет стены на этаже, где их ещё нет.</summary>
    private void FindFirstWalls()
    {
        if (_vm.Plan is { Calibration: not null } plan && !_vm.State.PlanObjects.Values.Any(o => o.FloorId == plan.FloorId && o.Kind == PlanObjectKind.Wall)) FindWalls(asked: false);
    }

    /// <param name="asked">Поиск вызвал инженер; иначе он начался сам и не мешает другой работе.</param>
    private async void FindWalls(bool asked)
    {
        if (_finding || _vm.Plan is not { } plan) return;
        if (_vm.State.Attachments[plan.AttachmentId].Data is not { } data) { _vm.Status = Tr.T("Подложка недоступна. Загрузите план заново."); return; }
        (_finding, Cursor) = (true, Cursors.AppStarting);
        string busy = _vm.Status = Tr.T("Поиск стен, дверей и окон на подложке…");
        try
        {
            var (objects, turn) = await Task.Run(() => PlanSearch.Find(plan, data, PlanImages.Pixels));
            var found = new FoundPlan(_vm.State, plan, objects, turn);
            if (!found.Fits(_vm.State)) { if (_vm.Status == busy) _vm.Status = Tr.T("План этажа изменился. Повторите поиск."); return; }
            if (!found.Any)
            {
                if (objects.Count > 0) _vm.Status = Tr.T("Всё найденное уже начерчено на плане.");
                else if (!asked) { if (_vm.Status == busy) _vm.Status = Tr.T("На подложке не нашлось стен. Начертите их инструментом «Стена» (W)."); }
                else Message.Tell(this, Tr.T("Поиск стен"), Tr.T("На подложке не нашлось стен.\n\nПроверьте масштаб: по нему программа отличает стену от мебели и размерных линий. Бледный или мелкий снимок лучше заменить сканом 300 точек на дюйм, PDF или DWG.\n\nСтены можно начертить вручную инструментом «Стена» (W)."));
                return;
            }
            // Пока программа искала, инженер мог перейти на другой этаж или начать рисовать.
            if (!asked && (_vm.FloorId != plan.FloorId || !_vm.IsPlan || PlanArea.IsBusy)) { _vm.Status = Tr.T("Стены, двери и окна найдены. Чтобы проверить и добавить их, нажмите «Найти стены»."); return; }
            _vm.Offer(found, keepTool: false);
            _ = Dispatcher.BeginInvoke(() => PlanArea.Focus(), DispatcherPriority.Input);
        }
        catch (Exception x) when (x is VisitFileException or DomainException or IOException or NotSupportedException or FileFormatException or ArgumentException or OverflowException or OutOfMemoryException)
        {
            _vm.Status = Tr.F($"Поиск стен не выполнен. {Tr.Text(x.Message)}");
        }
        finally { (_finding, Cursor) = (false, null); }
    }
}
