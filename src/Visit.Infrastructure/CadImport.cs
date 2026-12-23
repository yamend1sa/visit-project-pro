using System.Globalization;
using ACadSharp;
using ACadSharp.Blocks;
using ACadSharp.Entities;
using ACadSharp.IO;
using ACadSharp.Tables;
using ACadSharp.Types.Units;
using CSMath;
using Visit.Core;

namespace Visit.Infrastructure;

/// <param name="Source">Имена блоков от внешнего к внутреннему через «/», у размеров — <see cref="CadPath.Size"/>.</param>
public sealed record CadPath(string Layer, Point2[] Points, string? Source = null)
{
    public const string Size = "*размер";
}
public sealed record CadText(string Layer, Point2 At, double Height, double RotationDeg, string Value);

/// <summary>
/// Содержимое чертежа в метрах; ось Y направлена вниз, как у плана. Losses — всё, что не попадёт на план.
/// </summary>
/// <param name="UnitsNote">Откуда взят масштаб; его подтверждает инженер перед импортом.</param>
public sealed record CadDrawing(double Width, double Height, double MetersPerUnit, string UnitsNote,
    IReadOnlyList<CadPath> Paths, IReadOnlyList<CadText> Texts, IReadOnlyList<(string Name, int Count)> Layers, IReadOnlyList<(string What, int Count)> Losses);

/// <summary>Чтение DWG и DXF. Чертёж служит подложкой: стены и помещения инженер подтверждает сам.</summary>
public static class CadImport
{
    private const int ArcSteps = 48, MaxDepth = 8, MaxPoints = 2_000_000;

    public static bool IsCad(string fileName) => Path.GetExtension(fileName).ToLowerInvariant() is ".dwg" or ".dxf";

    /// <param name="metersPerUnit">Масштаб единицы чертежа, если в файле он не указан или указан неверно.</param>
    public static CadDrawing Read(byte[] data, double? metersPerUnit = null)
    {
        CadDocument doc;
        try
        {
            using var stream = new MemoryStream(data);
            doc = data.AsSpan().StartsWith("AC10"u8) ? DwgReader.Read(stream) : DxfReader.Read(stream);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            throw new VisitFileException($"Чертёж не удалось прочитать. Сохраните его в формате DXF 2018 и повторите импорт. ({e.Message})");
        }
        var (unit, note) = metersPerUnit is { } given ? (given, "задано инженером") : Unit(doc.Header.InsUnits);
        var c = new Collector();
        foreach (var e in doc.Entities) c.Add(e, null, 0, null);
        foreach (var layout in doc.Layouts.Where(l => l.IsPaperSpace && l.AssociatedBlock is not null))
        {
            int n = layout.AssociatedBlock.Entities.Count(e => e is not Viewport);
            if (n > 0) c.Lose($"Лист «{layout.Name}» (импортируется только модель)", n);
        }
        if (c.Paths.Count == 0 && c.Texts.Count == 0)
            throw new VisitFileException("В пространстве модели нет поддерживаемых линий и текста." + (c.Losses.Count == 0 ? "" : " Найдено: " + string.Join(", ", c.Losses.Select(l => $"{l.Key} — {l.Value}")) + "."));

        // Начало координат — левый верхний угол чертежа.
        var all = c.Paths.SelectMany(p => p.Points).Concat(c.Texts.Select(t => t.At)).ToList();
        double x0 = all.Min(p => p.X), x1 = all.Max(p => p.X), y0 = all.Min(p => p.Y), y1 = all.Max(p => p.Y);
        Point2 Map(Point2 p) => new((p.X - x0) * unit, (y1 - p.Y) * unit);
        return new(Math.Max((x1 - x0) * unit, 0.01), Math.Max((y1 - y0) * unit, 0.01), unit, note,
            [.. c.Paths.Select(p => p with { Points = [.. p.Points.Select(Map)] })],
            [.. c.Texts.Select(t => t with { At = Map(t.At), Height = t.Height * unit })],
            [.. c.Layers.OrderBy(l => l.Key, StringComparer.CurrentCulture).Select(l => (l.Key, l.Value))],
            [.. c.Losses.OrderBy(l => l.Key, StringComparer.CurrentCulture).Select(l => (l.Key, l.Value))]);
    }

