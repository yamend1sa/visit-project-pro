using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace Visit.Core;

// CRM хранится отдельно от проекта. Связи — постоянные идентификаторы: совпадение названий связью не считается.

public sealed record Client(Guid Id, string Name, string Bin, string Address, string Phone, string Email, string Bank, string Note) : IEntity;
public sealed record Contact(Guid Id, Guid ClientId, string Name, string Role, string Phone, string Email, string Note) : IEntity;

/// <summary>Обращение или разговор. Внутренняя запись: в выдачу клиенту не попадает.</summary>
public sealed record Talk(Guid Id, Guid ClientId, Guid? SiteId, DateTimeOffset At, string Kind, string Text) : IEntity;

public enum SiteStatus { Request, Survey, Design, Offer, Contract, Works, Accepted, Service, Closed }

/// <param name="UtcOffset">Часовой пояс объекта, часы от UTC (Р12). По нему наступает день оплаты и напоминание.</param>
public sealed record Site(Guid Id, Guid ClientId, string Name, string Address, SiteStatus Status, decimal UtcOffset, string Note) : IEntity
{
    public DateOnly Today(DateTimeOffset now) => DateOnly.FromDateTime(now.ToOffset(TimeSpan.FromHours((double)UtcOffset)).DateTime);
    /// <summary>Местное время объекта как момент.</summary>
    public DateTimeOffset At(DateTime local) => new(DateTime.SpecifyKind(local, DateTimeKind.Unspecified), TimeSpan.FromHours((double)UtcOffset));
    public DateTime Local(DateTimeOffset at) => at.ToOffset(TimeSpan.FromHours((double)UtcOffset)).DateTime;

    public static string StatusName(SiteStatus s) => s switch
    {
        SiteStatus.Request => "Обращение", SiteStatus.Survey => "Обследование", SiteStatus.Design => "Проектирование", SiteStatus.Offer => "КП отправлено", SiteStatus.Contract => "Договор",
        SiteStatus.Works => "Работы", SiteStatus.Accepted => "Сдан", SiteStatus.Service => "Обслуживание", _ => "Закрыт",
    };
}

/// <summary>Фото или документ объекта. Содержимое лежит рядом с базой и копируется вместе с ней.</summary>
public sealed record SiteFile(Guid Id, Guid SiteId, string FileName, string Sha256, long Size, DateOnly Added, string Note) : IEntity;

/// <summary>Связь с файлом проекта. Id — постоянный идентификатор проекта; путь лишь подсказывает, где файл лежал.</summary>
public sealed record ProjectLink(Guid Id, Guid SiteId, string Name, string Path, DateTimeOffset LinkedAt) : IEntity
{
    /// <summary>Утверждённые редакции проекта на момент связывания или обновления.</summary>
    public ImmutableArray<OfferVersion> Offers { get; init; } = [];
}

public enum CostKind { Equipment, Materials, Salary, Transport, Other }

public sealed record PlanCost(CostKind Kind, decimal Amount);

/// <summary>Утверждённая редакция КП: снимок сумм. Правки проекта его не меняют.</summary>
/// <param name="Net">Выручка без налога.</param>
public sealed record OfferVersion(Guid Id, int Number, string Variant, DateTimeOffset ApprovedAt, bool Final, decimal Total, decimal Net, string TaxText, ImmutableArray<PaymentPart> Payments, ImmutableArray<PlanCost> Plan, string Fingerprint)
{
    [JsonIgnore] public string Title => $"Ред. {Number}, «{Variant}» от {ApprovedAt.LocalDateTime:dd.MM.yyyy}, {Money.Show(Total)}{(Final ? "" : ", черновик")}";
}

/// <param name="Due">Последний день оплаты включительно; null — срок не задан.</param>
public sealed record ContractStage(Guid Id, string Name, decimal Amount, DateOnly? Due);

/// <param name="Total">Сумма к оплате с налогом.</param>
/// <param name="Net">Выручка без налога: на этой базе считается прибыль.</param>
/// <param name="Version">Растёт при каждом изменении суммы или этапов.</param>
public sealed record Contract(Guid Id, Guid SiteId, string Number, DateOnly Date, decimal Total, decimal Net, string TaxText, ImmutableArray<ContractStage> Stages, int Version = 1) : IEntity
{
    public Guid? ProjectId { get; init; }
    public OfferVersion? Offer { get; init; }
    public ImmutableArray<PlanCost> Plan { get; init; } = [];
    public string Note { get; init; } = "";
    [JsonIgnore] public string Title => $"Договор {(Number.Length > 0 ? $"№ {Number}" : "без номера")} от {Date:dd.MM.yyyy}";
}

public enum MovementKind { Payment, Refund }
public readonly record struct StagePart(Guid StageId, decimal Amount);

/// <summary>Поступление или возврат. Распределён по этапам явно (Р12).</summary>
public sealed record Movement(Guid Id, Guid ContractId, MovementKind Kind, decimal Amount, DateOnly Date, string Document, string Note, ImmutableArray<StagePart> Parts) : IEntity
{
    [JsonIgnore] public decimal Signed => Kind == MovementKind.Payment ? Amount : -Amount;
}

/// <summary>Принятые заказчиком работы и поставки. Только они дают выручку: поступление денег ею не является.</summary>
/// <param name="Amount">Стоимость без налога.</param>
public sealed record Acceptance(Guid Id, Guid ContractId, Guid? StageId, decimal Amount, DateOnly Date, string Document, string Note) : IEntity;

public readonly record struct CostShare(Guid AcceptanceId, decimal Amount);

