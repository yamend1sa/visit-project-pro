using Visit.Core;

namespace Visit.Application;

public enum SheetFormat { A4, A3, A2, A1, A0 }

/// <summary>Элемент листа. Координаты — миллиметры бумаги от левого верхнего угла, ось Y вниз.</summary>
public abstract record SheetItem(string Layer);

/// <param name="Width">Толщина линии, мм; 0 — без обводки.</param>
/// <param name="Fill">Заливка; в DWG и DXF заливка не выводится, остаётся контур.</param>
public sealed record SheetPath(string Layer, IReadOnlyList<Point2> Points, bool Closed, string Color, double Width, string? Fill = null) : SheetItem(Layer);
public sealed record SheetCircle(string Layer, Point2 At, double Radius, string Color, double Width, string? Fill = null) : SheetItem(Layer);
public enum TextSide { Left, Center, Right }

/// <param name="At">Точка на базовой линии.</param>
/// <param name="Height">Высота прописной буквы, мм.</param>
/// <param name="Max">Наибольшая ширина, мм: более длинный текст сжимается по ширине; 0 — без ограничения.</param>
/// <param name="Halo">Белая подкладка, чтобы подпись читалась поверх плана.</param>
public sealed record SheetText(string Layer, Point2 At, string Text, double Height, string Color = SheetText.Ink, TextSide Side = TextSide.Left, double Rotation = 0, double Max = 0, bool Bold = false, bool Halo = false) : SheetItem(Layer)
{
    public const string Ink = "#1D2830";
}

/// <summary>Растровая подложка или логотип: PNG либо JPEG.</summary>
/// <param name="At">Левый верхний угол изображения; вокруг него выполняется поворот.</param>
/// <param name="Fade">Доля осветления, чтобы оборудование читалось поверх плана.</param>
public sealed record SheetImage(string Layer, string Name, byte[] Data, Point2 At, double Width, double Height, double Rotation = 0, double Fade = 0) : SheetItem(Layer);

/// <summary>Готовый лист чертежа. PDF, PNG, DWG и DXF получают одно содержимое.</summary>
/// <param name="Scale">Знаменатель масштаба; null — лист без масштаба.</param>
public sealed record Sheet(string Name, SheetFormat Format, double Width, double Height, double? Scale, IReadOnlyList<SheetItem> Items)
{
    public IEnumerable<string> Texts() => Items.OfType<SheetText>().Select(t => t.Text).Where(t => t.Length > 0);
    public string ScaleText => Scale is { } s ? $"1:{s:0.##}" : "без масштаба";
}

/// <summary>Надписи штампа и условия вывода. Рамка и штамп — временный собственный шаблон (Р11).</summary>
/// <param name="Format">null — наименьший подходящий формат.</param>
/// <param name="Scale">null — наиболее крупный стандартный масштаб, который помещается.</param>
/// <param name="Mark">«ЧЕРНОВИК» либо пусто.</param>
public sealed record SheetSettings(string Company, string Customer, string Object, string Project, string Revision, DateOnly Date, string Author, string Checker, string Approver, string Stage, byte[]? Logo, string Mark, SheetFormat? Format = null, double? Scale = null);

public static class Layers
{
    public const string Frame = "Рамка", Stamp = "Штамп", Legend = "Легенда", Underlay = "Подложка", Walls = "Стены", Rooms = "Помещения", Trays = "Лотки", Cables = "Кабель", Devices = "Оборудование", Labels = "Подписи", Racks = "Шкаф", Patch = "Патч-корды", Network = "Сеть";
    public static readonly IReadOnlyList<string> All = [Frame, Stamp, Legend, Underlay, Walls, Rooms, Trays, Cables, Devices, Labels, Racks, Patch, Network];
}

/// <summary>Рабочее поле листа между рамкой, заголовком, легендой и штампом.</summary>
public sealed record SheetArea(double X, double Y, double Width, double Height)
{
    public Point2 Centre => new(X + Width / 2, Y + Height / 2);
}

