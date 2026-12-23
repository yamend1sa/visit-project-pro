using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using Visit.Core;

namespace Visit.Desktop;

/// <summary>Что показано в середине окна.</summary>
public enum CenterView { Plan, Model, Camera }

/// <summary>
/// Объёмная модель и расчётный вид с камеры. Только просмотр: из этого окна в проект ничего не записывается,
/// меняются лишь положение наблюдателя и выделение.
/// </summary>
/// <summary>Откуда смотрят на модель и какое место показано целиком.</summary>
public sealed record SceneEye(Orbit Orbit, (Guid Building, Guid? Floor)? Place);

public sealed class SceneArea : Grid
{
    private readonly Viewport3D _port = new() { IsHitTestVisible = false, ClipToBounds = true };
    private readonly ModelVisual3D _world = new(), _inside = new(), _mark = new();
    /// <summary>Ближе этого расстояния, м, видна начинка шкафов: устройства, порты и патч-корды.</summary>
    private const double InsideDistance = 25;
    private Model3DGroup? _racks;
    private Point3[] _cabinets = [];
    private readonly Overlay _overlay;
    private MainViewModel _vm = null!;

    private readonly record struct Key(ProjectState State, Guid Floor, bool Whole, SceneDetail Detail, Phase Phase, string Layers, bool Building, bool Underlay, Guid? Camera);
    private Key? _built;
    private (ProjectState State, NetworkMap Net)? _net;
    private Orbit? _orbit;
    private (Guid Building, Guid? Floor)? _fitted;
    private Point? _from;
    private bool _moved, _pan;
    private Selection _marked;

    public SceneArea()
    {
        Focusable = true;
        FocusVisualStyle = null;
        ClipToBounds = true;
        this.Use(BackgroundProperty, "Canvas");
        _overlay = new(this) { IsHitTestVisible = false };
        Children.Add(_port);
        Children.Add(_overlay);
        _port.Children.Add(new ModelVisual3D { Content = Lights() });
        _port.Children.Add(_world);
        _port.Children.Add(_inside);
        _port.Children.Add(_mark);
        // Область могла строиться скрытой, когда её размер был нулевым.
        SizeChanged += (_, _) => { if (_orbit is null && Scene is not null) Update(); else Place(); };
        _still.Tick += (_, _) => { _still.Stop(); Moving = false; _overlay.InvalidateVisual(); };
    }

    public Scene3D? Scene { get; private set; }
    public ScenePose? Pose { get; private set; }
    /// <summary>Камера расчётного вида; null — показана модель.</summary>
    public CameraView? Shot { get; private set; }
    public string? Message { get; private set; }
    public TimeSpan BuildTime { get; private set; }
    public Point? Pointer { get; private set; }
    /// <summary>Наблюдатель движется: в облегчённом режиме подписи появятся, когда он остановится.</summary>
    public bool Moving { get; private set; }
    private readonly System.Windows.Threading.DispatcherTimer _still = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private void Move() { Moving = true; _still.Stop(); _still.Start(); Place(); }
    public MainViewModel Vm => _vm;
    private bool Simulation => _vm.View == CenterView.Camera;

