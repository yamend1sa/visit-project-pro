using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace Visit.Core;

public enum Section { Equipment, Material, Work, Other }

/// <summary>Откуда берётся объём работы.</summary>
public enum WorkBasis { CableMeter, TrayMeter, Install, Move, Setup, Dismantle, WallPass, SlabPass, Chase, Manual }

/// <summary>Работа прайса.</summary>
/// <param name="Device">Тип устройства; null — любое. Точное совпадение важнее общего.</param>
/// <param name="Medium">Среда кабеля для прокладки; null — любая.</param>
/// <param name="Rate">Базовая ставка для заказчика, ₸ за единицу; null — не задана.</param>
/// <param name="LaborHours">Норма, человеко-часов на единицу.</param>
/// <param name="Included">Операции, которые входят в ставку.</param>
public sealed record WorkRate(Guid Id, string Name, string Unit, WorkBasis Basis, DeviceType? Device, CableMedium? Medium, decimal? Rate, decimal LaborHours, string Included, string Source, int Order)
{
    /// <summary>Условия, уже учтённые в ставке: повторно не начисляются.</summary>
    public ImmutableArray<Guid> IncludedConditions { get; init; } = [];
}

/// <summary>Условие сложности. Из одной группы действует одно правило.</summary>
/// <param name="Bases">Операции, к которым применимо правило.</param>
/// <param name="FromHeight">Условие включается само для частей выше этой отметки от пола, м; null — отмечает инженер.</param>
public sealed record WorkCondition(Guid Id, string Name, string Group, decimal Factor, ImmutableArray<WorkBasis> Bases, double? FromHeight, string Source, int Order)
{
    /// <summary>Если в группе есть надбавки, условие нужно указать для каждой части.</summary>
    public bool Ask { get; init; }
    /// <summary>Скрытая прокладка: длина участков идёт в штробление.</summary>
    public bool Hidden { get; init; }
}

/// <summary>Условие отмечено на участке, устройстве, стене, этаже или на всём проекте (ElementId — идентификатор проекта).</summary>
public sealed record ConditionMark(Guid Id, Guid ElementId, Guid ConditionId) : IEntity;

/// <summary>Транспорт, аренда и прочие затраты. Во внутреннюю себестоимость входят ровно один раз.</summary>
/// <param name="Cost">Наша цена за единицу, ₸.</param>
/// <param name="Price">Цена клиента за единицу, ₸.</param>
/// <param name="Included">Включено в цену работ: отдельной строки у клиента нет.</param>
/// <param name="System">Система; null — «Общие».</param>
/// <param name="Covers">Условие сложности, которое оплачено этой строкой и не начисляется повторно.</param>
public sealed record ExtraCost(Guid Id, string Name, string Unit, decimal Quantity, decimal? Cost, decimal? Price, bool Included, SystemKind? System, Guid? Covers, string Source);

public sealed record CrewMember(string Name, decimal Hours, decimal Rate);
/// <summary>Задача бригады. Задачи одной очереди идут параллельно, очереди — друг за другом.</summary>
public sealed record CrewTask(Guid Id, string Name, int Step, ImmutableArray<CrewMember> Crew);

public enum TaxMode { None, OnTop, Inside }
public sealed record PaymentPart(string Name, decimal Percent);

/// <summary>Условия расчёта варианта. Проценты; решение Р09.</summary>
public sealed record EstimateSettings
{
    public decimal EquipmentMarkup { get; init; }
    public decimal MaterialMarkup { get; init; }
    public decimal WorkMarkup { get; init; }
    public decimal Discount { get; init; }
    public TaxMode Tax { get; init; }
    public string TaxName { get; init; } = "НДС";
    public decimal TaxRate { get; init; }
    /// <summary>Непредвиденные расходы, % от остальной себестоимости.</summary>
    public decimal Contingency { get; init; }
    public decimal ShiftHours { get; init; } = 8;
    /// <summary>Покупаемое оборудование предоставляет заказчик: в КП остаются работы и список таких позиций.</summary>
    public bool CustomerSupplies { get; init; }
    /// <summary>Пустой график в документы не попадает: условия оплаты назначает пользователь.</summary>
    public ImmutableArray<PaymentPart> Payments { get; init; } = [];
}

