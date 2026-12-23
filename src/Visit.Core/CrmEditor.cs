using System.Collections.Immutable;

namespace Visit.Core;

/// <summary>Правки CRM. Каждая возвращает новое состояние или DomainException с текстом для пользователя.</summary>
public static class CrmEditor
{
    private static string Name(string text, string what) => text.Trim() is { Length: > 0 } t ? t : throw new DomainException($"{what}: укажите название.");
    private static void Positive(decimal v, string what) { if (v <= 0 || Money.Round(v) != v) throw new DomainException($"{what}: нужна сумма больше нуля с точностью до тиына."); }
    private static T Get<T>(ImmutableDictionary<Guid, T> d, Guid id, string what) => d.TryGetValue(id, out var x) ? x : throw new DomainException($"{what}: запись не найдена. Обновите список.");

    // ---------- Клиенты и объекты ----------

    public static CrmState Put(CrmState s, Client x) => s with { Clients = s.Clients.SetItem(x.Id, x with { Name = Name(x.Name, "Клиент") }) };
    public static CrmState Put(CrmState s, Contact x) { Get(s.Clients, x.ClientId, "Клиент"); return s with { Contacts = s.Contacts.SetItem(x.Id, x with { Name = Name(x.Name, "Контакт") }) }; }
    public static CrmState Put(CrmState s, Talk x)
    {
        Get(s.Clients, x.ClientId, "Клиент");
        if (x.SiteId is { } site && Get(s.Sites, site, "Объект").ClientId != x.ClientId) throw new DomainException("Объект принадлежит другому клиенту.");
        return x.Text.Trim().Length == 0 ? throw new DomainException("Опишите обращение.") : s with { Talks = s.Talks.SetItem(x.Id, x) };
    }

    public static CrmState Put(CrmState s, Site x)
    {
        Get(s.Clients, x.ClientId, "Клиент");
        if (x.UtcOffset is < -12 or > 14 || x.UtcOffset * 4 % 1 != 0) throw new DomainException("Часовой пояс — от −12 до +14 часов с шагом 15 минут, например 5.");
        if (s.Sites.TryGetValue(x.Id, out var old) && old.ClientId != x.ClientId) throw new DomainException("Объект нельзя передать другому клиенту: с ним связаны договоры и платежи.");
        return s with { Sites = s.Sites.SetItem(x.Id, x with { Name = Name(x.Name, "Объект") }) };
    }

    public static CrmState Put(CrmState s, SiteFile x) { Get(s.Sites, x.SiteId, "Объект"); return s with { Files = s.Files.SetItem(x.Id, x) }; }

    /// <summary>Удаляет объект без договоров и работ. Деньги и сдачи из истории не исчезают.</summary>
    public static CrmState RemoveSite(CrmState s, Guid id)
    {
        if (s.Contracts.Values.Any(c => c.SiteId == id)) throw new DomainException("У объекта есть договор. Поставьте статус «Закрыт»: история и суммы сохранятся.");
        if (s.Assignments.Values.Any(a => a.SiteId == id) || s.Visits.Values.Any(a => a.SiteId == id)) throw new DomainException("У объекта есть работы или выезды. Поставьте статус «Закрыт».");
        return s with
        {
            Sites = s.Sites.Remove(id), Projects = Drop(s.Projects, x => x.SiteId == id), Files = Drop(s.Files, x => x.SiteId == id), Talks = s.Talks.SetItems(s.Talks.Values.Where(t => t.SiteId == id).Select(t => KeyValuePair.Create(t.Id, t with { SiteId = null }))),
            Reminders = Drop(s.Reminders, x => x.SiteId == id), Units = Drop(s.Units, x => x.SiteId == id), Plans = Drop(s.Plans, x => x.SiteId == id),
        };
    }

    public static CrmState RemoveClient(CrmState s, Guid id) => s.Sites.Values.Any(x => x.ClientId == id) ? throw new DomainException("Сначала удалите объекты клиента.")
        : s with { Clients = s.Clients.Remove(id), Contacts = Drop(s.Contacts, x => x.ClientId == id), Talks = Drop(s.Talks, x => x.ClientId == id) };

    private static ImmutableDictionary<Guid, T> Drop<T>(ImmutableDictionary<Guid, T> d, Func<T, bool> which) where T : IEntity => d.RemoveRange(d.Values.Where(which).Select(x => x.Id));

