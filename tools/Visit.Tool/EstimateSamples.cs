using System.Collections.Immutable;
using Visit.Application;
using Visit.Core;
using Visit.Infrastructure;

namespace Visit.Tool;

/// <summary>Проекты проверок этапа 4. Все цены, ставки и коэффициенты тестовые.</summary>
public static class EstimateSamples
{
    private const string Test = "тестовая ставка";

    public static EstimateVariant Edit(this EstimateVariant v, WorkBasis b, decimal rate, decimal hours = 0) => v with { Rates = [.. v.Rates.Select(r => r.Basis == b ? r with { Rate = rate, LaborHours = hours, Source = Test } : r)] };
    public static EstimateVariant Factor(this EstimateVariant v, string condition, decimal factor) => v with { Conditions = [.. v.Conditions.Select(c => c.Name == condition ? c with { Factor = factor, Source = Test } : c)] };
    public static WorkCondition Condition(this EstimateVariant v, string name) => v.Conditions.Single(c => c.Name == name);
    public static ProjectState Update(this ProjectState s, Guid id, Func<EstimateVariant, EstimateVariant> f) => EstimateEditor.Update(s, id, f);

    private static ProjectState Info(ProjectState s, Guid id, Func<DeviceInfo, DeviceInfo> f) => s with { Devices = s.Devices.SetItem(id, s.Devices[id] with { Info = f(s.Devices[id].Info) }) };
    private static ProjectState Existing(ProjectState s) { foreach (var d in s.Devices.Keys) s = Info(s, d, i => i with { Supply = Supply.Existing, Condition = Core.Condition.Working, Work = Work.None }); return s; }
    private static ProjectState NoNorms(ProjectState s) => s with { Norms = ImmutableDictionary<Guid, MaterialNorm>.Empty };
    /// <summary>Кабель бухтами по 305 м предоставил заказчик: в смете остаётся только работа.</summary>
    public static ProjectState CustomerCable(ProjectState s)
    {
        var reel = new CableStock(Guid.NewGuid(), false, null, 305, 4, "бухты заказчика") { Customer = true };
        return s with { Stock = ImmutableDictionary<Guid, CableStock>.Empty.Add(reel.Id, reel) };
    }

    /// <summary>Проверка 6: проект проверки 15, прокладка 500 ₸/м, без наценок и налогов.</summary>
    public static ProjectState Scenario6(byte[] pdf)
    {
        var s = CustomerCable(NoNorms(Existing(Samples.Scenario15(pdf)))) with { Name = "Проверка 6" };
        s = s with { Segments = s.Segments.ToImmutableDictionary(x => x.Key, x => x.Value with { Existing = x.Value.Kind == SegmentKind.Tray }) };
        return EstimateEditor.Create(s, "Стандарт", EstimateDefaults.Template().Edit(WorkBasis.CableMeter, 500)).State;
    }

    /// <summary>Проверки 13 и 14: 80 м без надбавок, 20 м на высоте и ночью; два монтажника по 6 часов, транспорт включён в цену.</summary>
    public static ProjectState Scenario13(byte[] pdf)
    {
        const double z = 2.5;
        var s = NoNorms(Samples.Blank("Проверки 13 и 14", pdf)) with { Slack = new(SlackMode.Combined, 10, 0, 0, 0, 0, 0, 0) };
        var f = s.Floors.Keys.Single();
        (s, var cab) = ProjectCommands.AddDevice(s, DeviceType.Cabinet, f, Samples.At(2, 2), z);
        (s, var cam) = ProjectCommands.AddDevice(s, DeviceType.Camera, f, Samples.At(18, 6), z);
        RouteTarget Free(double x, double y) => new RouteTarget.Free(Samples.At(x, y), z);
        s = RouteEditor.AddLine(s, f, [new RouteTarget.AtDevice(cab), Free(38, 2), Free(38, 20), Free(12, 20), Free(12, 6), new RouteTarget.AtDevice(cam)], s.CableTypes.Values.Single(c => c.Name == "UTP Cat.5e").Id, z).State;
        s = CustomerCable(Existing(s));
        (s, var id) = EstimateEditor.Create(s, "Стандарт", EstimateDefaults.Template().Edit(WorkBasis.CableMeter, 500).Factor("Выше 3 м", 1.5m).Factor("Ночная смена", 1.2m));
        var hard = s.Lines.Values.Single().Path.Select(p => p.SegmentId).TakeLast(2).ToList();
        foreach (string name in new[] { "Выше 3 м", "Ночная смена" }) s = EstimateEditor.Mark(s, hard, s.Estimates[id].Condition(name), true, s.Estimates[id].Conditions);
        return s.Update(id, v => v with
        {
            Extras = [new(Guid.NewGuid(), "Транспорт", "рейс", 1, 5000, null, true, null, null, Test)],
            Tasks = [new(Guid.NewGuid(), "Прокладка кабеля", 1, [new("Монтажник 1", 6, 2500), new("Монтажник 2", 6, 2500)])],
        });
    }