/// <summary>Цена позиции, взятая из прайса или введённая вручную.</summary>
/// <param name="Key">Позиция: model:, cable:, tray:, norm:, cord: и её идентификатор.</param>
/// <param name="Cost">Закупочная цена, ₸.</param>
/// <param name="Original">Цена в валюте прайса.</param>
/// <param name="Rate">Тенге за единицу валюты.</param>
public sealed record PriceSnapshot(string Key, decimal? Cost, decimal? Sale, string Supplier, string Currency, decimal? Original, decimal Rate, DateOnly? PriceDate, DateOnly? RateDate, string Availability, DateOnly? CheckedAt, string Source);

/// <summary>Ручная правка строки сметы. Пустое поле — действует расчётное значение.</summary>
/// <param name="Price">Цена клиента за единицу до скидки: наценка и коэффициенты к ней не применяются.</param>
public sealed record RowEdit(string Key, bool Removed = false, decimal? Quantity = null, decimal? Price = null, decimal? Cost = null, decimal? Markup = null, decimal? Discount = null, string Note = "");

/// <param name="SourceKey">Строка проекта, которую заменяет или повторяет ручная.</param>
public sealed record ManualRow(Guid Id, Section Section, string System, string Name, string Unit, decimal Quantity, decimal? Cost, decimal? Price, string? SourceKey, string Note)
{
    /// <summary>Поставщик товара из каталога; null — строка введена вручную.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public SupplierRef? Supplier { get; init; }
}

/// <summary>Замена модели проекта другой моделью в этом варианте.</summary>
public sealed record Substitution(Guid ModelId, EquipmentModel Model);

/// <summary>Рабочий вариант сметы. Хранит собственные расценки, условия, цены и правки, поэтому варианты не влияют друг на друга.</summary>
public sealed record EstimateVariant(Guid Id, string Name, int Order) : IEntity
{
    public EstimateSettings Settings { get; init; } = new();
    public ImmutableArray<WorkRate> Rates { get; init; } = [];
    public ImmutableArray<WorkCondition> Conditions { get; init; } = [];
    public ImmutableArray<ExtraCost> Extras { get; init; } = [];
    public ImmutableArray<CrewTask> Tasks { get; init; } = [];
    public ImmutableArray<PriceSnapshot> Prices { get; init; } = [];
    public ImmutableArray<RowEdit> Edits { get; init; } = [];
    public ImmutableArray<ManualRow> Manual { get; init; } = [];
    public ImmutableArray<Substitution> Substitutions { get; init; } = [];
}

/// <summary>Сколько единиц материала уже есть для этого объекта.</summary>
/// <param name="Key">Ключ строки ведомости материалов.</param>
public sealed record MaterialSupply(Guid Id, string Key, double Contractor, double Customer, string Note) : IEntity;

/// <summary>Реквизиты и условия предложения.</summary>
/// <param name="ServiceNotes">Служебные заметки. В клиентские файлы не попадают.</param>
public sealed record Proposal(Guid Id, string Company, string Bin, string Address, string Phone, string Email, string Bank,
    string Customer, string Object, string Number, int ValidDays, string Term, string Warranty, string Terms, string ServiceNotes, Guid? LogoId) : IEntity
{
    public static Proposal Empty => new(Guid.NewGuid(), "VISIT SERVICE", "", "", "", "", "", "", "", "", 0, "", "", "", "", null);
}