    // ---------- Проекты ----------

    /// <summary>Снимок утверждённой редакции проекта: суммы, график и плановые затраты (27.5).</summary>
    public static OfferVersion Snapshot(ApprovedEstimate r)
    {
        var f = r.Result.Finance;
        // Непредвиденные расходы и аренда относятся к прочим; транспорт узнаётся по названию затраты.
        static bool Transport(ExtraCost x) => new[] { "трансп", "достав", "проезд" }.Any(t => x.Name.Contains(t, StringComparison.CurrentCultureIgnoreCase));
        decimal transport = Math.Min(f.Extras, r.Result.Extras.Where(Transport).Sum(x => Money.Round(x.Quantity * (x.Cost ?? 0))));
        ImmutableArray<PlanCost> plan = [new(CostKind.Equipment, f.EquipmentCost), new(CostKind.Materials, f.MaterialCost), new(CostKind.Salary, f.Salary), new(CostKind.Transport, transport), new(CostKind.Other, f.Extras - transport + f.Contingency)];
        var x = r.Result.Settings;
        string tax = x.Tax == TaxMode.None ? $"без {x.TaxName}" : $"{x.TaxName} {x.TaxRate:0.##} %{(x.Tax == TaxMode.Inside ? " включён" : " сверху")}";
        return new(r.Id, r.Number, r.Result.Name, r.ApprovedAt, r.Final, f.Total, f.Revenue, tax, x.Payments, plan, r.Fingerprint);
    }

    /// <summary>Связывает проект с объектом. Повторное связывание по тому же идентификатору обновляет запись, а не создаёт вторую.</summary>
    public static CrmState LinkProject(CrmState s, Guid site, ProjectState p, string path, DateTimeOffset now)
    {
        Get(s.Sites, site, "Объект");
        var old = s.Projects.GetValueOrDefault(p.Id);
        if (old is not null && old.SiteId != site) throw new DomainException($"Проект уже связан с объектом «{s.SiteTitle(old.SiteId)}». Сначала снимите ту связь.");
        // Утверждённые редакции не исчезают из истории, даже если открыта старая копия файла.
        var offers = (old?.Offers ?? []).Concat(p.Revisions.Values.Select(Snapshot)).GroupBy(o => o.Id).Select(g => g.First()).OrderBy(o => o.Number).ToImmutableArray();
        return s with { Projects = s.Projects.SetItem(p.Id, new(p.Id, site, p.Name, path, old?.LinkedAt ?? now) { Offers = offers }) };
    }

    public static CrmState UnlinkProject(CrmState s, Guid project) => s.Contracts.Values.Any(c => c.ProjectId == project) ? throw new DomainException("По проекту заключён договор. Связь сохраняется.") : s with { Projects = s.Projects.Remove(project) };

    // ---------- Договор ----------

    /// <summary>Делит сумму по процентам графика; последний этап забирает остаток округления.</summary>
    public static ImmutableArray<ContractStage> Split(decimal total, IReadOnlyList<PaymentPart> parts)
    {
        if (parts.Count == 0) return [new(Guid.NewGuid(), "Оплата по договору", total, null)];
        var list = ImmutableArray.CreateBuilder<ContractStage>();
        for (int i = 0; i < parts.Count; i++) list.Add(new(Guid.NewGuid(), parts[i].Name, i == parts.Count - 1 ? total - list.Sum(x => x.Amount) : Money.Round(total * parts[i].Percent / 100), null));
        return list.ToImmutable();
    }

    /// <summary>Договор по утверждённой редакции КП. Суммы копируются: дальнейшие правки проекта их не меняют.</summary>
    public static (CrmState State, Guid Id) CreateContract(CrmState s, Guid project, Guid offer, string number, DateOnly date)
    {
        var link = Get(s.Projects, project, "Проект");
        var o = link.Offers.FirstOrDefault(x => x.Id == offer) ?? throw new DomainException("Договор заключается по утверждённой редакции КП. Утвердите вариант и обновите связь с проектом.");
        if (s.Contracts.Values.FirstOrDefault(x => x.Offer?.Id == offer) is { } same) throw new DomainException($"По этой редакции уже заключён {same.Title}. Вторая запись удвоила бы долг и прибыль.");
        var c = new Contract(Guid.NewGuid(), link.SiteId, number.Trim(), date, o.Total, o.Net, o.TaxText, Split(o.Total, o.Payments)) { ProjectId = project, Offer = o, Plan = o.Plan };
        return (PutContract(s, c), c.Id);
    }

