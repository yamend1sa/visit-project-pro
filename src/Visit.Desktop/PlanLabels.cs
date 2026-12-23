using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace Visit.Desktop;

/// <summary>Подписи чертежа. Каждая встаёт на первое свободное место из предложенных, поэтому не ложится на другие подписи и на обозначения.</summary>
/// <remarks>Сначала рисунок сообщает занятые места, затем в порядке важности размещаются подписи.</remarks>
public sealed class PlanLabels(DrawingContext dc, Size field, double dpi)
{
    private const double Cell = 48;
    private static readonly Typeface Face = new(Ui.Font, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
    private readonly Dictionary<(int, int), List<Rect>> _taken = [];
    private readonly SortedDictionary<int, List<Action>> _waiting = [];
    private Rect _cover = Rect.Empty;
    private readonly Rect _view = new(-120, -120, field.Width + 240, field.Height + 240);

    /// <summary>Откладывает подпись до конца рисунка. Меньший номер размещается раньше.</summary>
    public void Later(int order, Point near, Action place)
    {
        if (!_view.Contains(near)) return;
        if (!_waiting.TryGetValue(order, out var list)) _waiting[order] = list = [];
        list.Add(place);
    }

    public void Place() { foreach (var list in _waiting.Values) foreach (var a in list) a(); }

    /// <summary>Место занято обозначением или подписью.</summary>
    public void Take(Rect r)
    {
        foreach (var c in Cells(r))
        {
            if (!_taken.TryGetValue(c, out var list)) _taken[c] = list = [];
            list.Add(r);
        }
    }

    /// <summary>Здесь чертёж закрыт: подписи скрытых предметов не нужны.</summary>
    public void Cover(Rect r) { Take(r); _cover = r; }

    private bool IsFree(Rect r) => !Cells(r).Any(c => _taken.TryGetValue(c, out var list) && list.Exists(t => t.Left < r.Right && r.Left < t.Right && t.Top < r.Bottom && r.Top < t.Bottom));

    private double Busy(Rect r) => Cells(r).SelectMany(c => _taken.GetValueOrDefault(c) ?? []).Distinct().Sum(t => Rect.Intersect(t, r) is { IsEmpty: false } x ? x.Width * x.Height : 0);

    private static IEnumerable<(int, int)> Cells(Rect r)
    {
        for (int x = (int)Math.Floor(r.Left / Cell); x <= (int)Math.Floor(r.Right / Cell); x++)
            for (int y = (int)Math.Floor(r.Top / Cell); y <= (int)Math.Floor(r.Bottom / Cell); y++) yield return (x, y);
    }

    /// <summary>Подпись предмета.</summary>
    /// <param name="must">Показать и тогда, когда свободного места нет.</param>
    /// <param name="places">Углы подписи по её ширине и высоте, лучший первым.</param>
    public void Put(string text, Brush brush, double size, bool must, Func<double, double, Point[]> places)
    {
        var t = Ready(text, brush, size);
        var spots = places(t.Width, t.Height);
        int i = Array.FindIndex(spots, p => IsFree(Box(p, t)));
        // Свободного места нет: там, где закрывается меньше всего.
        if (i < 0) { if (!must) return; i = Enumerable.Range(0, spots.Length).MinBy(n => Busy(Box(spots[n], t))); }
        var box = Box(spots[i], t);
        if (_cover.IntersectsWith(box)) return;
        Take(box);
        Draw(t, box, spots[i]);
    }

    /// <summary>Подпись вдоль линии, как размер на чертеже: над линией, под ней или ближе к концу. Не помещается полная — ставится краткая, нет места и для неё — подписи нет.</summary>
    public void Along(string full, string brief, Point p, Point q, double gap, Brush brush, double size)
    {
        var line = q - p;
        double length = line.Length, angle = Math.Atan2(line.Y, line.X) * 180 / Math.PI;
        if (angle > 90.01) angle -= 180; else if (angle <= -90.01) angle += 180;
        foreach (var text in full == brief ? [brief] : new[] { full, brief })
        {
            var t = Ready(text, brush, size);
            foreach (double at in new[] { 0.5, 0.33, 0.67, 0.2, 0.8 })
            {
                if (t.Width / 2 + 8 > Math.Min(at, 1 - at) * length) continue;
                foreach (double side in new[] { -gap - t.Height, gap })
                {
                    var middle = p + line * at;
                    var turn = new RotateTransform(angle, middle.X, middle.Y);
                    var box = Box(new(middle.X - t.Width / 2, middle.Y + side), t);
                    var space = turn.TransformBounds(box);
                    space.Inflate(-0.5, -0.5);
                    if (!IsFree(space)) continue;
                    Take(space);
                    dc.PushTransform(turn);
                    Draw(t, box, new(box.X + 2, box.Y));
                    dc.Pop();
                    return;
                }
            }
        }
    }

    private static Rect Box(Point p, Label t) => new(p.X - 2, p.Y, t.Width + 4, t.Height);

    private void Draw(Label t, Rect box, Point at)
    {
        dc.DrawRectangle(Glyphs.Halo, null, box);
        dc.PushTransform(new TranslateTransform(at.X, at.Y));
        dc.DrawDrawing(t.Picture);
        dc.Pop();
    }

    private sealed record Label(DrawingGroup Picture, double Width, double Height);
    // Разметка текста дороже остального рисунка, а подписи между перерисовками почти не меняются.
    private static readonly Dictionary<(string, Color, double, double), Label> Known = [];

    private Label Ready(string text, Brush brush, double size)
    {
        var key = (text, ((SolidColorBrush)brush).Color, size, dpi);
        if (Known.TryGetValue(key, out var label)) return label;
        if (Known.Count >= 4000) Known.Clear();
        var t = Text(text, brush, size);
        var picture = new DrawingGroup();
        using (var c = picture.Open()) c.DrawText(t, default);
        picture.Freeze();
        return Known[key] = new(picture, t.Width, t.Height);
    }

    public FormattedText Text(string text, Brush brush, double size) => new(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Face, size, brush, dpi);

    /// <summary>Места вокруг обозначения с половиной стороны r: сначала справа сверху.</summary>
    public static Func<double, double, Point[]> Around(Point c, double r) => (w, h) =>
    [
        new(c.X + r, c.Y - h - 4), new(c.X + r + 2, c.Y - h / 2), new(c.X + r, c.Y + 4), new(c.X - r - w, c.Y - h - 4), new(c.X - r - 2 - w, c.Y - h / 2), new(c.X - r - w, c.Y + 4),
        new(c.X - w / 2, c.Y - r - h - 2), new(c.X - w / 2, c.Y + r + 2),
    ];

    /// <summary>Места внутри прямоугольника: углы, середина и промежутки между ними.</summary>
    public static Func<double, double, Point[]> Inside(Rect box) => (w, h) =>
    [
        new(box.Left + 6, box.Top + 4), new(box.Left + 6, box.Bottom - h - 4), new(box.Right - w - 6, box.Top + 4), new(box.Right - w - 6, box.Bottom - h - 4),
        new(box.Left + (box.Width - w) / 2, box.Top + (box.Height - h) / 2), new(box.Left + 6, box.Top + (box.Height - h) / 2),
        .. from k in new[] { 0.25, 0.75, 0.125, 0.375, 0.625, 0.875 } from x in new[] { box.Left + 6, box.Right - w - 6 } select new Point(x, box.Top + (box.Height - h) * k),
    ];
}
