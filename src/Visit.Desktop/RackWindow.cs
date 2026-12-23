using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using Visit.Application;
using Visit.Core;

namespace Visit.Desktop;

/// <summary>Общие приёмы рисования схем и выгрузки в PNG.</summary>
public static class Drawing
{
    public static FormattedText Text(string text, double size, Brush brush, double max = 0, bool bold = false)
    {
        var t = new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, bold ? FontWeights.SemiBold : FontWeights.Normal, FontStretches.Normal), size, brush, 1.25);
        if (max > 0) { t.MaxTextWidth = max; t.MaxLineCount = 1; t.Trimming = TextTrimming.CharacterEllipsis; }
        return t;
    }

    public static void SavePng(Window owner, FrameworkElement view, string name, Action<string> status)
    {
        var d = new SaveFileDialog { Filter = Tr.T("Изображение PNG (*.png)|*.png"), FileName = string.Concat(name.Split(Path.GetInvalidFileNameChars())) + ".png" };
        if (d.ShowDialog(owner) != true) return;
        const double k = 2;
        // Файл всегда светлый, как печать.
        void Repaint(bool paper) { Glyphs.Paper = paper; view.InvalidateVisual(); view.UpdateLayout(); }
        Repaint(true);
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(view.ActualWidth * k), (int)Math.Ceiling(view.ActualHeight * k), 96 * k, 96 * k, PixelFormats.Pbgra32);
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen()) dc.DrawRectangle(new VisualBrush(view) { Stretch = Stretch.None, AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top }, null, new Rect(0, 0, view.ActualWidth, view.ActualHeight));
        bitmap.Render(visual);
        Repaint(false);
        var png = new PngBitmapEncoder { Frames = { BitmapFrame.Create(bitmap) } };
        try
        {
            using var file = File.Create(d.FileName);
            png.Save(file);
            status(Tr.F($"Сохранено: {d.FileName}"));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { status(Tr.F($"Изображение не сохранено. {Tr.Text(e.Message)}")); }
    }
}

/// <summary>Виды шкафа спереди и сзади по одной компоновке.</summary>
public sealed class RackView(MainViewModel vm, Guid cabinet) : FrameworkElement
{
    private const double U = 26, Face = 440, Rail = 30, Gap = 40, Top = 58;
    private Guid? _drag;
    private double _grab;

    public Guid? Selected { get; set; }
    public event Action? Changed;

    private ProjectState S => vm.State;
    private Device? Cabinet => S.Devices.GetValueOrDefault(cabinet);
    private int Height_ => Rack.ShownUnits(S, Cabinet ?? new(cabinet, DeviceType.Cabinet, 0, "", default, 0, 0, 0));
    private double Left(bool rear) => 12 + Rail + (rear ? Face + 2 * Rail + Gap : 0);
    private double Y(int unit) => Top + (Height_ - unit) * U;

    protected override Size MeasureOverride(Size s) => new(2 * (Face + 2 * Rail) + Gap + 24, Top + Height_ * U + 24);

    private Rect Box(RackItem x, bool rear) => new(Left(rear) , Y(x.To ?? 0), Face, (x.Units ?? 1) * U);

