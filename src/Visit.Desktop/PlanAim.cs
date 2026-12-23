using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Visit.Application;
using Visit.Core;

namespace Visit.Desktop;

/// <summary>Ручки выбранной камеры на плане: поворот, точка взгляда и высота. Правка видна сразу, а в проект попадает одним шагом, когда кнопку отпустят.</summary>
public sealed partial class PlanView
{
    private enum Handle { None, Turn, Aim, Lift }

    private const double GripRadius = 6.5, LiftAside = 38, TurnAhead = 46;
    private Handle _grip, _hot;               // схвачена / под курсором
    private Guid _gripId;
    private Point _gripFrom;
    private Vector _gripShift;              // от курсора до середины прицела
    private double _gripZ;
    private bool _gripMoved, _gripConflict;
    private Func<ProjectState, ProjectState>? _gripChange;
    private (string Was, string Now)? _gripHint;    // строка состояния до подсказки и сама подсказка

    /// <summary>Камера, для которой показаны ручки.</summary>
    private (Device D, Point At)? Aimed =>
        _vm.Tool == Tool.Select && _vm.Phase != Phase.Before && Review is null && _vm.Group.Count == 0 && _frame is null
        && _vm.Selection is { Kind: SelectionKind.Device } sel && S.Devices.TryGetValue(sel.Id, out var d) && d.Type == DeviceType.Camera && d.IsActive() && _vm.IsVisible(d)
        && _vm.Where(d) is { } at && at.FloorId == _vm.FloorId ? (d, DevicePoint(d, at, Replaced())) : null;

    private static Vector Ahead(Device d) { var (sin, cos) = Math.SinCos(d.RotationDeg * Math.PI / 180); return new(cos, sin); }

    /// <summary>Место точки взгляда на экране. Дальняя точка показана у края плана.</summary>
    private (Point At, bool True) AimPoint(Device d, Point at)
    {
        var along = Ahead(d);
        double reach = CameraAim.Reach(d.Z, d.Info.TiltDeg) is { } r ? r * _scale : double.PositiveInfinity, room = double.PositiveInfinity;
        if (along.X != 0) room = Math.Min(room, ((along.X > 0 ? ActualWidth - 26 : 26) - at.X) / along.X);
        if (along.Y != 0) room = Math.Min(room, ((along.Y > 0 ? ActualHeight - 26 : 26) - at.Y) / along.Y);
        double shown = Math.Max(Math.Min(reach, room), 24);
        return (at + along * shown, Math.Abs(shown - reach) < 0.5);
    }

    private Point GripPoint(Handle g, Device d, Point at)
    {
        var along = Ahead(d);
        if (g == Handle.Aim) return AimPoint(d, at).At;
        if (g == Handle.Turn) { double aim = (AimPoint(d, at).At - at).Length; return at + along * (aim > TurnAhead + 24 ? TurnAhead : aim + 26); }
        // Высота — сбоку от направления взгляда, по возможности сверху.
        Vector side = new(along.Y, -along.X);
        return at + (side.Y > 0.2 ? -side : side) * LiftAside;
    }

    private Handle GripAt(Point p)
    {
        if (Aimed is not var (d, at)) return Handle.None;
        var near = new[] { Handle.Aim, Handle.Turn, Handle.Lift }.Select(g => (g, Dist: (GripPoint(g, d, at) - p).Length)).MinBy(x => x.Dist);
        return near.Dist <= GripRadius + 4 ? near.g : Handle.None;
    }

    private void GripDown(Handle g)
    {
        var (d, at) = Aimed!.Value;
        (_grip, _gripId, _gripFrom, _gripZ, _gripMoved, _gripConflict) = (g, d.Id, _mouse, d.Z, false, false);
        // Прицел идёт за курсором, даже если точка взгляда была дальше края плана.
        _gripShift = g == Handle.Aim ? AimPoint(d, at).At - _mouse : default;
        CaptureMouse();
    }

