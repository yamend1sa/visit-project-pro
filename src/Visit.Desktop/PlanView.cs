using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Visit.Application;
using Visit.Core;

namespace Visit.Desktop;

/// <summary>Какую часть плана показывает окно.</summary>
public sealed record PlanPlace(double Scale, Vector Offset);

/// <summary>Редактор плана: подложка, устройства, трассы и инструменты мыши.</summary>
public sealed partial class PlanView : FrameworkElement
{
    private const double DeviceRadius = 14, NodeRadius = 8, SegmentDistance = 6, DragThreshold = 4;

    private MainViewModel _vm = null!;
    private double _scale = 20;                 // экранных единиц на метр
    private Vector _offset = new(40, 40);
    private Point _mouse;
    private Point? _panFrom, _dragFrom;
    private Selection _dragged;
    private bool _dragging, _dragConflict;
    private Point2 _dragTo;
    private Point? _frame;                      // угол рамки выделения
    private Selection _toggle;                  // предмет, который щелчок добавит или уберёт
    private Group? _moving;
    private Vector _shift;
    private readonly List<(RouteTarget Target, Point2 At, Guid Floor)> _route = [];
    private readonly List<Point2> _points = []; // рулетка, калибровка и объекты плана
    private Guid _pointsFloor;

    public PlanView()
    {
        Focusable = true;
        ClipToBounds = true;
        FocusVisualStyle = null;
    }

    public void Bind(MainViewModel vm)
    {
        _vm = vm;
        Tool tool = vm.Tool;
        vm.Redraw += () =>
        {
            if (tool != vm.Tool) { tool = vm.Tool; Reset(); }
            Cursor = tool == Tool.Select ? Cursors.Arrow : Cursors.Cross;
            _under = null;
            InvalidateVisual();
        };
    }

    private bool Visible(RouteSegment x, ILookup<Guid, CableLine> lines) => _vm.IsVisible(x, lines) && (_vm.Phase != Phase.Before || lines[x.Id].Any());

    private ILookup<Guid, CableLine> LinesBySegment() => S.Lines.Values.Where(l => _vm.Phase != Phase.Before || S.Devices[l.FromDeviceId].WasBefore() && S.Devices[l.ToDeviceId].WasBefore()).SelectMany(l => l.Path.Select(p => p.SegmentId).Distinct().Select(id => (id, l))).ToLookup(x => x.id, x => x.l);

    private ProjectState S => _vm.State;
    private Point ToScreen(Point2 w) => new(w.X * _scale + _offset.X, w.Y * _scale + _offset.Y);
    private Point2 ToWorld(Point p) => new((p.X - _offset.X) / _scale, (p.Y - _offset.Y) / _scale);

    /// <summary>Масштаб и сдвиг: у каждого открытого проекта свои.</summary>
    public PlanPlace Place { get => new(_scale, _offset); set => Look(value.Scale, value.Offset); }
    /// <summary>Сменился масштаб или сдвиг: линейки и строка состояния идут следом.</summary>
    public event Action? PlaceChanged;

    private void Look(double scale, Vector offset)
    {
        (_scale, _offset) = (scale, offset);
        InvalidateVisual();
        PlaceChanged?.Invoke();
    }