    /// <summary>Передняя панель порта: одинаковая разметка для рисунка и патч-кордов.</summary>
    private static Point PortAt(Rect box, int index, int count)
    {
        var (column, row, columns, rows) = Rack.PortCell(index, count);
        double w = Math.Min(14, (box.Width - 120) / columns), x = box.Right - 10 - columns * w;
        return new(x + column * w + w / 2, box.Bottom - U / 2 + (rows == 2 ? row == 0 ? -5.6 : 5.6 : 0));
    }

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Glyphs.Canvas, null, new Rect(RenderSize));
        if (Cabinet is not { } c) return;
        var model = S.ModelOf(c);
        dc.DrawText(Drawing.Text($"{c.Name} — {model?.Title ?? Tr.F($"модель не выбрана, показано {Height_}U")}{(model?[Param.DepthMm] is { } depth ? Tr.F($", глубина {depth:0} мм") : "")}", 14, Glyphs.Ink, RenderSize.Width - 24, true), new(12, 6));
        var items = Rack.Items(S, cabinet);
        var bad = Rack.Report(S, c);
        var clash = bad.Overlaps.SelectMany(o => new[] { o.A.Device.Id, o.B.Device.Id }).Concat(bad.Outside.Select(o => o.Device.Id)).Concat(bad.TooDeep.Select(o => o.Item.Device.Id)).ToHashSet();
        var net = vm.Net;
        foreach (bool rear in new[] { false, true })
        {
            double left = Left(rear);
            dc.DrawText(Drawing.Text(rear ? Tr.T("Вид сзади") : Tr.T("Вид спереди"), 12, Glyphs.Ink), new(left, 32));
            dc.DrawRectangle(Glyphs.Named("#20272D"), null, new Rect(left - Rail, Top - 6, Face + 2 * Rail, Height_ * U + 12));
            dc.DrawRectangle(Glyphs.Named("#39434B"), null, new Rect(left, Top, Face, Height_ * U));
            for (int u = 1; u <= Height_; u++)
            {
                foreach (double x in new[] { left - Rail, left + Face })
                {
                    var n = Drawing.Text($"{u}", 9.5, Glyphs.Named("#C9D2D8"));
                    dc.DrawText(n, new(x + (Rail - n.Width) / 2, Y(u) + (U - n.Height) / 2));
                }
                dc.DrawLine(new Pen(Glyphs.Named("#4D5963"), 0.6), new(left, Y(u)), new(left + Face, Y(u)));
            }
            // Оборудование, закреплённое с другой стороны, видно как корпус без панели.
            foreach (var x in items.Where(x => x.From is not null).OrderBy(x => x.Rear == rear)) Item(dc, x, rear, clash.Contains(x.Device.Id), net);
        }
        foreach (var k in S.Links.Values.Where(k => k.Kind == LinkKind.Patch))
        {
            if (End(items, net, k.A) is not { } a || End(items, net, k.B) is not { } b) continue;
            var g = new StreamGeometry();
            double bend = 14 + Math.Abs(a.Y - b.Y) * 0.12;
            using (var p = g.Open()) { p.BeginFigure(a, false, false); p.BezierTo(new(a.X + bend, a.Y + 8), new(b.X + bend, b.Y - 8), b, true, true); }
            g.Freeze();
            dc.DrawGeometry(null, new Pen(Brushes.White, 2.6) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, g);
            dc.DrawGeometry(null, new Pen(Glyphs.Named(LinkColors.Of(k)), 1.6), g);
        }
    }

    private Point? End(IReadOnlyList<RackItem> items, NetworkMap net, PortRef p)
    {
        if (items.FirstOrDefault(x => x.Device.Id == p.DeviceId) is not { From: not null } x || net.Ports(p.DeviceId) is not { } ports) return null;
        int index = ports.ToList().FindIndex(q => q.Ref == p);
        return index < 0 || ports.Count > Rack.MaxDrawnPorts ? null : PortAt(Box(x, x.Rear), index, ports.Count);
    }

    private void Item(DrawingContext dc, RackItem x, bool rear, bool bad, NetworkMap net)
    {
        var box = Box(x, rear);
        box.Inflate(-1, -1);
        bool front = x.Rear == rear, on = Selected == x.Device.Id;
        var edge = new Pen(on ? Glyphs.Selected : bad ? Glyphs.Named("#FF5A4F") : Glyphs.Named("#11171B"), on || bad ? 2.5 : 1);
        var body = front ? x.Device.Type switch { DeviceType.PatchPanel or DeviceType.Organizer or DeviceType.OpticalCross => "#2B3238", DeviceType.Shelf => "#9AA5AD", DeviceType.Ups => "#3A3F45", _ => "#DDE3E7" } : "#8E99A1";
        if (!front) dc.PushOpacity(0.55);
        dc.DrawRoundedRectangle(Glyphs.Named(body), edge, box, 2, 2);
        if (!front) dc.Pop();
        bool dark = !front || body is "#2B3238" or "#3A3F45";
        var ink = Glyphs.Named(dark ? "#FFFFFF" : "#1D2830");
        var ports = net.Ports(x.Device.Id);
        bool face = front && ports is { Count: > 0 and <= Rack.MaxDrawnPorts };
        dc.DrawText(Drawing.Text(x.Device.Name + (x.Units is null ? Tr.T(" (высота неизвестна)") : ""), 11, ink, face ? Math.Max(60, PortAt(Box(x, rear), 0, ports!.Count).X - box.Left - 16) : box.Width - 90), new(box.Left + 7, box.Bottom - U / 2 - 7));
        if (front && x.Units > 1 && x.Model is { } m) dc.DrawText(Drawing.Text(m.Title, 9.5, ink, box.Width - 100), new(box.Left + 7, box.Top + 3));
        if (face)
        {
            var rows = net.Table(x.Device);
            for (int i = 0; i < rows.Count; i++)
            {
                var p = PortAt(Box(x, rear), i, rows.Count);
                double half = Math.Min(14, (box.Width - 118) / Rack.PortCell(0, rows.Count).Columns) / 2 - 0.7;
                dc.DrawRectangle(Glyphs.Named(LinkColors.Of(rows[i].State)), new Pen(Glyphs.Named("#11171B"), 0.6), new Rect(p.X - half, p.Y - 4.9, 2 * half, 9.8));
                var number = Drawing.Text($"{rows[i].Port.Ref.Number}", 7.5, Brushes.White, 0, true);
                dc.DrawText(number, new(p.X - number.Width / 2, p.Y - number.Height / 2));
            }
        }
        else if (front)
            switch (x.Device.Type)
            {
                case DeviceType.Recorder or DeviceType.Server:
                    for (int i = 0; i < 4; i++) dc.DrawRectangle(null, new Pen(Glyphs.Named("#7A8691"), 1), new Rect(box.Right - 88 + i * 20, box.Bottom - U + 6, 17, 10));
                    break;
                case DeviceType.Ups:
                    dc.DrawRoundedRectangle(Glyphs.Named("#7FD1A0"), null, new Rect(box.Right - 60, box.Bottom - U + 5, 40, 12), 2, 2);
                    break;
                case DeviceType.Pdu:
                    for (int i = 0; i < Math.Min(8, x.Model?[Param.Outlets] ?? 0); i++) dc.DrawEllipse(Glyphs.Named("#2B3238"), null, new(box.Right - 14 - i * 13, box.Bottom - U / 2 + 1), 4.5, 4.5);
                    break;
                case DeviceType.Fan:
                    for (int i = 0; i < 3; i++) dc.DrawEllipse(null, new Pen(Glyphs.Named("#2B3238"), 1.5), new(box.Right - 16 - i * 22, box.Bottom - U / 2 + 1), 8, 8);
                    break;
                case DeviceType.Organizer:
                    for (int i = 0; i < 5; i++) dc.DrawRoundedRectangle(null, new Pen(Glyphs.Named("#8E99A1"), 1.5), new Rect(box.Right - 30 - i * 32, box.Bottom - U + 5, 20, 11), 3, 3);
                    break;
            }
    }

    private RackItem? Hit(Point p, out bool rear)
    {
        rear = p.X > Left(true) - Rail - Gap / 2;
        bool side = rear;
        return Rack.Items(S, cabinet).Where(x => x.From is not null && Box(x, side).Contains(p)).OrderByDescending(x => x.Rear == side).FirstOrDefault();
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        var p = e.GetPosition(this);
        var hit = Hit(p, out bool rear);
        Selected = hit?.Device.Id;
        if (hit is not null) { _drag = hit.Device.Id; _grab = p.Y - Box(hit, rear).Top; CaptureMouse(); }
        Changed?.Invoke();
        InvalidateVisual();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (_drag is not { } id) return;
        var p = e.GetPosition(this);
        var x = Rack.Items(S, cabinet).FirstOrDefault(i => i.Device.Id == id);
        if (x is null) return;
        int top = Height_ - (int)Math.Round((p.Y - _grab - Top) / U), from = Math.Clamp(top - (x.Units ?? 1) + 1, 1, Math.Max(1, Height_ - (x.Units ?? 1) + 1));
        bool rear = p.X > Left(true) - Rail - Gap / 2;
        if (from == x.From && rear == x.Rear) return;
        vm.Editor.Preview(s => s with { Devices = s.Devices.SetItem(id, s.Devices[id] with { Info = s.Devices[id].Info with { RackU = from, RackRear = rear } }) });
        InvalidateVisual();
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (_drag is null) return;
        _drag = null;
        ReleaseMouseCapture();
        if (vm.Editor.IsPreview) vm.Editor.CommitPreview(Tr.T("Место в шкафу"));
        Changed?.Invoke();
        InvalidateVisual();
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        if (_drag is null) return;
        _drag = null;
        vm.Editor.CancelPreview();
        InvalidateVisual();
    }
}

