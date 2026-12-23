namespace Visit.Core;

/// <summary>Исходная запись, из которой сложилась сумма.</summary>
public sealed record Source(string Kind, Guid Id, DateOnly Date, string Site, string Title, decimal Amount);

/// <summary>Расчёт одного этапа на дату.</summary>
/// <param name="Expired">Срок истёк: последний день оплаты уже прошёл.</param>
public sealed record StageBalance(ContractStage Stage, decimal Paid, decimal Refunded, bool Expired)
{
    public decimal Net => Paid - Refunded;
    public decimal Remainder => Math.Max(0, Stage.Amount - Net);
    /// <summary>Излишек этапа. До явного распределения он не закрывает другие этапы.</summary>
    public decimal Excess => Math.Max(0, Net - Stage.Amount);
    public decimal Overdue => Expired ? Remainder : 0;
}

/// <summary>Расчёты по договору на дату: движения с более поздней датой не учитываются.</summary>
public sealed record ContractBalance(Contract Contract, DateOnly AsOf, IReadOnlyList<StageBalance> Stages)
{
    public decimal Paid => Stages.Sum(s => s.Paid);
    public decimal Refunded => Stages.Sum(s => s.Refunded);
    public decimal Net => Paid - Refunded;
    public decimal Remainder => Math.Max(0, Contract.Total - Net);
    public decimal Overpayment => Math.Max(0, Net - Contract.Total);
    /// <summary>Излишек на одних этапах при долге на других: его нужно распределить.</summary>
    public decimal Undistributed => Math.Min(Stages.Sum(s => s.Excess), Stages.Sum(s => s.Remainder));
    public decimal Overdue => Stages.Sum(s => s.Overdue);
}

public sealed record CostLine(CostKind Kind, decimal Plan, decimal Fact, decimal Accepted)
{
    public decimal Delta => Fact - Plan;
    /// <summary>Сколько по плану ещё предстоит потратить.</summary>
    public decimal Left => Math.Max(0, Plan - Fact);
}

/// <summary>Прибыль договора на дату на базе без налога.</summary>
/// <param name="Accepted">Стоимость принятых работ и поставок.</param>
/// <param name="AcceptedCost">Затраты, отнесённые к этим сдачам.</param>
/// <param name="OpenCost">Затраты, уже понесённые по непринятым работам.</param>
public sealed record ContractProfit(Contract Contract, DateOnly AsOf, IReadOnlyList<CostLine> Costs, decimal Accepted, decimal AcceptedCost, decimal OpenCost)
{
    public decimal Profit => Accepted - AcceptedCost;
    public decimal OpenRevenue => Contract.Net - Accepted;
    /// <summary>Плановые затраты заданы: без них прогноз не показывается.</summary>
    public bool HasPlan => Contract.Plan.Any(p => p.Amount > 0);
    /// <summary>Прогноз затрат незакрытой части: понесённые и предстоящие. После полной сдачи предстоящих нет.</summary>
    public decimal? ForecastCost => OpenRevenue == 0 ? OpenCost : HasPlan ? OpenCost + Costs.Sum(c => c.Left) : null;
    public decimal? Forecast => OpenRevenue - ForecastCost;
}

/// <summary>Показатели за период и остатки на его конец.</summary>
public sealed record FinanceRow(string Name, decimal Received, decimal Refunded, decimal Accepted, decimal Cost, decimal Remainder, decimal Overpayment, decimal Overdue, IReadOnlyList<Source> Sources)
{
    public decimal Net => Received - Refunded;
    public decimal Profit => Accepted - Cost;
}

public static class CrmFinance
{
    public static ContractBalance Balance(CrmState s, Contract c, DateOnly asOf)
    {
        var parts = s.Movements.Values.Where(m => m.ContractId == c.Id && m.Date <= asOf).SelectMany(m => m.Parts.Select(p => (m.Kind, p.StageId, p.Amount))).ToLookup(p => (p.StageId, p.Kind), p => p.Amount);
        return new(c, asOf, [.. c.Stages.Select(x => new StageBalance(x, parts[(x.Id, MovementKind.Payment)].Sum(), parts[(x.Id, MovementKind.Refund)].Sum(), x.Due is { } d && asOf > d))]);
    }