    private void GripMove(Point p)
    {
        if (!_gripMoved && (p - _gripFrom).Length < DragThreshold) return;
        _gripMoved = true;
        var (id, to, fine) = (_gripId, ToWorld(p + _gripShift), Keyboard.Modifiers.HasFlag(ModifierKeys.Shift));
        // Пять точек экрана — 10 см высоты; с Shift — 1 см.
        double z = _gripZ + (_gripFrom.Y - p.Y) * (fine ? 0.002 : 0.02);
        var change = _gripChange = _grip switch
        {
            Handle.Turn => s => CameraAim.Turn(s, id, to, Straight ? 15 : 1),
            Handle.Aim => s => CameraAim.LookAt(s, id, to, Straight ? 15 : 0.1),
            _ => s => CameraAim.Lift(s, id, z, fine ? 0.01 : 0.1),
        };
        _gripConflict = false;
        _vm.Editor.Preview(s =>
        {
            var next = change(s);
            _gripConflict = RouteEditor.BrokenPins(s, next).Count > 0;
            return _gripConflict ? s : next;
        });
        if (_gripConflict) _vm.Status = Tr.T("Конфликт: участок трассы закреплён. Отпустите кнопку, чтобы выбрать исправление.");
    }

    private void GripUp()
    {
        var (grip, moved, conflict, change) = (_grip, _gripMoved, _gripConflict, _gripChange);
        (_grip, _gripMoved, _gripChange) = (Handle.None, false, null);
        ReleaseMouseCapture();
        InvalidateVisual();
        if (!moved)
        {
            // Щелчок без сдвига: под ручкой может стоять другое устройство.
            if (Hit(_gripFrom) is { Kind: SelectionKind.Device } under) _vm.Selection = under;
            return;
        }
        string title = grip switch { Handle.Turn => Tr.T("Поворот устройства"), Handle.Aim => Tr.T("Наведение камеры"), _ => Tr.T("Высота устройства") };
        if (!conflict) { _vm.Editor.CommitPreview(title); return; }
        _vm.Editor.CancelPreview();
        _vm.Try(title, change!);
    }

    /// <summary>Отпускает ручку без записи в проект.</summary>
    private void GripCancel()
    {
        if (_gripMoved) _vm.Editor.CancelPreview();
        (_grip, _hot, _gripMoved, _gripChange) = (Handle.None, Handle.None, false, null);
        Advise(null);
    }

    /// <summary>Пишет подсказку в строку состояния, а когда ручку оставили, возвращает прежний текст.</summary>
    private void Advise(string? hint)
    {
        if (_gripHint is var (was, now) && _vm.Status == now) _vm.Status = was;
        _gripHint = hint is null ? null : (_vm.Status, hint);
        if (hint is not null) _vm.Status = hint;
    }

    private void GripHover(Point p)
    {
        var hot = _panFrom is null && _dragFrom is null ? GripAt(p) : Handle.None;
        if (hot == _hot) { if (hot != Handle.None) InvalidateVisual(); return; }
        _hot = hot;
        Advise(hot switch
        {
            Handle.Turn => Tr.T("Тяните кольцо, чтобы повернуть камеру. Shift — шаг 15°."),
            Handle.Aim => Tr.T("Тяните прицел туда, куда должна смотреть камера. Меняются поворот и наклон."),
            Handle.Lift => Tr.T("Тяните вверх или вниз, чтобы поднять или опустить камеру. Shift — шаг 1 см."),
            _ => null,
        });
        if (_vm.Tool == Tool.Select && Review is null) Cursor = hot switch { Handle.Turn => Cursors.Hand, Handle.Aim => Cursors.SizeAll, Handle.Lift => Cursors.SizeNS, _ => Cursors.Arrow };
        InvalidateVisual();
    }

