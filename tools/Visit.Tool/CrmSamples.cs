using System.Collections.Immutable;
using Visit.Application;
using Visit.Core;
using Visit.Infrastructure;

namespace Visit.Tool;

/// <summary>Условные данные CRM для проверок этапа 5. Имена и суммы вымышлены.</summary>
public static class CrmSamples
{
    public static readonly DateTimeOffset Now = new(2026, 12, 22, 9, 0, 0, TimeSpan.FromHours(5));
    private static ImmutableArray<StagePart> To(Contract c, int stage, decimal amount) => [new(c.Stages[stage].Id, amount)];

    public static (CrmState State, Guid Id) Client(CrmState s, string name) { var x = new Client(Guid.NewGuid(), name, "", "", "", "", "", ""); return (CrmEditor.Put(s, x), x.Id); }
    public static (CrmState State, Guid Id) Site(CrmState s, Guid client, string name, SiteStatus status = SiteStatus.Works) { var x = new Site(Guid.NewGuid(), client, name, "Тестовый адрес", status, 5, ""); return (CrmEditor.Put(s, x), x.Id); }
    public static (CrmState State, Guid Id) Contract(CrmState s, Guid site, string number, DateOnly date, params (string Name, decimal Amount, DateOnly? Due)[] stages)
    {
        decimal total = stages.Sum(x => x.Amount);
        var c = new Contract(Guid.NewGuid(), site, number, date, total, total, "без НДС", [.. stages.Select(x => new ContractStage(Guid.NewGuid(), x.Name, x.Amount, x.Due))]);
        return (CrmEditor.PutContract(s, c), c.Id);
    }
    public static CrmState Pay(CrmState s, Guid contract, int stage, decimal amount, DateOnly date, string document = "", MovementKind kind = MovementKind.Payment) =>
        CrmEditor.PutMovement(s, new(Guid.NewGuid(), contract, kind, amount, date, document, "", To(s.Contracts[contract], stage, amount)));
    public static (CrmState State, Guid Id) Accept(CrmState s, Guid contract, decimal amount, DateOnly date, string document = "") { var a = new Acceptance(Guid.NewGuid(), contract, null, amount, date, document, ""); return (CrmEditor.PutAcceptance(s, a), a.Id); }
    public static CrmState Spend(CrmState s, Guid contract, CostKind kind, string name, decimal amount, DateOnly date, params CostShare[] shares) =>
        CrmEditor.PutCost(s, new(Guid.NewGuid(), contract, kind, name, amount, date, "", [.. shares]));

    /// <summary>Проверка 7: 1 000 000 без НДС, этапы 700 000 и 300 000, оплачен первый.</summary>
    public static (CrmState State, Guid Contract) Scenario7(CrmState s)
    {
        (s, var client) = Client(s, "Клиент проверки 7");
        (s, var site) = Site(s, client, "Объект проверки 7");
        (s, var c) = Contract(s, site, "7", new(2026, 10, 1), ("Аванс", 700_000, new(2026, 10, 10)), ("Окончательный расчёт", 300_000, new(2027, 1, 31)));
        return (Pay(s, c, 0, 700_000, new(2026, 10, 9), "п/п 1"), c);
    }

    /// <summary>Проверка 8: объекты А и Б одного клиента, пересечение работ монтажника и напоминание, срок которого уже прошёл.</summary>
    public static (CrmState State, Guid Client, Guid A, Guid B, Guid Worker) Scenario8(CrmState s)
    {
        (s, var client) = Client(s, "Клиент проверки 8");
        (s, var a) = Site(s, client, "Объект А");
        (s, var b) = Site(s, client, "Объект Б");
        (s, var ca) = Contract(s, a, "8-А", new(2026, 11, 2), ("Оплата", 600_000, new(2027, 1, 15)));
        (s, _) = Contract(s, b, "8-Б", new(2026, 11, 2), ("Оплата", 400_000, new(2027, 1, 20)));
        s = Pay(s, ca, 0, 100_000, new(2026, 11, 5), "п/п 8");
        var worker = new Worker(Guid.NewGuid(), "Монтажник 1", "");
        s = CrmEditor.Put(s, worker);
        DateTimeOffset At(int hour) => new(2026, 12, 23, hour, 0, 0, TimeSpan.FromHours(5));
        s = CrmEditor.Put(s, new Assignment(Guid.NewGuid(), a, "Прокладка кабеля", worker.Id, At(9), At(12), "Прораб", false, ""));
        s = CrmEditor.Put(s, new Assignment(Guid.NewGuid(), b, "Монтаж камер", worker.Id, At(11), At(13), "Прораб", false, ""));
        s = CrmEditor.Put(s, new Reminder(Guid.NewGuid(), a, new(2026, 12, 20, 10, 0, 0, TimeSpan.FromHours(5)), "Позвонить заказчику о допуске"));
        return (s, client, a, b, worker.Id);
    }