    private static (double, string) Unit(UnitsType u) => u switch
    {
        UnitsType.Millimeters => (0.001, "из файла: миллиметры"),
        UnitsType.Centimeters => (0.01, "из файла: сантиметры"),
        UnitsType.Decimeters => (0.1, "из файла: дециметры"),
        UnitsType.Meters => (1, "из файла: метры"),
        UnitsType.Kilometers => (1000, "из файла: километры"),
        UnitsType.Inches => (0.0254, "из файла: дюймы"),
        UnitsType.Feet => (0.3048, "из файла: футы"),
        _ => (0.001, "в файле не указаны, приняты миллиметры — проверьте"),
    };

    private sealed class Collector
    {
        public readonly List<CadPath> Paths = [];
        public readonly List<CadText> Texts = [];
        public readonly Dictionary<string, int> Layers = [], Losses = [];
        private int _points;

        public void Lose(string what, int count = 1) => Losses[what] = Losses.GetValueOrDefault(what) + count;

        /// <param name="blockLayer">Слой вставки: объекты блока на слое 0 принимают его.</param>
        public void Add(Entity e, string? blockLayer, int depth, string? source)
        {
            void Path(string layer, IEnumerable<XYZ> points) => this.Path(layer, points, source);
            string layer = e.Layer?.Name ?? "0";
            if (layer == "0" && blockLayer is not null) layer = blockLayer;
            if (e.IsInvisible) { Lose("Скрытые объекты"); return; }
            if (e.Layer is { } l && (!l.IsOn || l.Flags.HasFlag(LayerFlags.Frozen))) { Lose($"Объекты выключенного слоя «{l.Name}»"); return; }
            if (_points > MaxPoints) { Lose("Объекты сверх предела сложности чертежа"); return; }
            switch (e)
            {
                case Line x: Path(layer, [x.StartPoint, x.EndPoint]); break;
                case Arc x: Path(layer, x.PolygonalVertexes(ArcSteps)); break;
                case Circle x: Path(layer, Closed(x.PolygonalVertexes(ArcSteps))); break;
                case Ellipse x: Path(layer, x.IsFullEllipse ? Closed(x.PolygonalVertexes(ArcSteps)) : x.PolygonalVertexes(ArcSteps)); break;
                case Spline x when x.TryPolygonalVertexes(ArcSteps * 2, out var pts): Path(layer, pts); break;
                case Polyline3D or Polyline2D or LwPolyline: Path(layer, Polyline((IPolyline)e)); break;
                case Solid x: Path(layer, [x.FirstCorner, x.SecondCorner, x.FourthCorner, x.ThirdCorner, x.FirstCorner]); break;
                case AttributeDefinition: break;
                case TextEntity x: Text(layer, x.InsertPoint, x.Height, x.Rotation, x.Value); break;
                case MText x:
                    int line = 0;
                    foreach (var t in x.GetPlainTextLines())
                    {
                        double down = (1 + 1.6 * line++) * x.Height;
                        Text(layer, new XYZ(x.InsertPoint.X + down * Math.Sin(x.Rotation), x.InsertPoint.Y - down * Math.Cos(x.Rotation), 0), x.Height, x.Rotation, t);
                    }
                    break;
                case MLine x: foreach (var edge in Lines(x)) Path(layer, edge); break;
                case Insert x: Block(x, layer, depth, source); break;
                case Dimension x when x.Block is { } b: foreach (var inner in b.Entities) Add(inner, layer, depth + 1, CadPath.Size); break;
                case Point: Lose("Точки (POINT)"); break;
                default: Lose($"{e.ObjectName}"); break;
            }
        }

        private void Block(Insert x, string layer, int depth, string? source)
        {
            if (x.Block is null || depth >= MaxDepth) { Lose("Вставка блока (INSERT)"); return; }
            if ((x.Block.BlockEntity.Flags & (BlockTypeFlags.XRef | BlockTypeFlags.XRefOverlay)) != 0) { Lose($"Внешняя ссылка «{x.Block.Name}»"); return; }
            if (x.IsMultiple) Lose("Повторы массива блоков (MINSERT)", x.RowCount * x.ColumnCount - 1);
            var t = x.GetTransform();
            source = source is null ? x.Block.Name : $"{source}/{x.Block.Name}";
            foreach (var inner in x.Block.Entities)
            {
                if (inner is AttributeDefinition) continue;
                Entity copy;
                try { copy = (Entity)inner.Clone(); copy.Layer = (Layer?)inner.Layer?.Clone(); copy.ApplyTransform(t); }
                catch (Exception e) when (e is NotImplementedException or NotSupportedException or InvalidOperationException) { Lose($"{inner.ObjectName} внутри блока"); continue; }
                Add(copy, layer, depth + 1, source);
            }
            foreach (var a in x.Attributes.Where(a => !a.IsInvisible)) Text(layer, a.InsertPoint, a.Height, a.Rotation, a.Value);
        }