    public static ContractProfit Profit(CrmState s, Contract c, DateOnly asOf)
    {
        var accepted = s.Acceptances.Values.Where(a => a.ContractId == c.Id && a.Date <= asOf).ToDictionary(a => a.Id);
        var costs = s.Costs.Values.Where(x => x.ContractId == c.Id && x.Date <= asOf).ToList();
        decimal Taken(CostEntry x) => x.Shares.Where(p => accepted.ContainsKey(p.AcceptanceId)).Sum(p => p.Amount);
        var lines = Enum.GetValues<CostKind>().Select(k => new CostLine(k, c.Plan.Where(p => p.Kind == k).Sum(p => p.Amount), costs.Where(x => x.Kind == k).Sum(x => x.Amount), costs.Where(x => x.Kind == k).Sum(Taken))).ToList();
        decimal taken = lines.Sum(l => l.Accepted);
        return new(c, asOf, lines, accepted.Values.Sum(a => a.Amount), taken, lines.Sum(l => l.Fact) - taken);
    }

    /// <summary>Сдача признаёт затраты в свой день, но не раньше дня самой затраты.</summary>
    private static DateOnly CostDay(CostEntry x, Acceptance a) => x.Date > a.Date ? x.Date : a.Date;

    /// <summary>Свод по договорам за период. Остатки, переплата и просрочка — на конец периода.</summary>
    /// <param name="asOf">Дата остатков; обычно конец периода либо сегодня, если период не закончился.</param>
    public static FinanceRow Row(CrmState s, string name, IEnumerable<Contract> contracts, DateOnly from, DateOnly to, DateOnly asOf)
    {
        var src = new List<Source>();
        decimal remainder = 0, over = 0, overdue = 0;
        bool In(DateOnly d) => d >= from && d <= to;
        foreach (var c in contracts)
        {
            string site = s.SiteTitle(c.SiteId);
            foreach (var m in s.Movements.Values.Where(m => m.ContractId == c.Id && In(m.Date)))
                src.Add(new(m.Kind == MovementKind.Payment ? "Оплата" : "Возврат", m.Id, m.Date, site, $"{c.Title}{(m.Document.Length > 0 ? $", {m.Document}" : "")}", m.Amount));
            foreach (var a in s.Acceptances.Values.Where(a => a.ContractId == c.Id && In(a.Date))) src.Add(new("Сдача", a.Id, a.Date, site, $"{c.Title}{(a.Document.Length > 0 ? $", {a.Document}" : "")}", a.Amount));
            foreach (var x in s.Costs.Values.Where(x => x.ContractId == c.Id))
                foreach (var p in x.Shares) if (s.Acceptances[p.AcceptanceId] is var a && CostDay(x, a) is var day && In(day)) src.Add(new("Затрата", x.Id, day, site, $"{CostEntry.KindName(x.Kind)}: {x.Name}", p.Amount));
            if (c.Date > asOf) continue;
            var b = Balance(s, c, asOf);
            (remainder, over, overdue) = (remainder + b.Remainder, over + b.Overpayment, overdue + b.Overdue);
            foreach (var x in b.Stages.Where(x => x.Remainder > 0)) src.Add(new(x.Overdue > 0 ? "Просрочка" : "Остаток", x.Stage.Id, x.Stage.Due ?? asOf, site, $"{c.Title}, «{x.Stage.Name}»", x.Remainder));
            if (b.Overpayment > 0) src.Add(new("Переплата", c.Id, asOf, site, c.Title, b.Overpayment));
        }
        decimal Sum(string kind) => src.Where(x => x.Kind == kind).Sum(x => x.Amount);
        return new(name, Sum("Оплата"), Sum("Возврат"), Sum("Сдача"), Sum("Затрата"), remainder, over, overdue, [.. src.OrderBy(x => x.Date).ThenBy(x => x.Kind)]);
    }