    /// <summary>Сохраняет договор. Сумма этапов обязана совпасть с суммой договора.</summary>
    public static CrmState PutContract(CrmState s, Contract c)
    {
        Get(s.Sites, c.SiteId, "Объект");
        Positive(c.Total, "Сумма договора");
        if (c.Net <= 0 || c.Net > c.Total) throw new DomainException("Сумма без налога должна быть больше нуля и не больше суммы договора.");
        if (c.Stages.IsEmpty) throw new DomainException("Нужен хотя бы один этап оплаты.");
        foreach (var x in c.Stages) { Name(x.Name, "Этап"); Positive(x.Amount, $"Этап «{x.Name}»"); }
        if (c.Stages.Select(x => x.Id).Distinct().Count() != c.Stages.Length) throw new DomainException("Этапы договора повторяются.");
        decimal sum = c.Stages.Sum(x => x.Amount);
        if (sum != c.Total) throw new DomainException($"Этапы составляют {Money.Show(sum)}, а договор — {Money.Show(c.Total)}. Разница {Money.Show(sum - c.Total)}.");
        if (c.Plan.Any(x => x.Amount < 0)) throw new DomainException("Плановые затраты не могут быть отрицательными.");
        if (s.Contracts.TryGetValue(c.Id, out var old))
        {
            if (old.SiteId != c.SiteId || old.ProjectId != c.ProjectId || old.Offer?.Id != c.Offer?.Id) throw new DomainException("Объект и редакция КП договора не меняются. Создайте новый договор.");
            var kept = c.Stages.Select(x => x.Id).ToHashSet();
            var used = s.Movements.Values.Where(m => m.ContractId == c.Id).SelectMany(m => m.Parts.Select(p => p.StageId)).Concat(s.Acceptances.Values.Where(a => a.ContractId == c.Id).Select(a => a.StageId).OfType<Guid>());
            if (used.Any(id => !kept.Contains(id))) throw new DomainException("На удаляемый этап записаны платежи или сдача. Сначала перенесите их.");
            if (s.Acceptances.Values.Where(a => a.ContractId == c.Id).Sum(a => a.Amount) is var done && done > c.Net) throw new DomainException($"Уже принято работ на {Money.Show(done)}: сумма без налога не может быть меньше.");
            bool changed = old.Total != c.Total || old.Net != c.Net || !old.Stages.SequenceEqual(c.Stages);
            c = c with { Version = changed ? old.Version + 1 : old.Version };
        }
        return s with { Contracts = s.Contracts.SetItem(c.Id, c) };
    }

    public static CrmState RemoveContract(CrmState s, Guid id) => s.Movements.Values.Any(m => m.ContractId == id) || s.Acceptances.Values.Any(a => a.ContractId == id) || s.Costs.Values.Any(c => c.ContractId == id)
        ? throw new DomainException("По договору есть платежи, сдача или затраты. Удалить его нельзя.") : s with { Contracts = s.Contracts.Remove(id) };

    // ---------- Деньги ----------

    /// <summary>Платёж или возврат. Каждая сумма привязана к этапам явно (Р12); излишек остаётся на выбранном этапе и показывается отдельно.</summary>
    public static CrmState PutMovement(CrmState s, Movement m)
    {
        var c = Get(s.Contracts, m.ContractId, "Договор");
        Positive(m.Amount, m.Kind == MovementKind.Payment ? "Платёж" : "Возврат");
        if (m.Parts.IsEmpty || m.Parts.Any(p => p.Amount <= 0) || m.Parts.Select(p => p.StageId).Distinct().Count() != m.Parts.Length) throw new DomainException("Распределите сумму по этапам: у каждого этапа одна положительная часть.");
        if (m.Parts.Any(p => c.Stages.All(x => x.Id != p.StageId))) throw new DomainException("Этап принадлежит другому договору.");
        if (m.Parts.Sum(p => p.Amount) is var sum && sum != m.Amount) throw new DomainException($"По этапам распределено {Money.Show(sum)} из {Money.Show(m.Amount)}.");
        if (m.Document.Trim().Length > 0 && s.Movements.Values.FirstOrDefault(x => x.Id != m.Id && x.ContractId == m.ContractId && x.Kind == m.Kind && x.Date == m.Date && x.Amount == m.Amount && x.Document.Trim().Equals(m.Document.Trim(), StringComparison.CurrentCultureIgnoreCase)) is not null)
            throw new DomainException($"Документ «{m.Document}» на ту же сумму и дату уже записан.");
        var next = s with { Movements = s.Movements.SetItem(m.Id, m) };
        NoNegative(next, c);
        return next;
    }