        /// <summary>Мультилиния — стена из нескольких параллельных линий; вырезанные в ней проёмы остаются разрывами.</summary>
        private static IEnumerable<List<XYZ>> Lines(MLine m)
        {
            var v = m.Vertices;
            bool closed = m.Flags.HasFlag(MLineFlags.Closed);
            int elements = v.Count == 0 ? 0 : v.Min(x => x.Segments.Count);
            static XYZ On(MLine.Vertex x, int i) => x.Position + x.Miter * (x.Segments[i].Parameters.Count > 0 ? x.Segments[i].Parameters[0] : 0);
            for (int i = 0; i < elements; i++)
                for (int k = 0; k < (closed ? v.Count : v.Count - 1); k++)
                {
                    XYZ a = On(v[k], i), b = On(v[(k + 1) % v.Count], i), along = v[k].Direction;
                    double length = Math.Sqrt((b.X - a.X) * (b.X - a.X) + (b.Y - a.Y) * (b.Y - a.Y));
                    // Дальше в параметрах — начала и концы видимых участков вдоль линии.
                    var cuts = v[k].Segments[i].Parameters.Skip(1).ToList();
                    if (cuts.Count == 0) cuts.Add(0);
                    for (int c = 0; c < cuts.Count; c += 2)
                    {
                        double to = c + 1 < cuts.Count ? Math.Min(cuts[c + 1], length) : length;
                        if (to > cuts[c]) yield return [a + along * cuts[c], to < length ? a + along * to : b];
                    }
                }
            if (closed || elements < 2) yield break;
            // Торцы: без них стена осталась бы открытой.
            foreach (var end in new[] { v[0], v[^1] })
            {
                var row = Enumerable.Range(0, elements).Select(i => (At: end.Segments[i].Parameters.FirstOrDefault(), P: On(end, i))).OrderBy(x => x.At).ToList();
                yield return [row[0].P, row[^1].P];
            }
        }

        private static List<XYZ> Polyline(IPolyline p)
        {
            var v = p.Vertices.ToList();
            var result = new List<XYZ>();
            for (int i = 0; i < v.Count; i++)
            {
                var a = Location(v[i]);
                result.Add(a);
                if (i == v.Count - 1 && !p.IsClosed || Math.Abs(v[i].Bulge) < 1e-9) continue;
                var b = Location(v[(i + 1) % v.Count]);
                // Дуга по хорде: bulge — тангенс четверти центрального угла.
                double angle = 4 * Math.Atan(v[i].Bulge), dx = b.X - a.X, dy = b.Y - a.Y, chord = Math.Sqrt(dx * dx + dy * dy);
                if (chord < 1e-12) continue;
                double off = chord / 2 / Math.Tan(angle / 2), cx = (a.X + b.X) / 2 - dy / chord * off, cy = (a.Y + b.Y) / 2 + dx / chord * off;
                double r = Math.Sqrt((a.X - cx) * (a.X - cx) + (a.Y - cy) * (a.Y - cy)), start = Math.Atan2(a.Y - cy, a.X - cx);
                int n = Math.Max(2, (int)Math.Ceiling(Math.Abs(angle) / (2 * Math.PI) * ArcSteps));
                for (int k = 1; k < n; k++) result.Add(new XYZ(cx + r * Math.Cos(start + angle * k / n), cy + r * Math.Sin(start + angle * k / n), 0));
            }
            return p.IsClosed ? Closed(result) : result;
        }

        private static XYZ Location(IVertex v) => new(v.Location[0], v.Location[1], 0);
        private static List<XYZ> Closed(IEnumerable<XYZ> p) { var l = p.ToList(); if (l.Count > 0) l.Add(l[0]); return l; }

        private void Path(string layer, IEnumerable<XYZ> points, string? source)
        {
            Point2[] p = [.. points.Select(v => new Point2(v.X, v.Y))];
            if (p.Length < 2 || p.Any(v => !double.IsFinite(v.X) || !double.IsFinite(v.Y))) { Lose("Объекты без размеров"); return; }
            _points += p.Length;
            Paths.Add(new(layer, p, source));
            Layers[layer] = Layers.GetValueOrDefault(layer) + 1;
        }

        private void Text(string layer, XYZ at, double height, double rotation, string? value)
        {
            if (string.IsNullOrWhiteSpace(value) || !(height > 0)) return;
            Texts.Add(new(layer, new(at.X, at.Y), height, -rotation * 180 / Math.PI, value));
            Layers[layer] = Layers.GetValueOrDefault(layer) + 1;
        }
    }
}