    /// <summary>Гарантия, план обслуживания и выезд для объекта.</summary>
    public static CrmState Service(CrmState s, Guid site, Guid worker)
    {
        s = CrmEditor.Put(s, new InstalledUnit(Guid.NewGuid(), site, "Камера 1", "Тест Камера 4 Мп", "SN-0001", new(2026, 12, 1), new(2026, 12, 1), 12, null));
        var plan = new ServicePlan(Guid.NewGuid(), site, "Осмотр и чистка камер", new(2026, 12, 10), 6);
        s = CrmEditor.Put(s, plan);
        return CrmEditor.Put(s, new ServiceVisit(Guid.NewGuid(), site, plan.Id, worker, new(2026, 12, 10), "Плановый осмотр", "Камеры очищены, замечаний нет"));
    }

    public static CrmState Demo()
    {
        var s = Scenario7(CrmState.Empty).State;
        (s, _, var a, _, var worker) = Scenario8(s);
        return Service(s, a, worker);
    }

    /// <summary>Прямая линия 10 м: в масштабе 1:100 на бумаге должна измеряться в 100 мм.</summary>
    public static ProjectState TenMetres()
    {
        var s = ProjectState.CreateNew("Проверка печати 10 м") with { Slack = new(SlackMode.Combined, 0, 0, 0, 0, 0, 0, 0) };
        var f = s.Floors.Keys.Single();
        (s, var a) = ProjectCommands.AddDevice(s, DeviceType.Cabinet, f, new(0, 0), 2.5);
        (s, var b) = ProjectCommands.AddDevice(s, DeviceType.Camera, f, new(10, 0), 2.5);
        return RouteEditor.AddLine(s, f, [new RouteTarget.AtDevice(a), new RouteTarget.AtDevice(b)], s.CableTypes.Values.Single(c => c.Name == "UTP Cat.5e").Id, 2.5).State;
    }

    /// <summary>Пример этапа 4 с утверждённой редакцией и подтверждёнными фактами: линия уложена на метр длиннее проекта.</summary>
    public static ProjectState Stage5(byte[] pdf)
    {
        var s = EstimateSamples.Stage4(pdf) with { Name = "Пример этапа 5" };
        s = EstimateEditor.Approve(s, s.Estimates.Values.MinBy(v => v.Order)!.Id, CheckReport.Create(s), VisitFile.Fingerprint(s), Now).State;
        var day = DateOnly.FromDateTime(Now.Date);
        InstallFact Fact(Guid id, double? length, string model, string serial, string source) => new(Guid.NewGuid(), id, day.AddDays(-2), source, length, true, model, serial, "", "", Now);
        var line = AsBuilt.Lines(s, Calculator.Calculate(s))[0];
        s = AsBuilt.Confirm(s, Fact(line.Line.Id, Math.Round(line.Project + 1, 1), "", "", "метки на кабеле"), day);
        foreach (var (d, i) in AsBuilt.Devices(s).Where(d => d.Device.Type == DeviceType.Camera).Take(2).Select((d, i) => (d, i)))
            s = AsBuilt.Confirm(s, Fact(d.Device.Id, null, d.ProjectModel, $"SN-000{i + 1}", "осмотр на объекте"), day);
        return s;
    }

    /// <summary>База для примера: проверки 7 и 8 и объект, связанный с проектом «Пример этапа 5».</summary>
    public static CrmState Linked(ProjectState project)
    {
        var s = Demo();
        (s, var client) = Client(s, "Тестовый заказчик");
        (s, var site) = Site(s, client, "Тестовый объект");
        s = CrmEditor.LinkProject(s, site, project, "", Now);
        (s, _) = CrmEditor.CreateContract(s, project.Id, project.Revisions.Values.Single().Id, "5", new(2026, 12, 22));
        s = CrmEditor.TakeUnits(s, site, project, new(2026, 12, 20), 12).State;
        return CrmEditor.Put(s, new Talk(Guid.NewGuid(), client, site, Now.AddDays(-30), "Заявка", "Просит рассчитать видеонаблюдение и связь на складе"));
    }
}