    public static CrmState RemoveMovement(CrmState s, Guid id)
    {
        var m = Get(s.Movements, id, "Платёж");
        var next = s with { Movements = s.Movements.Remove(id) };
        NoNegative(next, s.Contracts[m.ContractId]);
        return next;
    }

    /// <summary>По каждому этапу на любую дату вернули не больше, чем получили.</summary>
    private static void NoNegative(CrmState s, Contract c)
    {
        foreach (var x in c.Stages)
        {
            decimal net = 0;
            foreach (var day in s.Movements.Values.Where(m => m.ContractId == c.Id).SelectMany(m => m.Parts.Where(p => p.StageId == x.Id).Select(p => (m.Date, Sum: m.Kind == MovementKind.Payment ? p.Amount : -p.Amount))).GroupBy(p => p.Date).OrderBy(g => g.Key))
                if ((net += day.Sum(p => p.Sum)) < 0) throw new DomainException($"Этап «{x.Name}»: на {day.Key:dd.MM.yyyy} возвращено на {Money.Show(-net)} больше, чем получено.");
        }
    }

    // ---------- Сдача и затраты ----------

    public static CrmState PutAcceptance(CrmState s, Acceptance a)
    {
        var c = Get(s.Contracts, a.ContractId, "Договор");
        Positive(a.Amount, "Стоимость принятых работ");
        if (a.StageId is { } id && c.Stages.All(x => x.Id != id)) throw new DomainException("Этап принадлежит другому договору.");
        decimal other = s.Acceptances.Values.Where(x => x.ContractId == c.Id && x.Id != a.Id).Sum(x => x.Amount);
        // Повторное признание выручки невозможно: принять можно только остаток договора.
        if (other + a.Amount > c.Net) throw new DomainException($"Договор без налога {Money.Show(c.Net)}, уже принято {Money.Show(other)}. Можно принять ещё {Money.Show(c.Net - other)}.");
        return s with { Acceptances = s.Acceptances.SetItem(a.Id, a) };
    }

    /// <summary>Удаляет ошибочную сдачу. Её затраты возвращаются в непринятые.</summary>
    public static CrmState RemoveAcceptance(CrmState s, Guid id) => s with
    {
        Acceptances = s.Acceptances.Remove(id), Costs = s.Costs.SetItems(s.Costs.Values.Where(c => c.Shares.Any(x => x.AcceptanceId == id)).Select(c => KeyValuePair.Create(c.Id, c with { Shares = c.Shares.RemoveAll(x => x.AcceptanceId == id) }))),
    };

    /// <summary>Затрата учитывается один раз: доли по сдачам не превышают её сумму, повтор документа отклоняется.</summary>
    public static CrmState PutCost(CrmState s, CostEntry x)
    {
        var c = Get(s.Contracts, x.ContractId, "Договор");
        x = x with { Name = Name(x.Name, "Затрата") };
        Positive(x.Amount, x.Name);
        if (x.Shares.Any(p => p.Amount <= 0) || x.Shares.Select(p => p.AcceptanceId).Distinct().Count() != x.Shares.Length) throw new DomainException("Доли затраты должны быть положительными, по одной на каждую сдачу.");
        if (x.Shares.Any(p => !s.Acceptances.TryGetValue(p.AcceptanceId, out var a) || a.ContractId != c.Id)) throw new DomainException("Сдача принадлежит другому договору.");
        if (x.Open < 0) throw new DomainException($"По сдачам распределено больше, чем потрачено: {Money.Show(x.Amount - x.Open)} из {Money.Show(x.Amount)}.");
        if (x.Document.Trim().Length > 0 && s.Costs.Values.FirstOrDefault(y => y.Id != x.Id && y.Kind == x.Kind && y.Date == x.Date && y.Amount == x.Amount && y.Document.Trim().Equals(x.Document.Trim(), StringComparison.CurrentCultureIgnoreCase)) is { } same)
            throw new DomainException($"Документ «{x.Document}» на ту же сумму уже записан: «{same.Name}», {s.SiteTitle(s.Contracts[same.ContractId].SiteId)}.");
        return s with { Costs = s.Costs.SetItem(x.Id, x) };
    }