    public void Bind(MainViewModel vm)
    {
        _vm = vm;
        vm.Redraw += Update;
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(MainViewModel.View) or nameof(MainViewModel.WholeBuilding) or nameof(MainViewModel.LightScene) or nameof(MainViewModel.CameraId)) Update();
        };
    }

    /// <summary>Точка обзора: у каждого открытого проекта своя.</summary>
    public SceneEye? Eye { get => _orbit is null ? null : new(_orbit, _fitted); set => (_orbit, _fitted) = value is null ? (null, null) : (value.Orbit, value.Place); }

    /// <summary>Строит модель заново в цветах темы.</summary>
    public void Repaint() { _built = null; Update(); }

    // ---------- Построение ----------

    /// <summary>Приводит картинку в соответствие с проектом. На плане сцена не хранится, чтобы не занимать память.</summary>
    public void Update()
    {
        if (_vm.View == CenterView.Plan) { Release(); return; }
        if (_vm.Editor.IsPreview) return;
        var s = _vm.State;
        Guid? camera = null;
        Message = null;
        Shot = null;
        if (Simulation)
        {
            if (_vm.CameraId is not { } id || !s.Devices.TryGetValue(id, out var d)) Message = Tr.T("Выделите камеру на плане или в 3D либо выберите её в списке вверху.");
            else if (_vm.Where(d) is not { } at) Message = Tr.F($"{d.Name}: в показанном состоянии объекта этой камеры нет.");
            else
            {
                var (view, missing) = Coverage.View(s.ModelOf(d), d.Id, new(at.X, at.Y), at.Z, d.RotationDeg, d.Info.TiltDeg, d.Info.FocalMm);
                if (view is null) Message = Tr.F($"{d.Name}: расчётный вид недоступен, не хватает данных: {string.Join(", ", Tr.Text(missing))}. Выберите модель камеры справа.");
                else if (view.Hfov > 160) Message = Tr.F($"{d.Name}: угол {view.Hfov:0.#}° нельзя показать плоским кадром. Используйте обзор на плане.");
                else (Shot, camera) = (view, d.Id);
            }
            if (Shot is null) { Release(); Message ??= ""; Refresh(); return; }
        }
        bool whole = _vm.WholeBuilding && !Simulation;
        var floor = camera is { } c ? _vm.Where(s.Devices[c])!.FloorId : _vm.FloorId;
        var key = new Key(s, floor, whole, _vm.LightScene ? SceneDetail.Light : SceneDetail.Normal, _vm.Phase, string.Concat(_vm.Layers.Select(l => l.Visible ? '1' : '0')), _vm.ShowBuilding, _vm.ShowUnderlay, camera);
        if (_built != key)
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            if (_net is not { } n || !ReferenceEquals(n.State, s)) _net = n = (s, new NetworkMap(s));
            Scene = Scene3D.Build(s, n.Net, Options(key));
            Show(Scene, camera);
            BuildTime = watch.Elapsed;
            _built = key;
            _marked = default;
            _mark.Content = null;
        }
        if (!Simulation && Aspect > 0)
        {
            // Новый этаж или режим «всё здание» показывается целиком, прочие правки вид не сбивают.
            var place = (s.Floors[floor].BuildingId, whole ? (Guid?)null : floor);
            if (_orbit is null || _fitted != place) { _fitted = place; Fit(false); }
        }
        Mark();
        Place();
    }

    private SceneOptions Options(Key k) => new(k.Floor, k.Whole, k.Detail)
    {
        Where = _vm.Where, Layer = _vm.IsVisible, ShowBuilding = k.Building || Simulation, OnlyUsed = k.Phase == Phase.Before,
        Line = l => k.Phase != Phase.Before || k.State.Devices[l.FromDeviceId].WasBefore() && k.State.Devices[l.ToDeviceId].WasBefore(),
        Alerts = _vm.Editor.Result.Trays.Where(t => t.Overfilled).Select(t => t.SegmentId).ToHashSet(),
    };

    private void Release()
    {
        Scene = null;
        Pose = null;
        _built = null;
        _net = null;
        _marked = default;
        _racks = null;
        _world.Content = _inside.Content = _mark.Content = null;
        _overlay.Forget();
        Refresh();
    }

    private static Model3DGroup Lights()
    {
        var g = new Model3DGroup();
        g.Children.Add(new AmbientLight(Color.FromRgb(120, 120, 124)));
        g.Children.Add(new DirectionalLight(Color.FromRgb(130, 130, 126), new(-0.4, 0.55, -0.75)));
        g.Children.Add(new DirectionalLight(Color.FromRgb(50, 52, 58), new(0.6, -0.4, -0.2)));
        g.Freeze();
        return g;
    }

    private void Show(Scene3D scene, Guid? own)
    {
        // Сама камера, зоны и границы помещений в кадр не попадают: на объекте их нет или они мешают обзору.
        var items = own is null ? scene.Items : [.. scene.Items.Where(i => i.Id != own && !(i.Kind == SceneKind.PlanObject && _vm.State.PlanObjects[i.Id].Kind is PlanObjectKind.Zone or PlanObjectKind.Forbidden or PlanObjectKind.Passage or PlanObjectKind.WifiPoint))];
        // Начинка шкафов хранится отдельно и издали не рисуется: на экране она меньше точки.
        static bool Inside(SceneItem i) => i.Kind is SceneKind.RackItem or SceneKind.Port or SceneKind.PatchCord;
        _racks = new();
        foreach (var group in items.Where(Inside).SelectMany(i => i.Meshes).GroupBy(m => m.Color)) _racks.Children.Add(Model([.. group], group.Key));
        _racks.Freeze();
        _cabinets = [.. items.Where(i => i.Kind == SceneKind.Device && _vm.State.Devices[i.Id].Type == DeviceType.Cabinet).Select(i => i.Anchor)];
        items = [.. items.Where(i => !Inside(i))];
        var g = new Model3DGroup();
        foreach (var group in items.SelectMany(i => i.Meshes).GroupBy(m => m.Color).OrderBy(x => x.First().IsClear)) g.Children.Add(Model([.. group], group.Key));
        if (scene.Options.Detail == SceneDetail.Normal && _vm.ShowUnderlay && _vm.State.PlanOf(scene.Options.FloorId) is { } plan && PlanImages.Get(_vm.State, plan) is { } image)
        {
            double z = _vm.State.Floors[plan.FloorId].Elevation + 0.006;
            var mesh = new MeshGeometry3D { TextureCoordinates = [new(0, 0), new(0, 1), new(1, 1), new(1, 0)], TriangleIndices = [0, 1, 2, 0, 2, 3] };
            foreach (var p in new Point2[] { new(0, 0), new(0, plan.Height), new(plan.Width, plan.Height), new(plan.Width, 0) }) mesh.Positions.Add(To(Scene3D.At(plan.ToWorld(p), z)));
            var sheet = new GeometryModel3D(mesh, new DiffuseMaterial(new ImageBrush(image)));
            // Лист рисуется до прозрачных плоскостей, иначе он закрыл бы их.
            g.Children.Insert(g.Children.Count - items.SelectMany(i => i.Meshes).Where(m => m.IsClear).Select(m => m.Color).Distinct().Count(), sheet);
        }
        g.Freeze();
        _world.Content = g;
        RenderOptions.SetEdgeMode(_port, scene.Options.Detail == SceneDetail.Light ? EdgeMode.Aliased : EdgeMode.Unspecified);
    }

    private static Point3D To(Point3 p) => new(p.X, p.Y, p.Z);
    private static Vector3D Way(Point3 p) => new(p.X, p.Y, p.Z);

    private static GeometryModel3D Model(IReadOnlyList<Mesh> meshes, string color)
    {
        var points = new Point3DCollection(meshes.Sum(m => m.Points.Length));
        var triangles = new Int32Collection(meshes.Sum(m => m.Triangles.Length));
        foreach (var m in meshes)
        {
            int n = points.Count;
            foreach (var p in m.Points) points.Add(To(p));
            foreach (int t in m.Triangles) triangles.Add(n + t);
        }
        var material = new DiffuseMaterial(Glyphs.Named(color));
        return new(new MeshGeometry3D { Positions = points, TriangleIndices = triangles }, material) { BackMaterial = color.Length == 9 ? material : null };
    }

    // ---------- Выделение ----------

    private bool Selected(SceneItem i, IReadOnlySet<Guid> path) => _vm.Selection.Kind switch
    {
        SelectionKind.Device => i.Kind is SceneKind.Device or SceneKind.RackItem && i.Id == _vm.Selection.Id,
        SelectionKind.Segment => i.Kind == SceneKind.Segment && i.Id == _vm.Selection.Id,
        SelectionKind.PlanObject => i.Kind == SceneKind.PlanObject && i.Id == _vm.Selection.Id,
        SelectionKind.Node => i.Kind == SceneKind.Segment && path.Contains(i.Id),
        SelectionKind.Line => i.Kind == SceneKind.Segment && path.Contains(i.Id),
        _ => false,
    };

    private IEnumerable<SceneItem> SelectedItems()
    {
        var s = _vm.State;
        HashSet<Guid> path = _vm.Selection.Kind == SelectionKind.Line && s.Lines.TryGetValue(_vm.Selection.Id, out var l) ? [.. l.Path.Select(p => p.SegmentId)]
            : _vm.Selection.Kind == SelectionKind.Node ? [.. s.Segments.Values.Where(x => x.NodeA == _vm.Selection.Id || x.NodeB == _vm.Selection.Id).Select(x => x.Id)] : [];
        return Scene?.Items.Where(i => Selected(i, path)) ?? [];
    }

    private void Mark()
    {
        if (Scene is null || Simulation) { _mark.Content = null; _marked = default; return; }
        if (_marked == _vm.Selection) return;
        _marked = _vm.Selection;
        var g = new Model3DGroup();
        var meshes = SelectedItems().SelectMany(i => i.Meshes).Where(m => !m.IsClear).ToList();
        if (meshes.Count > 0) g.Children.Add(Model(meshes, Scene3D.SelectedColor));
        // У выделенной камеры показан видимый объём.
        if (_vm.Selection.Kind == SelectionKind.Device && _vm.State.Devices.TryGetValue(_vm.Selection.Id, out var d) && d.Type == DeviceType.Camera && _vm.Where(d) is { } at && at.FloorId == Scene.Options.FloorId
            && Coverage.View(_vm.State.ModelOf(d), d.Id, new(at.X, at.Y), at.Z, d.RotationDeg, d.Info.TiltDeg, d.Info.FocalMm).View is { } view)
            g.Children.Add(Model([Scene.ViewVolume(_vm.State, view)], "#2E1F7A9C"));
        g.Freeze();
        _mark.Content = g;
    }

    // ---------- Наблюдатель ----------

    private double Aspect => ActualHeight > 10 ? ActualWidth / ActualHeight : 0;

    private void Place()
    {
        if (Scene is null) { Refresh(); return; }
        if (Shot is { } shot)
        {
            Pose = ScenePose.Of(shot, _vm.State.Floors[Scene.Options.FloorId].Elevation);
            // Кадр сохраняет пропорции матрицы, остальное место — поля.
            double w = Math.Max(1, ActualWidth), h = Math.Max(1, ActualHeight - Overlay.Header - Overlay.Footer);
            (_port.Width, _port.Height) = w / h > Pose.Aspect ? (h * Pose.Aspect, h) : (w, w / Pose.Aspect);
            _port.Margin = new(0, Overlay.Header, 0, Overlay.Footer);
        }
        else
        {
            if (_orbit is null || Aspect <= 0) return;
            Pose = _orbit.Pose(Aspect);
            (_port.Width, _port.Height, _port.Margin) = (double.NaN, double.NaN, default);
        }
        var racks = _cabinets.Any(c => (c - Pose.Eye).Length < InsideDistance) ? _racks : null;
        if (!ReferenceEquals(_inside.Content, racks)) _inside.Content = racks;
        double near = Shot is null ? Math.Max(0.02, _orbit!.Distance / 200) : 0.05;
        _port.Camera = new PerspectiveCamera(To(Pose.Eye), Way(Pose.Look), Way(Pose.Up), Pose.Hfov) { NearPlaneDistance = near, FarPlaneDistance = near * 100000 };
        Refresh();
    }

    private void Refresh() { if (Shot is null) this.Use(BackgroundProperty, "Canvas"); else Background = Glyphs.Named("#20272D"); _overlay.InvalidateVisual(); }

    /// <summary>Прямоугольник кадра в координатах области.</summary>
    public Rect Frame => Shot is null ? new(0, 0, ActualWidth, ActualHeight)
        : new((ActualWidth - _port.Width) / 2, Overlay.Header + (ActualHeight - Overlay.Header - Overlay.Footer - _port.Height) / 2, _port.Width, _port.Height);

    private Point ToFrame(Point p) { var f = Frame; return new((p.X - f.X) / f.Width * 2 - 1, 1 - (p.Y - f.Y) / f.Height * 2); }

    public void Fit(bool redraw = true)
    {
        if (Scene?.Bounds() is not { } b || Simulation || Aspect <= 0) return;
        _orbit = (_orbit ?? new(default, 1, -65, 48)).Fit(b.Min, b.Max, Aspect);
        if (redraw) Place();
    }

    /// <summary>Приближает выделенное; шкаф показывается с лицевой стороны.</summary>
    public void FocusSelected()
    {
        var items = SelectedItems().ToList();
        if (items.Count == 0 || Simulation || _orbit is null) { _vm.Status = Tr.T("Выделите объект, чтобы приблизить его."); return; }
        Point3 min = items[0].Min, max = items[0].Max;
        foreach (var i in items) (min, max) = (new(Math.Min(min.X, i.Min.X), Math.Min(min.Y, i.Min.Y), Math.Min(min.Z, i.Min.Z)), new(Math.Max(max.X, i.Max.X), Math.Max(max.Y, i.Max.Y), Math.Max(max.Z, i.Max.Z)));
        var face = items[0].Facing;
        if (items[0].Kind == SceneKind.RackItem || _vm.State.Devices.TryGetValue(items[0].Id, out var d) && d.Type == DeviceType.Cabinet) Face(face, min, max);
        else _orbit = _orbit.Fit(min, max, Aspect) is var o && o.Distance < 1.5 ? o with { Distance = 1.5 } : o;
        Place();
    }

    private void Face(Point3 way, Point3 min, Point3 max) => _orbit = (_orbit! with { YawDeg = Math.Atan2(way.Y, way.X) * 180 / Math.PI + 12, PitchDeg = 8 }).Fit(min, max, Aspect);

    /// <summary>Обходит шкаф: показывает противоположную сторону.</summary>
    public void TurnAround() { if (_orbit is null || Simulation) return; _orbit = _orbit.Rotate(180, 0); Place(); }

    /// <summary>Поворот для замера числа кадров.</summary>
    public void Spin(double degrees) { if (_orbit is null) return; _orbit = _orbit.Rotate(degrees, 0); Move(); }

    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        Focus();
        // Расчётный вид неподвижен: им управляют только данные камеры.
        if (Simulation || _orbit is null) return;
        if (e.ChangedButton == MouseButton.Left && e.ClickCount == 2) { Click(e.GetPosition(this)); FocusSelected(); return; }
        _from = e.GetPosition(this);
        _moved = false;
        _pan = e.ChangedButton != MouseButton.Left || Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
        CaptureMouse();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        Pointer = e.GetPosition(this);
        if (Simulation) { _overlay.InvalidateVisual(); return; }
        if (_from is not { } from || _orbit is null) return;
        var d = Pointer.Value - from;
        if (!_moved && d.Length < 4) return;
        _moved = true;
        _from = Pointer;
        _orbit = _pan ? _orbit.Pan(d.X / ActualWidth, d.Y / ActualHeight, Aspect) : _orbit.Rotate(-d.X * 0.35, d.Y * 0.35);
        Move();
    }

    protected override void OnMouseLeave(MouseEventArgs e) { Pointer = null; _overlay.InvalidateVisual(); }
    protected override void OnLostMouseCapture(MouseEventArgs e) => _from = null;

    protected override void OnMouseUp(MouseButtonEventArgs e)
    {
        bool click = _from is not null && !_moved && !_pan;
        _from = null;
        ReleaseMouseCapture();
        if (click) Click(e.GetPosition(this));
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        if (Simulation || _orbit is null) return;
        var p = ToFrame(e.GetPosition(this));
        _orbit = _orbit.Zoom(Math.Pow(0.9988, e.Delta), p.X, p.Y, Aspect);
        Move();
    }

    private void Click(Point at)
    {
        if (Scene is null || Pose is null) return;
        var p = ToFrame(at);
        // Метка устройства крупнее самого устройства, поэтому сначала проверяется она.
        var near = Scene.Items.Where(i => i.Kind == SceneKind.Device).Select(i => (Item: i, At: Pose.Project(i.Anchor))).Where(x => x.At is not null)
            .Select(x => (x.Item, x.At!.Value.Depth, Off: Math.Sqrt(Math.Pow((x.At.Value.X - p.X) * ActualWidth / 2, 2) + Math.Pow((x.At.Value.Y - p.Y) * ActualHeight / 2, 2)))).Where(x => x.Off < 9).OrderBy(x => x.Depth).Select(x => x.Item).FirstOrDefault();
        var direct = Scene.Pick(Pose.Eye, Pose.Ray(p.X, p.Y), i => i.Kind != SceneKind.Floor)?.Item;
        var hit = direct is { Kind: SceneKind.Device or SceneKind.RackItem or SceneKind.Port or SceneKind.PatchCord } ? direct : near ?? direct;
        if (hit is null) { _vm.Selection = default; return; }
        // Предмет другого этажа делает его текущим: свойства и план покажут тот же объект.
        if (_vm.FloorId != hit.FloorId) _vm.FloorId = hit.FloorId;
        _vm.Selection = hit.Kind switch
        {
            SceneKind.Device or SceneKind.RackItem or SceneKind.Port => new(SelectionKind.Device, hit.Id),
            SceneKind.PatchCord => new(SelectionKind.Device, _vm.State.Devices[_vm.State.Links[hit.Id].A.DeviceId].Id),
            SceneKind.Segment => new(SelectionKind.Segment, hit.Id),
            _ => new(SelectionKind.PlanObject, hit.Id),
        };
        _vm.Status = hit.Name;
    }

    /// <summary>Что под указателем в расчётном виде.</summary>
    public (string Text, Point At)? UnderPointer()
    {
        if (Shot is not { } shot || Scene is null || Pose is null || Pointer is not { } p || !Frame.Contains(p)) return null;
        var q = ToFrame(p);
        if (Scene.Pick(Pose.Eye, Pose.Ray(q.X, q.Y), i => i.Id != shot.Id) is not { } hit) return (Tr.T("За пределами модели"), p);
        double height = hit.At.Z - _vm.State.Floors[Scene.Options.FloorId].Elevation;
        double? density = shot.Frame(Scene3D.ToPlan(hit.At), height);
        string level = density is { } x && !double.IsNaN(x) ? Tr.F($", {x:0} пикс./м — {Tr.Low(Coverage.LevelName(_vm.State.Level(x)))}") : Tr.T(", плотность неизвестна: в модели нет разрешения");
        return (Tr.F($"{Shown.Name(hit.Item, _vm.State)}: {hit.Distance:0.0} м{level}"), p);
    }
}