    /// <summary>Проверка 4б: 12 камер, закупаются 6, монтируются 8; две камеры заказчика без закупки.</summary>
    public static ProjectState Scenario4b(byte[] pdf)
    {
        var s = NoNorms(Samples.Scenario4a(pdf)) with { Name = "Проверка 4б" };
        s = EstimateEditor.Create(s, "Стандарт", Priced()).State;
        return s;
    }

    /// <summary>Проверка 5: установленная камера переносится, закупается только новый кабель.</summary>
    public static ProjectState Scenario5(byte[] pdf)
    {
        const double z = 3;
        var s = NoNorms(Samples.Blank("Проверка 5", pdf));
        var f = s.Floors.Keys.Single();
        (s, var cab) = ProjectCommands.AddDevice(s, DeviceType.Cabinet, f, Samples.At(3, 12), z);
        (s, var cam) = ProjectCommands.AddDevice(s, DeviceType.Camera, f, Samples.At(28, 12), z);
        s = EquipmentEditor.SetModel(s, cam, CatalogSeed.TestModels.Single(m => m.Name == "Камера 4 Мп, 4 мм"));
        s = Existing(s);
        s = RouteEditor.AddLine(s, f, [new RouteTarget.AtDevice(cam), new RouteTarget.AtDevice(cab)], s.CableTypes.Values.Single(c => c.Name == "UTP Cat.5e").Id, z).State;
        var old = Samples.At(12, 5);
        s = Info(s, cam, i => i with { Work = Work.Move, MovedFrom = new(f, old.X, old.Y, z) });
        s = CablePrice(s, 100);
        return EstimateEditor.Create(s, "Стандарт", Priced()).State;
    }

    /// <summary>Проверка 11б: шесть камер по 18 Вт и коммутатор 120 Вт, утверждённая и рабочая смета.</summary>
    public static ProjectState Scenario11b(byte[] pdf)
    {
        var s = NoNorms(Samples.Scenario11a(pdf)) with { Name = "Проверка 11б" };
        foreach (var d in s.Devices.Values.Where(d => d.Type == DeviceType.Camera && d.Number > 6).ToList()) s = RouteEditor.DeleteDevice(s, d.Id);
        s = EquipmentEditor.Prune(CustomerCable(s));
        (s, var id) = EstimateEditor.Create(s, "Стандарт", Priced());
        var sw = s.Devices.Values.Single(d => d.Type == DeviceType.Switch);
        s = EstimateEditor.SetPrice(s, id, new($"model:{s.Devices.Values.First(d => d.Type == DeviceType.Camera).Info.ModelId}", 30000, null, "", "KZT", 30000, 1, null, null, "", null, Test));
        return EstimateEditor.SetPrice(s, id, new($"model:{sw.Info.ModelId}", 40000, null, "", "KZT", 40000, 1, null, null, "", null, Test));
    }

    /// <summary>Продолжение проверки 11б: смета утверждена, в рабочей копии уже восемь камер, модель на 150 Вт стоит 50 000 ₸.</summary>
    public static ProjectState Scenario11bWorking(byte[] pdf)
    {
        var s = Scenario11b(pdf) with { Name = "Проверка 11б, рабочая копия" };
        s = EstimateEditor.Approve(s, s.Estimates.Keys.Single(), CheckReport.Create(s), VisitFile.Fingerprint(s), DateTimeOffset.Now).State;
        var sw = s.Devices.Values.Single(d => d.Type == DeviceType.Switch);
        var sample = s.Devices.Values.First(d => d.Type == DeviceType.Camera);
        for (int n = 7; n <= 8; n++)
        {
            (s, var cam) = ProjectCommands.AddDevice(s, DeviceType.Camera, sample.FloorId, new(10 + n, 21.5), 3);
            s = EquipmentEditor.SetModel(s, cam, s.ModelOf(sample));
            (s, var line) = RouteEditor.AddLine(s, sample.FloorId, [new RouteTarget.AtDevice(cam), new RouteTarget.AtDevice(sw.Id)], s.CableTypes.Values.Single(c => c.Name == "UTP Cat.5e").Id, 3);
            s = NetworkEditor.SetPort(s, line, false, new(sw.Id, n));
        }
        var bigger = BiggerSwitch();
        return s with { Models = s.Models.Add(bigger.Id, bigger) };
    }