    public static CrmState RemoveCost(CrmState s, Guid id) => s with { Costs = s.Costs.Remove(id) };

    /// <summary>Относит к сдаче всё, что ещё не отнесено: удобно при полной сдаче.</summary>
    public static CrmState TakeOpenCosts(CrmState s, Guid acceptance)
    {
        var a = Get(s.Acceptances, acceptance, "Сдача");
        foreach (var x in s.Costs.Values.Where(x => x.ContractId == a.ContractId && x.Open > 0 && x.Date <= a.Date).ToList())
        {
            decimal had = x.Shares.FirstOrDefault(p => p.AcceptanceId == acceptance).Amount;
            s = s with { Costs = s.Costs.SetItem(x.Id, x with { Shares = [.. x.Shares.Where(p => p.AcceptanceId != acceptance), new(acceptance, had + x.Open)] }) };
        }
        return s;
    }

    // ---------- Календарь и обслуживание ----------

    public static CrmState Put(CrmState s, Worker x) => s with { Workers = s.Workers.SetItem(x.Id, x with { Name = Name(x.Name, "Монтажник") }) };
    public static CrmState RemoveWorker(CrmState s, Guid id) => s.Assignments.Values.Any(a => a.WorkerId == id) || s.Visits.Values.Any(v => v.WorkerId == id) ? throw new DomainException("За монтажником записаны работы. Отметьте его как неработающего.") : s with { Workers = s.Workers.Remove(id) };

    public static CrmState Put(CrmState s, Assignment x)
    {
        Get(s.Sites, x.SiteId, "Объект"); Get(s.Workers, x.WorkerId, "Монтажник");
        if (x.End <= x.Start) throw new DomainException("Работа должна заканчиваться позже, чем начинается.");
        return s with { Assignments = s.Assignments.SetItem(x.Id, x with { Stage = Name(x.Stage, "Работа") }) };
    }

    public static CrmState Put(CrmState s, Reminder x)
    {
        if (x.SiteId is { } id) Get(s.Sites, id, "Объект");
        return x.Text.Trim().Length == 0 ? throw new DomainException("Введите текст напоминания.") : s with { Reminders = s.Reminders.SetItem(x.Id, x) };
    }

    public static CrmState Put(CrmState s, InstalledUnit x)
    {
        Get(s.Sites, x.SiteId, "Объект");
        if (x.WarrantyMonths is < 0 or > 600) throw new DomainException("Срок гарантии — от 0 до 600 месяцев.");
        return s with { Units = s.Units.SetItem(x.Id, x with { Name = Name(x.Name, "Оборудование") }) };
    }

    /// <summary>Переносит оборудование проекта, установка которого подтверждена. Уже перенесённые устройства обновляются без повторов.</summary>
    public static (CrmState State, int Count) TakeUnits(CrmState s, Guid site, ProjectState project, DateOnly? warrantyFrom, int months)
    {
        if (s.Projects.GetValueOrDefault(project.Id)?.SiteId != site) throw new DomainException("Открытый проект не связан с этим объектом.");
        int count = 0;
        foreach (var x in AsBuilt.Devices(project).Where(x => x.Fact is { Installed: true }))
        {
            var old = s.Units.Values.FirstOrDefault(u => u.DeviceId == x.Device.Id);
            // Проектная модель не выдаётся за установленную: без подтверждения поле остаётся пустым.
            s = Put(s, new InstalledUnit(old?.Id ?? Guid.NewGuid(), site, x.Device.Name, x.Fact!.Model, x.Fact.Serial, x.Fact.Date, warrantyFrom ?? old?.WarrantyFrom, warrantyFrom is null && old is not null ? old.WarrantyMonths : months, x.Device.Id));
            count++;
        }
        return count == 0 ? throw new DomainException("В проекте нет оборудования с подтверждённой установкой. Введите фактические данные монтажа.") : (s, count);
    }