public sealed record LegendEntry(string Text, Action<List<SheetItem>, Point2> Draw);

/// <summary>Оформление листа: формат, рамка, штамп, легенда и контрольный отрезок печати.</summary>
public static class SheetLayout
{
    /// <summary>Р11: контрольный отрезок и допуск при печати в фактическом размере.</summary>
    public const double ControlLength = 100, ControlTolerance = 1;
    /// <summary>Место для номера листа, пока состав комплекта ещё не известен.</summary>
    public const string NumberMark = "\u0002", TotalMark = "\u0003";
    private const double Left = 20, Edge = 5, StampWidth = 185, StampHeight = 40, Title = 9, LegendColumn = 62, LegendRow = 5.6;
    public static readonly double[] Scales = [10, 20, 25, 50, 75, 100, 150, 200, 250, 300, 400, 500, 750, 1000, 2000, 5000];

    /// <summary>Размеры листа: А4 книжный, остальные альбомные.</summary>
    public static (double Width, double Height) Size(SheetFormat f) => f switch { SheetFormat.A4 => (210, 297), SheetFormat.A3 => (420, 297), SheetFormat.A2 => (594, 420), SheetFormat.A1 => (841, 594), _ => (1189, 841) };

    /// <summary>Лист А4 для проверки принтера: отрезки 100 мм по ширине и высоте бумаги.</summary>
    public static Sheet ControlSheet()
    {
        const double x = 40, y = 60, tick = 3;
        SheetPath Line(double x0, double y0, double x1, double y1) => new(Layers.Frame, [new(x0, y0), new(x1, y1)], false, SheetText.Ink, 0.25);
        return new("Контрольный лист", SheetFormat.A4, 210, 297, null,
        [
            new SheetText(Layers.Frame, new(x, 30), "Проверка размера печати", 4, Bold: true),
            new SheetText(Layers.Frame, new(x, 38), $"Измерьте оба отрезка линейкой: каждый должен быть {ControlLength:0} ± {ControlTolerance:0} мм.", 2.2),
            Line(x, y, x + ControlLength, y), Line(x, y - tick, x, y + tick), Line(x + ControlLength, y - tick, x + ControlLength, y + tick),
            Line(x, y + 20, x, y + 20 + ControlLength), Line(x - tick, y + 20, x + tick, y + 20), Line(x - tick, y + 20 + ControlLength, x + tick, y + 20 + ControlLength),
            new SheetText(Layers.Frame, new(x + ControlLength / 2, y - 2), $"{ControlLength:0} мм по ширине", 2.2, Side: TextSide.Center),
            new SheetText(Layers.Frame, new(x + 4, y + 20 + ControlLength / 2), $"{ControlLength:0} мм по высоте", 2.2),
        ]);
    }

    private static (int Columns, int Rows, double Strip) Legend(SheetFormat f, int entries)
    {
        var (w, _) = Size(f);
        bool beside = w - Left - Edge > StampWidth + 110;
        double width = beside ? w - Left - Edge - StampWidth : w - Left - Edge;
        int columns = Math.Max(1, (int)((width - 4) / LegendColumn)), rows = (entries + columns - 1) / columns;
        // Под условными обозначениями всегда остаётся место для контрольного отрезка.
        double box = (entries > 0 ? 8 + rows * LegendRow : 0) + 11;
        return (columns, rows, beside ? Math.Max(StampHeight, box) : StampHeight + box);
    }

    public static SheetArea Area(SheetFormat f, int entries)
    {
        var (w, h) = Size(f);
        return new(Left + 3, Edge + Title, w - Left - Edge - 6, h - 2 * Edge - Title - Legend(f, entries).Strip - 3);
    }

