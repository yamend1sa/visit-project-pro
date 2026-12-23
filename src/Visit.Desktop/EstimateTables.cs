using System.Collections.Immutable;
using System.Windows;
using Visit.Core;

namespace Visit.Desktop;

/// <summary>Таблицы сметы: расценки, условия, затраты, бригада, цены, замены, наличие и курсы.</summary>
public static partial class TableDialog
{
    private static readonly Dictionary<string, WorkBasis> Bases = new()
    {
        [Tr.T("кабель")] = WorkBasis.CableMeter, [Tr.T("лоток")] = WorkBasis.TrayMeter, [Tr.T("монтаж")] = WorkBasis.Install, [Tr.T("перенос")] = WorkBasis.Move, [Tr.T("настройка")] = WorkBasis.Setup, [Tr.T("демонтаж")] = WorkBasis.Dismantle,
        [Tr.T("проход стены")] = WorkBasis.WallPass, [Tr.T("проход перекрытия")] = WorkBasis.SlabPass, [Tr.T("штробление")] = WorkBasis.Chase, [Tr.T("вручную")] = WorkBasis.Manual,
    };
    private static string Of(WorkBasis b) => Bases.First(x => x.Value == b).Key;
    internal static string M(decimal? v) => v?.ToString("0.####") ?? "";

    internal static decimal? Dec(string text, string what, decimal min = 0, decimal max = 1_000_000_000_000)
    {
        if (text.Trim().Length == 0) return null;
        return Pricing.TryNumber(text, out var v) && v >= min && v <= max ? v : throw new DomainException(Tr.F($"{what}: «{text.Trim()}» не подходит, нужно число{(min == 0 ? Tr.T(" не меньше нуля") : "")}."));
    }
    private static decimal Must(string text, string what, decimal min = 0) => Dec(text, what, min) ?? throw new DomainException(Tr.F($"{what}: введите число."));
    private static string[] List(string text) => text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static ProjectState With(ProjectState s, Guid id, Func<EstimateVariant, EstimateVariant> f) => EstimateEditor.Update(s, id, f);

    public static ProjectState? Rates(Window owner, ProjectState s, EstimateVariant v)
    {
        var devices = Enum.GetValues<DeviceType>().ToDictionary(x => Tr.Text(EquipmentEditor.TypeName(x)));
        var conditions = v.Conditions.ToDictionary(c => c.Name);
        return Ask(owner, Tr.F($"Расценки работ, вариант «{v.Name}»"), Tr.T("Пустая ставка — не задана: стоимость будет неполной. Точное устройство важнее «любое». Норма — человеко-часов на единицу. «Уже в ставке» — названия условий через запятую, которые повторно не начисляются."),
            [new(Tr.T("Работа"), 190), new(Tr.T("Ед."), 60), new(Tr.T("Объём"), 120, [.. Bases.Keys]), new(Tr.T("Устройство"), 130, [Tr.T("любое"), .. devices.Keys]), new(Tr.T("Кабель"), 90, [Tr.T("любой"), .. Media.Keys]), new(Tr.T("Ставка, ₸"), 80), new(Tr.T("Норма, ч"), 72), new(Tr.T("Входит в работу"), 180), new(Tr.T("Уже в ставке"), 130), new(Tr.T("Источник"), 110)],
            v.Rates.OrderBy(r => r.Order).Select(r => new EditRow(r.Id, [r.Name, r.Unit, Of(r.Basis), r.Device is { } d ? Tr.Text(EquipmentEditor.TypeName(d)) : Tr.T("любое"), r.Medium is { } m ? Media.First(x => x.Value == m).Key : Tr.T("любой"), M(r.Rate), M(r.LaborHours), r.Included, string.Join(", ", v.Conditions.Where(c => r.IncludedConditions.Contains(c.Id)).Select(c => c.Name)), r.Source])),
            ["", "шт", Tr.T("монтаж"), Tr.T("любое"), Tr.T("любой"), "", "0", "", "", ""], rows =>
            {
                var used = new HashSet<string>();
                return With(s, v.Id, x => x with { Rates = [.. rows.Select((r, i) => new WorkRate(r.Id ?? Guid.NewGuid(), Name(r, used), r.Cells[1].Trim(), Bases[r.Cells[2]], devices.TryGetValue(r.Cells[3], out var d) ? d : null, Media.TryGetValue(r.Cells[4], out var m) ? m : null,
                    Dec(r.Cells[5], Tr.F($"«{r.Cells[0]}», ставка")), Dec(r.Cells[6], Tr.F($"«{r.Cells[0]}», норма")) ?? 0, r.Cells[7].Trim(), r.Cells[9].Trim(), i + 1)
                    { IncludedConditions = [.. List(r.Cells[8]).Select(n => conditions.TryGetValue(n, out var c) ? c.Id : throw new DomainException(Tr.F($"«{r.Cells[0]}»: условия «{n}» нет в таблице условий.")))] })] });
            });
    }