    public static CrmState Put(CrmState s, ServicePlan x)
    {
        Get(s.Sites, x.SiteId, "Объект");
        if (x.EveryMonths is < 1 or > 120) throw new DomainException("Период обслуживания — от 1 до 120 месяцев.");
        return s with { Plans = s.Plans.SetItem(x.Id, x with { Name = Name(x.Name, "План обслуживания") }) };
    }

    public static CrmState Put(CrmState s, ServiceVisit x)
    {
        Get(s.Sites, x.SiteId, "Объект");
        if (x.PlanId is { } p && Get(s.Plans, p, "План обслуживания").SiteId != x.SiteId) throw new DomainException("План обслуживания относится к другому объекту.");
        if (x.WorkerId is { } w) Get(s.Workers, w, "Монтажник");
        return x.Reason.Trim().Length == 0 ? throw new DomainException("Укажите причину выезда.") : s with { Visits = s.Visits.SetItem(x.Id, x) };
    }

    // ---------- Целостность ----------

    /// <summary>Проверяет ссылки и суммы. Пусто — нарушений нет.</summary>
    public static IReadOnlyList<string> Check(CrmState s)
    {
        var e = new List<string>();
        void Ref<T, U>(IEnumerable<T> from, Func<T, Guid?> key, ImmutableDictionary<Guid, U> to, string what) { foreach (var x in from) if (key(x) is { } k && !to.ContainsKey(k)) e.Add($"{what}: нет записи {k}"); }
        Ref(s.Contacts.Values, x => x.ClientId, s.Clients, "контакт без клиента");
        Ref(s.Sites.Values, x => x.ClientId, s.Clients, "объект без клиента");
        Ref(s.Talks.Values, x => x.ClientId, s.Clients, "обращение без клиента");
        Ref(s.Talks.Values, x => x.SiteId, s.Sites, "обращение без объекта");
        Ref(s.Files.Values, x => x.SiteId, s.Sites, "файл без объекта");
        Ref(s.Projects.Values, x => x.SiteId, s.Sites, "проект без объекта");
        Ref(s.Contracts.Values, x => x.SiteId, s.Sites, "договор без объекта");
        Ref(s.Contracts.Values, x => x.ProjectId, s.Projects, "договор без проекта");
        Ref(s.Movements.Values, x => x.ContractId, s.Contracts, "платёж без договора");
        Ref(s.Acceptances.Values, x => x.ContractId, s.Contracts, "сдача без договора");
        Ref(s.Costs.Values, x => x.ContractId, s.Contracts, "затрата без договора");
        Ref(s.Assignments.Values, x => x.SiteId, s.Sites, "работа без объекта");
        Ref(s.Assignments.Values, x => x.WorkerId, s.Workers, "работа без монтажника");
        Ref(s.Reminders.Values, x => x.SiteId, s.Sites, "напоминание без объекта");
        Ref(s.Units.Values, x => x.SiteId, s.Sites, "оборудование без объекта");
        Ref(s.Plans.Values, x => x.SiteId, s.Sites, "план обслуживания без объекта");
        Ref(s.Visits.Values, x => x.SiteId, s.Sites, "выезд без объекта");
        Ref(s.Visits.Values, x => x.PlanId, s.Plans, "выезд без плана");
        Ref(s.Visits.Values, x => x.WorkerId, s.Workers, "выезд без монтажника");
        if (e.Count > 0) return e;
        foreach (var c in s.Contracts.Values)
        {
            var stages = c.Stages.Select(x => x.Id).ToHashSet();
            if (c.Stages.Sum(x => x.Amount) != c.Total) e.Add($"{c.Title}: этапы не равны сумме договора");
            if (s.Movements.Values.Where(m => m.ContractId == c.Id).Any(m => m.Parts.Sum(p => p.Amount) != m.Amount || m.Parts.Any(p => !stages.Contains(p.StageId)))) e.Add($"{c.Title}: платёж распределён неверно");
            var done = s.Acceptances.Values.Where(a => a.ContractId == c.Id).ToList();
            if (done.Sum(a => a.Amount) > c.Net) e.Add($"{c.Title}: принято больше суммы договора");
            if (s.Costs.Values.Where(x => x.ContractId == c.Id).Any(x => x.Open < 0 || x.Shares.Any(p => done.All(a => a.Id != p.AcceptanceId)))) e.Add($"{c.Title}: затрата распределена неверно");
        }
        return e;
    }
}