    /// <summary>Коммутатор на замену по цене 50 000 ₸ для проверки 11б.</summary>
    public static EquipmentModel BiggerSwitch() => EquipmentModel.Create(DeviceType.Switch, "Тест", "Коммутатор 8 портов, PoE 150 Вт", "тестовые данные",
        (Param.Ports, 8), (Param.PoePorts, 8), (Param.PoePerPortW, 30), (Param.PoeBudgetW, 150), (Param.PortMbps, 1000), (Param.HeightU, 1), (Param.DepthMm, 250), (Param.MainsW, 170), (Param.HeatW, 20), (Param.PurchasePrice, 50000));

    /// <summary>Проверка 12: закупаемая камера удалена из сметы, у камеры заказчика неизвестна мощность PoE.</summary>
    public static ProjectState Scenario12(byte[] pdf)
    {
        const double z = 3;
        var s = CustomerCable(NoNorms(Samples.Blank("Проверка 12", pdf)));
        var f = s.Floors.Keys.Single();
        var utp = s.CableTypes.Values.Single(c => c.Name == "UTP Cat.5e").Id;
        (s, var sw) = ProjectCommands.AddDevice(s, DeviceType.Switch, f, Samples.At(4, 12), z);
        s = EquipmentEditor.SetModel(s, sw, CatalogSeed.TestModels.Single(m => m.Name == "Коммутатор 8 портов, PoE 120 Вт"));
        var known = CatalogSeed.TestModels.Single(m => m.Name == "Камера 2 Мп, 2,8 мм").With(Param.PurchasePrice, 20000, Test);
        var unknown = CatalogSeed.TestModels.Single(m => m.Name == "Камера 4 Мп, 4 мм").With(Param.PoePortW, (double?)null, "");
        foreach (var (x, model, supply, port) in new[] { (15.0, known, Supply.Purchase, 1), (28.0, unknown, Supply.Customer, 2) })
        {
            (s, var cam) = ProjectCommands.AddDevice(s, DeviceType.Camera, f, Samples.At(x, 5), z);
            s = Info(EquipmentEditor.SetModel(s, cam, model), cam, i => i with { Supply = supply });
            (s, var line) = RouteEditor.AddLine(s, f, [new RouteTarget.AtDevice(cam), new RouteTarget.Free(Samples.At(x, 12), z), new RouteTarget.AtDevice(sw)], utp, z);
            s = NetworkEditor.SetPort(s, line, false, new(sw, port));
        }
        (s, var id) = EstimateEditor.Create(s, "Стандарт", Priced());
        string key = Estimator.Calculate(s, s.Estimates[id]).Rows.Single(r => r.Section == Section.Equipment && r.Name.Contains("Камера")).Key;
        return EstimateEditor.RemoveRow(s, id, key);
    }

    /// <summary>Шаблон с тестовыми ставками на все работы.</summary>
    public static EstimateVariant Priced() => EstimateDefaults.Template().Edit(WorkBasis.CableMeter, 500, 0.05m).Edit(WorkBasis.TrayMeter, 1200, 0.2m).Edit(WorkBasis.Install, 6000, 1).Edit(WorkBasis.Move, 7000, 1.5m)
        .Edit(WorkBasis.Setup, 4000, 0.5m).Edit(WorkBasis.Dismantle, 3000, 0.5m).Edit(WorkBasis.WallPass, 1500, 0.3m).Edit(WorkBasis.SlabPass, 5000, 1).Edit(WorkBasis.Chase, 1800, 0.4m).Edit(WorkBasis.Manual, 30000, 4);

    public static ProjectState CablePrice(ProjectState s, double price) => s with { CableTypes = s.CableTypes.SetItems(s.CableTypes.Values.Select(c => KeyValuePair.Create(c.Id, c with { Price = price }))) };

    /// <summary>Прайс тестового поставщика: точные артикулы, повтор артикула, аналог и строка без цены.</summary>
    public static byte[] PriceList() => Infrastructure.Xlsx.Write("Прайс", ["Производитель", "Артикул", "Наименование", "Оптовая цена", "Дилерская цена", "Валюта", "Наличие", "Дата цены", "Наличие проверено", "Аналог для"],
    [
        ["Тест", "Камера 2 Мп, 2,8 мм", "Купольная", 21000, 19500, "KZT", "в наличии", "20.12.2026", "21.12.2026", ""],
        ["Тест", "Камера 4 Мп, 4 мм", "Цилиндрическая, белая", 34000, 31000, "KZT", "5 шт", "20.12.2026", "21.12.2026", ""],
        ["Тест", "Камера 4 Мп, 4 мм", "Цилиндрическая, чёрная", 35500, 32000, "KZT", "под заказ", "20.12.2026", "", ""],
        ["Тест", "Коммутатор 8 портов, PoE 120 Вт", "", 85, 80, "USD", "2 шт", "20.12.2026", "21.12.2026", ""],
        ["Другой", "АН-416", "Камера 4 Мп, объектив 4 мм", 29000, 27500, "KZT", "в наличии", "20.12.2026", "21.12.2026", "Камера 4 Мп, 4 мм"],
        ["", "UTP Cat.5e", "Кабель, м", 95, 90, "KZT", "в наличии", "20.12.2026", "21.12.2026", ""],
        ["Тест", "Регистратор 16 каналов", "", "по запросу", null, "KZT", "", "20.12.2026", "", ""],
    ]);