public sealed class RackWindow : Window
{
    private sealed record Row(RackItem X)
    {
        public string Units => X.From is { } f ? X.Units > 1 ? $"{f}–{X.To}" : $"{f}" : "—";
        public string Side => X.Rear ? Tr.T("сзади") : Tr.T("спереди");
        public string Size => X.Units is { } u ? $"{u}U" : "?";
    }

    public RackWindow(Window owner, MainViewModel vm, Guid cabinet)
    {
        (Owner, Title, Width, Height, MinWidth, MinHeight) = (owner, vm.State.Devices[cabinet].Name, Math.Min(1500, SystemParameters.WorkArea.Width - 20), 780, 900, 480);
        (WindowStartupLocation, ShowInTaskbar, FontFamily, FontSize, Background) = (WindowStartupLocation.CenterScreen, false, new("Segoe UI"), 13, (Brush)System.Windows.Application.Current.Resources["Panel"]);
        var view = new RackView(vm, cabinet) { HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
        var grid = new DataGrid { Height = 230, BorderThickness = new(1), BorderBrush = (Brush)System.Windows.Application.Current.Resources["Border"] };
        void Col(string header, string path, double width) => grid.Columns.Add(new DataGridTextColumn { Header = header, Width = width, Binding = new System.Windows.Data.Binding(path) { Mode = System.Windows.Data.BindingMode.OneWay } });
        Col(Tr.T("Юниты"), "Units", 55); Col(Tr.T("Сторона"), "Side", 65); Col(Tr.T("Оборудование"), "X.Device.Name", 190); Col(Tr.T("Высота"), "Size", 55);
        var summary = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new(0, 10, 0, 0) };
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new(0, 8, 0, 0), Foreground = (Brush)System.Windows.Application.Current.Resources["Muted"] };
        var side = new StackPanel { Width = 370, Margin = new(12) };
        bool loading = false;