    /// <summary>Собирает лист: содержимое, рамка, легенда, контрольный отрезок и штамп.</summary>
    public static Sheet Build(string name, SheetFormat f, double? scale, SheetSettings s, IReadOnlyList<LegendEntry> legend, IEnumerable<SheetItem> content, int number, int count)
    {
        var (w, h) = Size(f);
        var items = new List<SheetItem>(content);
        void Box(string layer, double x, double y, double bw, double bh, double line) => items.Add(Rect(layer, x, y, bw, bh, SheetText.Ink, line));
        void Text(string layer, double x, double y, string t, double size, double max, bool bold = false, TextSide side = TextSide.Left, string color = SheetText.Ink) { if (t.Length > 0) items.Add(new SheetText(layer, new(x, y), t, size, color, side, 0, max, bold)); }

        Box(Layers.Frame, 0.1, 0.1, w - 0.2, h - 0.2, 0.18);
        Box(Layers.Frame, Left, Edge, w - Left - Edge, h - 2 * Edge, 0.6);
        double markWidth = s.Mark.Length > 0 ? 45 : 0;
        Text(Layers.Frame, Left + 3, Edge + 6.4, name, 3.5, w - Left - Edge - 6 - markWidth, true);
        Text(Layers.Frame, w - Edge - 3, Edge + 6.4, s.Mark, 4, 44, true, TextSide.Right, "#C62828");

        var (columns, _, strip) = Legend(f, legend.Count);
        double top = h - Edge - strip, sx = w - Edge - StampWidth, sy = h - Edge - StampHeight;
        bool beside = w - Left - Edge > StampWidth + 110;
        items.Add(new SheetPath(Layers.Legend, [new(Left, top), new(beside ? sx : w - Edge, top)], false, SheetText.Ink, 0.35));
        if (beside && strip > StampHeight) items.Add(new SheetPath(Layers.Legend, [new(sx, top), new(sx, sy)], false, SheetText.Ink, 0.35));
        double y0 = top;
        if (legend.Count > 0)
        {
            Text(Layers.Legend, Left + 3, top + 5, "Условные обозначения", 2.5, 60, true);
            y0 += 8;
            for (int i = 0; i < legend.Count; i++)
            {
                double x = Left + 7 + i % columns * LegendColumn, y = y0 + (i / columns + 0.5) * LegendRow;
                legend[i].Draw(items, new(x, y));
                Text(Layers.Legend, x + 6, y + 1, legend[i].Text, 2, LegendColumn - 9);
            }
            y0 += (legend.Count + columns - 1) / columns * LegendRow;
        }
        double cy = y0 + 4;
        items.Add(new SheetPath(Layers.Legend, [new(Left + 4, cy), new(Left + 4 + ControlLength, cy)], false, SheetText.Ink, 0.25));
        for (int i = 0; i <= 10; i++) items.Add(new SheetPath(Layers.Legend, [new(Left + 4 + i * 10, cy - (i % 5 == 0 ? 2 : 1)), new(Left + 4 + i * 10, cy + (i % 5 == 0 ? 2 : 1))], false, SheetText.Ink, 0.25));
        Text(Layers.Legend, Left + 4, cy + 5, $"Контроль печати: {ControlLength:0} мм ± {ControlTolerance:0} мм, печатать без подгонки под страницу", 1.8, ControlLength);

        // Штамп.
        Box(Layers.Stamp, sx, sy, StampWidth, StampHeight, 0.6);
        void Line(double x1, double y1, double x2, double y2, double line = 0.25) => items.Add(new SheetPath(Layers.Stamp, [new(sx + x1, sy + y1), new(sx + x2, sy + y2)], false, SheetText.Ink, line));
        Line(65, 0, 65, 40, 0.5); Line(145, 0, 145, 40, 0.5);
        for (int i = 1; i <= 4; i++) Line(0, i * 5, 65, i * 5);
        foreach (double x in new[] { 18.0, 38, 52 }) Line(x, 0, x, 20);
        void Cell(double x, double y, double width, string t, double size = 2, bool bold = false, bool centre = false) => Text(Layers.Stamp, sx + (centre ? x + width / 2 : x + 1.2), sy + y, t, size, width - 2.4, bold, centre ? TextSide.Center : TextSide.Left);
        Cell(0, 3.5, 18, "Роль"); Cell(18, 3.5, 20, "Фамилия"); Cell(38, 3.5, 14, "Подпись"); Cell(52, 3.5, 13, "Дата");
        foreach (var (role, person, i) in new[] { ("Разработал", s.Author, 1), ("Проверил", s.Checker, 2), ("Утвердил", s.Approver, 3) }) { Cell(0, i * 5 + 3.5, 18, role); Cell(18, i * 5 + 3.5, 20, person); }
        Cell(0, 24.5, 65, $"Проект: {s.Project}"); Cell(0, 30, 65, s.Revision); Cell(0, 35.5, 65, $"Дата выпуска: {s.Date:dd.MM.yyyy}");
        Line(65, 10, 145, 10); Line(65, 22, 145, 22);
        Cell(65, 6.5, 80, s.Customer.Length > 0 ? $"Заказчик: {s.Customer}" : "Заказчик:", 2.2); Cell(65, 17, 80, s.Object.Length > 0 ? s.Object : "Объект не указан", 2.8, true, true);
        var title = Wrap(name, 3, 76, 2);
        for (int i = 0; i < title.Count; i++) Cell(65, (title.Count == 1 ? 32.5 : 29.5) + i * 6, 80, title[i], 3, true, true);
        Line(145, 16, 185, 16); Line(145, 21, 185, 21); Line(145, 30, 185, 30); Line(158, 16, 158, 30); Line(171, 16, 171, 30);
        if (s.Logo is { } logo && ImageSize(logo) is { } px)
        {
            double k = Math.Min(36 / px.Width, 12 / px.Height);
            items.Add(new SheetImage(Layers.Stamp, "logo", logo, new(sx + 165 - px.Width * k / 2, sy + 8 - px.Height * k / 2), px.Width * k, px.Height * k));
        }
        else Cell(145, 9.5, 40, s.Company, 3, true, true);
        Cell(145, 19.6, 13, "Стадия", 1.8, false, true); Cell(158, 19.6, 13, "Лист", 1.8, false, true); Cell(171, 19.6, 14, "Листов", 1.8, false, true);
        Cell(145, 27, 13, s.Stage, 2.8, true, true); Cell(158, 27, 13, number == 0 ? NumberMark : $"{number}", 2.8, true, true); Cell(171, 27, 14, number == 0 ? TotalMark : $"{count}", 2.8, true, true);
        string scaleText = scale is { } v ? $"Масштаб 1:{v:0.##}" : "Без масштаба";
        Cell(145, 34.5, 40, scaleText, 2.4, true, true); Cell(145, 38.5, 40, $"Формат {f}", 2, false, true);
        // Управляющие символы из чужого чертежа не печатаются и не записываются.
        for (int i = 0; i < items.Count; i++) if (items[i] is SheetText { Text: not (NumberMark or TotalMark) } t && t.Text.Any(c => char.IsControl(c) || char.IsSurrogate(c))) items[i] = t with { Text = new([.. t.Text.Where(c => !char.IsControl(c) && !char.IsSurrogate(c))]) };
        return new(name, f, w, h, scale, items);
    }