    public static ProjectState? Conditions(Window owner, ProjectState s, EstimateVariant v) => Ask(owner, Tr.F($"Условия сложности, вариант «{v.Name}»"),
        Tr.T("Из одной группы действует одно условие. Коэффициент 1 — без надбавки. «С высоты» включает условие само для частей выше отметки. «Спросить» — без отметки стоимость считается неполной. Работы — через запятую: ") + string.Join(", ", Bases.Keys.SkipLast(1)) + ".",
        [new(Tr.T("Условие"), 160), new(Tr.T("Группа"), 140), new(Tr.T("Коэффициент"), 90), new(Tr.T("С высоты, м"), 85), new(Tr.T("Спросить"), 75, [Tr.T("да"), Tr.T("нет")]), new(Tr.T("Скрытая прокладка"), 125, [Tr.T("да"), Tr.T("нет")]), new(Tr.T("Работы"), 330), new(Tr.T("Источник"), 170)],
        v.Conditions.OrderBy(c => c.Order).Select(c => new EditRow(c.Id, [c.Name, c.Group, M(c.Factor), F(c.FromHeight), c.Ask ? Tr.T("да") : Tr.T("нет"), c.Hidden ? Tr.T("да") : Tr.T("нет"), string.Join(", ", c.Bases.Select(Of)), c.Source])),
        ["", "", "1", "", Tr.T("нет"), Tr.T("нет"), Tr.T("кабель, лоток, монтаж"), ""], rows =>
        {
            var used = new HashSet<string>();
            var next = rows.Select((r, i) => new WorkCondition(r.Id ?? Guid.NewGuid(), Name(r, used), r.Cells[1].Trim() is { Length: > 0 } g ? g : r.Cells[0].Trim(), Must(r.Cells[2], Tr.F($"«{r.Cells[0]}», коэффициент"), 0.01m),
                [.. List(r.Cells[6]).Select(n => Bases.TryGetValue(n.ToLowerInvariant(), out var b) ? b : throw new DomainException(Tr.F($"«{r.Cells[0]}»: работа «{n}» неизвестна.")))], Optional(r, 3, Tr.T("высота")), r.Cells[7].Trim(), i + 1) { Ask = r.Cells[4] == Tr.T("да"), Hidden = r.Cells[5] == Tr.T("да") }).ToImmutableArray();
            var kept = next.Select(c => c.Id).ToHashSet();
            // Ссылки на удалённое условие убираются вместе с ним; отметки остаются для других вариантов.
            return With(s, v.Id, x => x with { Conditions = next, Rates = [.. x.Rates.Select(r => r with { IncludedConditions = r.IncludedConditions.RemoveAll(c => !kept.Contains(c)) })], Extras = [.. x.Extras.Select(e => e.Covers is { } c && !kept.Contains(c) ? e with { Covers = null } : e)] });
        });

    public static ProjectState? Extras(Window owner, ProjectState s, EstimateVariant v)
    {
        var systems = Systems.All.ToDictionary(x => Tr.Text(Systems.Name(x)));
        var conditions = v.Conditions.ToDictionary(c => c.Name);
        return Ask(owner, Tr.F($"Транспорт, аренда и прочее, вариант «{v.Name}»"), Tr.T("Наши затраты входят в себестоимость ровно один раз. «В цене работ» — отдельной строки у заказчика нет. «Заменяет надбавку» — условие, за которое уже платят этой строкой."),
            [new(Tr.T("Затрата"), 200), new(Tr.T("Ед."), 60), new(Tr.T("Количество"), 80), new(Tr.T("Наша цена, ₸"), 95), new(Tr.T("Цена клиента, ₸"), 105), new(Tr.T("Для клиента"), 125, [Tr.T("отдельно"), Tr.T("в цене работ")]), new(Tr.T("Система"), 160, [Tr.Text(Materials.Shared), .. systems.Keys]), new(Tr.T("Заменяет надбавку"), 150, [Tr.T("нет"), .. conditions.Keys]), new(Tr.T("Источник"), 130)],
            v.Extras.Select(x => new EditRow(x.Id, [x.Name, x.Unit, M(x.Quantity), M(x.Cost), M(x.Price), x.Included ? Tr.T("в цене работ") : Tr.T("отдельно"), x.System is { } k ? Tr.Text(Systems.Name(k)) : Tr.Text(Materials.Shared), v.Conditions.FirstOrDefault(c => c.Id == x.Covers)?.Name ?? Tr.T("нет"), x.Source])),
            ["", "рейс", "1", "", "", Tr.T("отдельно"), Tr.Text(Materials.Shared), Tr.T("нет"), ""], rows => With(s, v.Id, x => x with
            {
                Extras = [.. rows.Select(r => new ExtraCost(r.Id ?? Guid.NewGuid(), r.Cells[0].Trim() is { Length: > 0 } n ? n : throw new DomainException(Tr.T("У каждой затраты должно быть название.")), r.Cells[1].Trim(), Must(r.Cells[2], Tr.F($"«{r.Cells[0]}», количество")), Dec(r.Cells[3], Tr.F($"«{r.Cells[0]}», наша цена")), Dec(r.Cells[4], Tr.F($"«{r.Cells[0]}», цена клиента")),
                    r.Cells[5] == Tr.T("в цене работ"), systems.TryGetValue(r.Cells[6], out var k) ? k : null, conditions.TryGetValue(r.Cells[7], out var c) ? c.Id : null, r.Cells[8].Trim()))],
            }));
    }