        void Refresh()
        {
            if (!vm.State.Devices.TryGetValue(cabinet, out var c)) { Close(); return; }
            loading = true;
            var rows = Rack.Items(vm.State, cabinet).Select(x => new Row(x)).ToList();
            grid.ItemsSource = rows;
            grid.SelectedItem = rows.FirstOrDefault(r => r.X.Device.Id == view.Selected);
            loading = false;
            var r = Rack.Report(vm.State, c);
            string Sum(string name, RackSum x, string unit) => $"{name}: {x.Known:0.##}{(x.Limit is { } l ? Tr.F($" из {l:0.##}") : "")} {unit}{(x.Missing.Count > 0 ? Tr.F($", неполно — нет данных: {string.Join(", ", x.Missing.Take(3).Select(d => d.Name))}{(x.Missing.Count > 3 ? "…" : "")}") : x.Limit is null ? Tr.T(", предел шкафа не задан") : x.Exceeded ? Tr.T(" — ПРЕВЫШЕНО") : "")}";
            var notes = new List<string>
            {
                r.Height is null ? Tr.T("Высота шкафа неизвестна: выберите модель шкафа.") : Tr.F($"Занято {r.Used}U, свободно {r.Free}U{(r.Waiting > 0 ? Tr.F($", ждёт размещения {r.Waiting}U") : "")}{(r.Lack > 0 ? Tr.F($" — НЕ ХВАТАЕТ {r.Lack}U") : "")}"),
                Tr.F($"Резерв расширения: {r.ReserveU}U"), Sum(Tr.T("Масса"), r.Mass, Tr.T("кг")), Sum(Tr.T("Потребление"), r.Power, Tr.T("Вт")), Sum(Tr.T("Тепло"), r.Heat, Tr.T("Вт")),
            };
            notes.AddRange(r.Overlaps.Select(o => Tr.F($"Пересечение на {o.U}U: {o.A.Device.Name} и {o.B.Device.Name}")));
            notes.AddRange(r.TooDeep.Select(o => Tr.F($"Глубже шкафа: {o.Item.Device.Name}, {o.Depth:0} мм")));
            notes.AddRange(r.Outside.Select(o => Tr.F($"Выше шкафа: {o.Device.Name}")));
            if (r.NoHeight.Count > 0) notes.Add(Tr.F($"Высота неизвестна: {string.Join(", ", r.NoHeight.Select(d => d.Name))}"));
            int cords = vm.State.Links.Values.Count(k => k.Kind == LinkKind.Patch && new[] { k.A, k.B }.All(p => vm.State.Devices[p.DeviceId].CabinetId == cabinet));
            notes.Add(Tr.F($"Патч-кордов в шкафу: {cords}"));
            summary.Text = string.Join("\n", notes);
            view.InvalidateMeasure();
            view.InvalidateVisual();
        }
        void Do(string title, Func<ProjectState, ProjectState> change) { status.Text = vm.Try(title, change) ? "" : vm.Status; Refresh(); }
        void Shift(int by)
        {
            if (view.Selected is not { } id || vm.State.Devices[id].CabinetId != cabinet) { status.Text = Tr.T("Выделите оборудование."); return; }
            var info = vm.State.Devices[id].Info;
            int height = (int?)vm.State.ModelOf(vm.State.Devices[cabinet])?[Param.Units] ?? 60, size = (int?)vm.State.ModelOf(vm.State.Devices[id])?[Param.HeightU] ?? 1;
            int to = Math.Clamp((info.RackU ?? (by > 0 ? 0 : 2)) + by, 1, Math.Max(1, height - size + 1));
            Do(Tr.T("Место в шкафу"), s => s with { Devices = s.Devices.SetItem(id, s.Devices[id] with { Info = info with { RackU = to } }) });
        }
        void Set(string title, Func<DeviceInfo, DeviceInfo> f)
        {
            if (view.Selected is not { } id) { status.Text = Tr.T("Выделите оборудование."); return; }
            Do(title, s => s with { Devices = s.Devices.SetItem(id, s.Devices[id] with { Info = f(s.Devices[id].Info) }) });
        }
        WrapPanel Buttons(params (string Text, Action Run)[] list)
        {
            var p = new WrapPanel { Margin = new(0, 8, 0, 0) };
            foreach (var (text, run) in list) { var b = new Button { Content = text, Margin = new(0, 0, 4, 4) }; b.Click += (_, _) => run(); p.Children.Add(b); }
            return p;
        }
        side.Children.Add(new TextBlock { Text = Tr.T("Перетащите оборудование мышью или задайте место кнопками. Перенос на другой вид меняет сторону крепления."), TextWrapping = TextWrapping.Wrap, Margin = new(0, 0, 0, 10) });
        side.Children.Add(grid);
        side.Children.Add(Buttons((Tr.T("Выше"), () => Shift(1)), (Tr.T("Ниже"), () => Shift(-1)), (Tr.T("Другая сторона"), () => Set(Tr.T("Сторона крепления"), i => i with { RackRear = !i.RackRear })), (Tr.T("Снять с юнита"), () => Set(Tr.T("Место в шкафу"), i => i with { RackU = null })),
            (Tr.T("Разместить остальное"), () => Do(Tr.T("Компоновка шкафа"), s => Rack.Arrange(s, cabinet, false))), (Tr.T("Разложить заново"), () => Do(Tr.T("Компоновка шкафа"), s => Rack.Arrange(s, cabinet, true))),
            (Tr.T("Подобрать шкаф…"), () =>
            {
                var found = Rack.Suggest(vm.State, vm.State.Devices[cabinet], vm.AllModels).Select(x => new Suggestion(x.Model, Tr.Text(x.Problem), x.Missing)).ToList();
                var chosen = PickDialog.Ask(this, Tr.T("Подбор шкафа"), Tr.T("Подходящие шкафы сверху: учтены высота с резервом, наибольшая глубина и масса оборудования."), [(Tr.T("Результат"), 170), (Tr.T("Модель"), 260), (Tr.T("Высота"), 60), (Tr.T("Глубина"), 70), (Tr.T("Исполнение"), 100), (Tr.T("Не хватает данных"), 170)], found,
                    x => [x.Problem is null ? Tr.T("подходит") : Tr.F($"не подходит: {Tr.Text(x.Problem)}"), x.Model.Title, x.Model.Text(Param.Units) ?? "?", x.Model.Text(Param.DepthMm) ?? "?", x.Model.Text(Param.Mounting) ?? "", string.Join(", ", x.Missing)], Tr.T("Выбрать"));
                if (chosen is not null) Do(Tr.T("Модель шкафа"), s => EquipmentEditor.SetModel(s, cabinet, chosen.Model, vm.Catalog.Photo(chosen.Model)));
            }),
            (Tr.T("Патч-корды…"), () => { if (TableDialog.Links(this, vm.State) is { } next) Do(Tr.T("Патч-корды"), _ => next); }), (Tr.T("Сохранить PNG…"), () => Drawing.SavePng(this, view, Title, t => status.Text = t)), (Tr.T("Отменить правку"), () => { vm.Editor.Undo(); Refresh(); })));
        side.Children.Add(summary);
        side.Children.Add(status);
        grid.SelectionChanged += (_, _) => { if (!loading && grid.SelectedItem is Row r) { view.Selected = r.X.Device.Id; view.InvalidateVisual(); } };
        view.Changed += Refresh;
        var root = new DockPanel();
        var scroll = new ScrollViewer { Content = side, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        DockPanel.SetDock(scroll, Dock.Right);
        root.Children.Add(scroll);
        root.Children.Add(new ScrollViewer { Content = view, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Background = Theme.Get("Canvas") });
        Content = root;
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
        Refresh();
    }

    private sealed record Suggestion(EquipmentModel Model, string? Problem, IReadOnlyList<string> Missing);
}

/// <summary>Схема сети: регистраторы и серверы, ниже коммутаторы, под ними подключённые устройства.</summary>
public sealed class DiagramView : FrameworkElement
{
    private const double Box = 290, Head = 50, RowHeight = 25, GapX = 34, GapY = 62;
    private sealed class Node(NetworkNode n) { public Device D => n.Device; public List<(Node N, string Port, string Speed)> Children = []; public List<(string Port, Device D, bool Bad)> Leaves => n.Leaves; public double X, Y, Width; }

