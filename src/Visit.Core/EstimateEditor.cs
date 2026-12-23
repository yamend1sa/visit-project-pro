using System.Collections.Immutable;

namespace Visit.Core;

/// <summary>Утверждённая редакция: полный расчёт, условия и реквизиты на момент утверждения.</summary>
/// <param name="Final">Политика выпуска разрешила окончательные документы.</param>
/// <param name="Blocks">Почему разрешён только черновик.</param>
/// <param name="Fingerprint">Отпечаток проекта, по которому она рассчитана.</param>
/// <param name="Source">Вариант, из которого получена редакция: по нему можно открыть новую рабочую.</param>
public sealed record ApprovedEstimate(Guid Id, int Number, Guid VariantId, DateTimeOffset ApprovedAt, EstimateResult Result, Proposal Proposal, bool Final, ImmutableArray<string> Blocks, string Fingerprint, EstimateVariant Source) : IEntity
{
    public string Title => $"Редакция {Number}, «{Result.Name}» от {ApprovedAt.LocalDateTime:dd.MM.yyyy HH:mm}";
}

public sealed record EstimateChange(string System, string Name, string Unit, decimal? QuantityBefore, decimal? QuantityAfter, decimal? PriceBefore, decimal? PriceAfter, decimal? AmountBefore, decimal? AmountAfter)
{
    public decimal Delta => (AmountAfter ?? 0) - (AmountBefore ?? 0);
}

/// <summary>Правки сметы. Каждая возвращает новое состояние проекта.</summary>
public static class EstimateEditor
{
    public static readonly string[] Usual = ["Эконом", "Стандарт", "Премиум"];

    private static ProjectState Set(ProjectState s, EstimateVariant v) => s with { Estimates = s.Estimates.SetItem(v.Id, v) };
    private static ProjectState Change(ProjectState s, Guid id, Func<EstimateVariant, EstimateVariant> f) => Set(s, f(s.Estimates[id]));

    public static (ProjectState State, Guid Id) Create(ProjectState s, string name, EstimateVariant template)
    {
        name = name.Trim();
        if (name.Length == 0) throw new DomainException("Укажите название варианта.");
        if (s.Estimates.Values.Any(v => string.Equals(v.Name, name, StringComparison.CurrentCultureIgnoreCase))) throw new DomainException($"Вариант «{name}» уже есть.");
        var v = template with { Id = Guid.NewGuid(), Name = name, Order = s.Estimates.Values.Select(x => x.Order).DefaultIfEmpty().Max() + 1 };
        return (Set(s with { Proposal = s.Proposal ?? Proposal.Empty }, v), v.Id);
    }

    public static ProjectState Rename(ProjectState s, Guid id, string name)
    {
        name = name.Trim();
        if (name.Length == 0 || s.Estimates.Values.Any(v => v.Id != id && string.Equals(v.Name, name, StringComparison.CurrentCultureIgnoreCase))) throw new DomainException("Название варианта пустое или повторяется.");
        return Change(s, id, v => v with { Name = name });
    }

    public static ProjectState Update(ProjectState s, Guid id, Func<EstimateVariant, EstimateVariant> f) => Change(s, id, f);

    /// <summary>Меняет правку строки; пустая правка убирается, и действует расчёт.</summary>
    public static ProjectState SetEdit(ProjectState s, Guid id, string key, Func<RowEdit, RowEdit> f) => Change(s, id, v =>
    {
        var old = v.Edits.FirstOrDefault(e => e.Key == key);
        var next = f(old ?? new(key));
        if (next is { Quantity: < 0 } or { Price: < 0 } or { Cost: < 0 }) throw new DomainException("Количество и цена не могут быть отрицательными.");
        if (next.Discount is < 0 or > 100 || next.Markup < -100) throw new DomainException("Скидка — от 0 до 100 %, наценка — не меньше −100 %.");
        var rest = old is null ? v.Edits : v.Edits.Remove(old);
        return v with { Edits = next == new RowEdit(key) ? rest : rest.Add(next) };
    });