/// <summary>Фактическая затрата без налога. Доли показывают, к каким сдачам она относится; остаток — затраты непринятых работ.</summary>
public sealed record CostEntry(Guid Id, Guid ContractId, CostKind Kind, string Name, decimal Amount, DateOnly Date, string Document, ImmutableArray<CostShare> Shares) : IEntity
{
    [JsonIgnore] public decimal Open => Amount - Shares.Sum(x => x.Amount);
    public static string KindName(CostKind k) => k switch { CostKind.Equipment => "Оборудование", CostKind.Materials => "Материалы", CostKind.Salary => "Зарплата", CostKind.Transport => "Транспорт", _ => "Прочее" };
}

public sealed record Worker(Guid Id, string Name, string Phone, bool Active = true) : IEntity;

/// <summary>Работа одного исполнителя на объекте.</summary>
public sealed record Assignment(Guid Id, Guid SiteId, string Stage, Guid WorkerId, DateTimeOffset Start, DateTimeOffset End, string Responsible, bool Done, string Note) : IEntity
{
    [JsonIgnore] public decimal Hours => (decimal)(End - Start).TotalHours;
}

public sealed record Reminder(Guid Id, Guid? SiteId, DateTimeOffset At, string Text, DateTimeOffset? DoneAt = null) : IEntity;

/// <summary>Установленное оборудование и его гарантия.</summary>
/// <param name="DeviceId">Устройство проекта; null — введено вручную.</param>
public sealed record InstalledUnit(Guid Id, Guid SiteId, string Name, string Model, string Serial, DateOnly? Installed, DateOnly? WarrantyFrom, int WarrantyMonths, Guid? DeviceId) : IEntity
{
    /// <summary>Последний день гарантии включительно.</summary>
    [JsonIgnore] public DateOnly? WarrantyTo => WarrantyFrom is { } d && WarrantyMonths > 0 ? d.AddMonths(WarrantyMonths).AddDays(-1) : null;
}

/// <summary>План обслуживания: первый срок и период. Следующий срок считается от последнего выезда по плану.</summary>
public sealed record ServicePlan(Guid Id, Guid SiteId, string Name, DateOnly First, int EveryMonths, bool Active = true) : IEntity;
public sealed record ServiceVisit(Guid Id, Guid SiteId, Guid? PlanId, Guid? WorkerId, DateOnly Date, string Reason, string Result) : IEntity;

/// <summary>Всё содержимое CRM. Неизменяемо, как и проект.</summary>
public sealed record CrmState
{
    public static readonly CrmState Empty = new();
    public ImmutableDictionary<Guid, Client> Clients { get; init; } = ImmutableDictionary<Guid, Client>.Empty;
    public ImmutableDictionary<Guid, Contact> Contacts { get; init; } = ImmutableDictionary<Guid, Contact>.Empty;
    public ImmutableDictionary<Guid, Talk> Talks { get; init; } = ImmutableDictionary<Guid, Talk>.Empty;
    public ImmutableDictionary<Guid, Site> Sites { get; init; } = ImmutableDictionary<Guid, Site>.Empty;
    public ImmutableDictionary<Guid, SiteFile> Files { get; init; } = ImmutableDictionary<Guid, SiteFile>.Empty;
    public ImmutableDictionary<Guid, ProjectLink> Projects { get; init; } = ImmutableDictionary<Guid, ProjectLink>.Empty;
    public ImmutableDictionary<Guid, Contract> Contracts { get; init; } = ImmutableDictionary<Guid, Contract>.Empty;
    public ImmutableDictionary<Guid, Movement> Movements { get; init; } = ImmutableDictionary<Guid, Movement>.Empty;
    public ImmutableDictionary<Guid, Acceptance> Acceptances { get; init; } = ImmutableDictionary<Guid, Acceptance>.Empty;
    public ImmutableDictionary<Guid, CostEntry> Costs { get; init; } = ImmutableDictionary<Guid, CostEntry>.Empty;
    public ImmutableDictionary<Guid, Worker> Workers { get; init; } = ImmutableDictionary<Guid, Worker>.Empty;
    public ImmutableDictionary<Guid, Assignment> Assignments { get; init; } = ImmutableDictionary<Guid, Assignment>.Empty;
    public ImmutableDictionary<Guid, Reminder> Reminders { get; init; } = ImmutableDictionary<Guid, Reminder>.Empty;
    public ImmutableDictionary<Guid, InstalledUnit> Units { get; init; } = ImmutableDictionary<Guid, InstalledUnit>.Empty;
    public ImmutableDictionary<Guid, ServicePlan> Plans { get; init; } = ImmutableDictionary<Guid, ServicePlan>.Empty;
    public ImmutableDictionary<Guid, ServiceVisit> Visits { get; init; } = ImmutableDictionary<Guid, ServiceVisit>.Empty;

    /// <summary>Записи одного вида. Порядок видов совпадает с порядком зависимостей: сначала те, на кого ссылаются.</summary>
    public IEnumerable<IEntity> All() => Clients.Values.Concat<IEntity>(Contacts.Values).Concat(Sites.Values).Concat(Talks.Values).Concat(Files.Values).Concat(Projects.Values).Concat(Contracts.Values).Concat(Movements.Values)
        .Concat(Acceptances.Values).Concat(Costs.Values).Concat(Workers.Values).Concat(Assignments.Values).Concat(Reminders.Values).Concat(Units.Values).Concat(Plans.Values).Concat(Visits.Values);

    public IEnumerable<Contract> ContractsOf(Guid site) => Contracts.Values.Where(c => c.SiteId == site).OrderBy(c => c.Date).ThenBy(c => c.Number);
    public string SiteTitle(Guid site) => Sites.TryGetValue(site, out var s) ? $"{Clients[s.ClientId].Name} — {s.Name}" : "";
}