    private readonly ProjectState _s;
    private readonly List<Node> _nodes = [], _roots;
    private readonly IReadOnlyList<Device> _lonely;
    private readonly double _width, _height;

    public DiagramView(ProjectState s, NetworkMap net)
    {
        _s = s;
        var tree = NetworkTree.Create(s, net);
        Node Wrap(NetworkNode n) { var x = new Node(n); _nodes.Add(x); foreach (var c in n.Children) x.Children.Add((Wrap(c.Node), c.Port, c.Speed)); return x; }
        _roots = [.. tree.Roots.Select(Wrap)];
        _lonely = tree.Lonely;
        double x = 24;
        foreach (var r in _roots) { Measure(r); Place(r, x, 56); x += r.Width + GapX; }
        if (_lonely.Count > 0) { _lonelyX = x; x += Box + GapX; }
        _width = Math.Max(420, x);
        _height = Math.Max(160, _nodes.Select(n => n.Y + Head + n.Leaves.Count * RowHeight).Append(56 + Head + _lonely.Count * RowHeight).Max() + 30);
    }

    private readonly double _lonelyX;
    private static double Measure(Node n) => n.Width = Math.Max(Box, n.Children.Sum(c => Measure(c.N)) + Math.Max(0, n.Children.Count - 1) * GapX);