/// <summary>Подписи поверх сцены: метки устройств, номера портов и пояснение расчётного вида.</summary>
internal sealed class Overlay(SceneArea area) : FrameworkElement
{
    public const double Header = 48, Footer = 24;

    // При вращении подписи одни и те же: разметка текста хранится, а предметы разобраны по видам один раз на сцену.
    private readonly Dictionary<(string, double, Brush, bool), FormattedText> _texts = [];
    private (Scene3D Scene, SceneItem[] Devices, SceneItem[] Faces, SceneItem[] Areas)? _parts;
    private static readonly Pen Edge = Frozen(new(Brushes.White, 1.2));
    private static Pen Frozen(Pen p) { p.Freeze(); return p; }

    public void Forget() { _parts = null; _texts.Clear(); }

    private FormattedText Cached(string text, double size, Brush brush, bool bold)
    {
        if (_texts.Count > 3000) _texts.Clear();
        return _texts.TryGetValue((text, size, brush, bold), out var t) ? t : _texts[(text, size, brush, bold)] = Drawing.Text(text, size, brush, 0, bold);
    }

    /// <summary>
    /// Метки одного цвета рисуются одной фигурой, белая кайма — подложкой: обводка тысяч кружков занимала больше времени, чем сама модель.
    /// Метки, попавшие в одну клетку 3×3 точки экрана, неразличимы и рисуются один раз.
    /// </summary>
    private static void Dots(DrawingContext dc, IEnumerable<Point> at, Brush brush)
    {
        var points = at.DistinctBy(p => ((int)Math.Floor(p.X / 3), (int)Math.Floor(p.Y / 3))).ToList();
        dc.DrawGeometry(Brushes.White, null, Circles(points, 5));
        dc.DrawGeometry(brush, null, Circles(points, 3.6));
    }