    /// <summary>Строки по объектам и итог. Долг одного объекта платежами другого не уменьшается.</summary>
    /// <param name="client">Только этот клиент; null — все.</param>
    public static (IReadOnlyList<FinanceRow> Rows, FinanceRow Total) BySite(CrmState s, Guid? client, DateOnly from, DateOnly to, DateOnly asOf)
    {
        var sites = s.Sites.Values.Where(x => client is null || x.ClientId == client).OrderBy(x => s.Clients[x.ClientId].Name, StringComparer.CurrentCulture).ThenBy(x => x.Name, StringComparer.CurrentCulture).ToList();
        return ([.. sites.Select(x => Row(s, s.SiteTitle(x.Id), s.ContractsOf(x.Id), from, to, asOf))], Row(s, "Итого", sites.SelectMany(x => s.ContractsOf(x.Id)), from, to, asOf));
    }

    public static (IReadOnlyList<FinanceRow> Rows, FinanceRow Total) ByClient(CrmState s, DateOnly from, DateOnly to, DateOnly asOf) =>
        ([.. s.Clients.Values.OrderBy(c => c.Name, StringComparer.CurrentCulture).Select(c => BySite(s, c.Id, from, to, asOf).Total with { Name = c.Name })], Row(s, "Итого", s.Contracts.Values, from, to, asOf));

    /// <summary>Месяцы или годы, в которых есть записи. Остатки каждой строки — на конец её периода, но не позже сегодняшнего дня.</summary>
    public static IReadOnlyList<FinanceRow> ByPeriod(CrmState s, IReadOnlyList<Contract> contracts, bool years, DateOnly today)
    {
        var ids = contracts.Select(c => c.Id).ToHashSet();
        var days = contracts.Select(c => c.Date).Concat(s.Movements.Values.Where(m => ids.Contains(m.ContractId)).Select(m => m.Date)).Concat(s.Acceptances.Values.Where(a => ids.Contains(a.ContractId)).Select(a => a.Date))
            .Concat(s.Costs.Values.Where(x => ids.Contains(x.ContractId)).SelectMany(x => x.Shares.Select(p => CostDay(x, s.Acceptances[p.AcceptanceId])))).ToList();
        if (days.Count == 0) return [];
        DateOnly Start(DateOnly d) => new(d.Year, years ? 1 : d.Month, 1);
        var rows = new List<FinanceRow>();
        for (var at = Start(days.Min()); at <= days.Max(); at = years ? at.AddYears(1) : at.AddMonths(1))
        {
            var end = (years ? at.AddYears(1) : at.AddMonths(1)).AddDays(-1);
            rows.Add(Row(s, years ? $"{at.Year}" : at.ToString("MMMM yyyy"), contracts, at, end, end > today && at <= today ? today : end));
        }
        return rows;
    }
}

/// <summary>Один монтажник в двух местах сразу.</summary>
public sealed record WorkOverlap(Assignment A, Assignment B, DateTimeOffset From, DateTimeOffset To);

public enum AgendaKind { Work, Payment, Reminder, Service, Warranty }
/// <param name="Late">Срок уже прошёл.</param>
public sealed record AgendaItem(AgendaKind Kind, Guid Id, Guid? SiteId, DateOnly Day, string Time, string Text, bool Late);

public static class CrmCalendar
{
    public static IReadOnlyList<WorkOverlap> Overlaps(CrmState s)
    {
        var list = new List<WorkOverlap>();
        foreach (var g in s.Assignments.Values.GroupBy(a => a.WorkerId))
        {
            var a = g.OrderBy(x => x.Start).ThenBy(x => x.End).ToList();
            for (int i = 0; i < a.Count; i++)
                for (int j = i + 1; j < a.Count && a[j].Start < a[i].End; j++) list.Add(new(a[i], a[j], a[j].Start, a[i].End < a[j].End ? a[i].End : a[j].End));
        }
        return [.. list.OrderBy(x => x.From)];
    }