/// <summary>Строка сметы вместе со всем, из чего получена сумма.</summary>
public sealed record EstimateRow(string Key, Section Section, string System, string Name, string Unit, decimal Quantity)
{
    /// <summary>Количество по проекту; null — строка добавлена вручную.</summary>
    public decimal? ProjectQuantity { get; init; }
    /// <summary>Из чего получено количество.</summary>
    public string Basis { get; init; } = "";
    /// <summary>Закупочная цена за единицу; null — не задана.</summary>
    public decimal? Cost { get; init; }
    public bool HasCost => Section is Section.Equipment or Section.Material;
    public decimal? CostTotal { get; init; }
    /// <summary>Из них имеется у исполнителя.</summary>
    public decimal OwnQuantity { get; init; }
    /// <summary>Цена клиента до наценки, коэффициентов и скидки.</summary>
    public decimal? BasePrice { get; init; }
    public decimal Markup { get; init; }
    public decimal Factor { get; init; } = 1;
    /// <summary>Условия сложности с коэффициентами.</summary>
    public string Reasons { get; init; } = "";
    /// <summary>Условия без коэффициентов, их видит клиент.</summary>
    public string Conditions { get; init; } = "";
    public decimal Discount { get; init; }
    /// <summary>Цена клиента за единицу после скидки, без округления.</summary>
    public decimal? Price { get; init; }
    /// <summary>Сумма строки, округлённая до тиына.</summary>
    public decimal? Amount { get; init; }
    public decimal LaborHours { get; init; }
    public string PriceSource { get; init; } = "";
    public string? PriceKey { get; init; }
    public string Supplier { get; init; } = "";
    /// <summary>Чего не хватает или что противоречит.</summary>
    public string? Problem { get; init; }
    /// <summary>Противоречие правил, а не нехватка данных.</summary>
    public bool Conflict { get; init; }
    public bool Edited { get; init; }
    public string Note { get; init; } = "";
    /// <summary>Объекты проекта, из которых получена строка.</summary>
    public ImmutableArray<Guid> Elements { get; init; } = [];
}

/// <summary>Позиция, которую предоставляет заказчик.</summary>
public sealed record ProvidedItem(string System, string Name, string Unit, decimal Quantity);

/// <param name="Remainder">Останется после работ.</param>
public sealed record PurchaseRow(string Key, string Supplier, string Name, string Unit, decimal Quantity, decimal? Price, decimal? Cost, decimal Remainder, decimal? RemainderCost, string Note);

public sealed record SystemTotal(string System, decimal Equipment, decimal Materials, decimal Works, decimal Other, decimal Tax)
{
    public decimal Net => Equipment + Materials + Works + Other;
}

public sealed record LaborTotal(decimal ManHours, decimal Duration, int Shifts, decimal Salary, decimal NormHours);

/// <summary>Показатели на одной базе: выручка и затраты без налога сверху.</summary>
public sealed record Finance(decimal Revenue, decimal Tax, decimal Total, decimal EquipmentCost, decimal MaterialCost, decimal OwnCost, decimal Salary, decimal Extras, decimal Contingency, decimal WorkRevenue, ImmutableArray<string> Missing)
{
    public decimal Cost => EquipmentCost + MaterialCost + Salary + Extras + Contingency;
    public decimal Profit => Revenue - Cost;
    /// <summary>100 × (V − C) / C; null — не определено.</summary>
    public decimal? Markup => Percent(Profit, Cost);
    /// <summary>100 × (V − C) / V; null — не определено.</summary>
    public decimal? Margin => Percent(Profit, Revenue);
    public decimal WorkCost => Salary + Extras;
    public decimal WorkProfit => WorkRevenue - WorkCost;
    public decimal? WorkMargin => Percent(WorkProfit, WorkRevenue);
    private static decimal? Percent(decimal part, decimal whole) => whole == 0 ? null : 100 * part / whole;
}