    public static ProjectState? Crew(Window owner, ProjectState s, EstimateVariant v) => Ask(owner, Tr.F($"Бригада, вариант «{v.Name}»"),
        Tr.T("Одна строка — один человек в одной задаче. Задачи с одинаковой очередью идут одновременно, очереди — друг за другом. Зарплата = часы × ставка каждого и в цену заказчика не добавляется."),
        [new(Tr.T("Очередь"), 70), new(Tr.T("Задача"), 240), new(Tr.T("Исполнитель"), 200), new(Tr.T("Часы"), 80), new(Tr.T("Ставка, ₸/ч"), 100)],
        v.Tasks.OrderBy(t => t.Step).SelectMany(t => t.Crew.Select(c => new EditRow(t.Id, [$"{t.Step}", t.Name, c.Name, M(c.Hours), M(c.Rate)]))),
        ["1", "Монтаж", "", "8", ""], rows => With(s, v.Id, x => x with
        {
            Tasks = [.. rows.Select(r => (Step: int.TryParse(r.Cells[0], out int n) && n is > 0 and < 1000 ? n : throw new DomainException(Tr.T("Очередь — целое число от 1.")), Task: r.Cells[1].Trim() is { Length: > 0 } t ? t : throw new DomainException(Tr.T("Укажите задачу.")),
                    Member: new CrewMember(r.Cells[2].Trim() is { Length: > 0 } w ? w : throw new DomainException(Tr.T("Укажите исполнителя: имя или должность.")), Must(r.Cells[3], Tr.F($"{r.Cells[2]}, часы")), Must(r.Cells[4], Tr.F($"{r.Cells[2]}, ставка")))))
                .GroupBy(r => (r.Step, r.Task)).OrderBy(g => g.Key.Step).Select(g => new CrewTask(Guid.NewGuid(), g.Key.Task, g.Key.Step, [.. g.Select(r => r.Member)]))],
        }));

    /// <summary>Цены позиций варианта, введённые вручную.</summary>
    public static ProjectState? VariantPrices(Window owner, ProjectState s, EstimateVariant v)
    {
        var targets = Pricing.Targets(s, v);
        var now = v.Prices.ToDictionary(p => p.Key);
        return Ask(owner, Tr.F($"Цены, вариант «{v.Name}»"), Tr.T("«Цена клиента» — готовая цена, общая наценка к ней не добавляется. Если она пуста, цена клиента = закупка + наценка. Новая закупочная цена записывается и в справочник проекта; остальные варианты сохраняют свою."),
            [new(Tr.T("Позиция"), 330, ReadOnly: true), new(Tr.T("Закупка, ₸"), 100), new(Tr.T("Цена клиента, ₸"), 115), new(Tr.T("Поставщик"), 150), new(Tr.T("Источник цены"), 260)],
            targets.Select(t => new EditRow(null, [t.Title, M(t.Current), M(now.GetValueOrDefault(t.Key)?.Sale), now.GetValueOrDefault(t.Key)?.Supplier ?? "", now.GetValueOrDefault(t.Key)?.Source ?? ""])), null, rows =>
            {
                var next = s;
                for (int i = 0; i < rows.Count; i++)
                {
                    var (t, c) = (targets[i], rows[i].Cells);
                    var old = now.GetValueOrDefault(t.Key);
                    decimal? cost = Dec(c[1], Tr.F($"«{t.Title}», закупка")), sale = Dec(c[2], Tr.F($"«{t.Title}», цена клиента"));
                    if (cost == t.Current && sale == old?.Sale && c[3].Trim() == (old?.Supplier ?? "") && c[4].Trim() == (old?.Source ?? "")) continue;
                    string source = c[4].Trim() is { Length: > 0 } typed && typed != old?.Source ? typed : cost == t.Current && old is not null ? old.Source : $"вручную {DateTime.Today:dd.MM.yyyy}";
                    next = EstimateEditor.SetPrice(next, v.Id, cost == old?.Cost && old is not null ? old with { Sale = sale, Supplier = c[3].Trim(), Source = source } : new(t.Key, cost, sale, c[3].Trim(), Pricing.Tenge, cost, 1, DateOnly.FromDateTime(DateTime.Today), null, "", null, source));
                }
                return next;
            });
    }

