using System.Collections.Immutable;
using Visit.Core;

namespace Visit.Application;

/// <summary>
/// Стены, двери и окна, найденные на подложке, до решения инженера. Инженер убирает лишнее, меняет вид проёма
/// и принимает остальное одной правкой; до этого проект не меняется.
/// </summary>
public sealed class FoundPlan
{
    /// <summary>Уверенность, с которой предложение включено сразу.</summary>
    public const double Usual = 0.45;

    public sealed class Item
    {
        public required FoundObject Found { get; init; }
        /// <summary>Вид проёма инженер может исправить.</summary>
        public PlanObjectKind Kind { get; internal set; }
        /// <summary>Стена, в которой находится проём.</summary>
        public Item? Wall { get; init; }
        /// <summary>Такой предмет на этаже уже начерчен.</summary>
        public bool Drawn { get; internal set; }
        /// <summary>Решение инженера; null — решает порог уверенности.</summary>
        public bool? Choice { get; internal set; }
    }

    /// <param name="turnDeg">Наклон стен на подложке, градусы.</param>
    public FoundPlan(ProjectState s, Plan plan, IReadOnlyList<FoundObject> found, double turnDeg = 0)
    {
        (Plan, TurnDeg) = (plan, Math.Abs(turnDeg) < 0.05 ? 0 : turnDeg);
        var items = new List<Item>();
        foreach (var f in found) items.Add(new() { Found = f, Kind = f.Kind, Wall = f.Kind == PlanObjectKind.Wall ? null : items[f.Wall] });
        Items = items;
        // Криво лежащий скан выравнивается сразу; здание под углом разворачивается только по желанию.
        Straighten = TurnDeg != 0 && Math.Abs(TurnDeg) <= 5 && plan.Kind != PlanKind.Cad;
        Compare(s);
        var heights = Existing(s, PlanObjectKind.Wall).GroupBy(o => o.Height).ToList();
        WallHeight = heights.Count > 0 ? heights.MaxBy(g => g.Count())!.Key : 3;
    }

    public Plan Plan { get; }
    public double TurnDeg { get; }
    public IReadOnlyList<Item> Items { get; }

    public bool Walls { get; set; } = true;
    public bool Doors { get; set; } = true;
    public bool Windows { get; set; } = true;
    /// <summary>Наименьшая уверенность, 0…1.</summary>
    public double Trust { get; set; } = Usual;
    public double WallHeight { get; set; }
    /// <summary>Повернуть подложку так, чтобы стены шли строго по горизонтали и вертикали.</summary>
    public bool Straighten { get; set; }

    /// <summary>Подложка лежит там же, где при поиске: контрольные размеры на неё не влияют.</summary>
    public bool Fits(ProjectState s) => s.Plans.TryGetValue(Plan.Id, out var now) && now with { Calibration = Plan.Calibration, Checks = Plan.Checks } == Plan;

    private IEnumerable<PlanObject> Existing(ProjectState s, PlanObjectKind kind) => s.PlanObjects.Values.Where(o => o.FloorId == Plan.FloorId && o.Kind == kind);

    /// <summary>Отмечает то, что на этаже уже начерчено: второй раз оно не предлагается.</summary>
    public void Compare(ProjectState s)
    {
        var walls = Existing(s, PlanObjectKind.Wall).ToList();
        var openings = Existing(s, PlanObjectKind.Door).Concat(Existing(s, PlanObjectKind.Window)).ToList();
        foreach (var i in Items)
        {
            var (a, b) = (i.Found.A, i.Found.B);
            Point2 middle = new((a.X + b.X) / 2, (a.Y + b.Y) / 2);
            i.Drawn = i.Kind == PlanObjectKind.Wall
                ? walls.Any(o => Covers(o, a, b))
                : openings.Any(o => o.Points[0].DistanceTo(o.Points[1]) is var length && Shapes.DistanceTo(middle, o.Points[0], o.Points[1]) < 0.35 && Math.Abs(length - i.Found.Length) < 0.5 * Math.Max(length, i.Found.Length));
        }
    }

    private static bool Covers(PlanObject wall, Point2 a, Point2 b)
    {
        const int n = 20;
        double near = Math.Max(0.15, wall.Size / 2 + 0.05);
        int on = 0;
        for (int k = 0; k <= n; k++) if (Shapes.DistanceTo(new(a.X + (b.X - a.X) * k / n, a.Y + (b.Y - a.Y) * k / n), wall.Points[0], wall.Points[1]) < near) on++;
        return on > 0.6 * n;
    }