    /// <summary>Удаляет строку: ручную и прочую затрату — совсем, расчётную — с пометкой, чтобы проверка видела пропуск.</summary>
    public static ProjectState RemoveRow(ProjectState s, Guid id, string key, string note = "")
    {
        if (key.StartsWith("manual|") && Guid.TryParse(key[7..], out var m)) return Change(s, id, v => v with { Manual = v.Manual.RemoveAll(x => x.Id == m), Edits = v.Edits.RemoveAll(e => e.Key == key) });
        if (key.StartsWith("extra|") && Guid.TryParse(key[6..], out var x)) return Change(s, id, v => v with { Extras = v.Extras.RemoveAll(e => e.Id == x), Edits = v.Edits.RemoveAll(e => e.Key == key) });
        return SetEdit(s, id, key, e => e with { Removed = true, Note = note });
    }

    public static ProjectState AddManual(ProjectState s, Guid id, ManualRow row)
    {
        if (row.Name.Trim().Length == 0 || row.Quantity <= 0) throw new DomainException("Укажите название и количество больше нуля.");
        return Change(s, id, v => v with { Manual = v.Manual.Add(row) });
    }

    /// <summary>Замена модели проекта в одном варианте; null возвращает модель проекта.</summary>
    public static ProjectState Substitute(ProjectState s, Guid id, Guid modelId, EquipmentModel? model)
    {
        if (model is not null && s.Models.TryGetValue(modelId, out var old) && old.Type != model.Type) throw new DomainException("Заменить можно только моделью того же типа.");
        return Change(s, id, v => v with { Substitutions = model is null || model.Id == modelId ? v.Substitutions.RemoveAll(x => x.ModelId == modelId) : v.Substitutions.RemoveAll(x => x.ModelId == modelId).Add(new(modelId, model)) });
    }

    /// <summary>Проект с моделями этого варианта: по нему считаются обзор и инженерные проверки варианта.</summary>
    public static ProjectState Applied(ProjectState s, EstimateVariant v) =>
        s with { Models = s.Models.SetItems(v.Substitutions.Where(x => s.Models.ContainsKey(x.ModelId)).Select(x => KeyValuePair.Create(x.ModelId, x.Model with { Id = x.ModelId }))) };

    /// <summary>Отмечает условие на объектах проекта. Другие условия той же группы с них снимаются.</summary>
    /// <param name="keepOthers">Оставить противоречащие отметки: проверка попросит выбрать одну.</param>
    public static ProjectState Mark(ProjectState s, IEnumerable<Guid> elements, WorkCondition condition, bool on, IEnumerable<WorkCondition> all, bool keepOthers = false)
    {
        var group = all.Where(c => c.Group == condition.Group).Select(c => c.Id).ToHashSet();
        var marks = s.Marks;
        foreach (var e in elements)
        {
            marks = marks.RemoveRange(marks.Values.Where(m => m.ElementId == e && (m.ConditionId == condition.Id || on && !keepOthers && group.Contains(m.ConditionId))).Select(m => m.Id));
            if (on) { var m = new ConditionMark(Guid.NewGuid(), e, condition.Id); marks = marks.Add(m.Id, m); }
        }
        return s with { Marks = marks };
    }

    public static ProjectState SetSupply(ProjectState s, string key, double contractor, double customer, string note)
    {
        if (contractor < 0 || customer < 0) throw new DomainException("Количество не может быть отрицательным.");
        var old = s.Supplies.Values.FirstOrDefault(x => x.Key == key);
        if (old is not null) s = s with { Supplies = s.Supplies.Remove(old.Id) };
        if (contractor == 0 && customer == 0) return s;
        var x = new MaterialSupply(old?.Id ?? Guid.NewGuid(), key, contractor, customer, note);
        return s with { Supplies = s.Supplies.Add(x.Id, x) };
    }