    public static SheetPath Rect(string layer, double x, double y, double w, double h, string color, double line, string? fill = null) => new(layer, [new(x, y), new(x + w, y), new(x + w, y + h), new(x, y + h)], true, color, line, fill);

    /// <summary>Оценка ширины строки сверху: точный шрифт зависит от программы, открывшей чертёж.</summary>
    public static double TextWidth(string text, double height) => text.Sum(c => c is ' ' or '.' or ',' or ':' or 'i' or 'l' or '|' or '1' or '(' or ')' ? 0.5 : c is 'Ш' or 'Щ' or 'Ж' or 'М' or 'Ю' or 'Ф' or 'W' or 'M' or 'ш' or 'щ' or 'ж' or 'ю' ? 1.1 : char.IsUpper(c) ? 0.9 : 0.76) * height;

    /// <summary>Переносит строку по словам; последняя строка забирает остаток и при выводе сжимается.</summary>
    public static IReadOnlyList<string> Wrap(string text, double height, double width, int lines)
    {
        var result = new List<string>();
        string line = "";
        foreach (var word in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            string next = line.Length == 0 ? word : $"{line} {word}";
            if (line.Length > 0 && TextWidth(next, height) > width && result.Count < lines - 1) { result.Add(line); line = word; }
            else line = next;
        }
        if (line.Length > 0) result.Add(line);
        return result;
    }

