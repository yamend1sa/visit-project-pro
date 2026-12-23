using System.Globalization;
using System.Text.RegularExpressions;
using Visit.Core;

namespace Visit.Application.Assist;

/// <summary>Объяснение расчёта: все числа взяты из ядра.</summary>
/// <param name="Lines">Строки объяснения; они же передаются модели как единственный источник чисел.</param>
public sealed record Explanation(string Title, IReadOnlyList<string> Lines)
{
    public string Text => string.Join("\n", Lines);
}

/// <summary>Отвечает на вопросы о проекте по данным ядра, без нейросети.</summary>
public static partial class Explainer
{
    public static Explanation Explain(ProjectState s, ProjectResult r, Topic topic, Guid id = default) => topic switch
    {
        Topic.Line => Line(s, r, id),
        Topic.Cable => Cable(s, r),
        Topic.Tray => new("Лотки", r.Trays.Count == 0 ? ["Лотков в проекте нет."] : [$"Лотки, всего: {r.TrayLength:0.##} м. Каждый участок считается один раз, сколько бы кабелей в нём ни шло.",
            .. r.Trays.OrderByDescending(t => t.Fill ?? -1).Take(6).Select(t => $"{t.Name}, {t.Floor}: {t.Length:0.##} м, кабелей {t.Cables.Count}{(t.Fill is { } f ? $", заполнение {f:0.#} % при пределе {t.Type!.FillLimit:0.#} %" : ", заполнение не рассчитано")}")]),
        Topic.Archive => ArchiveOf(s),
        Topic.Poe => Poe(s),
        Topic.Ups => UpsOf(s),
        Topic.Estimate => EstimateOf(s, r),
        Topic.Area => Area(s, id),
        Topic.Checks => Checks(s, r),
        Topic.Coverage => CoverageOf(s),
        Topic.Equipment => new("Оборудование", s.Devices.IsEmpty ? ["Оборудования в проекте нет."] : [$"Всего устройств: {s.Devices.Count}.",
            .. s.Devices.Values.GroupBy(d => d.Type).OrderBy(g => g.Key).Select(g => $"{EquipmentEditor.TypeName(g.Key)}: {g.Count()}{(g.Count(d => s.ModelOf(d) is null) is > 0 and var n ? $", без модели {n}" : "")}")]),
        Topic.Scale => Scale(s, id),
        _ => new("Проект", [$"«{s.Name}»: зданий {s.Buildings.Count}, этажей {s.Floors.Count}, устройств {s.Devices.Count}, кабельных линий {s.Lines.Count}.",
            .. Explain(s, r, Topic.Equipment).Lines.Skip(1), $"Кабель с запасом: {r.Total:0.##} м. Лотки: {r.TrayLength:0.##} м."]),
    };

    private static Explanation Line(ProjectState s, ProjectResult r, Guid id)
    {
        if (r.Lines.FirstOrDefault(l => l.Line.Id == id) is not { } l) return new("Линия", ["Линия не найдена."]);
        var t = s.CableTypes[l.Line.CableTypeId];
        var rows = new List<string> { $"{l.Line.Name}: {l.From} → {l.To}, {l.Cable}.", $"По плану {l.Run:0.##} м, по высоте {l.Vertical:0.##} м. Чистая длина {l.Net:0.##} м." };
        var parts = new List<string> { $"{l.Net:0.##}" };
        if (l.PercentSlack > 0) { rows.Add($"Запас {l.Percent:0.##} %: {l.PercentSlack:0.##} м."); parts.Add($"{l.PercentSlack:0.##}"); }
        if (l.Ends > 0) { rows.Add($"Запас на концах: {l.EndA:0.##} м у «{l.From}» и {l.EndB:0.##} м у «{l.To}». Добавляется один раз на линию."); parts.Add($"{l.EndA:0.##}"); parts.Add($"{l.EndB:0.##}"); }
        if (l.Individual > 0) { rows.Add($"Запас самой линии: {l.Individual:0.##} м."); parts.Add($"{l.Individual:0.##}"); }
        rows.Add($"К закупке: {string.Join(" + ", parts)} = {l.Total:0.##} м.");
        if (t.MaxLength is { } max) rows.Add($"Предел длины для {t.Name}: {max:0.##} м. С предельной длиной сравнивается {l.Net + l.Ends:0.##} м: {(l.Net + l.Ends <= max + 1e-9 ? "в норме" : "превышение")}.");
        if (l.Preliminary) rows.Add("Длина предварительная: масштаб плана не подтверждён.");
        if (l.Warning is { } w) rows.Add(w);
        return new($"Длина {l.Line.Name}", rows);
    }

    private static Explanation Cable(ProjectState s, ProjectResult r)
    {
        if (r.Lines.Count == 0) return new("Кабель", ["Кабельных линий в проекте нет."]);
        var rows = new List<string> { $"Линий {r.Lines.Count}, чистая длина {r.Net:0.##} м, с запасом {r.Total:0.##} м." };
        rows.AddRange(r.Lines.GroupBy(l => l.Cable).Select(g => $"{g.Key}: линий {g.Count()}, {g.Sum(l => l.Total):0.##} м с запасом."));
        var top = r.Lines.MaxBy(l => l.Total)!;
        rows.Add($"Самая длинная: {top.Line.Name}, {top.Total:0.##} м.");
        if (r.Preliminary) rows.Add("Метраж предварительный: масштаб плана не подтверждён.");
        return new("Кабель", rows);
    }

    private static Explanation ArchiveOf(ProjectState s)
    {
        var rows = new List<string>();
        foreach (var d in Archive.Recorders(s))
        {
            var a = Archive.Calculate(s, d);
            rows.Add($"{d.Name}: потоков {a.Streams.Count}, срок {(a.Storage is null ? "не задан" : $"{a.Days:0.##} дн.")}");
            rows.Add($"Запись {Archive.Show(a.Sum)}, служебные данные {Archive.Show(a.Overhead)}, резерв {Archive.Show(a.Reserve)}. Нужно {Archive.Show(a.Need)}.");
            rows.Add(a.Usable is { } u ? $"Полезный объём дисков {Archive.Show(u)}: {(a.Need <= u + 1 ? "хватает" : "не хватает")}." : "Полезный объём дисков не рассчитан.");
            if (a.Need > 0 && a.Usable is { } use && a.Missing.Count == 0) rows.Add($"На этих дисках поместится примерно {Math.Floor(a.Days * use / a.Need):0} дн.");
            if (a.Missing.Count > 0) rows.Add($"Не хватает данных: {string.Join(", ", a.Missing)}.");
        }
        return new("Архив", rows.Count == 0 ? ["В проекте нет регистратора или видеосервера."] : rows);
    }

    private static Explanation Poe(ProjectState s)
    {
        var net = new NetworkMap(s);
        var rows = new List<string>();
        foreach (var d in s.Devices.Values.Where(d => d.IsActive() && NetworkMap.CanFeed(d.Type)).OrderBy(d => d.Type).ThenBy(d => d.Number))
        {
            if (net.Budget(d) is not { } b || b.Budget is null && b.Load == 0 && b.Missing.Count == 0) continue;
            rows.Add($"{d.Name}: нагрузка {b.Load:0.##} Вт, резерв {b.Reserve:0.##} Вт, бюджет {(b.Budget is { } x ? $"{x:0.##} Вт" : "неизвестен")}"
                + (b.Remainder is { } rest ? rest >= -1e-9 ? $", остаток {rest:0.##} Вт." : $". Не хватает {-rest:0.##} Вт." : "."));
            if (b.Missing.Count > 0) rows.Add($"Мощность неизвестна: {string.Join(", ", b.Missing.Take(6).Select(m => m.Device.Name))}. Итог неполный.");
        }
        return new("Питание PoE", rows.Count == 0 ? ["В проекте нет источника PoE с подключёнными устройствами."] : rows);
    }

    private static Explanation UpsOf(ProjectState s)
    {
        var net = new NetworkMap(s);
        var rows = s.Devices.Values.Where(d => d.IsActive() && d.Type == DeviceType.Ups).OrderBy(d => d.Number).Select(d =>
        {
            var u = Ups.Calculate(s, net, d);
            return $"{d.Name}: нагрузка {u.LoadW:0.##} Вт, время работы {(u.Hours is { } h ? $"{h:0.##} ч" : "не рассчитано")}{(u.TargetHours is { } t ? $", требуется {t:0.##} ч" : "")}.{(u.Missing.Count > 0 ? $" Не хватает данных: {string.Join(", ", u.Missing)}." : "")}";
        }).ToList();
        return new("Автономная работа", rows.Count == 0 ? ["В проекте нет ИБП."] : rows);
    }

    private static Explanation EstimateOf(ProjectState s, ProjectResult r)
    {
        if (s.Estimates.Values.MinBy(v => v.Order) is not { } variant) return new("Смета", ["Вариантов сметы в проекте нет. Создайте смету на вкладке «Смета»."]);
        var e = Estimator.Calculate(s, r, Materials.Calculate(s, r), Cutting.Plan(s, r), variant);
        var rows = new List<string> { $"Вариант «{e.Name}», строк {e.Rows.Length}." };
        rows.AddRange(e.Systems.Select(x => $"{x.System}: оборудование {Money.Show(x.Equipment)}, материалы {Money.Show(x.Materials)}, работы {Money.Show(x.Works)}, прочее {Money.Show(x.Other)}, налог {Money.Show(x.Tax)}."));
        rows.Add($"Всего без налога {Money.Show(e.Systems.Sum(x => x.Net))}, налог {Money.Show(e.Systems.Sum(x => x.Tax))}.");
        if (e.Rows.Count(x => x.Amount is null) is > 0 and var n) rows.Add($"Итог неполный: строк без цены {n}.");
        return new("Смета", rows);
    }

    private static Explanation Area(ProjectState s, Guid id)
    {
        var rooms = s.PlanObjects.Values.Where(o => id == default ? o.Kind == PlanObjectKind.Room : o.Id == id).OrderBy(o => s.Floors[o.FloorId].Order).ThenBy(o => o.Name, StringComparer.CurrentCulture).ToList();
        if (rooms.Count == 0) return new("Площадь", ["Помещений на плане нет. Начертите их или распознайте план."]);
        var rows = rooms.Take(20).Select(o => $"{o.Name}, {s.FloorTitle(o.FloorId)}: {o.Area:0.##} м²{(s.PlanOf(o.FloorId) is { ScaleConfirmed: false } ? " (предварительно, масштаб не подтверждён)" : "")}").ToList();
        if (rooms.Count > 1) rows.Add($"Всего помещений {rooms.Count}, площадь {rooms.Sum(o => o.Area):0.##} м².");
        return new("Площадь", rows);
    }

    private static Explanation Checks(ProjectState s, ProjectResult r)
    {
        var all = ProjectCheck.Run(s, r, Materials.Calculate(s, r), Cutting.Plan(s, r));
        if (all.Count == 0) return new("Проверка проекта", ["Замечаний нет."]);
        int N(Severity v) => all.Count(i => i.Severity == v);
        return new("Проверка проекта", [$"Критических {N(Severity.Critical)}, предупреждений {N(Severity.Warning)}, рекомендаций {N(Severity.Advice)}, не проверено {N(Severity.NotChecked)}.",
            .. all.OrderBy(i => i.Severity switch { Severity.Critical => 0, Severity.Warning => 1, Severity.NotChecked => 2, _ => 3 }).Take(6).Select(i => $"{i.Object}: {i.Reason}{(i.Fact.Length > 0 ? $". Факт: {i.Fact}" : "")}{(i.Limit.Length > 0 ? $". Предел: {i.Limit}" : "")}"),
            .. all.Count > 6 ? new[] { $"Остальные {all.Count - 6} — на вкладке «Проверка»." } : []]);
    }

    private static Explanation CoverageOf(ProjectState s)
    {
        var rows = s.PlanObjects.Values.Where(o => o.Kind == PlanObjectKind.Zone).OrderBy(o => o.Name, StringComparer.CurrentCulture).Take(8).Select(z =>
        {
            var c = Coverage.Of(s, z);
            return $"{z.Name}: видно {c.Map.Percent:0.#} %, слепая часть {c.Map.Blind:0.##} м², камер {c.Cameras.Count}{(c.Missing.Count > 0 ? $", не учтены камеры без данных: {c.Missing.Count}" : "")}.";
        }).ToList();
        return new("Обзор камер", rows.Count == 0 ? ["Зон наблюдения на плане нет. Начертите зону, чтобы посчитать обзор и слепые места."] : rows);
    }

    private static Explanation Scale(ProjectState s, Guid floor)
    {
        if (!s.Floors.ContainsKey(floor) || s.PlanOf(floor) is not { } p) return new("Масштаб", ["На этом этаже нет плана."]);
        var rows = new List<string> { p.Calibration is { } c ? $"Масштаб задан по размеру {c.LengthMeters:0.###} м." : "Масштаб не задан, длины предварительные." };
        rows.AddRange(p.Checks.Select(c => $"Контрольный размер {c.LengthMeters:0.###} м: по плану {p.Measured(c):0.##} м, расхождение {p.Deviation(c):0.##} % при допуске {PlanGeometry.ScaleTolerancePercent:0.##} %."));
        return new("Масштаб", rows);
    }

    // ---------- Проверка ответа модели ----------

    [GeneratedRegex(@"\d+(?:[ \u00A0\u202F]\d{3}(?!\d))*(?:[.,]\d+)?")] private static partial Regex Numbers();

    /// <summary>Числа ответа, которых нет в фактах и вопросе. Они не из расчёта, и инженер должен об этом знать.</summary>
    public static IReadOnlyList<string> Unsupported(string answer, params string[] known)
    {
        static IEnumerable<(string Text, double Value)> Read(string t) => Numbers().Matches(t).Select(m => (m.Value, double.Parse(Regex.Replace(m.Value, @"[ \u00A0\u202F]", "").Replace(',', '.'), CultureInfo.InvariantCulture)));
        // Из текста вычитаются номера пунктов списка.
        answer = Regex.Replace(answer, @"(?m)^\s*\d+[.)]\s", "");
        var facts = known.SelectMany(Read).Select(x => x.Value).ToHashSet();
        return [.. Read(answer).Where(x => !facts.Any(f => Math.Abs(f - x.Value) < 1e-9)).Select(x => x.Text).Distinct()];
    }
}