    private static StreamGeometry Circles(List<Point> at, double r)
    {
        var g = new StreamGeometry { FillRule = FillRule.Nonzero };
        using (var c = g.Open())
            foreach (var p in at)
            {
                c.BeginFigure(new(p.X - r, p.Y), true, true);
                c.ArcTo(new(p.X + r, p.Y), new(r, r), 0, false, SweepDirection.Clockwise, false, false);
                c.ArcTo(new(p.X - r, p.Y), new(r, r), 0, false, SweepDirection.Clockwise, false, false);
            }
        g.Freeze();
        return g;
    }

    protected override void OnRender(DrawingContext dc)
    {
        var vm = area.Vm;
        if (area.Message is { Length: > 0 } message)
        {
            var t = Drawing.Text(message, 13, Glyphs.Muted, Math.Max(100, Math.Min(480, ActualWidth - 80)));
            t.MaxLineCount = 4;
            t.TextAlignment = TextAlignment.Center;
            dc.DrawText(t, new((ActualWidth - t.MaxTextWidth) / 2, ActualHeight / 2 - t.Height / 2));
            return;
        }
        if (area.Scene is not { } scene || area.Pose is not { } pose) return;
        if (area.Shot is { } shot) { Simulation(dc, vm, shot); return; }
        bool light = scene.Options.Detail == SceneDetail.Light;
        double w = ActualWidth, h = ActualHeight;
        Point? At(Point3 p) => pose.Project(p) is { } q && Math.Abs(q.X) < 1.05 && Math.Abs(q.Y) < 1.05 ? new((q.X + 1) / 2 * w, (1 - q.Y) / 2 * h) : null;
        // Сколько точек экрана в метре у предмета.
        double Pixels(Point3 p) => pose.Project(p) is { } q ? w / 2 / Math.Tan(pose.Hfov * Math.PI / 360) / q.Depth : 0;
        var taken = new List<Rect>();
        void Label(string text, Point p, double size, Brush brush, bool must = false)
        {
            // Целые координаты: иначе буквы растрируются заново в каждом кадре.
            p = new(Math.Round(p.X), Math.Round(p.Y));
            var t = Cached(text, size, brush, must);
            var box = new Rect(p.X, p.Y, t.Width + 4, t.Height);
            if (!must && taken.Any(box.IntersectsWith)) return;
            taken.Add(box);
            dc.DrawRectangle(Glyphs.Halo, null, box);
            dc.DrawText(t, new(p.X + 2, p.Y));
        }
        var chosen = vm.Selection.Kind == SelectionKind.Device ? vm.Selection.Id : default;
        if (_parts is not { } parts || parts.Scene != (object)scene)
            _parts = parts = (scene, [.. scene.Items.Where(i => i.Kind == SceneKind.Device)], [.. scene.Items.Where(i => i.Kind is SceneKind.Port or SceneKind.RackItem)],
                [.. scene.Items.Where(i => i.Kind == SceneKind.PlanObject && vm.State.PlanObjects[i.Id].Kind is PlanObjectKind.Room or PlanObjectKind.Zone or PlanObjectKind.Forbidden)]);
        var devices = parts.Devices.Select(i => (Item: i, At: At(i.Anchor), Depth: (i.Anchor - pose.Eye).Length)).Where(x => x.At is not null).OrderByDescending(x => x.Item.Id == chosen).ThenBy(x => x.Depth).ToList();
        // Вблизи метка не нужна: видно само устройство.
        var marked = devices.Where(x => x.Depth > 0 && !(vm.State.Devices[x.Item.Id].Type == DeviceType.Cabinet && Pixels(x.Item.Anchor) > 60)).ToList();
        foreach (var g in marked.Where(x => x.Item.Id != chosen && Pixels(x.Item.Anchor) <= 160).GroupBy(x => vm.State.Devices[x.Item.Id].System)) Dots(dc, g.Select(x => x.At!.Value), Glyphs.Of(g.Key));
        foreach (var x in marked.Where(x => x.Item.Id == chosen)) dc.DrawEllipse(Glyphs.Selected, Edge, x.At!.Value, 6, 6);
        // Раскрытый на весь экран шкаф подписан изнутри: названиями устройств и номерами портов.
        foreach (var (i, p, _) in devices.Where(x => vm.State.Devices[x.Item.Id].Type != DeviceType.Cabinet || Pixels(x.Item.Anchor) < 330).Take(light ? area.Moving ? 1 : 25 : 80).Where(x => !light || !area.Moving || x.Item.Id == chosen)) Label(i.Name, new(p!.Value.X + 8, p.Value.Y - 18), 12, i.Id == chosen ? Glyphs.Selected : Glyphs.Ink, i.Id == chosen);
        if (!light || !area.Moving) foreach (var i in parts.Faces)
        {
            double k = Pixels(i.Anchor);
            // Подписи шкафа видны только с той стороны, куда обращено лицо устройства.
            if (k < 330 || i.Facing.Dot(pose.Eye - i.Anchor) <= 0) continue;
            if (i.Kind == SceneKind.Port)
            {
                if (k * 0.013 < 9 || At(i.Anchor) is not { } c) continue;
                var t = Drawing.Text($"{i.Port!.Value.Number}", Math.Clamp(k * 0.0075, 6, 16), Brushes.White, 0, true);
                dc.DrawText(t, new(c.X - t.Width / 2, c.Y - t.Height / 2));
            }
            else if (At(i.Anchor - new Point3(0, 0, 1).Cross(i.Facing) * 0.225) is { } edge)
            {
                bool dark = vm.State.Devices[i.Id].Type is DeviceType.PatchPanel or DeviceType.Organizer or DeviceType.OpticalCross or DeviceType.Ups;
                var t = Drawing.Text(i.Name, Math.Clamp(k * 0.014, 8, 18), i.Id == chosen || dark ? Brushes.White : Glyphs.Named("#1D2830"), Math.Max(20, k * 0.19), true);
                dc.DrawText(t, new(edge.X, edge.Y - t.Height / 2));
            }
        }
        if (vm.ShowBuilding && !light)
            foreach (var i in parts.Areas)
                if (At(new((i.Min.X + i.Max.X) / 2, (i.Min.Y + i.Max.Y) / 2, i.Min.Z)) is { } c) Label(i.Name, new(c.X - 20, c.Y), 11, Glyphs.Muted);
        var hint = Drawing.Text(Tr.F($"{(light ? Tr.T("Облегчённый режим. ") : "")}Левая кнопка — поворот, правая — сдвиг, колесо — масштаб, двойной щелчок — приблизить объект"), 11, Glyphs.Muted, Math.Max(50, w - 20));
        dc.DrawRectangle(Glyphs.Halo, null, new Rect(6, h - hint.Height - 8, hint.Width + 8, hint.Height + 4));
        dc.DrawText(hint, new(10, h - hint.Height - 6));
        double y = 8;
        foreach (var note in scene.Notes.Take(3))
        {
            var t = Drawing.Text(Tr.Text(note), 11, Glyphs.Tone("Warning"), Math.Max(50, w - 20));
            t.MaxLineCount = 2;
            dc.DrawRectangle(Glyphs.Halo, null, new Rect(6, y - 1, t.Width + 8, t.Height + 2));
            dc.DrawText(t, new(10, y));
            y += t.Height + 4;
        }
    }