    private static void Place(Node n, double x, double y)
    {
        (n.X, n.Y) = (x + (n.Width - Box) / 2, y);
        double next = y + Head + n.Leaves.Count * RowHeight + GapY, at = x;
        foreach (var c in n.Children) { Place(c.N, at, next); at += c.N.Width + GapX; }
    }

    protected override Size MeasureOverride(Size s) => new(_width, _height);

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Glyphs.Canvas, null, new Rect(RenderSize));
        dc.DrawText(Drawing.Text(Tr.F($"Схема сети — {_s.Name}"), 15, Glyphs.Ink, _width - 40, true), new(24, 12));
        foreach (var n in _nodes)
            foreach (var (c, port, speed) in n.Children)
            {
                Point a = new(n.X + Box / 2, n.Y + Head + n.Leaves.Count * RowHeight), b = new(c.X + Box / 2, c.Y);
                bool bad = speed.EndsWith("перегрузка", StringComparison.Ordinal);
                var pen = new Pen(bad ? Glyphs.Error : Glyphs.Accent, bad ? 2.5 : 1.8);
                double mid = b.Y - 34;
                dc.DrawLine(pen, a, new(a.X, mid)); dc.DrawLine(pen, new(a.X, mid), new(b.X, mid)); dc.DrawLine(pen, new(b.X, mid), b);
                dc.DrawText(Drawing.Text($"{Tr.Text(port)}, {Tr.Text(speed)}", 10, bad ? Glyphs.Error : Glyphs.Ink, Box / 2 + 30), new(b.X + 6, mid + 4));
            }
        foreach (var n in _nodes) Card(dc, n.X, n.Y, n.D.Name, $"{(_s.ModelOf(n.D)?.Title ?? Tr.T("модель не выбрана"))}{(n.D.CabinetId is { } c && _s.Devices.TryGetValue(c, out var cab) ? $" · {cab.Name}" : "")}", n.D.Info.Ip, Glyphs.Of(n.D.System), [.. n.Leaves.Select(l => ($"{l.Port}", l.D, l.Bad))]);
        if (_lonely.Count > 0) Card(dc, _lonelyX, 56, Tr.T("Не подключены"), Tr.T("порт не назначен"), null, Glyphs.Error, [.. _lonely.Select(d => ("—", d, true))]);
        if (_nodes.Count == 0 && _lonely.Count == 0) dc.DrawText(Drawing.Text(Tr.T("Сетевого оборудования нет."), 13, Glyphs.Ink), new(24, 56));
    }

    private void Card(DrawingContext dc, double x, double y, string title, string note, string? ip, Brush color, IReadOnlyList<(string Port, Device D, bool Bad)> leaves)
    {
        dc.DrawRoundedRectangle(Glyphs.Canvas, new Pen(color, 1.5), new Rect(x, y, Box, Head + leaves.Count * RowHeight), 4, 4);
        dc.DrawRoundedRectangle(color is SolidColorBrush b ? Glyphs.Fill(b.Color.ToString()) : color, null, new Rect(x, y, Box, 22), 4, 4);
        dc.DrawText(Drawing.Text(title + (string.IsNullOrEmpty(ip) ? "" : $" · {ip}"), 12, Brushes.White, Box - 14, true), new(x + 7, y + 3));
        dc.DrawText(Drawing.Text(note, 10.5, Glyphs.Ink, Box - 14), new(x + 7, y + 28));
        for (int i = 0; i < leaves.Count; i++)
        {
            double top = y + Head + i * RowHeight;
            dc.DrawLine(new Pen(Glyphs.Tone("Border"), 1), new(x, top), new(x + Box, top));
            dc.DrawText(Drawing.Text(leaves[i].Port, 11, leaves[i].Bad ? Glyphs.Error : Glyphs.Accent, 24, true), new(x + 7, top + 5));
            dc.DrawText(Drawing.Text(leaves[i].D.Name + (string.IsNullOrEmpty(leaves[i].D.Info.Ip) ? "" : $" · {leaves[i].D.Info.Ip}"), 11, leaves[i].Bad ? Glyphs.Error : Glyphs.Ink, Box - 40), new(x + 33, top + 5));
        }
    }

    public static void Show(Window owner, MainViewModel vm)
    {
        var view = new DiagramView(vm.State, vm.Net) { HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
        var zoom = new Slider { Minimum = 0.3, Maximum = 2, Value = 1, Width = 160, Margin = new(8, 0, 16, 0), VerticalAlignment = VerticalAlignment.Center };
        zoom.ValueChanged += (_, _) => view.LayoutTransform = new ScaleTransform(zoom.Value, zoom.Value);
        var status = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new(12, 0, 0, 0) };
        var save = new Button { Content = Tr.T("Сохранить PNG…") };
        var window = new Window { Owner = owner, Title = Tr.T("Схема сети"), Width = 1200, Height = 740, WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false, FontFamily = new("Segoe UI"), FontSize = 13 };
        save.Click += (_, _) => Drawing.SavePng(window, view, Tr.F($"{vm.State.Name} — схема сети"), t => status.Text = t);
        var bar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new(12, 8, 12, 8), Children = { new TextBlock { Text = Tr.T("Масштаб"), VerticalAlignment = VerticalAlignment.Center }, zoom, save, status } };
        DockPanel.SetDock(bar, Dock.Top);
        window.Content = new DockPanel { Children = { bar, new ScrollViewer { Content = view, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Background = Theme.Get("Canvas") } } };
        window.PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) window.Close(); };
        window.ShowDialog();
    }
}