    /// <summary>Пример этапа 4: три варианта сметы по проекту этапа 3.</summary>
    public static ProjectState Stage4(byte[] pdf)
    {
        var s = CablePrice(Samples.Stage3(pdf), 120) with { Name = "Пример этапа 4" };
        // Материалам по нормам нужны цены: они введены снимком прямо в варианте.
        var prices = s.Norms.Values.Select(n => new PriceSnapshot($"norm:{n.Id}", 80, null, "Тестовый поставщик", "KZT", 80, 1, null, null, "", null, "тестовая цена")).ToList();
        var template = Priced().Factor("Выше 5 м", 1.5m).Factor("Ночная смена", 1.2m) with
        {
            Settings = new() { EquipmentMarkup = 20, MaterialMarkup = 15, Contingency = 3, Payments = [new("Аванс", 70), new("После сдачи работ", 30)] },
            Extras = [new(Guid.NewGuid(), "Транспорт", "рейс", 2, 7000, 9000, false, null, null, Test)],
            Tasks = [new(Guid.NewGuid(), "Монтаж трасс и кабеля", 1, [new("Монтажник 1", 14, 2500), new("Монтажник 2", 14, 2500)]), new(Guid.NewGuid(), "Настройка", 2, [new("Инженер", 6, 4000)])],
        };
        (s, var id) = EstimateEditor.Create(s, "Стандарт", template);
        var missing = Pricing.Targets(s, s.Estimates[id]).Where(t => t.Current is null && prices.All(p => p.Key != t.Key));
        PriceSnapshot Own(string key, decimal cost) => new(key, cost, null, "Тестовый поставщик", "KZT", cost, 1, null, null, "", null, "тестовая цена");
        decimal Cost(string key) => key.StartsWith("model:") && s.Models.TryGetValue(Guid.Parse(key[6..]), out var m) ? m.Type switch
        {
            DeviceType.Camera => m.Name.Contains("2,8–12") ? 48000 : m.Name.Contains("2 Мп") ? 21000 : 34000, DeviceType.Switch => 92000, DeviceType.Recorder => 118000, DeviceType.Cabinet => 39000, DeviceType.Ups => 96000,
            DeviceType.Disk => 87000, DeviceType.AccessPoint => 45000, DeviceType.PatchPanel => 14000, _ => 4500,
        } : 700;
        prices.AddRange(missing.Select(t => Own(t.Key, Cost(t.Key))));
        s = s.Update(id, v => v with { Prices = [.. prices] });
        var models = CatalogSeed.TestModels.ToDictionary(m => m.Name);
        Guid Used(string name) => s.Models.Values.Single(m => m.Name == name).Id;
        (s, var cheap) = EstimateEditor.Create(s, "Эконом", s.Estimates[id]);
        s = EstimateEditor.Substitute(s, cheap, Used("Камера 4 Мп, 2,8–12 мм"), models["Камера 2 Мп, 2,8 мм"]);
        s = s.Update(cheap, v => v with { Prices = v.Prices.Add(Own($"model:{models["Камера 2 Мп, 2,8 мм"].Id}", 21000)) });
        (s, var best) = EstimateEditor.Create(s, "Премиум", s.Estimates[id]);
        s = s.Update(best, v => v with { Manual = v.Manual.Add(new(Guid.NewGuid(), Section.Work, Systems.Name(SystemKind.Cctv), "Расширенная гарантия, 1 год", "услуга", 1, null, 60000, null, "")) });
        return s with { Proposal = Proposal.Empty with { Bin = "000000000000", Address = "Тестовый адрес, 1", Phone = "+7 000 000 00 00", Customer = "Тестовый заказчик", Object = "Тестовый объект", Number = "Т-1", Term = "10 рабочих дней", Warranty = "12 месяцев на работы", Terms = "Кабель оплачивается по отрезанной длине.", ServiceNotes = "Служебная пометка: заказчику не показывать" } };
    }
}