    /// <summary>Предлагается ли предмет: принятый или отклонённый. Проём без своей стены не предлагается.</summary>
    public bool Offered(Item i) =>
        !i.Drawn && i.Kind switch { PlanObjectKind.Wall => Walls, PlanObjectKind.Door => Doors, _ => Windows } && (i.Wall is not { Drawn: false } wall || Taken(wall));

    /// <summary>Попадёт ли предмет на план.</summary>
    public bool Taken(Item i) => Offered(i) && (i.Choice ?? i.Found.Trust >= Trust);

    /// <summary>Сколько будет добавлено и сколько найдено всего, без уже начерченного.</summary>
    public (int Taken, int All) Count(PlanObjectKind kind) => (Items.Count(i => i.Kind == kind && Taken(i)), Items.Count(i => i.Kind == kind && !i.Drawn));

    /// <summary>Есть ли что предложить инженеру.</summary>
    public bool Any => Items.Any(i => !i.Drawn);

    /// <summary>Решение по одному предмету или по всем, попавшим в рамку.</summary>
    public void Choose(IEnumerable<Item> items, bool take)
    {
        foreach (var i in items)
        {
            i.Choice = take;
            if (take && i.Wall is { Drawn: false } wall && !Taken(wall)) wall.Choice = true;
        }
    }

    /// <summary>Дверь становится окном и наоборот.</summary>
    public void Switch(Item i)
    {
        if (i.Kind == PlanObjectKind.Wall) return;
        i.Kind = i.Kind == PlanObjectKind.Door ? PlanObjectKind.Window : PlanObjectKind.Door;
        i.Choice = true;
    }

    /// <summary>Добавляет принятое на этаж. Высоты дверей и окон — как у начерченных вручную.</summary>
    public (ProjectState State, ImmutableArray<Guid> Added) Apply(ProjectState s)
    {
        var taken = Items.Where(Taken).ToList();
        if (taken.Count == 0) throw new DomainException("Добавлять нечего: отметьте хотя бы один предмет.");
        if (!(double.IsFinite(WallHeight) && WallHeight is >= 0.1 and <= 100)) throw new DomainException("Высота стен должна быть от 0,1 до 100 м.");
        if (!Fits(s)) throw new DomainException("План этажа изменился. Повторите поиск.");
        var plan = Plan;
        if (Straighten && TurnDeg != 0) plan = (s = PlanGeometry.Rotate(s, plan.Id, -TurnDeg)).Plans[plan.Id];
        Point2 At(Point2 p)
        {
            if (!ReferenceEquals(plan, Plan)) p = plan.ToWorld(Plan.ToPlan(p));
            return new(Math.Round(p.X, 2), Math.Round(p.Y, 2));
        }
        var objects = s.PlanObjects.ToBuilder();
        var numbers = s.PlanObjects.Values.GroupBy(o => o.Kind).ToDictionary(g => g.Key, g => g.Count());
        var added = ImmutableArray.CreateBuilder<Guid>();
        var placed = new Dictionary<Item, PlanObject>();
        void Add(Item i, Point2 a, Point2 b)
        {
            if (a.DistanceTo(b) < 0.05) return;
            var o = ProjectCommands.NewObject(i.Kind, Plan.FloorId, numbers[i.Kind] = numbers.GetValueOrDefault(i.Kind) + 1, [a, b]);
            if (i.Kind == PlanObjectKind.Wall) o = o with { Height = WallHeight, Size = Math.Round(Math.Clamp(i.Found.Size, 0.05, 1), 2) };
            objects[o.Id] = placed[i] = o;
            added.Add(o.Id);
        }
        foreach (var i in taken.Where(i => i.Kind == PlanObjectKind.Wall)) Add(i, At(i.Found.A), At(i.Found.B));
        foreach (var i in taken.Where(i => i.Kind != PlanObjectKind.Wall))
        {
            Point2 a = At(i.Found.A), b = At(i.Found.B);
            double Far(PlanObject wall) => Math.Max(Shapes.DistanceTo(a, wall.Points[0], wall.Points[1]), Shapes.DistanceTo(b, wall.Points[0], wall.Points[1]));
            // Проём лежит на своей стене, а если её начертили раньше — на начерченной.
            var wall = i.Wall is { } own && placed.TryGetValue(own, out var put) ? put : Existing(s, PlanObjectKind.Wall).Where(o => Far(o) < 0.5).MinBy(Far);
            if (wall is not null) Add(i, Shapes.Project(a, wall.Points[0], wall.Points[1]), Shapes.Project(b, wall.Points[0], wall.Points[1]));
        }
        s = s with { PlanObjects = objects.ToImmutable() };
        return (s, added.ToImmutable());
    }
}