    private bool _grid = true, _darkSheet = true;
    public bool Grid { get => _grid; set { _grid = value; InvalidateVisual(); } }
    /// <summary>В тёмной теме чертёж показан светлыми линиями на тёмном поле; фотография остаётся как есть. Файл и печать не меняются.</summary>
    public bool DarkSheet { get => _darkSheet; set { _darkSheet = value; InvalidateVisual(); } }
    /// <summary>Строго по горизонтали и вертикали без клавиши Shift; с нажатой Shift — свободно.</summary>
    public bool OrthoMode { get; set; }
    private bool Straight => Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) != OrthoMode;
    /// <summary>Под объектами лежит белый лист.</summary>
    public bool OnPaper => _vm is not null && _vm.ShowUnderlay && _vm.Plan is { } p && !(Theme.IsDark && DarkSheet && PlanImages.IsDrawing(S, p));
    public Point2 WorldAt(Point p) => ToWorld(p);
    public Point2 Middle => ToWorld(new(ActualWidth / 2, ActualHeight / 2));
    public bool Shows(Point2 p) => new Rect(RenderSize).Contains(ToScreen(p));

    /// <summary>Границы плана и всего, что стоит на этаже, м.</summary>
    private (Point2 From, Point2 To) Extent()
    {
        var pts = Shown().Select(d => new Point2(d.At.X, d.At.Y))
            .Concat(S.Nodes.Values.Where(n => n.FloorId == _vm.FloorId).Select(n => S.Position(n).Xy))
            .Concat(S.PlanObjects.Values.Where(o => o.FloorId == _vm.FloorId).SelectMany(o => o.Points)).ToList();
        if (_vm.Plan is { } plan) { var (a, b) = plan.Bounds(); pts.Add(a); pts.Add(b); }
        return pts.Count == 0 ? (new(0, 0), new(40, 25)) : (new(pts.Min(p => p.X), pts.Min(p => p.Y)), new(pts.Max(p => p.X), pts.Max(p => p.Y)));
    }

    /// <summary>Показывает план и объекты этажа целиком.</summary>
    public void Fit()
    {
        var (from, to) = Extent();
        double w = Math.Max(1, to.X - from.X), h = Math.Max(1, to.Y - from.Y);
        if (ActualWidth < 50 || ActualHeight < 50) return;
        double k = Math.Min((ActualWidth - 40) / w, (ActualHeight - 40) / h);
        Look(k, new((ActualWidth - w * k) / 2 - from.X * k, (ActualHeight - h * k) / 2 - from.Y * k));
    }

    /// <summary>Приближает или отдаляет, оставляя точку экрана на месте.</summary>
    public void Zoom(double by, Point? around = null)
    {
        var p = (around ?? new(ActualWidth / 2, ActualHeight / 2)) - new Point();
        double next = Math.Clamp(_scale * by, 0.5, 2000);
        Look(next, p - (p - _offset) * (next / _scale));
    }

    /// <summary>Сдвигает план, если устройство за краем поля.</summary>
    public void Reveal(Guid id)
    {
        if (!S.Devices.TryGetValue(id, out var d) || _vm.Where(d) is not { } at || at.FloorId != _vm.FloorId || Shows(new(at.X, at.Y))) return;
        Look(_scale, new(ActualWidth / 2 - at.X * _scale, ActualHeight / 2 - at.Y * _scale));
    }

    /// <summary>На плане что-то рисуют, измеряют или перетаскивают.</summary>
    public bool IsBusy => _route.Count > 0 || _points.Count > 0 || _dragFrom is not null || _frame is not null || _grip != Handle.None;

    /// <summary>Прерывает рисование. Возвращает false, если прерывать нечего.</summary>
    public bool Reset()
    {
        bool active = IsBusy;
        _route.Clear();
        _points.Clear();
        if (_dragging) _vm.Editor.CancelPreview();
        GripCancel();
        _dragging = false;
        _dragFrom = _frame = null;
        (_moving, _toggle, _press) = (null, default, null);
        InvalidateVisual();
        return active;
    }

    public void RemoveLastPoint()
    {
        if (_route.Count > 0) _route.RemoveAt(_route.Count - 1);
        else if (_points.Count > 0) _points.RemoveAt(_points.Count - 1);
        InvalidateVisual();
    }

    /// <summary>Завершает лоток или многоугольник клавишей Enter.</summary>
    public void Finish()
    {
        if (ObjectKind(_vm.Tool) is { } kind) { if (_points.Count >= 3) AddObject(kind); return; }
        if (_vm.Tool != Tool.Tray || _route.Count < 2) return;
        var targets = _route.Select(r => r.Target).ToList();
        _route.Clear();
        _vm.Try(Tr.T("Новый лоток"), s => RouteEditor.AddTray(s, _vm.FloorId, targets, _vm.RouteHeight, _vm.TrayTypeId == default ? null : _vm.TrayTypeId));
    }

    private static PlanObjectKind? ObjectKind(Tool t) => Enum.TryParse<PlanObjectKind>(t.ToString(), out var k) ? k : null;

    /// <summary>Устройства этажа в показанном состоянии объекта. Содержимое шкафов отдельно не рисуется.</summary>
    private IEnumerable<(Device D, Placement At)> Shown()
    {
        foreach (var d in S.Devices.Values)
        {
            if (d.CabinetId is { } c && S.Devices.TryGetValue(c, out var home) && EquipmentEditor.InsideOf(d, home) && _vm.Where(home) is not null) continue;
            if (_vm.Where(d) is { } at && at.FloorId == _vm.FloorId) yield return (d, at);
        }
    }

    /// <summary>Заменяемое устройство рисуется рядом с новым, если стоит в той же точке.</summary>
    private Point DevicePoint(Device d, Placement at, IReadOnlySet<Guid> replaced) => ToScreen(new(at.X, at.Y)) + (replaced.Contains(d.Id) ? new Vector(-27, 21) : default);
    private HashSet<Guid> Replaced() => _vm.Phase != Phase.Works ? [] : [.. S.Devices.Values.Where(d => d.Info.ReplacesId is { } o && S.Devices.TryGetValue(o, out var old) && !old.IsActive() && new Point2(old.X, old.Y).DistanceTo(new(d.X, d.Y)) < 1e-6).Select(d => d.Info.ReplacesId!.Value)];

    private void AddObject(PlanObjectKind kind)
    {
        var points = _points.ToList();
        _points.Clear();
        Guid id = default;
        if (!_vm.Try(Tr.F($"Новый объект: {Tr.Text(PlanObject.KindName(kind))}"), s => { (s, id) = ProjectCommands.AddObject(s, kind, _vm.FloorId, points); return s; })) return;
        _vm.Selection = new(SelectionKind.PlanObject, id);
        // Стены чертятся цепочкой: конец одной — начало следующей.
        if (kind == PlanObjectKind.Wall) _points.Add(points[1]);
    }

    private void AddObjectPoint(PlanObjectKind kind)
    {
        if (_pointsFloor != _vm.FloorId) _points.Clear();
        _pointsFloor = _vm.FloorId;
        var w = Snap(ToWorld(_mouse));
        bool line = kind is PlanObjectKind.Wall or PlanObjectKind.Door or PlanObjectKind.Window or PlanObjectKind.Passage;
        _points.Add(_points.Count > 0 && (line || Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) ? Ortho(_points[^1], w) : w);
        if (kind == PlanObjectKind.WifiPoint || _points.Count == 2 && (line || !Keyboard.Modifiers.HasFlag(ModifierKeys.Control))) AddObject(kind);
    }

    /// <summary>Притягивает точку к углам уже начерченных объектов.</summary>
    private Point2 Snap(Point2 w)
    {
        var near = S.PlanObjects.Values.Where(o => o.FloorId == _vm.FloorId).SelectMany(o => o.Points).Select(p => (P: p, D: p.DistanceTo(w) * _scale)).Where(x => x.D <= 9).OrderBy(x => x.D).ToList();
        return near.Count > 0 ? near[0].P : w;
    }

    // ---------- Поиск под курсором ----------

    private Selection Hit(Point p, bool nodes = true)
    {
        var replaced = Replaced();
        var device = Shown().Where(d => _vm.IsVisible(d.D)).Select(d => (d.D.Id, Dist: (DevicePoint(d.D, d.At, replaced) - p).Length)).Where(x => x.Dist <= DeviceRadius).OrderBy(x => x.Dist).FirstOrDefault();
        if (device.Id != default) return new(SelectionKind.Device, device.Id);

        if (nodes)
        {
            // В одной точке плана может стоять несколько узлов стояка: берём узел с горизонтальным участком, ближайший к высоте трассы.
            var node = S.Nodes.Values.Where(n => n.DeviceId is null && n.FloorId == _vm.FloorId && (ToScreen(new(n.X, n.Y)) - p).Length <= NodeRadius)
                .OrderByDescending(n => S.Segments.Values.Any(x => (x.NodeA == n.Id || x.NodeB == n.Id) && !Calculator.IsVertical(S, x)))
                .ThenBy(n => Math.Abs(n.Z - _vm.RouteHeight)).FirstOrDefault();
            if (node is not null) return new(SelectionKind.Node, node.Id);
        }

        var w = ToWorld(p);
        var lines = LinesBySegment();
        var seg = S.Segments.Values.Where(x => S.Nodes[x.NodeA].FloorId == _vm.FloorId && !Calculator.IsVertical(S, x) && !Calculator.IsShaft(S, x) && Visible(x, lines))
            .Select(x => (x.Id, Dist: RouteEditor.Distance(S, x, w) * _scale)).Where(x => x.Dist <= SegmentDistance).OrderBy(x => x.Dist).FirstOrDefault();
        if (seg.Id != default) return new(SelectionKind.Segment, seg.Id);
        // Контрольные размеры не мешают прокладке: они доступны только в режиме выбора.
        if (_vm.Tool != Tool.Select) return default;
        if (_vm.ShowBuilding)
        {
            // Помещение и зона берутся за границу, чтобы внутри них план можно было двигать.
            var item = S.PlanObjects.Values.Where(o => o.FloorId == _vm.FloorId).Select(o => (o, Dist: ObjectDistance(o, p, w))).Where(x => x.Dist <= SegmentDistance)
                .OrderBy(x => x.o.Kind is PlanObjectKind.Wall or PlanObjectKind.Room or PlanObjectKind.Zone).ThenBy(x => x.Dist).FirstOrDefault();
            if (item.o is not null) return new(SelectionKind.PlanObject, item.o.Id);
        }
        if (_vm.Plan is not { } plan) return default;
        var check = plan.Checks.Select(c => (c.Id, Dist: DistanceToLine(p, ToScreen(plan.ToWorld(c.A)), ToScreen(plan.ToWorld(c.B))))).Where(x => x.Dist <= SegmentDistance).OrderBy(x => x.Dist).FirstOrDefault();
        return check.Id != default ? new(SelectionKind.Check, check.Id) : default;
    }

    private double ObjectDistance(PlanObject o, Point p, Point2 w)
    {
        if (o.IsLine) return Math.Max(0, DistanceToLine(p, ToScreen(o.Points[0]), ToScreen(o.Points[1])) - o.Size / 2 * _scale);
        if (o.Kind == PlanObjectKind.WifiPoint) return Math.Max(0, (ToScreen(o.Points[0]) - p).Length - 9);
        if (o.Kind is PlanObjectKind.Column or PlanObjectKind.Stairs or PlanObjectKind.Obstacle && Shapes.Contains(o.Points, w)) return 0;
        // Зону наблюдения можно взять и за подпись.
        if (o.Kind == PlanObjectKind.Zone && Shape(o).Bounds is var b && new Rect(b.Left + 4, b.Bottom - 22, Math.Min(b.Width, 200), 18).Contains(p)) return 0;
        return Enumerable.Range(0, o.Points.Length).Min(i => DistanceToLine(p, ToScreen(o.Points[i]), ToScreen(o.Points[(i + 1) % o.Points.Length])));
    }

    private static double DistanceToLine(Point p, Point a, Point b)
    {
        var d = b - a;
        double t = Math.Clamp((p - a) * d / Math.Max(d.LengthSquared, 1e-9), 0, 1);
        return (a + d * t - p).Length;
    }

    private Point2 Ortho(Point2 from, Point2 to) =>
        !Straight ? to
        : Math.Abs(to.X - from.X) >= Math.Abs(to.Y - from.Y) ? to with { Y = from.Y } : to with { X = from.X };

    private (RouteTarget Target, Point2 At, Guid Floor) TargetAt(Point p)
    {
        var hit = Hit(p);
        var w = ToWorld(p);
        if (_route.Count > 0 && _route[^1].Floor == _vm.FloorId && hit.Kind is SelectionKind.None or SelectionKind.Segment) w = Ortho(_route.LastOrDefault().At, w);
        switch (hit.Kind)
        {
            case SelectionKind.Device: return (new RouteTarget.AtDevice(hit.Id), new(S.Devices[hit.Id].X, S.Devices[hit.Id].Y), _vm.FloorId);
            case SelectionKind.Node: return (new RouteTarget.AtNode(hit.Id), S.Position(hit.Id).Xy, _vm.FloorId);
            case SelectionKind.Segment:
                var x = S.Segments[hit.Id];
                Point2 a = S.Position(x.NodeA).Xy, b = S.Position(x.NodeB).Xy;
                double len = a.DistanceTo(b), t = Math.Clamp(((w.X - a.X) * (b.X - a.X) + (w.Y - a.Y) * (b.Y - a.Y)) / (len * len), 0, 1);
                Point2 q = new(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t);
                return (new RouteTarget.OnSegment(hit.Id, q), q, _vm.FloorId);
            default: return (new RouteTarget.Free(w, _vm.RouteHeight, _vm.FloorId), w, _vm.FloorId);
        }
    }

    // ---------- Мышь ----------

    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        Focus();
        _mouse = e.GetPosition(this);
        if (e.ChangedButton == MouseButton.Middle) { _panFrom = _mouse; CaptureMouse(); return; }
        if (e.ChangedButton == MouseButton.Right) { OnRight(); e.Handled = true; return; }
        if (e.ChangedButton != MouseButton.Left) return;

        switch (_vm.Tool)
        {
            case Tool.Select when GripAt(_mouse) is not Handle.None and var grip: GripDown(grip); break;
            case Tool.Select when Review is not null: FoundDown(); break;
            case Tool.Select:
                var hit = Hit(_mouse);
                bool several = (Keyboard.Modifiers & (ModifierKeys.Shift | ModifierKeys.Control)) != 0, item = hit.Kind is SelectionKind.Device or SelectionKind.PlanObject;
                (_moving, _toggle) = (null, default);
                if (several && hit.Kind == SelectionKind.None) { _frame = _mouse; CaptureMouse(); return; }
                if (several && item || _vm.Group.Count > 0 && _vm.IsSelected(hit.Kind, hit.Id) && e.ClickCount == 1)
                {
                    // Щелчок меняет состав группы, протягивание двигает её целиком: различие видно, когда кнопку отпустят.
                    _toggle = hit;
                    if (_vm.IsSelected(hit.Kind, hit.Id)) _moving = _vm.Picked;
                    if (_vm.Phase == Phase.Before) { _moving = null; CaptureMouse(); return; }
                    (_dragged, _dragFrom) = (hit, _mouse);
                    CaptureMouse();
                    return;
                }
                _vm.Selection = hit;
                if (e.ClickCount == 2 && hit.Kind == SelectionKind.Segment) { AddBend(hit.Id, ToWorld(_mouse)); return; }
                if (_vm.Phase == Phase.Before && hit.Kind == SelectionKind.Device) { _vm.Status = Tr.T("Показан объект до работ: перемещать оборудование можно в другом виде."); return; }
                if (e.ClickCount == 2 && hit.Kind == SelectionKind.Device && S.Devices[hit.Id].Type == DeviceType.Cabinet) { RackRequested?.Invoke(hit.Id); return; }
                if (hit.Kind is SelectionKind.Device or SelectionKind.Node or SelectionKind.PlanObject) { _dragged = hit; _dragFrom = _mouse; }
                else if (hit.Kind == SelectionKind.None) _panFrom = _mouse;
                CaptureMouse();
                break;
            case Tool.Line: AddLinePoint(); break;
            case Tool.Auto: AddAutoPoint(); break;
            case Tool.Shaft: AddShaftPoint(); break;
            case Tool.Perspective: AddCorner(); break;
            case var t when ObjectKind(t) is { } kind: AddObjectPoint(kind); break;
            case Tool.Tray:
                if (e.ClickCount == 2) { Finish(); break; }
                _route.Add(TargetAt(_mouse));
                break;
            case Tool.Calibrate or Tool.Check or Tool.Ruler: AddMeasurePoint(); break;
            default: PlaceDevice(); break;
        }
        InvalidateVisual();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var p = e.GetPosition(this);
        if (_grip != Handle.None) { _mouse = p; GripMove(p); return; }
        if (_frame is not null) InvalidateVisual();
        else if (_panFrom is { } from) { Look(_scale, _offset + (p - from)); _panFrom = p; }
        else if (_dragFrom is { } start)
        {
            if (!_dragging && (p - start).Length < DragThreshold) return;
            if (!_dragging && _toggle.Kind != SelectionKind.None && _moving is null) _vm.Selection = _toggle;
            _dragging = true;
            _toggle = default;
            if (_moving is { Count: > 1 } group)
            {
                _shift = (p - start) / _scale;
                if (Straight) _shift = Math.Abs(_shift.X) > Math.Abs(_shift.Y) ? new(_shift.X, 0) : new(0, _shift.Y);
                _dragConflict = false;
                _vm.Editor.Preview(s =>
                {
                    var next = GroupCommands.Move(s, group, _shift.X, _shift.Y);
                    _dragConflict = RouteEditor.BrokenPins(s, next).Count > 0;
                    return _dragConflict ? s : next;
                });
                if (_dragConflict) _vm.Status = Tr.T("Конфликт: участок трассы закреплён. Отпустите кнопку, чтобы выбрать исправление.");
                _mouse = p;
                return;
            }
            bool device = _dragged.Kind == SelectionKind.Device;
            var id = _dragged.Id;
            var shift = (p - start) / _scale;
            bool straight = Straight;
            _dragConflict = false;
            if (_dragged.Kind == SelectionKind.PlanObject)
            {
                if (straight) shift = Math.Abs(shift.X) > Math.Abs(shift.Y) ? new(shift.X, 0) : new(0, shift.Y);
                _vm.Editor.Preview(s => ProjectCommands.MoveObject(s, id, shift.X, shift.Y));
                _mouse = p;
                return;
            }
            _vm.Editor.Preview(s =>
            {
                var o = device ? new Point2(s.Devices[id].X, s.Devices[id].Y) : s.Position(id).Xy;
                Point2 to = new(o.X + shift.X, o.Y + shift.Y);
                if (straight) to = Ortho(o, to);
                _dragTo = to;
                var next = device ? RouteEditor.MoveDevice(s, id, to) : RouteEditor.MoveNode(s, id, to);
                if (RouteEditor.BrokenPins(s, next).Count == 0) return next;
                // Закреплённая часть не сдвигается даже в предпросмотре.
                _dragConflict = true;
                return device ? RouteEditor.MoveDeviceKeepingRoute(s, id, to, _vm.RouteHeight) : s;
            });
            if (_dragConflict) _vm.Status = Tr.T("Конфликт: участок трассы закреплён. Отпустите кнопку, чтобы выбрать исправление.");
        }
        else if (_route.Count > 0 || _points.Count > 0) InvalidateVisual();
        _mouse = p;
        FoundHover(p);
        GripHover(p);
    }

    protected override void OnMouseUp(MouseButtonEventArgs e)
    {
        if (_grip != Handle.None) { if (e.ChangedButton == MouseButton.Left) GripUp(); return; }
        _panFrom = null;
        FoundUp(e.GetPosition(this));
        if (_frame is { } corner)
        {
            _frame = null;
            ReleaseMouseCapture();
            PickFrame(new Rect(corner, e.GetPosition(this)));
            return;
        }
        var (toggle, group) = (_toggle, _moving);
        (_toggle, _moving) = (default, null);
        bool moved = _dragging, conflict = _dragConflict, device = _dragged.Kind == SelectionKind.Device;
        _dragging = _dragConflict = false;
        _dragFrom = null;
        ReleaseMouseCapture();
        if (!moved)
        {
            if (toggle.Kind == SelectionKind.None) return;
            if ((Keyboard.Modifiers & (ModifierKeys.Shift | ModifierKeys.Control)) != 0) _vm.Toggle(toggle); else _vm.Selection = toggle;
            return;
        }
        if (group is { Count: > 1 })
        {
            string title = Tr.T("Перемещение группы");
            if (!conflict) { _vm.Editor.CommitPreview(title); return; }
            _vm.Editor.CancelPreview();
            var by = _shift;
            _vm.Try(title, s => GroupCommands.Move(s, group, by.X, by.Y));
            return;
        }
        if (!conflict) { _vm.Editor.CommitPreview(_dragged.Kind switch { SelectionKind.Device => Tr.T("Перемещение устройства"), SelectionKind.Node => Tr.T("Перемещение узла"), _ => Tr.T("Перемещение объекта плана") }); return; }
        _vm.Editor.CancelPreview();
        var (id, to) = (_dragged.Id, _dragTo);
        if (device) _vm.MoveDevice(id, to);
        else _vm.Try(Tr.T("Перемещение узла"), s => RouteEditor.MoveNode(s, id, to));
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        // Захват отобран системой (Alt+Tab, окно сообщения): незавершённый сдвиг не попадает в проект.
        GripCancel();
        if (_dragging) _vm.Editor.CancelPreview();
        _dragging = false;
        _dragFrom = _frame = null;
        _panFrom = null;
        (_toggle, _moving, _press) = (default, null, null);
        InvalidateVisual();
    }

    /// <summary>Добавляет к выделению всё, что целиком попало в рамку.</summary>
    private void PickFrame(Rect r)
    {
        InvalidateVisual();
        if (r.Width < DragThreshold && r.Height < DragThreshold) return;
        if (Review is { } found) { FoundFrame(found, r); return; }
        var g = _vm.Picked;
        var replaced = Replaced();
        _vm.Pick(new(g.Devices.Union(Shown().Where(d => _vm.IsVisible(d.D) && r.Contains(DevicePoint(d.D, d.At, replaced))).Select(d => d.D.Id)),
            _vm.ShowBuilding ? g.Objects.Union(S.PlanObjects.Values.Where(o => o.FloorId == _vm.FloorId && o.Points.All(p => r.Contains(ToScreen(p)))).Select(o => o.Id)) : g.Objects));
        _vm.Status = _vm.Picked.Count == 0 ? Tr.T("В рамке ничего нет.") : Tr.F($"Выделено: {_vm.Picked.Count}.");
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        Zoom(Math.Pow(1.0015, e.Delta), e.GetPosition(this));
    }

    private void PlaceDevice()
    {
        var type = Enum.Parse<DeviceType>(_vm.Tool.ToString());
        bool rack = Rack.Fits(type) || type == DeviceType.PoeExtender;
        double z = type switch { DeviceType.Cabinet => 1.5, _ when rack => 1.5, DeviceType.Socket or DeviceType.PowerPoint => 0.3, DeviceType.Reader or DeviceType.DoorPhone => 1.2, DeviceType.Phone => 0.8, _ => 3 };
        var at = ToWorld(_mouse);
        Guid id = default;
        Guid? cabinet = Rack.Fits(type) && Hit(_mouse) is { Kind: SelectionKind.Device } hit && S.Devices[hit.Id].Type == DeviceType.Cabinet ? hit.Id : null;
        var model = _vm.LastModels.GetValueOrDefault(type);
        if (_vm.Try(Tr.F($"Новое устройство: {Tr.Text(ProjectCommands.TypeName(type))}"), s =>
        {
            (s, id) = ProjectCommands.AddDevice(s, type, _vm.FloorId, at, z);
            if (cabinet is not null) s = EquipmentEditor.PutInCabinet(s, id, cabinet);
            return model is null ? s : EquipmentEditor.SetModel(s, id, model, _vm.Catalog.Photo(model));
        }))
            _vm.Selection = new(SelectionKind.Device, id);
    }

    private void AddLinePoint()
    {
        var t = TargetAt(_mouse);
        if (_route.Count == 0 && t.Target is not RouteTarget.AtDevice) { _vm.Status = Tr.T("Линия начинается на устройстве. Щёлкните камеру или другое устройство."); return; }
        _route.Add(t);
        if (_route.Count < 2 || t.Target is not RouteTarget.AtDevice) return;
        var targets = _route.Select(r => r.Target).ToList();
        _route.Clear();
        Guid id = default;
        if (_vm.Try(Tr.T("Новая линия"), s => { (s, id) = RouteEditor.AddLine(s, _vm.FloorId, targets, _vm.CableTypeId, _vm.RouteHeight); return s; }))
            _vm.Selection = new(SelectionKind.Line, id);
    }

    /// <summary>Масштаб плана задан известным размером.</summary>
    public Action? ScaleSet { get; set; }
    /// <summary>Двойной щелчок по шкафу.</summary>
    public Action<Guid>? RackRequested { get; set; }
    /// <summary>Запрос вариантов трассы: первое и последнее устройства.</summary>
    public Action<Guid, Guid>? AutoRequested { get; set; }
    /// <summary>Отмечены четыре угла прямоугольника на фото (в пикселях плана).</summary>
    public Action<IReadOnlyList<Point2>>? PerspectiveRequested { get; set; }

    private void AddAutoPoint()
    {
        var t = TargetAt(_mouse);
        if (t.Target is not RouteTarget.AtDevice to) { _vm.Status = Tr.T("Щёлкните устройство: трасса строится между двумя устройствами."); return; }
        if (_route.Count == 0) { _route.Add(t); return; }
        var from = ((RouteTarget.AtDevice)_route[0].Target).DeviceId;
        _route.Clear();
        InvalidateVisual();
        AutoRequested?.Invoke(from, to.DeviceId);
    }

    private void AddShaftPoint()
    {
        var t = TargetAt(_mouse);
        if (_route.Count == 0) { _route.Add(t); _vm.Status = Tr.T("Теперь выберите другой этаж вверху и щёлкните второй конец перехода."); return; }
        var first = _route[0];
        if (first.Floor == _vm.FloorId) { _vm.Status = Tr.T("Второй конец перехода должен быть на другом этаже. Выберите этаж вверху."); return; }
        _route.Clear();
        double rise = Math.Abs(S.Floors[_vm.FloorId].Elevation - S.Floors[first.Floor].Elevation);
        var a = InputDialog.Ask(Window.GetWindow(this), Tr.T("Переход между этажами"), Tr.T("Добавить"), (Tr.T("Высота узлов от пола, м"), _vm.RouteHeight.ToString("0.###")),
            (rise > 0 ? Tr.F($"Длина, м (пусто — по отметкам этажей, {rise:0.##} м)") : Tr.T("Длина, м (отметки этажей совпадают)"), ""));
        if (a is null) return;
        double length = 0;
        if (!NumberConverter.TryParse(a[0], out var z) || a[1].Trim().Length > 0 && !NumberConverter.TryParseLength(a[1], out length)) { _vm.Status = Tr.T("Переход не добавлен: проверьте числа."); return; }
        Guid seg = default;
        if (_vm.Try(Tr.T("Новый переход"), s => { (s, seg) = RouteEditor.AddShaft(s, first.Floor, first.At, _vm.FloorId, t.At, z, a[1].Trim().Length > 0 ? length : null); return s; }))
            _vm.Selection = new(SelectionKind.Node, S.Segments[seg].NodeB);
    }

    private void AddCorner()
    {
        if (_vm.Plan is not { Kind: PlanKind.Image } plan) { _vm.Status = Tr.T("Перспектива исправляется только у фотографии JPG или PNG."); return; }
        if (_pointsFloor != _vm.FloorId) _points.Clear();
        _pointsFloor = _vm.FloorId;
        _points.Add(ToWorld(_mouse));
        if (_points.Count < 4) return;
        var corners = _points.Select(plan.ToPlan).ToList();
        _points.Clear();
        InvalidateVisual();
        PerspectiveRequested?.Invoke(corners);
    }

    private void AddMeasurePoint()
    {
        if (_vm.Tool != Tool.Ruler && _vm.Plan is null) { _vm.Status = Tr.T("Сначала загрузите план."); return; }
        if (_vm.Tool == Tool.Check && _vm.Plan is { Calibration: null }) { _vm.Status = Tr.T("Сначала задайте масштаб (K), затем сверяйте его контрольными размерами."); return; }
        if (_points.Count == 2 || _pointsFloor != _vm.FloorId) _points.Clear();
        _pointsFloor = _vm.FloorId;
        var w = ToWorld(_mouse);
        _points.Add(_points.Count == 1 ? Ortho(_points[0], w) : w);
        if (_points.Count < 2) return;
        InvalidateVisual();
        if (_vm.Tool == Tool.Ruler)
        {
            _vm.Status = Tr.F($"Расстояние по плану: {_points[0].DistanceTo(_points[1]):0.##} м{(_vm.ScaleMissing ? Tr.T(" (предварительно: проверьте масштаб)") : "")}");
            return;
        }
        var plan = _vm.Plan!;
        var (a, b) = (plan.ToPlan(_points[0]), plan.ToPlan(_points[1]));
        bool checking = _vm.Tool == Tool.Check;
        var answer = InputDialog.Ask(Window.GetWindow(this), checking ? Tr.T("Контрольный размер") : Tr.T("Масштаб плана"), checking ? Tr.T("Сверить") : Tr.T("Задать масштаб"), (Tr.T("Известный размер между точками. Без единицы — метры, можно 12000 мм или 1200 см"), ""));
        _points.Clear();
        if (answer is null) return;
        if (!NumberConverter.TryParseLength(answer[0], out var meters)) { _vm.Status = Tr.T("Масштаб не изменён: размер не распознан как число."); return; }
        if (checking)
        {
            Guid id = default;
            if (!_vm.Try(Tr.T("Контрольный размер"), s => { (s, id) = PlanGeometry.AddCheck(s, plan.Id, a, b, meters); return s; })) return;
            // Выделенный размер сразу открыт справа: там видно расхождение и можно исправить значение.
            _vm.Tool = Tool.Select;
            _vm.Selection = new(SelectionKind.Check, id);
            return;
        }
        try
        {
            // Последствия для уже нанесённых объектов показываются до применения.
            var next = Calculator.Calculate(PlanGeometry.Calibrate(S, plan.Id, a, b, meters));
            var now = _vm.Editor.Result;
            if (now.Lines.Count > 0 && Math.Abs(next.Total - now.Total) > 0.005
                && !_vm.Confirm(Tr.F($"Изменится масштаб уже нанесённых объектов.\n\nКабель с запасом: {now.Total:0.##} → {next.Total:0.##} м\nЛотки: {now.TrayLength:0.##} → {next.TrayLength:0.##} м\n\nПрименить масштаб?"))) return;
        }
        catch (DomainException e) { _vm.Status = Tr.F($"Масштаб не изменён. {Tr.Text(e.Message)}"); return; }
        if (!_vm.Try(Tr.T("Калибровка"), s => PlanGeometry.Calibrate(s, plan.Id, a, b, meters), movesPins: true)) return;
        _vm.Tool = Tool.Select;
        Fit();
        ScaleSet?.Invoke();
    }

    private void AddBend(Guid segmentId, Point2 at)
    {
        Guid node = default;
        if (_vm.Try(Tr.T("Новый излом"), s => { (s, node) = RouteEditor.Split(s, segmentId, at); return s; })) _vm.Selection = new(SelectionKind.Node, node);
    }

    private void OnRight()
    {
        if (_vm.Tool != Tool.Select)
        {
            if (_vm.Tool == Tool.Tray && _route.Count >= 2) Finish();
            else if (!Reset()) _vm.Tool = Tool.Select;
            return;
        }
        if (Review is { } found) { FoundMenu(found); return; }
        var hit = Hit(_mouse);
        bool grouped = _vm.Group.Count > 0 && _vm.IsSelected(hit.Kind, hit.Id);
        if (!grouped) _vm.Selection = hit;
        var at = ToWorld(_mouse);
        var menu = new ContextMenu();
        void Item(string text, Action run)
        {
            var i = new MenuItem { Header = text };
            i.Click += (_, _) => run();
            menu.Items.Add(i);
        }
        void Show() { menu.PlacementTarget = this; menu.IsOpen = true; }
        void Clipboard()
        {
            if (hit.Kind is SelectionKind.Device or SelectionKind.PlanObject)
            {
                Item(Tr.T("Копировать"), () => _vm.Copy());
                Item(Tr.T("Вырезать"), _vm.Cut);
                Item(Tr.T("Повторить рядом"), _vm.Duplicate);
            }
            if (_vm.Clip is not null) Item(Tr.T("Вставить здесь"), () => _vm.Paste(at));
        }
        if (grouped)
        {
            Clipboard();
            Item(Tr.F($"Удалить группу: {_vm.Group.Count}"), _vm.DeleteSelected);
            Show();
            return;
        }
        switch (hit.Kind)
        {
            case SelectionKind.Segment:
                Item(Tr.T("Добавить излом"), () => AddBend(hit.Id, at));
                Item(Tr.T("Вертикальный переход…"), () =>
                {
                    var a = InputDialog.Ask(Window.GetWindow(this), Tr.T("Вертикальный переход"), Tr.T("Добавить"), (Tr.T("Высота трассы после перехода, м"), _vm.RouteHeight.ToString("0.###")));
                    if (a is null) return;
                    if (NumberConverter.TryParse(a[0], out var z)) _vm.Try(Tr.T("Вертикальный переход"), s => RouteEditor.AddVerticalTransition(s, hit.Id, at, z));
                    else _vm.Status = Tr.T("Высота не распознана как число.");
                });
                bool tray = S.Segments[hit.Id].Kind == SegmentKind.Tray;
                Item(tray ? Tr.T("Снять признак общего лотка") : Tr.T("Отметить как общий лоток"),
                    () => _vm.Try(Tr.T("Общий лоток"), s => RouteEditor.SetSegmentKind(s, hit.Id, tray ? SegmentKind.Cable : SegmentKind.Tray, _vm.TrayTypeId == default ? null : _vm.TrayTypeId)));
                bool pinned = S.Segments[hit.Id].Pinned;
                Item(pinned ? Tr.T("Открепить участок") : Tr.T("Закрепить участок"), () => _vm.Try(pinned ? Tr.T("Открепление участка") : Tr.T("Закрепление участка"), s => RouteEditor.SetPinned(s, hit.Id, !pinned)));
                foreach (var l in RouteEditor.LinesThrough(S, hit.Id).Take(12)) Item(Tr.F($"Выделить линию {l.Name}"), () => _vm.Selection = new(SelectionKind.Line, l.Id));
                break;
            case SelectionKind.Device when S.Devices[hit.Id].Type == DeviceType.Cabinet: Item(Tr.T("Открыть шкаф…"), () => RackRequested?.Invoke(hit.Id)); break;
            case SelectionKind.Device or SelectionKind.Node or SelectionKind.Check or SelectionKind.PlanObject: break;
            default:
                Clipboard();
                Item(Tr.T("Выделить всё на этаже"), _vm.SelectAll);
                Show();
                return;
        }
        Clipboard();
        bool shaft = hit.Kind == SelectionKind.Node && S.Segments.Values.Any(x => (x.NodeA == hit.Id || x.NodeB == hit.Id) && Calculator.IsShaft(S, x));
        Item(shaft ? Tr.T("Удалить переход") : hit.Kind == SelectionKind.Node ? Tr.T("Убрать излом") : Tr.T("Удалить"), _vm.DeleteSelected);
        Show();
    }

    // ---------- Отрисовка ----------

    protected override void OnRender(DrawingContext dc)
    {
        if (_vm is null) return;
        // На белом листе план рисуется как на печати; тёмный чертёж и поле без подложки следуют теме.
        Glyphs.Paper = OnPaper;
        try { Render(dc); }
        finally { Glyphs.Paper = false; }
    }

    private PlanLabels _labels = null!;

    private void Render(DrawingContext dc)
    {
        var labels = _labels = new(dc, RenderSize, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        dc.DrawRectangle(Theme.Get(Glyphs.Paper && Theme.IsDark ? "Desk" : "Canvas"), null, new Rect(RenderSize));
        if (Glyphs.Paper && Theme.IsDark)
        {
            var (from, to) = Extent();
            var sheet = new Rect(ToScreen(from), ToScreen(to));
            sheet.Inflate(24, 24);
            dc.DrawRectangle(Glyphs.Canvas, null, sheet);
        }

        else if (Grid) DrawGrid(dc);

        if (_vm.ShowUnderlay && _vm.Plan is { } plan)
        {
            if ((Theme.IsDark && !Glyphs.Paper ? PlanImages.Dark(S, plan) : PlanImages.Get(S, plan)) is { } image)
            {
                double k = plan.MetersPerUnit * _scale;
                var (sin, cos) = Math.SinCos(plan.RotationDeg * Math.PI / 180);
                var o = ToScreen(new(plan.OffsetX, plan.OffsetY));
                dc.PushTransform(new MatrixTransform(cos * k, sin * k, -sin * k, cos * k, o.X, o.Y));
                dc.DrawImage(image, new Rect(0, 0, plan.Width, plan.Height));
                if (!Theme.IsDark || !Glyphs.Paper) dc.DrawRectangle(null, new Pen(Glyphs.Tone(Theme.IsDark ? "GridBold" : "Border"), 1 / k), new Rect(0, 0, plan.Width, plan.Height));
                dc.Pop();
            }
            else Text(dc, Tr.T("Подложка недоступна. Загрузите план заново."), new(20, 20), Glyphs.Selected, 13);
        }

        var sel = _vm.Selection;
        // Обзор рассчитан для камер после работ.
        bool coverage = _vm.ShowCoverage && _vm.Phase != Phase.Before;
        if (coverage) DrawCoverage(dc);
        foreach (var o in S.PlanObjects.Values.Where(o => o.FloorId == _vm.FloorId && (_vm.ShowBuilding || _vm.Conflicts.Contains(o.Id))).OrderBy(o => Layer(o.Kind))) DrawObject(dc, o, _vm.IsSelected(SelectionKind.PlanObject, o.Id));
        DrawFound(dc);
        if (_vm.Plan is { } scaled)
            foreach (var c in scaled.Checks)
            {
                Point p = ToScreen(scaled.ToWorld(c.A)), q = ToScreen(scaled.ToWorld(c.B));
                bool wrong = scaled.IsOutOfTolerance(c);
                var brush = sel == new Selection(SelectionKind.Check, c.Id) ? Glyphs.Selected : wrong ? Glyphs.Error : Glyphs.Accent;
                dc.DrawLine(new Pen(brush, 1.5) { DashStyle = DashStyles.Dash }, p, q);
                Tick(dc, p, q, brush);
                string known = Tr.F($"{c.LengthMeters:0.###} м");
                labels.Later(4, p + (q - p) / 2, () => labels.Along(known + (wrong ? Tr.F($", по плану {scaled.Measured(c):0.##}") : Tr.T(" сверен")), known, p, q, 3, brush, 11));
            }
        var highlighted = sel.Kind == SelectionKind.Line && S.Lines.TryGetValue(sel.Id, out var line) ? line.Path.Select(p => p.SegmentId).ToHashSet() : [];
        var lines = LinesBySegment();
        var fills = _vm.Editor.Result.Trays.ToDictionary(t => t.SegmentId);
        var risers = new Dictionary<Point2, double>();

        foreach (var x in S.Segments.Values.Where(x => S.Nodes[x.NodeA].FloorId == _vm.FloorId && !Calculator.IsShaft(S, x) && Visible(x, lines)))
        {
            var (a, za) = S.Position(x.NodeA);
            var (b, zb) = S.Position(x.NodeB);
            if (Calculator.IsVertical(S, x)) { risers[a] = Math.Max(risers.GetValueOrDefault(a), Math.Abs(za - zb)); continue; }
            Point p = ToScreen(a), q = ToScreen(b);
            bool on = highlighted.Contains(x.Id) || sel == new Selection(SelectionKind.Segment, x.Id);
            if (x.Kind == SegmentKind.Tray) DrawTray(dc, p, q);
            var types = lines[x.Id].Where(l => _vm.IsVisible(Systems.Of(S, l))).GroupBy(l => l.CableTypeId).Select(g => (Type: S.CableTypes[g.Key], Count: g.Count())).OrderBy(g => g.Type.Order).ToList();
            bool full = fills.TryGetValue(x.Id, out var tray) && tray.Overfilled;
            dc.DrawLine(RoundPen(on ? Glyphs.Selected : full ? Glyphs.Error : types.Count == 1 ? Glyphs.Of(types[0].Type) : types.Count == 0 ? Glyphs.Tray : Glyphs.Ink, on ? 3 : 1.5), p, q);
            if (x.Pinned) foreach (var end in new[] { p + (q - p) * 0.25, p + (q - p) * 0.75 }) dc.DrawRectangle(Glyphs.Ink, null, new Rect(end.X - 3, end.Y - 3, 6, 6));
            if ((p - q).Length > 60)
            {
                string cables = (p - q).Length > 110 + 100 * types.Count && types.Count is 1 or 2 ? string.Concat(types.Select(g => $" · {g.Type.Name}{(g.Count > 1 ? $" ×{g.Count}" : "")}"))
                    : types.Sum(g => g.Count) > 1 ? Tr.F($" · {types.Sum(g => g.Count)} каб.") : "";
                string length = Tr.F($"{Calculator.SegmentLength(S, x):0.##} м");
                string all = length + cables + (tray?.Fill is { } fill ? $" · {fill:0.#} %" : "") + (x.Pinned ? Tr.T(" · закреплён") : "");
                labels.Later(3, p + (q - p) / 2, () => labels.Along(all, length, p, q, x.Kind == SegmentKind.Tray ? 7 : 3, full ? Glyphs.Error : Glyphs.Ink, 11));
            }
        }

        var shafts = S.Segments.Values.Where(x => Calculator.IsShaft(S, x)).SelectMany(x => new[] { (Node: x.NodeA, Other: x.NodeB, Seg: x), (Node: x.NodeB, Other: x.NodeA, Seg: x) }).ToLookup(x => x.Node);
        var shown = S.Segments.Values.Where(x => Visible(x, lines)).SelectMany(x => new[] { x.NodeA, x.NodeB }).ToHashSet();
        foreach (var n in S.Nodes.Values.Where(n => n.DeviceId is null && n.FloorId == _vm.FloorId && shown.Contains(n.Id)))
        {
            var p = ToScreen(new(n.X, n.Y));
            bool on = sel == new Selection(SelectionKind.Node, n.Id);
            if (shafts[n.Id].Any())
            {
                var to = shafts[n.Id].First();
                bool lit = on || highlighted.Contains(to.Seg.Id) || sel == new Selection(SelectionKind.Segment, to.Seg.Id);
                dc.DrawRectangle(Glyphs.Canvas, new Pen(lit ? Glyphs.Selected : Glyphs.Ink, 1.5), new Rect(p.X - 9, p.Y - 9, 18, 18));
                Icon.Draw(dc, "shaft", p, 14, lit ? Glyphs.Selected : Glyphs.Ink, lit ? Glyphs.Selected : Glyphs.Ink, 1.3);
                labels.Take(new(p.X - 10, p.Y - 10, 20, 20));
                string shaft = Tr.F($"↔ {S.FloorTitle(S.Nodes[to.Other].FloorId)}, {Calculator.SegmentLength(S, to.Seg):0.##} м");
                labels.Later(1, p, () => labels.Put(shaft, lit ? Glyphs.Selected : Glyphs.Ink, 11, true, PlanLabels.Around(p, 13)));
                continue;
            }
            if (on) Grip(dc, p); else dc.DrawRectangle(Glyphs.Canvas, new Pen(Glyphs.Cable, 1.25), new Rect(p.X - 2.5, p.Y - 2.5, 5, 5));
        }

        var replaced = Replaced();
        var inside = S.Devices.Values.Where(d => d.CabinetId is { } c && S.Devices.TryGetValue(c, out var home) && EquipmentEditor.InsideOf(d, home) && _vm.Where(d) is not null).ToLookup(d => d.CabinetId!.Value);
        // Источник и работы подписываются, когда они различаются: одинаковая подпись у всех ничего не сообщает.
        bool marks = _vm.ShowStatus && S.Devices.Values.Any(d => d.Info.Supply != Supply.Purchase || d.Info.Work is not Work.Install || d.Info.Condition == Visit.Core.Condition.Faulty);
        foreach (var (d, at) in Shown().Where(x => _vm.IsVisible(x.D)).ToList())
        {
            var p = DevicePoint(d, at, replaced);
            bool on = _vm.IsSelected(SelectionKind.Device, d.Id) || sel.Kind == SelectionKind.Device && inside[d.Id].Any(x => x.Id == sel.Id), gone = _vm.Phase == Phase.Works && !d.IsActive();
            if (_vm.Phase == Phase.Works && d.Info is { Work: Work.Move, MovedFrom: { } from } && from.FloorId == _vm.FloorId && (from.X, from.Y) != (d.X, d.Y))
            {
                var old = ToScreen(new(from.X, from.Y));
                dc.DrawLine(new Pen(Glyphs.Tint("#D9680F"), 1.5) { DashStyle = DashStyles.Dash }, old, p);
                dc.PushOpacity(0.4);
                Glyphs.Draw(dc, d.Type, old, d.RotationDeg, false, d.System);
                dc.Pop();
            }
            if (gone) dc.PushOpacity(0.45);
            Glyphs.Draw(dc, d.Type, p, d.RotationDeg, on, d.System);
            if (on) DrawPick(dc, p);
            if (gone)
            {
                dc.Pop();
                foreach (int k in new[] { -1, 1 }) dc.DrawLine(new Pen(Glyphs.Error, 2.5), new(p.X - 9, p.Y - 9 * k), new(p.X + 9, p.Y + 9 * k));
            }
            int count = inside[d.Id].Count();
            string name = d.Name + (count > 0 ? Tr.F($" · внутри {count}") : "");
            double half = on ? 20 : 13;
            labels.Take(new(p.X - half + 1, p.Y - half + 1, 2 * half - 2, 2 * half - 2));
            if (marks && _vm.Phase == Phase.Works && Statuses.Marks(d.Info) is var list && list.Any())
            {
                double x = gone ? p.X - 20 : p.X + half + 1, y = gone ? p.Y + half + 17 : p.Y - 6, from0 = x;
                foreach (var m in list) x += Mark(dc, m, new(x, y)) + 4;
                labels.Take(new(from0, y, x - from0, 14));
            }
            labels.Later(0, p, () => labels.Put(name, on ? Glyphs.Selected : Glyphs.Ink, 12, true, gone ? (_, _) => [new(p.X - 20, p.Y + half + 1)] : PlanLabels.Around(p, half + 1)));
        }
        foreach (var (at, h) in risers.Where(r => r.Value >= 0.005)) { var p = ToScreen(at); labels.Later(2, p, () => labels.Put(Tr.F($"↕ {h:0.##} м"), Glyphs.Cable, 11, false, (w, t) => [new(p.X - w / 2, p.Y + 14), .. PlanLabels.Around(p, 14)(w, t)])); }

        if (Aimed is var (aimed, stand)) foreach (var g in new[] { Handle.Turn, Handle.Aim, Handle.Lift }) { var p = GripPoint(g, aimed, stand); labels.Take(new(p.X - 10, p.Y - 10, 20, 20)); }
        if (coverage) DrawLegend(dc);
        labels.Place();
        DrawGrips(dc);
        if (_frame is { } corner)
        {
            dc.PushOpacity(0.15);
            dc.DrawRectangle(Glyphs.Accent, null, new Rect(corner, _mouse));
            dc.Pop();
            dc.DrawRectangle(null, new Pen(Glyphs.Accent, 1) { DashStyle = DashStyles.Dash }, new Rect(corner, _mouse));
        }
        var guide = new Pen(Glyphs.Selected, 2) { DashStyle = DashStyles.Dash };
        if (_route.Count > 0)
        {
            var here = _route.Where(x => x.Floor == _vm.FloorId).ToList();
            for (int i = 1; i < _route.Count; i++) if (_route[i - 1].Floor == _vm.FloorId && _route[i].Floor == _vm.FloorId) dc.DrawLine(guide, ToScreen(_route[i - 1].At), ToScreen(_route[i].At));
            var next = TargetAt(_mouse);
            if (_route[^1].Floor == _vm.FloorId && _vm.Tool != Tool.Shaft)
            {
                dc.DrawLine(guide, ToScreen(_route[^1].At), ToScreen(next.At));
                Text(dc, Tr.F($"{_route[^1].At.DistanceTo(next.At):0.##} м"), _mouse + new Vector(14, 12), Glyphs.Selected, 12);
            }
            foreach (var x in here) dc.DrawEllipse(Glyphs.Canvas, new Pen(Glyphs.Selected, 2), ToScreen(x.At), 4, 4);
            if (next.Target is not RouteTarget.Free) dc.DrawEllipse(null, new Pen(Glyphs.Selected, 2), ToScreen(next.At), 9, 9);
        }
        if (_points.Count > 0 && _pointsFloor == _vm.FloorId)
        {
            var kind = ObjectKind(_vm.Tool);
            bool polygon = Keyboard.Modifiers.HasFlag(ModifierKeys.Control) || _points.Count > 2;
            bool box = kind is PlanObjectKind.Room or PlanObjectKind.Forbidden or PlanObjectKind.Column or PlanObjectKind.Stairs or PlanObjectKind.Obstacle or PlanObjectKind.Zone && !polygon;
            var w = kind is null ? ToWorld(_mouse) : Snap(ToWorld(_mouse));
            var end = _points.Count == 2 && kind is null && _vm.Tool != Tool.Perspective ? _points[1] : box || _vm.Tool == Tool.Perspective ? w : Ortho(_points[^1], w);
            if (box) dc.DrawRectangle(null, guide, new Rect(ToScreen(_points[0]), ToScreen(end)));
            else
            {
                for (int i = 1; i < _points.Count; i++) dc.DrawLine(guide, ToScreen(_points[i - 1]), ToScreen(_points[i]));
                dc.DrawLine(guide, ToScreen(_points[^1]), ToScreen(end));
            }
            foreach (var x in _points.Append(end)) dc.DrawEllipse(Glyphs.Canvas, new Pen(Glyphs.Selected, 2), ToScreen(x), 4, 4);
            string size = box ? Tr.F($"{Math.Abs(end.X - _points[0].X):0.##} × {Math.Abs(end.Y - _points[0].Y):0.##} м") : Tr.F($"{(kind is null ? _points[0] : _points[^1]).DistanceTo(end):0.##} м");
            if (_vm.Tool == Tool.Ruler || kind is not null) Text(dc, size, ToScreen(end) + new Vector(12, 8), Glyphs.Selected, 13);
        }
    }

    /// <summary>Сетка под чертежом. Жирные линии совпадают с подписями линеек.</summary>
    private void DrawGrid(DrawingContext dc)
    {
        var (bold, fine) = Ticks.Step(_scale);
        int every = (int)Math.Round(bold / fine);
        Pen thin = new(Glyphs.Tone("GridFine"), 1), thick = new(Glyphs.Tone("GridBold"), 1);
        thin.Freeze();
        thick.Freeze();
        foreach (bool main in new[] { false, true })
        {
            var pen = main ? thick : thin;
            for (long i = (long)Math.Ceiling(-_offset.X / _scale / fine); i * fine * _scale + _offset.X < ActualWidth; i++)
                if (i % every == 0 == main) { double x = Math.Round(i * fine * _scale + _offset.X) + .5; dc.DrawLine(pen, new(x, 0), new(x, ActualHeight)); }
            for (long i = (long)Math.Ceiling(-_offset.Y / _scale / fine); i * fine * _scale + _offset.Y < ActualHeight; i++)
                if (i % every == 0 == main) { double y = Math.Round(i * fine * _scale + _offset.Y) + .5; dc.DrawLine(pen, new(0, y), new(ActualWidth, y)); }
        }
    }

    /// <summary>Рамка выделения с ручками по углам.</summary>
    private static void DrawPick(DrawingContext dc, Point p)
    {
        const double r = 17;
        dc.DrawRectangle(null, new Pen(Glyphs.Selected, 1), new Rect(p.X - r, p.Y - r, 2 * r, 2 * r));
        foreach (int x in new[] { -1, 1 }) foreach (int y in new[] { -1, 1 }) Grip(dc, new(p.X + x * r, p.Y + y * r));
    }

    /// <summary>Ручка: залитый квадрат, как в САПР.</summary>
    private static void Grip(DrawingContext dc, Point p) => dc.DrawRectangle(Glyphs.Selected, new Pen(Glyphs.Canvas, 1), new Rect(p.X - 3.5, p.Y - 3.5, 7, 7));

    /// <summary>Лоток: два борта и поперечины через равные промежутки.</summary>
    private static void DrawTray(DrawingContext dc, Point p, Point q)
    {
        const double half = 4.5, step = 12;
        var along = q - p;
        double length = along.Length;
        if (length < 1) return;
        along /= length;
        var side = new Vector(-along.Y, along.X) * half;
        var fill = Glyphs.Tray.Clone();
        fill.Opacity = 0.16;
        var body = new StreamGeometry();
        using (var g = body.Open()) { g.BeginFigure(p + side, true, true); g.PolyLineTo([q + side, q - side, p - side], true, false); }
        dc.DrawGeometry(fill, new Pen(Glyphs.Tray, 1), body);
        var rung = new Pen(fill, 1);
        for (double t = step / 2; t < length; t += step) dc.DrawLine(rung, p + along * t + side, p + along * t - side);
    }

    /// <summary>Засечки на концах размера.</summary>
    private static void Tick(DrawingContext dc, Point p, Point q, Brush brush)
    {
        var line = q - p;
        if (line.Length < 1) return;
        line.Normalize();
        var slope = new Vector(line.X - line.Y, line.X + line.Y) * 5;
        foreach (var e in new[] { p, q }) dc.DrawLine(new Pen(brush, 1.75), e - slope, e + slope);
    }

    private static double Mark(DrawingContext dc, StatusMark m, Point at)
    {
        var ink = Glyphs.Tint(m.Color);
        var t = Drawing.Text(Tr.Text(m.Text), 10, ink);
        double x = Math.Round(at.X), y = Math.Round(at.Y), w = Math.Ceiling(t.Width) + 9;
        dc.DrawRectangle(Glyphs.Canvas, new Pen(ink, 1), new Rect(x + 0.5, y + 0.5, w - 1, Math.Ceiling(t.Height) + 1));
        dc.DrawText(t, new(x + 4.5, y + 1));
        return w;
    }

    // ---------- Обзор камер ----------

    private static readonly uint[] LevelColors = [0x30708090, 0x382F78C4, 0x3C1E9AA8, 0x4238A169, 0x4CD69E2E];
    private (ProjectState State, Guid Floor, Guid? Only, bool Rough, CoverageMap? Map, ImageSource? Image)? _floorView;
    private readonly Dictionary<CoverageMap, ImageSource> _zoneImages = [];

    private void DrawCoverage(DrawingContext dc)
    {
        var zones = S.PlanObjects.Values.Where(o => o.Kind == PlanObjectKind.Zone && o.FloorId == _vm.FloorId).ToList();
        Guid? only = _vm.Selection.Kind == SelectionKind.Device && S.Devices.TryGetValue(_vm.Selection.Id, out var c) && c.Type == DeviceType.Camera && Coverage.View(S, c).View is not null ? c.Id : null;
        bool rough = _vm.Editor.IsPreview;
        if (_floorView is not { } v || !ReferenceEquals(v.State, S) || v.Floor != _vm.FloorId || v.Only != only || v.Rough != rough)
        {
            var map = Coverage.Floor(S, _vm.FloorId, 1.5, rough ? 5000 : 40000, only);
            _floorView = v = (S, _vm.FloorId, only, rough, map, map is null ? null : Image(map, false));
        }
        void Put(CoverageMap m, ImageSource image) { var o = ToScreen(m.Origin); dc.DrawImage(image, new Rect(o.X, o.Y, m.Columns * m.Cell * _scale, m.Rows * m.Cell * _scale)); }
        if (v is { Map: { } floor, Image: { } picture })
        {
            // Внутри зон показан только их собственный расчёт: он сделан для высоты и освещения зоны.
            Geometry clip = new RectangleGeometry(new Rect(RenderSize));
            if (only is null) foreach (var z in zones) clip = Geometry.Combine(clip, Shape(z), GeometryCombineMode.Exclude, null);
            dc.PushClip(clip);
            Put(floor, picture);
            dc.Pop();
        }
        var used = new HashSet<CoverageMap>();
        if (only is null)
            foreach (var z in zones)
            {
                var map = _vm.Zone(z).Map;
                used.Add(map);
                if (!_zoneImages.TryGetValue(map, out var image)) _zoneImages[map] = image = Image(map, true);
                dc.PushClip(Shape(z));
                Put(map, image);
                dc.Pop();
            }
        foreach (var old in _zoneImages.Keys.Where(k => !used.Contains(k)).ToList()) _zoneImages.Remove(old);
    }

    private void DrawLegend(DrawingContext dc)
    {
        bool zones = S.PlanObjects.Values.Any(o => o.Kind == PlanObjectKind.Zone && o.FloorId == _vm.FloorId);
        if (_floorView is not { Map: not null } v && !zones) return;
        var rows = new List<(Brush Fill, string Text)>();
        for (var l = ViewLevel.Identification; l >= ViewLevel.Detection; l--) if (S.Threshold(l) is { } t) rows.Add((Glyphs.Named($"#{LevelColors[(int)l] | 0xA0000000:X8}"), Tr.F($"{Tr.Text(Coverage.LevelName(l))}, от {t:0.##} пикс./м")));
        rows.Add((Brushes.Transparent, Tr.T("Штриховка — обзор двух и более камер")));
        if (zones) rows.Add((Glyphs.Named("#B0D32F2F"), Tr.T("Слепая часть зоны")));
        string head = _floorView is { Only: { } id } && S.Devices.TryGetValue(id, out var d) ? Tr.F($"Обзор: {d.Name}, высота 1,5 м") : zones ? Tr.T("Обзор на высоте зоны, вне зон — 1,5 м") : Tr.T("Обзор камер на высоте 1,5 м");
        var title = Drawing.Text(head, 11, Glyphs.Ink, 252, true);
        var source = Drawing.Text(Tr.Text(S.SourceOf(RuleKey.DoriDetection)), 9.5, Glyphs.Muted, 252);
        source.MaxLineCount = 3;
        double h = 28 + source.Height + rows.Count * 16;
        // На маленьком поле легенда закрыла бы сам план.
        if (RenderSize.Height < 2 * h || RenderSize.Width < 480) return;
        var box = new Rect(8, RenderSize.Height - h - 8, 268, h);
        _labels.Cover(box);
        dc.DrawRectangle(Glyphs.Halo, new Pen(Glyphs.Tone("Border"), 1), box);
        dc.DrawText(title, new(box.X + 8, box.Y + 5));
        for (int i = 0; i < rows.Count; i++)
        {
            double y = box.Y + 23 + i * 16;
            dc.DrawRectangle(rows[i].Fill, null, new Rect(box.X + 8, y + 2, 16, 10));
            if (rows[i].Fill == Brushes.Transparent) for (int k = 0; k < 3; k++) dc.DrawLine(new Pen(Glyphs.Muted, 1), new(box.X + 8 + k * 5, y + 2), new(box.X + 14 + k * 5, y + 12));
            dc.DrawText(Drawing.Text(rows[i].Text, 11, Glyphs.Ink, 230), new(box.X + 30, y - 1));
        }
        dc.DrawText(source, new(box.X + 8, box.Bottom - source.Height - 4));
    }

    private Geometry Shape(PlanObject o)
    {
        var shape = new StreamGeometry();
        using (var g = shape.Open()) { g.BeginFigure(ToScreen(o.Points[0]), true, true); g.PolyLineTo([.. o.Points.Skip(1).Select(ToScreen)], true, true); }
        shape.Freeze();
        return shape;
    }

    /// <summary>Растр уровней: перекрытие отмечено тонкой штриховкой, слепая часть зоны — красной с обратным наклоном.</summary>
    private static BitmapSource Image(CoverageMap m, bool blind)
    {
        // На крупной сетке в клетке больше точек растра: штриховка сохраняет размер.
        int k = Math.Clamp((int)Math.Round(1600.0 / Math.Max(m.Columns, m.Rows)), 4, 12);
        int w = m.Columns * k, h = m.Rows * k;
        var pixels = new uint[w * h];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int i = y / k * m.Columns + x / k;
                byte level = m.Levels[i];
                if (level == CoverageMap.Outside) continue;
                bool hatch = ((x + y) & 7) < 2, twice = ((x - y) & 15) < 1;
                pixels[y * w + x] = Premultiply(m.Counts[i] == 0 ? blind ? hatch ? 0xA0D32F2F : 0x28D32F2F : 0 : m.Counts[i] > 1 && twice ? 0x70808A94 : LevelColors[level == CoverageMap.Unknown ? 0 : level]);
            }
        var b = BitmapSource.Create(w, h, 96, 96, PixelFormats.Pbgra32, null, pixels, w * 4);
        b.Freeze();
        return b;

        static uint Premultiply(uint c) { uint a = c >> 24; return a << 24 | (c >> 16 & 255) * a / 255 << 16 | (c >> 8 & 255) * a / 255 << 8 | (c & 255) * a / 255; }
    }

    private static int Layer(PlanObjectKind k) => k switch { PlanObjectKind.Zone => -1, PlanObjectKind.Room => 0, PlanObjectKind.Obstacle => 4, PlanObjectKind.WifiPoint => 7, PlanObjectKind.Forbidden => 1, PlanObjectKind.Passage => 2, PlanObjectKind.Stairs => 3, PlanObjectKind.Column => 4, PlanObjectKind.Wall => 5, _ => 6 };

    private void DrawObject(DrawingContext dc, PlanObject o, bool selected)
    {
        bool conflict = _vm.Conflicts.Contains(o.Id);
        Pen Line(string color, double width) => new(selected ? Glyphs.Selected : conflict ? Glyphs.Error : Glyphs.Tint(color), conflict ? width + 2 : width);
        if (o.IsLine)
        {
            Point p = ToScreen(o.Points[0]), q = ToScreen(o.Points[1]);
            double wide = o.Size * _scale;
            switch (o.Kind)
            {
                case PlanObjectKind.Wall: dc.DrawLine(Line("#59636C", Math.Max(2, wide)), p, q); break;
                case PlanObjectKind.Passage:
                    dc.DrawLine(new Pen(Glyphs.Named("#551F9D55"), Math.Max(6, wide)), p, q);
                    dc.DrawLine(Line("#1F9D55", 1.5), p, q);
                    Sign(o.Name, Glyphs.Tint("#14713B"), new Rect(p, q), PlanLabels.Around(p + (q - p) / 2, Math.Max(6, wide / 2 + 3)));
                    break;
                default:
                    dc.DrawLine(new Pen(Glyphs.Canvas, Math.Max(4, 0.24 * _scale)), p, q);
                    dc.DrawLine(Line(o.Kind == PlanObjectKind.Door ? "#A15C1B" : "#2B9FD9", o.Kind == PlanObjectKind.Door ? 2 : 4), p, q);
                    break;
            }
            return;
        }
        if (o.Kind == PlanObjectKind.WifiPoint)
        {
            var p = ToScreen(o.Points[0]);
            var w = Wifi.At(S, o);
            string color = selected ? Palette.Get("Selected", false) : w.Ok switch { true => "#1F7A4D", false => "#B42318", _ => "#5A6873" };
            dc.DrawEllipse(Glyphs.Canvas, new Pen(Glyphs.Tint(color), 2), p, 7, 7);
            dc.DrawEllipse(Glyphs.Tint(color), null, p, 2.5, 2.5);
            Sign($"{o.Name}: {(w.Dbm is { } v ? Tr.F($"{v:0.#} дБм{(w.Measured ? "" : Tr.T(", расчёт"))}") : Tr.T("нет данных"))}{(w.Ok switch { true => "", false => Tr.T(", ниже порога"), _ => Tr.T(", не проверено") })}", Glyphs.Tint(color), new Rect(p, p), PlanLabels.Around(p, 9));
            _labels.Take(new(p.X - 8, p.Y - 8, 16, 16));
            return;
        }
        var shape = Shape(o);
        var (fill, edge) = o.Kind switch
        {
            PlanObjectKind.Room => ("#142B7FB8", "#5B8CAB"), PlanObjectKind.Forbidden => ("#33C62828", "#C62828"),
            PlanObjectKind.Column => ("#7A8691", "#59636C"), PlanObjectKind.Zone => ("#01FFFFFF", "#7A3EB1"), PlanObjectKind.Obstacle => ("#667A6A55", "#5C4C38"), _ => ("#22AD5B00", "#8A6A3B"),
        };
        dc.DrawGeometry(Glyphs.Named(fill), Line(edge, selected ? 2.5 : 1.5), shape);
        var box = shape.Bounds;
        if (o.Kind == PlanObjectKind.Stairs)
            for (double x = box.Left + 0.3 * _scale; _scale > 6 && x < box.Right; x += 0.3 * _scale) dc.DrawLine(new Pen(Glyphs.Tint(edge), 0.7), new(x, box.Top), new(x, box.Bottom));
        if (o.Kind == PlanObjectKind.Column || box.Width < 50) return;
        if (o.Kind == PlanObjectKind.Zone)
        {
            // Зона обычно лежит поверх помещения, чьё название — сверху: её подпись внизу.
            Func<double, double, Point[]> low = (w, h) => [new(box.Left + 6, box.Bottom - h - 4), new(box.Right - w - 6, box.Bottom - h - 4), .. PlanLabels.Inside(box)(w, h)];
            if (_vm.Phase == Phase.Before) { Sign(o.Name, Glyphs.Tint(edge), box, low); return; }
            var z = _vm.Zone(o);
            Sign(Tr.F($"{o.Name}: видно {z.Map.Percent:0.#} %, слепая {z.Map.Blind:0.#} м²{(z.Missing.Count > 0 ? Tr.T(", неполно") : "")}"), Glyphs.Tint(edge), box, low);
            return;
        }
        Sign(o.Kind == PlanObjectKind.Obstacle ? Tr.F($"{o.Name}, {o.Height:0.##} м") : o.Kind == PlanObjectKind.Room ? Tr.F($"{o.Name}, {o.Area:0.##} м²") : o.Name, Glyphs.Tint(o.Kind == PlanObjectKind.Room ? "#39566A" : edge), box, PlanLabels.Inside(box));
    }

    // Предмет может занимать весь экран: его подпись ставится, если видна хотя бы его часть.
    private void Sign(string text, Brush brush, Rect box, Func<double, double, Point[]> places)
    {
        if (!box.IntersectsWith(new(RenderSize))) return;
        var labels = _labels;
        labels.Later(5, new(0, 0), () => labels.Put(text, brush, 11, true, places));
    }

    private static Pen RoundPen(Brush b, double width, double opacity = 1)
    {
        if (opacity < 1) { b = b.Clone(); b.Opacity = opacity; }
        return new Pen(b, width) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
    }

    private void Text(DrawingContext dc, string text, Point at, Brush brush, double size)
    {
        var t = _labels.Text(text, brush, size);
        dc.DrawRectangle(Glyphs.Halo, null, new Rect(at.X - 2, at.Y, t.Width + 4, t.Height));
        dc.DrawText(t, at);
    }
}