    private void DrawGrips(DrawingContext dc)
    {
        if (Aimed is not var (d, at)) return;
        var active = _grip != Handle.None ? _grip : _hot;
        var (aim, exact) = AimPoint(d, at);
        var ink = Glyphs.Selected;
        Point turn = GripPoint(Handle.Turn, d, at), lift = GripPoint(Handle.Lift, d, at), far = (turn - at).Length > (aim - at).Length ? turn : aim;
        dc.DrawLine(new Pen(Glyphs.Canvas, 3), at, far);
        dc.DrawLine(new Pen(ink, 1.25) { DashStyle = new([5, 3], 0) }, at, far);
        dc.DrawLine(new Pen(ink, 1), at, lift);
        Brush Fill(Handle g) => active == g ? ink : Glyphs.Canvas;
        Brush Mark(Handle g) => active == g ? Glyphs.Canvas : ink;
        var line = new Pen(ink, 1.5);

        // Точка взгляда — прицел. Если она дальше края плана, вместо перекрестия стрелка по ходу взгляда.
        dc.DrawEllipse(Fill(Handle.Aim), line, aim, GripRadius, GripRadius);
        if (exact) foreach (var v in new Vector[] { new(1, 0), new(-1, 0), new(0, 1), new(0, -1) }) dc.DrawLine(line, aim + v * (GripRadius - 1), aim + v * (GripRadius + 4));
        else { var v = Ahead(d); var s = new Vector(-v.Y, v.X); Arrow(aim + v * (GripRadius + 11), aim + v * (GripRadius + 3) + s * 5, aim + v * (GripRadius + 3) - s * 5, ink); }
        dc.DrawEllipse(Mark(Handle.Aim), null, aim, 1.75, 1.75);

        // Поворот — кольцо на линии взгляда.
        dc.DrawEllipse(Fill(Handle.Turn), line, turn, GripRadius, GripRadius);
        dc.DrawEllipse(null, new Pen(Mark(Handle.Turn), 1.25), turn, 2.75, 2.75);

        // Высота — стрелки вверх и вниз.
        dc.DrawRoundedRectangle(Fill(Handle.Lift), line, new Rect(lift.X - 6, lift.Y - 9, 12, 18), 2, 2);
        Arrow(new(lift.X, lift.Y - 6.5), new(lift.X - 3.25, lift.Y - 2), new(lift.X + 3.25, lift.Y - 2), Mark(Handle.Lift));
        Arrow(new(lift.X, lift.Y + 6.5), new(lift.X - 3.25, lift.Y + 2), new(lift.X + 3.25, lift.Y + 2), Mark(Handle.Lift));

        if (active == Handle.None) return;
        string reach = CameraAim.Reach(d.Z, d.Info.TiltDeg) is { } r ? Tr.F($" · {r:0.0} м") : "";
        string text = active switch
        {
            Handle.Turn => Tr.F($"Поворот {d.RotationDeg:0.#}°"),
            Handle.Aim => Tr.F($"Поворот {d.RotationDeg:0.#}° · наклон {d.Info.TiltDeg:0.#}°") + reach,
            _ => Tr.F($"Высота {d.Z:0.##} м"),
        };
        Caption(dc, text, _mouse);

        void Arrow(Point tip, Point a, Point b, Brush brush)
        {
            var g = new StreamGeometry();
            using (var c = g.Open()) { c.BeginFigure(tip, true, true); c.PolyLineTo([a, b], false, false); }
            dc.DrawGeometry(brush, null, g);
        }
    }

    /// <summary>Подпись у курсора: у края плана она переходит на другую сторону и не обрезается.</summary>
    private void Caption(DrawingContext dc, string text, Point at)
    {
        var t = _labels.Text(text, Glyphs.Ink, 12);
        double x = at.X + 16, y = at.Y + 16;
        if (x + t.Width + 8 > ActualWidth) x = at.X - t.Width - 14;
        if (y + t.Height + 6 > ActualHeight) y = at.Y - t.Height - 12;
        // Кнопку держат и за краем плана: подпись остаётся на виду.
        (x, y) = (Math.Max(8, Math.Min(x, ActualWidth - t.Width - 8)), Math.Max(6, Math.Min(y, ActualHeight - t.Height - 6)));
        dc.DrawRoundedRectangle(Glyphs.Canvas, new Pen(Glyphs.Tone("Border"), 1), new Rect(x - 5, y - 2, t.Width + 10, t.Height + 4), 2, 2);
        dc.DrawText(t, new(x, y));
    }
}
