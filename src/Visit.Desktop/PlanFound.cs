using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Visit.Application;
using Visit.Core;

namespace Visit.Desktop;

/// <summary>Проверка найденного на подложке: предложенное лежит поверх чертежа, лишнее убирается щелчком или рамкой.</summary>
public sealed partial class PlanView
{
    private FoundPlan.Item? _under;                 // предмет под курсором
    private (Point At, FoundPlan.Item Item)? _press; // щелчок по предмету или начало сдвига плана — видно, когда кнопку отпустят

    private FoundPlan? Review => _vm.Tool == Tool.Select ? _vm.ShownFound : null;

    /// <summary>Цвет найденного: принятые предметы плана — серые, коричневые и голубые, предложение от них отличается.</summary>
    public static string FoundColor(PlanObjectKind kind) => kind switch { PlanObjectKind.Wall => "#15803D", PlanObjectKind.Door => "#C2410C", _ => "#1D5FD1" };

    private FoundPlan.Item? FoundAt(Point p) => _vm.ShownFound is not { } f ? null
        : f.Items.Where(f.Offered).Select(i => (i, Dist: Math.Max(0, DistanceToLine(p, ToScreen(i.Found.A), ToScreen(i.Found.B)) - i.Found.Size / 2 * _scale)))
            .Where(x => x.Dist <= SegmentDistance).OrderBy(x => x.i.Kind == PlanObjectKind.Wall).ThenBy(x => x.Dist).FirstOrDefault().i;

    private void FoundDown()
    {
        if ((Keyboard.Modifiers & (ModifierKeys.Shift | ModifierKeys.Control)) != 0) _frame = _mouse;
        else
        {
            _panFrom = _mouse;
            _press = FoundAt(_mouse) is { } item ? (_mouse, item) : null;
        }
        CaptureMouse();
    }

    /// <summary>Подсвечивает предмет под курсором.</summary>
    private void FoundHover(Point p)
    {
        var under = Review is null || _panFrom is not null || _frame is not null ? null : FoundAt(p);
        if (under == _under) return;
        _under = under;
        Cursor = under is null ? Cursors.Arrow : Cursors.Hand;
        InvalidateVisual();
    }

    private void FoundUp(Point p)
    {
        if (_press is not { } press) return;
        _press = null;
        if ((p - press.At).Length < DragThreshold) _vm.EditFound(f => f.Choose([press.Item], !f.Taken(press.Item)));
    }

    private void FoundFrame(FoundPlan f, Rect r)
    {
        bool take = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        var inside = f.Items.Where(i => f.Offered(i) && f.Taken(i) != take && r.Contains(ToScreen(i.Found.A)) && r.Contains(ToScreen(i.Found.B))).ToList();
        _vm.EditFound(x => x.Choose(inside, take));
        _vm.Status = inside.Count == 0 ? Tr.T("В рамке ничего нет.") : take ? Tr.F($"Возвращено: {inside.Count}.") : Tr.F($"Убрано: {inside.Count}.");
    }

    private void FoundMenu(FoundPlan f)
    {
        var menu = new ContextMenu { PlacementTarget = this };
        void Item(string text, Action run)
        {
            var i = new MenuItem { Header = text };
            i.Click += (_, _) => run();
            menu.Items.Add(i);
        }
        if (FoundAt(_mouse) is { } item)
        {
            bool taken = f.Taken(item);
            Item(taken ? Tr.T("Убрать") : Tr.T("Вернуть"), () => _vm.EditFound(x => x.Choose([item], !taken)));
            if (item.Kind != PlanObjectKind.Wall) Item(item.Kind == PlanObjectKind.Door ? Tr.T("Это окно") : Tr.T("Это дверь"), () => _vm.EditFound(x => x.Switch(item)));
            menu.Items.Add(new Separator());
        }
        Item(Tr.T("Добавить на план"), _vm.AcceptFound);
        Item(Tr.T("Отменить"), _vm.CancelFound);
        menu.IsOpen = true;
    }

    private void DrawFound(DrawingContext dc)
    {
        if (_vm.ShownFound is not { } f) return;
        foreach (var i in f.Items.Where(f.Offered).OrderBy(i => i == _under).ThenBy(i => i.Kind != PlanObjectKind.Wall))
        {
            Point p = ToScreen(i.Found.A), q = ToScreen(i.Found.B);
            if (!new Rect(RenderSize).IntersectsWith(Rect.Inflate(new Rect(p, q), 20, 20))) continue;
            bool on = i == _under;
            var ink = on ? Glyphs.Selected : Glyphs.Tint(FoundColor(i.Kind));
            if (!f.Taken(i))
            {
                dc.DrawLine(new Pen(Glyphs.Canvas, on ? 4 : 3), p, q);
                dc.DrawLine(new Pen(ink, on ? 2.5 : 1.5) { DashStyle = new([5, 4], 0) }, p, q);
                continue;
            }
            var along = q - p;
            if (along.Length < 1) continue;
            along.Normalize();
            var side = new Vector(-along.Y, along.X) * Math.Max(i.Kind == PlanObjectKind.Wall ? 1.5 : 3, i.Found.Size / 2 * _scale);
            var body = new StreamGeometry();
            using (var g = body.Open()) { g.BeginFigure(p + side, true, true); g.PolyLineTo([q + side, q - side, p - side], true, false); }
            // Проём закрывает стену, чтобы было видно, где он начинается.
            if (i.Kind != PlanObjectKind.Wall) dc.DrawGeometry(Glyphs.Canvas, null, body);
            dc.PushOpacity(i.Kind == PlanObjectKind.Wall ? 0.32 : 0.5);
            dc.DrawGeometry(ink, null, body);
            dc.Pop();
            dc.DrawGeometry(null, new Pen(ink, on ? 2.5 : 1.25), body);
        }
        if (_under is { } u && f.Offered(u))
        {
            string name = Tr.Text(PlanObject.KindName(u.Kind)), size = Tr.F($"{u.Found.Length:0.##} м"), wall = u.Kind == PlanObjectKind.Wall ? Tr.F($", толщина {u.Found.Size:0.##} м") : "";
            Caption(dc, Tr.F($"{name} {size}{wall} · уверенность {u.Found.Trust * 100:0} %"), _mouse);
        }
    }
}