    public static ProjectState? Supplies(Window owner, ProjectState s, IReadOnlyList<MaterialRow> materials)
    {
        var rows = materials.Where(m => m.Total > 0 && m.Unit.Length > 0 && !m.Key.StartsWith("cable|", StringComparison.Ordinal)).ToList();
        var now = s.Supplies.Values.ToDictionary(x => x.Key);
        return Ask(owner, Tr.T("Материалы, которые уже есть"), Tr.T("Пригодные материалы только для этого объекта: программа не ведёт склад. Своё не закупается, но его цена входит в себестоимость. Переданное заказчиком в смету не входит. Отрезки кабеля задаются в «Бухты и отрезки»."),
            [new(Tr.T("Материал"), 330, ReadOnly: true), new(Tr.T("Нужно"), 70, ReadOnly: true), new(Tr.T("Ед."), 45, ReadOnly: true), new(Tr.T("Есть у нас"), 90), new(Tr.T("Даёт заказчик"), 100), new(Tr.T("Примечание"), 230)],
            rows.Select(m => new EditRow(null, [$"{Tr.Text(m.System)}: {m.Name}", F(m.Total), m.Unit, F(now.GetValueOrDefault(m.Key)?.Contractor), F(now.GetValueOrDefault(m.Key)?.Customer), now.GetValueOrDefault(m.Key)?.Note ?? ""])), null,
            edited => edited.Select((r, i) => (r, i)).Aggregate(s, (x, p) => EstimateEditor.SetSupply(x, rows[p.i].Key, Optional(p.r, 3, Tr.T("количество")) ?? 0, Optional(p.r, 4, Tr.T("количество")) ?? 0, p.r.Cells[5].Trim())));
    }

    public static PriceBook? CurrencyRates(Window owner, PriceBook book) => Ask(owner, Tr.T("Курсы валют"), Tr.T("Действует последний курс не позже сегодняшней даты. Введённый курс не меняет цены, уже перенесённые в смету."),
        [new(Tr.T("Валюта"), 80, ["USD", "EUR", "RUB", "CNY"]), new(Tr.T("Дата"), 95), new(Tr.T("Единиц"), 75), new(Tr.T("Направление"), 160, [Tr.T("₸ за валюту"), Tr.T("валюта за ₸")]), new(Tr.T("Курс"), 100), new(Tr.T("Источник"), 200)],
        book.Rates.OrderBy(r => r.Currency).ThenByDescending(r => r.Date).Select(r => new EditRow(r.Id, [r.Currency, $"{r.Date:dd.MM.yyyy}", M(r.Units), r.Inverse ? Tr.T("валюта за ₸") : Tr.T("₸ за валюту"), r.Value.ToString("0.########"), r.Source])),
        ["USD", $"{DateTime.Today:dd.MM.yyyy}", "1", Tr.T("₸ за валюту"), "", ""], rows =>
        {
            var next = rows.Select(r => new CurrencyRate(r.Id ?? Guid.NewGuid(), r.Cells[0], Pricing.TryDate(r.Cells[1], out var d) ? d : throw new DomainException(Tr.F($"{r.Cells[0]}: дата «{r.Cells[1]}» не распознана.")), Must(r.Cells[4], Tr.F($"{r.Cells[0]}, курс"), 0.00000001m), Must(r.Cells[2], Tr.F($"{r.Cells[0]}, единиц"), 1), r.Cells[3] == Tr.T("валюта за ₸"), r.Cells[5].Trim())).ToList();
            if (next.GroupBy(r => (r.Currency, r.Date)).FirstOrDefault(g => g.Count() > 1) is { } twice) throw new DomainException(Tr.F($"{twice.Key.Currency}: два курса на {twice.Key.Date:dd.MM.yyyy}."));
            return book with { Rates = next };
        });
}