/// <summary>Рассчитанная смета. Утверждённая редакция хранит её целиком и не зависит от прайса и каталога.</summary>
public sealed record EstimateResult(string Name, EstimateSettings Settings, ImmutableArray<EstimateRow> Rows, ImmutableArray<EstimateRow> Removed, ImmutableArray<ProvidedItem> Provided,
    ImmutableArray<PurchaseRow> Purchases, ImmutableArray<SystemTotal> Systems, ImmutableArray<ExtraCost> Extras, ImmutableArray<CrewTask> Tasks, LaborTotal Labor, Finance Finance)
{
    /// <summary>Правки, строк для которых в проекте больше нет.</summary>
    public ImmutableArray<RowEdit> Stale { get; init; } = [];
    [JsonIgnore] public decimal Purchase => Purchases.Sum(p => p.Cost ?? 0);
    [JsonIgnore] public decimal RemainderCost => Purchases.Sum(p => p.RemainderCost ?? 0);
    [JsonIgnore] public bool Incomplete => Rows.Any(r => r.Amount is null);
}

public static class Money
{
    /// <summary>Округление до тиына, ровно половина — от нуля (Р09).</summary>
    public static decimal Round(decimal v) => Math.Round(v, 2, MidpointRounding.AwayFromZero);
    public static string Show(decimal? v) => v is { } x ? $"{x:#,0.00} ₸" : "не задано";
    public static string Percent(decimal? v) => v is { } x ? $"{x:0.##} %" : "Не определено";
}

/// <summary>Расчёт сметы из проекта. Порядок строки: цена → наценка → коэффициенты → скидка → округление; налог считается по системе (Р08, Р09).</summary>
public static class Estimator
{
    private sealed record Item(string System, DeviceType Type, Guid? ModelId, Supply Supply, int Count, Guid Id);

    public static EstimateResult Calculate(ProjectState s, EstimateVariant v)
    {
        var r = Calculator.Calculate(s);
        return Calculate(s, r, Materials.Calculate(s, r), Cutting.Plan(s, r), v);
    }