    /// <summary>Ставит цену в вариант и в справочник проекта, чтобы её учитывало сравнение трасс и моделей. Остальные варианты сохраняют прежнюю цену.</summary>
    public static ProjectState SetPrice(ProjectState s, Guid id, PriceSnapshot price)
    {
        var (old, sale, source) = Card(s, price.Key);
        foreach (var v in s.Estimates.Values)
        {
            if (v.Id == id) s = Set(s, v with { Prices = v.Prices.RemoveAll(p => p.Key == price.Key).Add(price) });
            else if (old is not null && v.Prices.All(p => p.Key != price.Key)) s = Set(s, v with { Prices = v.Prices.Add(new(price.Key, old, sale, "", "KZT", old, 1, null, null, "", null, source)) });
        }
        if (price.Cost is not { } cost || !Guid.TryParse(price.Key[(price.Key.IndexOf(':') + 1)..], out var item)) return s;
        return price.Key.Split(':')[0] switch
        {
            "model" when s.Models.TryGetValue(item, out var m) => s with { Models = s.Models.SetItem(item, m.With(Param.PurchasePrice, (double)cost, price.Source)) },
            "cable" when s.CableTypes.TryGetValue(item, out var c) => s with { CableTypes = s.CableTypes.SetItem(item, c with { Price = (double)cost }) },
            "tray" when s.TrayTypes.TryGetValue(item, out var t) => s with { TrayTypes = s.TrayTypes.SetItem(item, t with { Price = (double)cost }) },
            _ => s,
        };
    }

    private static (decimal? Cost, decimal? Sale, string Source) Card(ProjectState s, string key)
    {
        if (!Guid.TryParse(key[(key.IndexOf(':') + 1)..], out var id)) return default;
        return key.Split(':')[0] switch
        {
            "model" => ((decimal?)s.Models.GetValueOrDefault(id)?[Param.PurchasePrice], (decimal?)s.Models.GetValueOrDefault(id)?[Param.SalePrice], s.Models.GetValueOrDefault(id)?.SourceOf(Param.PurchasePrice) ?? ""),
            "cable" => ((decimal?)s.CableTypes.GetValueOrDefault(id)?.Price, null, "справочник проекта"),
            "tray" => ((decimal?)s.TrayTypes.GetValueOrDefault(id)?.Price, null, "справочник проекта"),
            _ => default,
        };
    }

    /// <summary>Сохраняет редакцию. Окончательные документы по ней разрешены, только если политика выпуска пройдена на том же состоянии проекта.</summary>
    public static (ProjectState State, ApprovedEstimate Revision) Approve(ProjectState s, Guid id, CheckReport? report, string fingerprint, DateTimeOffset now)
    {
        var v = s.Estimates[id];
        var result = Estimator.Calculate(s, v);
        if (result.Rows.IsEmpty) throw new DomainException("В смете нет строк.");
        var verdict = ReleasePolicy.Evaluate(s, report);
        var r = new ApprovedEstimate(Guid.NewGuid(), s.Revisions.Values.Select(x => x.Number).DefaultIfEmpty().Max() + 1, id, now, result, s.Proposal ?? Proposal.Empty, verdict.Final, [.. verdict.Blocks], fingerprint, v);
        return (s with { Revisions = s.Revisions.Add(r.Id, r) }, r);
    }

    /// <summary>Открывает новую рабочую редакцию из утверждённой. Утверждённая не меняется.</summary>
    public static (ProjectState State, Guid Id) Reopen(ProjectState s, Guid revision)
    {
        var r = s.Revisions[revision];
        string name = $"{r.Result.Name} (из ред. {r.Number})", unique = name;
        for (int n = 2; s.Estimates.Values.Any(v => v.Name == unique); n++) unique = $"{name} {n}";
        return Create(s, unique, r.Source);
    }