    /// <summary>Трудозатраты всех исполнителей и время, в течение которого шла хотя бы одна работа.</summary>
    public static (decimal ManHours, decimal Duration) Labor(IEnumerable<Assignment> works)
    {
        decimal hours = 0;
        var busy = TimeSpan.Zero;
        DateTimeOffset? end = null;
        foreach (var w in works.OrderBy(w => w.Start))
        {
            hours += w.Hours;
            var from = end is { } e && e > w.Start ? e : w.Start;
            if (w.End > from) busy += w.End - from;
            if (end is null || w.End > end) end = w.End;
        }
        return (hours, (decimal)busy.TotalHours);
    }

    /// <summary>Невыполненные напоминания, срок которых наступил, в том числе пока программа была закрыта.</summary>
    public static IReadOnlyList<Reminder> Missed(CrmState s, DateTimeOffset now) => [.. s.Reminders.Values.Where(r => r.DoneAt is null && r.At <= now).OrderBy(r => r.At)];

    /// <summary>Срок следующего обслуживания.</summary>
    public static DateOnly Next(CrmState s, ServicePlan p) =>
        s.Visits.Values.Where(v => v.PlanId == p.Id).Select(v => (DateOnly?)v.Date).Max() is { } last ? last.AddMonths(p.EveryMonths) : p.First;

    /// <summary>Всё, что происходит с from по to, и просроченное.</summary>
    public static IReadOnlyList<AgendaItem> Agenda(CrmState s, DateOnly from, DateOnly to, DateTimeOffset now, Guid? site = null)
    {
        var list = new List<AgendaItem>();
        var clash = Overlaps(s).SelectMany(o => new[] { o.A.Id, o.B.Id }).ToHashSet();
        void Add(AgendaKind kind, Guid id, Guid? at, DateOnly day, string time, string text, bool late) { if (day <= to && (day >= from || late) && (site is null || at == site)) list.Add(new(kind, id, at, day, time, text, late)); }
        foreach (var a in s.Assignments.Values)
        {
            var x = s.Sites[a.SiteId];
            var (b, e) = (x.Local(a.Start), x.Local(a.End));
            Add(AgendaKind.Work, a.Id, a.SiteId, DateOnly.FromDateTime(b), b.Date == e.Date ? $"{b:HH:mm}–{e:HH:mm}" : $"{b:HH:mm} – {e:dd.MM HH:mm}", $"{a.Stage}: {s.Workers[a.WorkerId].Name}{(a.Responsible.Length > 0 ? $", ответственный {a.Responsible}" : "")}{(clash.Contains(a.Id) ? " — ПЕРЕСЕЧЕНИЕ" : "")}", !a.Done && a.End < now);
        }
        foreach (var r in s.Reminders.Values.Where(r => r.DoneAt is null))
        {
            var local = r.SiteId is { } id ? s.Sites[id].Local(r.At) : r.At.LocalDateTime;
            Add(AgendaKind.Reminder, r.Id, r.SiteId, DateOnly.FromDateTime(local), $"{local:HH:mm}", r.Text, r.At <= now);
        }
        foreach (var c in s.Contracts.Values)
        {
            var today = s.Sites[c.SiteId].Today(now);
            foreach (var b in CrmFinance.Balance(s, c, today).Stages.Where(b => b.Remainder > 0 && b.Stage.Due is not null)) Add(AgendaKind.Payment, b.Stage.Id, c.SiteId, b.Stage.Due!.Value, "", $"Оплата «{b.Stage.Name}», {c.Title}: осталось {Money.Show(b.Remainder)}", b.Expired);
        }
        foreach (var p in s.Plans.Values.Where(p => p.Active)) { var day = Next(s, p); Add(AgendaKind.Service, p.Id, p.SiteId, day, "", $"Обслуживание: {p.Name}", day < s.Sites[p.SiteId].Today(now)); }
        foreach (var u in s.Units.Values) if (u.WarrantyTo is { } end) Add(AgendaKind.Warranty, u.Id, u.SiteId, end, "", $"Заканчивается гарантия: {u.Name}", false);
        return [.. list.OrderBy(x => x.Day).ThenBy(x => x.Time, StringComparer.Ordinal).ThenBy(x => x.Kind)];
    }
}