    public static EstimateResult Calculate(ProjectState s, ProjectResult result, IReadOnlyList<MaterialRow> materials, IReadOnlyList<(CableType Cable, CutPlan Plan)> cutting, EstimateVariant v)
    {
        var rows = new List<EstimateRow>();
        var removed = new List<EstimateRow>();
        var provided = new List<ProvidedItem>();
        var purchases = new List<PurchaseRow>();
        var edits = v.Edits.ToDictionary(e => e.Key);
        var prices = v.Prices.ToDictionary(p => p.Key);

        Goods();
        foreach (var w in WorkVolumes.Calculate(s, v)) Add(w, Section.Work, w.BasePrice, null);
        foreach (var x in v.Extras.Where(x => !x.Included))
            Add(new($"extra|{x.Id}", Section.Other, x.System is { } k ? Systems.Name(k) : Materials.Shared, x.Name, x.Unit, x.Quantity) { ProjectQuantity = x.Quantity, Basis = "прочие затраты", PriceSource = x.Source }, Section.Other, x.Price, null);
        foreach (var m in v.Manual)
        {
            var row = Add(new($"manual|{m.Id}", m.Section, m.System, m.Name, m.Unit, m.Quantity) { Basis = "добавлено вручную", Cost = m.Cost, PriceSource = "вручную", Supplier = m.Supplier?.Name ?? "", Note = m.Note }, m.Section, m.Price, null);
            // Оборудование и материал, добавленные строкой, тоже нужно купить.
            if (row is not null && m.Section is Section.Equipment or Section.Material) Buy(row, row.Quantity, 0, Order(m.Supplier, row.Supplier));
        }

        var totals = rows.GroupBy(r => r.System).OrderBy(g => g.Key == Materials.Shared).ThenBy(g => g.Key, StringComparer.CurrentCulture).Select(g =>
        {
            decimal Sum(Section x) => g.Where(r => r.Section == x).Sum(r => r.Amount ?? 0);
            var t = new SystemTotal(g.Key, Sum(Section.Equipment), Sum(Section.Material), Sum(Section.Work), Sum(Section.Other), 0);
            return t with { Tax = Tax(t.Net, v.Settings) };
        }).ToImmutableArray();
        var labor = Labor(v, rows);
        return new(v.Name, v.Settings, [.. rows], [.. removed], [.. provided], [.. purchases.OrderBy(p => p.Supplier.Length == 0).ThenBy(p => p.Supplier, StringComparer.CurrentCulture)], totals, v.Extras, v.Tasks, labor, Totals(totals, labor))
        { Stale = [.. edits.Values] };

        void Goods()
        {
            var swaps = v.Substitutions.ToDictionary(x => x.ModelId, x => x.Model);
            EquipmentModel? Model(Guid? id) => id is not { } i ? null : swaps.GetValueOrDefault(i) ?? s.Models.GetValueOrDefault(i);
            var items = s.Devices.Values.Where(d => d.IsActive()).Select(d => new Item(Systems.Name(d.System), d.Type, d.Info.ModelId, d.Info.Supply, 1, d.Id))
                .Concat(s.Storages.Values.Where(x => x.DiskCount > 0 && x.DiskModelId is not null && s.Devices.ContainsKey(x.RecorderId)).Select(x => new Item(Systems.Name(s.Devices[x.RecorderId].System), DeviceType.Disk, x.DiskModelId, Supply.Purchase, x.DiskCount, x.RecorderId)))
                .Concat(s.Devices.Values.Where(d => d.IsActive() && d.Info.BatteryModelId is not null && d.Info.BatteryCount > 0).Select(d => new Item(Systems.Name(d.System), DeviceType.Battery, d.Info.BatteryModelId, Supply.Purchase, d.Info.BatteryCount, d.Id)))
                .Concat(s.Lines.Values.Where(l => l.SfpModelId is not null).Select(l => new Item(Systems.Name(Systems.Of(s, l)), DeviceType.Sfp, l.SfpModelId, Supply.Purchase, 2, l.Id)));
            foreach (var g in items.GroupBy(x => (x.System, x.Type, x.ModelId, x.Supply)).OrderBy(g => g.Key.System, StringComparer.CurrentCulture).ThenBy(g => g.Key.Type).ThenBy(g => Model(g.Key.ModelId)?.Title, StringComparer.CurrentCulture))
            {
                var model = Model(g.Key.ModelId);
                string type = EquipmentEditor.TypeName(g.Key.Type), name = model is null ? $"{type}, модель не выбрана" : model.Title.Contains(type, StringComparison.CurrentCultureIgnoreCase) ? model.Title : $"{type} {model.Title}";
                int count = g.Sum(x => x.Count);
                if (g.Key.Supply == Supply.Existing) continue;
                if (g.Key.Supply == Supply.Customer || v.Settings.CustomerSupplies && g.Key.Supply == Supply.Purchase) { provided.Add(new(g.Key.System, name, "шт", count)); continue; }
                bool own = g.Key.Supply == Supply.Contractor;
                var price = Price(prices, $"model:{model?.Id}", D(model?[Param.PurchasePrice]), D(model?[Param.SalePrice]), model?.SourceOf(Param.PurchasePrice) ?? "");
                if (price.Supplier.Length == 0) price.Supplier = model?.Supplier?.Name ?? "";
                var row = new EstimateRow($"eq|{g.Key.System}|{g.Key.Type}|{g.Key.ModelId}|{g.Key.Supply}", Section.Equipment, g.Key.System, name, "шт", count)
                {
                    ProjectQuantity = count, OwnQuantity = own ? count : 0, Cost = price.Cost, PriceSource = price.Source, Supplier = price.Supplier, PriceKey = model is null ? null : $"model:{model.Id}",
                    Basis = (own ? "в наличии у исполнителя" : "закупка") + (g.Key.ModelId is { } id && swaps.ContainsKey(id) ? $", вместо «{s.Models.GetValueOrDefault(id)?.Title}»" : ""), Problem = model is null ? "модель не выбрана" : null, Elements = [.. g.Select(x => x.Id).Distinct()],
                };
                if (Add(row, Section.Equipment, price.Sale, price.Cost) is { } added && !own) Buy(added, added.Quantity, 0, Order(model?.Supplier, price.Supplier));
            }

            var stock = s.Supplies.Values.ToDictionary(x => x.Key);
            var bought = new HashSet<Guid>();
            foreach (var m in materials.Where(m => m.Total > 0 && m.Unit.Length > 0))
            {
                string[] key = m.Key.Split('|');
                Guid.TryParse(key[^1], out var id);
                bool cable = key[0] == "cable";
                string priceKey = $"{key[0]}:{key[^1]}";
                var card = key[0] switch { "cable" => s.CableTypes.GetValueOrDefault(id)?.Price, "tray" => s.TrayTypes.GetValueOrDefault(id)?.Price, _ => null };
                var price = Price(prices, priceKey, D(card), null, "справочник проекта");
                decimal total = Q(m.Total), own, customer;
                if (cable)
                {
                    // Клиент платит за отрезанные метры: каждая линия округляется вверх до шага резки, как в раскрое.
                    var lines = result.Lines.Where(l => l.Line.CableTypeId == id && Systems.Name(Systems.Of(s, l.Line)) == m.System).ToDictionary(l => l.Line.Id, l => Up(l.Total));
                    total = lines.Values.Sum() + Q(m.Adjustment);
                    var pieces = cutting.Where(c => c.Cable.Id == id).SelectMany(c => c.Plan.Sources).Where(x => !x.IsNew).ToList();
                    decimal Used(bool byCustomer) => pieces.Where(x => x.Customer == byCustomer).SelectMany(x => x.Lines).Sum(l => lines.GetValueOrDefault(l.LineId));
                    (own, customer) = (Used(false), Used(true));
                }
                else
                {
                    var have = stock.GetValueOrDefault(m.Key);
                    customer = Math.Min(total, Q(have?.Customer ?? 0));
                    own = Math.Min(total - customer, Q(have?.Contractor ?? 0));
                }
                if (customer > 0) provided.Add(new(m.System, m.Name, m.Unit, customer));
                var row = new EstimateRow(m.Key, Section.Material, m.System, m.Name, m.Unit, total - customer)
                {
                    ProjectQuantity = total - customer, OwnQuantity = own, Cost = price.Cost, PriceSource = price.Source, Supplier = price.Supplier, PriceKey = priceKey,
                    Basis = (cable ? $"отрезано {total:0.##} м: {m.Basis}" : m.Basis) + (customer > 0 ? $"; от заказчика {customer:0.##}" : "") + (own > 0 ? $"; у исполнителя {own:0.##}" : ""), Problem = m.NeedsReview ? "проверьте поправку материала" : null,
                };
                if (total - customer <= 0) continue;
                var added = Add(row, Section.Material, price.Sale, price.Cost);
                if (cable) { if (added is not null && bought.Add(id)) Coils(id, price); }
                else if (added is not null && added.Quantity - own is > 0 and var need)
                {
                    double piece = key[0] == "tray" && s.TrayTypes.GetValueOrDefault(id) is { } t ? t.PieceLength : 0;
                    decimal whole = piece > 0 ? Math.Ceiling(need / (decimal)piece - 0.0001m) * (decimal)piece : need;
                    Buy(added, whole, whole - need, piece > 0 ? $"{whole / (decimal)piece:0} × {piece:0.##} м" : "");
                }
            }
        }

        // Кабель закупается целыми бухтами на все системы сразу; остаток показан отдельно и в себестоимость клиента не входит (Р08).
        void Coils(Guid id, (decimal? Cost, decimal? Sale, string Source, string Supplier) price)
        {
            foreach (var g in cutting.Where(c => c.Cable.Id == id).SelectMany(c => c.Plan.Sources).Where(x => x.IsNew).GroupBy(x => x.Length).OrderBy(g => g.Key))
            {
                decimal metres = Q(g.Key * g.Count()), rest = Q(g.Sum(x => x.Remainder));
                purchases.Add(new($"cable:{id}", price.Supplier, $"Кабель {s.CableTypes[id].Name}", "м", metres, price.Cost, price.Cost is { } c ? Money.Round(c * metres) : null, rest, price.Cost is { } p ? Money.Round(p * rest) : null, $"{g.Count()} × {g.Key:0.##} м"));
            }
        }

        // Артикул нужен для заказа, пока товар берут у того же поставщика.
        static string Order(SupplierRef? x, string from) => x is { Article.Length: > 0 } && x.Name == from ? $"арт. {x.Article}" : "";

        void Buy(EstimateRow r, decimal quantity, decimal rest, string note)
        {
            if (quantity <= 0) return;
            decimal? Sum(decimal q) => r.Cost is { } c ? Money.Round(c * q) : null;
            // Одна модель нескольких систем закупается одной строкой.
            int same = purchases.FindIndex(p => p.Key == r.PriceKey && p.Price == r.Cost && r.PriceKey is not null);
            if (same >= 0) { var p = purchases[same]; purchases[same] = p with { Quantity = p.Quantity + quantity, Cost = Sum(p.Quantity + quantity), Remainder = p.Remainder + rest, RemainderCost = Sum(p.Remainder + rest), Note = note.Length == 0 || note == p.Note ? p.Note : $"{p.Note} + {note}" }; }
            else purchases.Add(new(r.PriceKey ?? r.Key, r.Supplier, r.Name, r.Unit, quantity, r.Cost, Sum(quantity), rest, Sum(rest), note));
        }

        // Правка применяется к расчётной строке; удалённая строка остаётся в списке удалённых для проверки.
        EstimateRow? Add(EstimateRow r, Section section, decimal? sale, decimal? cost)
        {
            edits.Remove(r.Key, out var e);
            decimal? unitCost = e?.Cost ?? r.Cost;
            decimal common = section switch { Section.Equipment => v.Settings.EquipmentMarkup, Section.Material => v.Settings.MaterialMarkup, Section.Work => v.Settings.WorkMarkup, _ => 0 };
            decimal markup = 0, factor = r.Factor, discount = e?.Discount ?? v.Settings.Discount, quantity = e?.Quantity ?? r.Quantity;
            decimal? price;
            string source = r.PriceSource;
            if (e?.Price is { } manual) (price, factor, source) = (manual, 1, "цена клиента вручную");
            else if (r.HasCost && (sale is null || e?.Markup is not null)) (price, markup) = (unitCost, e?.Markup ?? common);
            // Цена продажи из карточки — готовая цена клиента, общая наценка к ней не добавляется.
            else (price, markup) = (sale, e?.Markup ?? (r.HasCost ? 0 : common));
            decimal? unit = r.Conflict && e?.Price is null ? null : price * (1 + markup / 100) * factor * (1 - discount / 100);
            string? problem = r.Problem ?? (unit is null ? "нет цены" : r.HasCost && unitCost is null ? "нет закупочной цены" : null);
            r = r with
            {
                Quantity = quantity, Cost = unitCost, CostTotal = r.HasCost ? unitCost is { } c ? Money.Round(c * quantity) : null : 0, OwnQuantity = Math.Min(r.OwnQuantity, quantity),
                BasePrice = price, Markup = markup, Factor = factor, Discount = discount, Price = unit, Amount = unit is { } u ? Money.Round(u * quantity) : null,
                Problem = e?.Price is not null && r.Conflict ? null : problem, Conflict = r.Conflict && e?.Price is null, PriceSource = source, Edited = e is not null, Note = e?.Note is { Length: > 0 } n ? n : r.Note,
                LaborHours = r.Quantity == 0 ? 0 : r.LaborHours / r.Quantity * quantity,
            };
            if (e?.Removed == true) { removed.Add(r); return null; }
            rows.Add(r);
            return r;
        }

        Finance Totals(ImmutableArray<SystemTotal> totals, LaborTotal labor)
        {
            decimal net = totals.Sum(t => t.Net), tax = totals.Sum(t => t.Tax);
            decimal revenue = v.Settings.Tax == TaxMode.Inside ? net - tax : net;
            decimal Cost(Section x) => rows.Where(r => r.Section == x).Sum(r => r.CostTotal ?? 0);
            decimal equipment = Cost(Section.Equipment), material = Cost(Section.Material), extras = v.Extras.Sum(x => Money.Round((x.Cost ?? 0) * x.Quantity));
            decimal own = rows.Sum(r => Money.Round((r.Cost ?? 0) * r.OwnQuantity));
            var missing = new List<string>();
            foreach (var r in rows.Where(r => r.Amount is null)) missing.Add($"цена клиента: {r.Name}");
            foreach (var r in rows.Where(r => r.HasCost && r.CostTotal is null)) missing.Add($"закупочная цена: {r.Name}");
            foreach (var x in v.Extras.Where(x => x.Cost is null)) missing.Add($"затраты: {x.Name}");
            decimal works = totals.Sum(t => t.Works + t.Other);
            if (v.Tasks.IsEmpty && works > 0) missing.Add("бригада и зарплата не заданы");
            if (v.Settings.Tax == TaxMode.Inside) works -= Tax(works, v.Settings);
            return new(revenue, tax, v.Settings.Tax == TaxMode.OnTop ? net + tax : net, equipment, material, own, labor.Salary, extras, Money.Round((equipment + material + labor.Salary + extras) * v.Settings.Contingency / 100), works, [.. missing]);
        }
    }