    private void Simulation(DrawingContext dc, MainViewModel vm, CameraView c)
    {
        var d = vm.State.Devices[c.Id];
        dc.DrawRectangle(Glyphs.Named("#8A3B00"), null, new Rect(0, 0, ActualWidth, Header));
        dc.DrawText(Drawing.Text(Tr.F($"СИМУЛЯЦИЯ · {d.Name}{(vm.State.Floors.Count > 1 ? $", {vm.State.FloorTitle(area.Scene!.Options.FloorId)}" : "")}"), 15, Brushes.White, Math.Max(50, ActualWidth - 20), true), new(10, 5));
        dc.DrawText(Drawing.Text(Tr.F($"Высота {c.Z:0.##} м, поворот {c.RotationDeg:0.#}°, наклон {c.TiltDeg:0.#}°, угол {c.Hfov:0.#}°{(c.Vfov is { } v ? $" × {v:0.#}°" : Tr.T(", угол по вертикали неизвестен, кадр 16 : 9"))}. Расчёт по модели проекта, не снимок с камеры."), 11.5, Brushes.White, Math.Max(50, ActualWidth - 20)), new(10, 27));
        var foot = area.UnderPointer();
        dc.DrawText(Drawing.Text(foot?.Text ?? Tr.T("Наведите указатель на предмет: расстояние и плотность пикселей. Положение камеры меняется на плане и в свойствах справа."), 11.5, Brushes.White, Math.Max(50, ActualWidth - 20)), new(10, ActualHeight - Footer + 4));
        if (foot is { } f) dc.DrawEllipse(null, new Pen(Brushes.White, 1.5), f.At, 7, 7);
    }
}