    /// <summary>Строки, которые изменились между двумя расчётами.</summary>
    public static IReadOnlyList<EstimateChange> Compare(EstimateResult before, EstimateResult after)
    {
        var a = before.Rows.ToDictionary(r => r.Key);
        var b = after.Rows.ToDictionary(r => r.Key);
        return [.. after.Rows.Concat(before.Rows.Where(r => !b.ContainsKey(r.Key))).Select(r =>
        {
            a.TryGetValue(r.Key, out var x);
            b.TryGetValue(r.Key, out var y);
            return new EstimateChange(r.System, r.Name + (r.Conditions.Length > 0 ? $" ({r.Conditions})" : ""), r.Unit, x?.Quantity, y?.Quantity, x?.Price, y?.Price, x?.Amount, y?.Amount);
        }).Where(c => c.QuantityBefore != c.QuantityAfter || c.PriceBefore != c.PriceAfter || c.AmountBefore != c.AmountAfter)];
    }
}

/// <summary>Начальный прайс работ. Ставок нет: их задаёт пользователь.</summary>
public static class EstimateDefaults
{
    public static EstimateVariant Template()
    {
        const string unset = "ставка не задана", one = "1 — без надбавки, задайте свою";
        int n = 0;
        WorkRate Rate(string name, string unit, WorkBasis b, DeviceType? d = null, string included = "") => new(Guid.NewGuid(), name, unit, b, d, null, null, 0, included, unset, ++n);
        int k = 0;
        WorkCondition Rule(string group, string name, double? from, params WorkBasis[] bases) => new(Guid.NewGuid(), name, group, 1, [.. bases], from, one, ++k);
        WorkBasis[] site = [WorkBasis.CableMeter, WorkBasis.TrayMeter, WorkBasis.Install, WorkBasis.Move, WorkBasis.Dismantle], all = [.. site, WorkBasis.Setup, WorkBasis.WallPass, WorkBasis.SlabPass, WorkBasis.Chase], walls = [WorkBasis.WallPass, WorkBasis.Chase];
        return new(Guid.NewGuid(), "Стандарт", 1)
        {
            // Требование 10.1: начальный график 70/30, дальше его меняет пользователь.
            Settings = new() { Payments = [new("Аванс", 70), new("После сдачи работ", 30)] },
            Rates =
            [
                Rate("Прокладка кабеля", "м", WorkBasis.CableMeter, null, "размотка, укладка, крепление"), Rate("Монтаж лотка", "м", WorkBasis.TrayMeter, null, "крепления и соединения"),
                Rate("Монтаж камеры", "шт", WorkBasis.Install, DeviceType.Camera, "крепление и подключение"), Rate("Монтаж оборудования", "шт", WorkBasis.Install), Rate("Перенос оборудования", "шт", WorkBasis.Move, null, "снятие и установка на новом месте"),
                Rate("Настройка оборудования", "шт", WorkBasis.Setup), Rate("Демонтаж оборудования", "шт", WorkBasis.Dismantle), Rate("Сверление стены", "шт", WorkBasis.WallPass), Rate("Сверление перекрытия", "шт", WorkBasis.SlabPass),
                Rate("Штробление", "м", WorkBasis.Chase), Rate("Пусконаладка системы", "система", WorkBasis.Manual),
            ],
            Conditions =
            [
                Rule("Высота", "Выше 3 м", 3.01, site), Rule("Высота", "Выше 5 м", 5.01, site),
                Rule("Материал стен", "Бетон", null, walls) with { Ask = true }, Rule("Материал стен", "Кирпич", null, walls) with { Ask = true }, Rule("Материал стен", "Гипсокартон", null, walls) with { Ask = true },
                Rule("Место", "Снаружи здания", null, site), Rule("Способ прокладки", "Скрытая прокладка", null, WorkBasis.CableMeter) with { Hidden = true }, Rule("Смена", "Ночная смена", null, all),
            ],
        };
    }
}