    /// <summary>Налог на сумму системы. Свод складывает налоги систем, поэтому сходится с частями до тиына.</summary>
    public static decimal Tax(decimal net, EstimateSettings x) => x.Tax switch
    {
        TaxMode.OnTop => Money.Round(net * x.TaxRate / 100),
        TaxMode.Inside => Money.Round(net * x.TaxRate / (100 + x.TaxRate)),
        _ => 0,
    };

    private static LaborTotal Labor(EstimateVariant v, List<EstimateRow> rows)
    {
        // Один человек не может быть на двух задачах одной очереди сразу: его часы складываются.
        decimal duration = v.Tasks.GroupBy(t => t.Step).Sum(g => g.SelectMany(t => t.Crew).GroupBy(c => c.Name.Trim(), StringComparer.CurrentCultureIgnoreCase).Select(p => p.Sum(c => c.Hours)).DefaultIfEmpty().Max());
        var crew = v.Tasks.SelectMany(t => t.Crew).ToList();
        return new(crew.Sum(c => c.Hours), duration, v.Settings.ShiftHours > 0 ? (int)Math.Ceiling(duration / v.Settings.ShiftHours) : 0, crew.Sum(c => Money.Round(c.Hours * c.Rate)), rows.Sum(r => r.LaborHours));
    }

    private static (decimal? Cost, decimal? Sale, string Source, string Supplier) Price(Dictionary<string, PriceSnapshot> prices, string key, decimal? cost, decimal? sale, string source) =>
        prices.TryGetValue(key, out var p) ? (p.Cost, p.Sale ?? sale, p.Source, p.Supplier) : (cost, sale, cost is null && sale is null ? "" : source, "");

    internal static decimal Q(double v) => Math.Round((decimal)v, 2, MidpointRounding.AwayFromZero);
    private static decimal Up(double v) => (decimal)Math.Ceiling(v / Cutting.Step - 1e-7) / 100;
    private static decimal? D(double? v) => v is { } x ? (decimal)x : null;
}