    /// <summary>Размер PNG или JPEG в пикселях по заголовку файла.</summary>
    public static (double Width, double Height)? ImageSize(byte[] d)
    {
        if (d.Length > 24 && d[0] == 0x89 && d[1] == 'P') return (d[16] << 24 | d[17] << 16 | d[18] << 8 | d[19], d[20] << 24 | d[21] << 16 | d[22] << 8 | d[23]);
        if (d.Length < 4 || d[0] != 0xFF || d[1] != 0xD8) return null;
        for (int i = 2; i + 9 < d.Length && d[i] == 0xFF;)
        {
            int marker = d[i + 1], length = d[i + 2] << 8 | d[i + 3];
            if (marker is >= 0xC0 and <= 0xCF and not (0xC4 or 0xC8 or 0xCC)) return (d[i + 7] << 8 | d[i + 8], d[i + 5] << 8 | d[i + 6]);
            i += 2 + length;
        }
        return null;
    }
}

/// <summary>Расставляет подписи так, чтобы они по возможности не накрывали обозначения и друг друга.</summary>
public sealed class LabelPlacer(SheetArea area)
{
    private readonly List<(double X, double Y, double W, double H)> _busy = [];
    public void Block(double x, double y, double w, double h) => _busy.Add((x, y, w, h));

    /// <param name="gap">Отступ от точки до подписи, мм.</param>
    public void Put(List<SheetItem> items, string layer, Point2 at, double gap, IReadOnlyList<(string Text, double Height, string Color, bool Bold)> lines)
    {
        double w = lines.Max(l => SheetLayout.TextWidth(l.Text, l.Height)), h = lines.Sum(l => l.Height * 1.55);
        (double X, double Y, double W, double H) best = default;
        double worst = double.MaxValue;
        foreach (double k in new[] { 1.0, 2.2, 3.6 })
        {
            double g = gap * k;
            foreach (var (x, y) in new[] { (at.X + g, at.Y - h - g * 0.3), (at.X + g, at.Y + g * 0.3), (at.X - g - w, at.Y - h - g * 0.3), (at.X - g - w, at.Y + g * 0.3), (at.X - w / 2, at.Y - h - g), (at.X - w / 2, at.Y + g) })
            {
                double outside = Math.Max(0, area.X - x) + Math.Max(0, area.Y - y) + Math.Max(0, x + w - area.X - area.Width) + Math.Max(0, y + h - area.Y - area.Height);
                double cost = outside * 1000 + (k - 1) * 0.4 + _busy.Sum(b => Math.Max(0, Math.Min(x + w, b.X + b.W) - Math.Max(x, b.X)) * Math.Max(0, Math.Min(y + h, b.Y + b.H) - Math.Max(y, b.Y)));
                if (cost < worst - 1e-9) (worst, best) = (cost, (x, y, w, h));
            }
            if (worst < 0.5) break;
        }
        // За край рабочего поля подпись не выходит даже при тесноте.
        best.X = Math.Clamp(best.X, area.X, Math.Max(area.X, area.X + area.Width - w));
        best.Y = Math.Clamp(best.Y, area.Y, Math.Max(area.Y, area.Y + area.Height - h));
        _busy.Add(best);
        double line = best.Y;
        foreach (var (text, height, color, bold) in lines)
        {
            items.Add(new SheetText(layer, new(best.X, line + height * 1.25), text, height, color, Max: w + 0.01, Bold: bold, Halo: true));
            line += height * 1.55;
        }
    }
}
