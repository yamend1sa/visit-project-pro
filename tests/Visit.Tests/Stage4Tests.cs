using System.Collections.Immutable;
using System.IO.Compression;
using System.Text;
using Visit.Application;
using Visit.Core;
using Visit.Infrastructure;
using Visit.Tool;
using static Visit.Core.RouteTarget;

namespace Visit.Tests;

/// <summary>Проверки этапа 4 по ТЗ 1.1. Цены, ставки и коэффициенты тестовые.</summary>
public sealed class Stage4Tests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("visit-s4-").FullName;
    public void Dispose() => Directory.Delete(_dir, true);

    private static readonly DateTimeOffset Now = new(2026, 12, 22, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly Day = new(2026, 12, 22);
    private static byte[] Pdf => RouteTests.Pdf;
    private static readonly ReportFormat[] All = Enum.GetValues<ReportFormat>();

    private static EstimateVariant First(ProjectState s) => s.Estimates.Values.MinBy(v => v.Order)!;
    private static EstimateResult Calc(ProjectState s, Guid? id = null) => Estimator.Calculate(s, id is { } i ? s.Estimates[i] : First(s));
    private static IReadOnlyList<Issue> Check(ProjectState s) => CheckReport.Create(s).Issues;
    private static ProjectState Info(ProjectState s, Guid id, Func<DeviceInfo, DeviceInfo> f) => s with { Devices = s.Devices.SetItem(id, s.Devices[id] with { Info = f(s.Devices[id].Info) }) };
    private static ProjectState Bare(string name = "Тест") => ProjectState.CreateNew(name) with { Norms = ImmutableDictionary<Guid, MaterialNorm>.Empty, Slack = new(SlackMode.Combined, 0, 0, 0, 0, 0, 0, 0) };
    private ProjectState Reopen(ProjectState s, string name = "файл.visit") { var p = Path.Combine(_dir, name); VisitFile.Save(p, s); return VisitFile.Load(p).State; }
    private static ProjectState Mark(ProjectState s, Guid element, string name, bool keep = false) => EstimateEditor.Mark(s, [element], First(s).Condition(name), true, First(s).Conditions, keep);

    /// <summary>Прямая линия заданной длины по высоте 2,5 м между существующими устройствами.</summary>
    private static (ProjectState State, Guid Segment) Straight(double length, EstimateVariant template, bool customerCable = true)
    {
        var s = Bare();
        var f = s.Floors.Keys.Single();
        (s, var a) = ProjectCommands.AddDevice(s, DeviceType.Cabinet, f, new(0, 0), 2.5);
        (s, var b) = ProjectCommands.AddDevice(s, DeviceType.Camera, f, new(length, 0), 2.5);
        foreach (var d in new[] { a, b }) s = Info(s, d, i => i with { Supply = Supply.Existing, Condition = Condition.Working, Work = Work.None });
        s = RouteEditor.AddLine(s, f, [new AtDevice(a), new AtDevice(b)], s.CableTypes.Values.Single(c => c.Name == "UTP Cat.5e").Id, 2.5).State;
        if (customerCable) s = EstimateSamples.CustomerCable(s);
        return (EstimateEditor.Create(s, "Стандарт", template).State, s.Segments.Keys.Single());
    }

    // ---------- П04б ----------

    [Fact]
    public void P04b_customer_cameras_are_installed_but_not_purchased()
    {
        var s = EstimateSamples.Scenario4b(Pdf);
        var r = Calc(s);
        var camera = r.Rows.Single(x => x.Section == Section.Equipment && x.Name.Contains("Камера"));
        Assert.Equal(6, camera.Quantity);
        Assert.Equal(6, r.Purchases.Single(p => p.Name.Contains("Камера")).Quantity);
        var work = r.Rows.Single(x => x.Section == Section.Work && x.Name.StartsWith("Монтаж камеры"));
        Assert.Equal((8m, 48000m), (work.Quantity, work.Amount));
        Assert.Equal(2, r.Provided.Single(p => p.Name.Contains("Камера")).Quantity);
        // Дефицит портов сохраняется: смета схему не меняет.
        Assert.Contains(Check(s), i => i.Code == IssueCode.PortDeficit && i.Fact == "нужно 8");
        var client = Offer(s).ToReport().Texts().ToList();
        Assert.Contains("Предоставляет заказчик", client);
    }

    // ---------- П05 ----------

    [Fact]
    public void P05_moved_camera_is_not_purchased_and_keeps_both_places()
    {
        var s = EstimateSamples.Scenario5(Pdf);
        var r = Calc(s);
        Assert.DoesNotContain(r.Rows, x => x.Section == Section.Equipment);
        Assert.DoesNotContain(r.Purchases, x => x.Name.Contains("Камера"));
        var works = r.Rows.Where(x => x.Section == Section.Work).ToList();
        Assert.Equal(1, works.Single(x => x.Key.Contains("|Move|")).Quantity);
        Assert.Equal(25, works.Single(x => x.Key.Contains("|CableMeter|")).Quantity);
        Assert.DoesNotContain(works, x => x.Key.Contains("|Install|") || x.Key.Contains("|Dismantle|"));
        var cable = r.Rows.Single(x => x.Section == Section.Material);
        Assert.Equal(31.5m, cable.Quantity); // 25 + 10 % + 1 + 3
        Assert.Equal((100m, 10000m, 68.5m), (r.Purchases.Single().Quantity, r.Purchases.Single().Cost, r.Purchases.Single().Remainder));
        var cam = Reopen(s).Devices.Values.Single(d => d.Type == DeviceType.Camera);
        Assert.Equal((13.0, 7.5), (cam.Info.MovedFrom!.X, cam.Info.MovedFrom.Y));
        Assert.Equal((29.0, 14.5), (cam.X, cam.Y));
    }

    // ---------- П06 ----------

    [Fact]
    public void P06_five_metres_change_the_offer_by_2500()
    {
        var s = EstimateSamples.Scenario6(Pdf);
        var e = new ProjectEditor(s);
        EstimateResult before = Calc(s);
        Assert.Equal((35000m, 35000m), (before.Finance.Total, before.Rows.Single(x => x.Section == Section.Work).Amount));
        Assert.Equal(85, before.Provided.Single().Quantity);

        var end = s.Nodes.Values.Single(n => n.DeviceId is null && Math.Abs(n.X - 26) < 1e-6 && Math.Abs(n.Y - 14.5) < 1e-6).Id;
        var branch = s.Segments.Values.Single(x => x.Kind == SegmentKind.Cable && (x.NodeA == end || x.NodeB == end) && Math.Abs(Calculator.PlanLength(s, x) - 10) < 1e-6);
        e.Execute("длина", x => RouteEditor.SetSegmentPlanLength(x, branch.Id, 15));
        var after = Calc(e.State);
        Assert.Equal((37500m, 90.5m), (after.Finance.Total, after.Provided.Single().Quantity));
        Assert.Equal(2500, after.Finance.Total - before.Finance.Total);
        Assert.Equal(2500, EstimateEditor.Compare(before, after).Single().Delta);

        // Файл открывается, а документ проходит проверку Д25.
        var opened = Reopen(e.State);
        Assert.Equal(37500, Calc(opened).Finance.Total);
        var files = Releases.Build(Offer(opened).ToReport(), "КП", All, InternalSecrets.From(Calc(opened), Proposal.Empty, First(opened)));
        Assert.All(files, f => Assert.True(f.Verdict!.Clean));
        Assert.Contains(Xlsx.Read(files[0].Data), row => row.Contains("37500"));
    }

    // ---------- П11б ----------

    [Fact]
    public void P11b_replacement_changes_only_the_working_estimate()
    {
        var s = EstimateSamples.Scenario11b(Pdf);
        var e = new ProjectEditor(s);
        ApprovedEstimate approved = null!;
        e.Record("утверждение", x => { (x, approved) = EstimateEditor.Approve(x, First(x).Id, CheckReport.Create(x), VisitFile.Fingerprint(x), Now); return x; });
        string fixedCopy = Json(approved);
        Assert.Equal(40000, approved.Result.Rows.Single(r => r.Name.Contains("Коммутатор")).Amount);

        // Рабочая копия: ещё две камеры, и бюджета 120 Вт не хватает.
        var sw = e.State.Devices.Values.Single(d => d.Type == DeviceType.Switch);
        var sample = e.State.Devices.Values.First(d => d.Type == DeviceType.Camera);
        for (int n = 7; n <= 8; n++)
            e.Execute("камера", x =>
            {
                (x, var cam) = ProjectCommands.AddDevice(x, DeviceType.Camera, sample.FloorId, new(10 + n, 21.5), 3);
                x = EquipmentEditor.SetModel(x, cam, x.ModelOf(sample));
                (x, var line) = RouteEditor.AddLine(x, sample.FloorId, [new AtDevice(cam), new AtDevice(sw.Id)], x.CableTypes.Values.Single(c => c.Name == "UTP Cat.5e").Id, 3);
                return NetworkEditor.SetPort(x, line, false, new(sw.Id, n));
            });
        var working = Calc(e.State);
        var issue = Check(e.State).Single(i => i.Code == IssueCode.PoeBudget);
        Assert.Equal(("144 Вт", "120 Вт"), (issue.Fact, issue.Limit));
        var fix = Fixes.For(e.State, issue, [EstimateSamples.BiggerSwitch()]).Single();

        // Просмотр смету не меняет, подтверждение добавляет 10 000 ₸.
        e.Preview(fix.Apply);
        Assert.Equal(working.Finance.Total + 10000, Calc(e.State).Finance.Total);
        Assert.True(e.IsPreview);
        e.CancelPreview();
        Assert.Equal(working.Finance.Total, Calc(e.State).Finance.Total);
        e.Execute(fix.Title, fix.Apply);
        Assert.Equal(working.Finance.Total + 10000, Calc(e.State).Finance.Total);
        Assert.DoesNotContain(Check(e.State), i => i.Code == IssueCode.PoeBudget);
        Assert.Equal(fixedCopy, Json(e.State.Revisions.Values.Single()));

        e.Undo();
        Assert.Equal(working.Finance.Total, Calc(e.State).Finance.Total);
        Assert.Contains(Check(e.State), i => i.Code == IssueCode.PoeBudget);
        Assert.Equal(fixedCopy, Json(e.State.Revisions.Values.Single()));
        while (e.UndoTitle is not null) e.Undo();
        Assert.Equal(fixedCopy, Json(e.State.Revisions.Values.Single()));
        Assert.Equal(fixedCopy, Json(Reopen(e.State).Revisions.Values.Single()));
    }

    private static string Json<T>(T v) => System.Text.Json.JsonSerializer.Serialize(v);

    // ---------- П12 ----------

    [Fact]
    public void P12_missing_purchase_is_offered_and_customer_camera_is_separate()
    {
        var s = EstimateSamples.Scenario12(Pdf);
        var e = new ProjectEditor(s);
        var issues = Check(s);
        var missing = Assert.Single(issues, i => i.Code == IssueCode.EstimateMissing);
        Assert.Contains("2 Мп", missing.Object);
        Assert.Equal((IssueTarget.Estimate, "в смете 0"), (missing.Target, missing.Fact));
        var customer = s.Devices.Values.Single(d => d.Info.Supply == Supply.Customer);
        var power = Assert.Single(issues, i => i.Severity == Severity.NotChecked && i.Object.StartsWith(customer.Name) && i.Reason.Contains("PoE"));
        Assert.Equal(IssueTarget.Device, power.Target);

        var before = Calc(s).Finance.Total;
        var fix = Assert.Single(Fixes.For(s, missing, []));
        Assert.Contains("Смета:", fix.Effect);
        Assert.Equal(before, Calc(e.State).Finance.Total);
        e.Execute(fix.Title, fix.Apply);
        var after = Check(e.State);
        Assert.DoesNotContain(after, i => i.Code == IssueCode.EstimateMissing);
        Assert.Contains(after, i => i.Key == power.Key);
        // Возвращённая камера идёт по закупочной цене: об этом появляется рекомендация, других новых замечаний нет.
        Assert.Equal(issues.Count - 1, after.Count(i => i.Severity != Severity.Advice || issues.Any(x => x.Key == i.Key)));
        Assert.EndsWith(": наценка", Assert.Single(after, i => issues.All(x => x.Key != i.Key)).Object);
        Assert.Equal(1, Calc(e.State).Rows.Single(r => r.Section == Section.Equipment && r.Name.Contains("Камера")).Quantity);
        e.Undo();
        Assert.Contains(Check(e.State), i => i.Code == IssueCode.EstimateMissing);
    }

    // ---------- П13, П14 ----------

    [Fact]
    public void P13_parts_with_conditions_and_slack_is_not_paid_as_work()
    {
        var s = EstimateSamples.Scenario13(Pdf);
        var r = Calc(s);
        var rows = r.Rows.Where(x => x.Section == Section.Work).ToList();
        Assert.Equal([(80m, 40000m), (20m, 18000m)], rows.Select(x => (x.Quantity, x.Amount!.Value)));
        Assert.Equal(1.8m, rows[1].Factor);
        Assert.Contains("Выше 3 м × 1,5; Ночная смена × 1,2", rows[1].Reasons);
        Assert.Equal(58000, r.Finance.Total);
        Assert.Equal(110, r.Provided.Single().Quantity);
        // Без запаса сумма прокладки та же.
        var plain = Calc(s with { Slack = new(SlackMode.Combined, 0, 0, 0, 0, 0, 0, 0) });
        Assert.Equal((58000m, 100m), (plain.Finance.Total, plain.Provided.Single().Quantity));
    }

    [Fact]
    public void P14_crew_time_salary_and_margin()
    {
        var s = EstimateSamples.Scenario13(Pdf);
        var r = Calc(s);
        Assert.Equal((6m, 12m, 30000m), (r.Labor.Duration, r.Labor.ManHours, r.Labor.Salary));
        Assert.Equal((58000m, 35000m, 23000m), (r.Finance.Total, r.Finance.Cost, r.Finance.Profit));
        Assert.Equal(39.66m, Money.Round(r.Finance.Margin!.Value));
        Assert.DoesNotContain(r.Rows, x => x.Name == "Транспорт");
        // Последовательные очереди складываются, параллельные — нет.
        var v = First(s);
        CrewTask Task(int step, string who, decimal hours) => new(Guid.NewGuid(), "задача", step, [new(who, hours, 1000)]);
        LaborTotal With(params CrewTask[] t) => Calc(s.Update(v.Id, x => x with { Tasks = [.. t] })).Labor;
        Assert.Equal((9m, 13m, 2), (With(Task(1, "А", 5), Task(1, "Б", 4), Task(2, "А", 4)).Duration, With(Task(1, "А", 5), Task(1, "Б", 4), Task(2, "А", 4)).ManHours, With(Task(1, "А", 5), Task(1, "Б", 4), Task(2, "А", 4)).Shifts));
        Assert.Equal(9, With(Task(1, "А", 5), Task(1, "А", 4)).Duration);
    }

    // ---------- Д24 ----------

    private static readonly string[] Head = ["Производитель", "Артикул", "Наименование", "Оптовая цена", "Дилерская цена", "Валюта", "Наличие", "Дата цены", "Наличие проверено", "Аналог для"];
    private static IReadOnlyList<PriceLine> Price(string supplier, DateOnly date, params object?[][] rows)
    {
        var sheet = Xlsx.Read(Xlsx.Write("Прайс", Head, rows));
        var (header, map) = Pricing.Guess(sheet);
        Assert.Equal(Head.Length, map.Count);
        return Pricing.Preview(sheet, header, map, supplier, "KZT", date, "прайс.xlsx");
    }

    [Fact]
    public void D24_new_price_updates_only_the_working_edition()
    {
        var camera = EquipmentModel.Create(DeviceType.Camera, "Тест", "CAM-1", "проверка");
        var s = Bare();
        for (int i = 0; i < 10; i++) { (s, var d) = ProjectCommands.AddDevice(s, DeviceType.Camera, s.Floors.Keys.Single(), new(i, 0), 3); s = Info(EquipmentEditor.SetModel(s, d, camera), d, x => x with { Work = Work.None }); }
        (s, var id) = EstimateEditor.Create(s, "Стандарт", EstimateDefaults.Template());
        (s, var other) = EstimateEditor.Create(s, "Эконом", EstimateDefaults.Template());

        var rates = Pricing.ParseRates(Xlsx.Read(Xlsx.Write("Курсы", ["Валюта", "Дата", "Курс", "Единиц", "Направление"], [["USD", "20.12.2026", 500, 1, "₸ за валюту"], ["RUB", "20.12.2026", 0.2, 1, "валюта за ₸"], ["CNY", "20.12.2026", 700, 10, ""]])), "курсы.xlsx");
        Assert.Equal([500m, 5m, 70m], rates.Select(r => r.TengePerUnit));
        var book = PriceBook.Empty.Import(rates).Import([.. Price("Поставщик 1", new(2026, 12, 20), ["Тест", "CAM-1", "Камера", 1, null, "USD", "12 шт", "20.12.2026", "21.12.2026", ""]).Select(l => l.Item!)]);
        // Снимок цены за единицу 1 $ при курсе 500 даёт 500 ₸; партия из 10 единиц — 5 000 ₸.
        var match = Assert.Single(Pricing.Match(book, Pricing.Targets(s, s.Estimates[id]), false, Day));
        Assert.Equal((500m, "12 шт", new DateOnly(2026, 12, 21)), (match.Auto!.Tenge!.Value, match.Auto.Item.Availability, match.Auto.Item.CheckedAt!.Value));
        s = EstimateEditor.SetPrice(s, id, Pricing.Snapshot(match.Target, match.Auto));
        Assert.Equal(5000, Calc(s, id).Finance.Total);
        (s, var approved) = EstimateEditor.Approve(s, id, null, "", Now);

        // Загрузка новой цены не меняет ничего, пока инженер её не перенёс.
        book = book.Import([.. Price("Поставщик 1", new(2026, 12, 22), ["Тест", "CAM-1", "Камера", 1.2, null, "USD", "3 шт", "22.12.2026", null, ""]).Select(l => l.Item!)]);
        Assert.Equal(5000, Calc(s, id).Finance.Total);
        Assert.Equal(2, book.History(book.Current.Single()).Count);
        match = Pricing.Match(book, Pricing.Targets(s, s.Estimates[id]), false, Day).Single();
        s = EstimateEditor.SetPrice(s, id, Pricing.Snapshot(match.Target, match.Auto!));
        Assert.Equal((6000m, 5000m), (Calc(s, id).Finance.Total, s.Revisions[approved.Id].Result.Finance.Total));
        Assert.Null(match.Auto!.Item.CheckedAt);
        // Прежняя цена другого варианта закреплена, а справочник проекта получил новую: её видит сравнение моделей.
        Assert.Equal(500, s.Estimates[other].Prices.Single().Cost);
        Assert.Equal(600, s.Models[camera.Id][Param.PurchasePrice]);
        // Утверждённая редакция открывается без прайса и каталога.
        Assert.Equal(5000, Reopen(s).Revisions[approved.Id].Result.Finance.Total);
        Assert.Contains("1 USD = 500 ₸", approved.Result.Rows.Single().PriceSource);
    }

    [Fact]
    public void D24_ambiguous_article_waits_for_a_choice_and_suppliers_are_compared()
    {
        var target = new PriceTarget("model:x", "Камера Тест CAM-1", "Тест", "CAM-1", null);
        var lines = Price("Поставщик 1", Day, ["Тест", "CAM-1", "белая", 100, 90, "", "", null, null, ""], ["Тест", "CAM 1", "чёрная", 110, 95, "", "", null, null, ""], ["Тест", "CAM-2", "нет цены", "по запросу", null, "", "", null, null, ""], ["Другой", "X-7", "замена", 70, null, "", "есть", null, null, "CAM-1"]);
        Assert.NotNull(lines[0].Warning);
        Assert.Null(lines[2].Item);
        Assert.Contains("не цена", lines[2].Problem);
        var book = PriceBook.Empty.Import([.. lines.Select(l => l.Item).OfType<SupplierItem>()]);
        var match = Pricing.Match(book, [target], false, Day).Single();
        Assert.Null(match.Auto);
        Assert.Equal("нужен выбор", match.State);
        Assert.Equal([false, false, true], match.Offers.Select(o => o.Analog));
        Assert.Equal([90m, 95m, 70m], Pricing.Match(book, [target], true, Day).Single().Offers.Select(o => o.Tenge!.Value));

        // Одно предложение у другого поставщика и валюта без курса.
        var usd = PriceBook.Empty.Import([.. Price("Поставщик 2", Day, ["Тест", "CAM-1", "", 1, null, "USD", "", null, null, ""]).Select(l => l.Item!)]);
        match = Pricing.Match(usd, [target], false, Day).Single();
        Assert.Null(match.Auto);
        Assert.Contains("нет курса", Assert.Throws<DomainException>(() => Pricing.Snapshot(target, match.Offers[0])).Message);
        // Один и тот же столбец нельзя отдать двум полям, отрицательная и нулевая цена не загружаются.
        Assert.Contains("не цена", Price("П", Day, ["Тест", "Z", "", -5, null, "", "", null, null, ""])[0].Problem);

        var store = new PriceStore(_dir);
        store.Save(book);
        store.Save(new EstimateTemplate(EstimateSamples.Priced(), Proposal.Empty with { Company = "Тест" }, [1, 2], "logo.png"));
        var again = new PriceStore(_dir);
        Assert.Null(again.Load());
        Assert.Equal((book.Items.Count, "Тест", 500m), (again.Book.Items.Count, again.Template.Company.Company, again.Template.Estimate.Rates[0].Rate!.Value));
    }

    [Fact]
    public void Route_comparison_uses_project_prices_and_work_rates()
    {
        var (s, _) = Straight(10, EstimateDefaults.Template().Edit(WorkBasis.CableMeter, 500));
        var line = s.Lines.Keys.Single();
        s = EstimateSamples.CablePrice(s, 100);
        var devices = s.Devices.Keys.ToList();
        string text = AutoRoute.Find(s, devices[0], devices[1], s.Lines[line].CableTypeId, 2.5, null).Prices;
        Assert.Contains("прокладка 500 ₸/м", text);
        Assert.Contains("100 ₸/м", text);
    }

    // ---------- Д25 ----------

    private static byte[] Logo => Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNkYPhfDwAChwGA60e6kgAAAABJRU5ErkJggg==");
    private static ClientOffer Offer(ProjectState s, bool draft = true, string? system = null) => ClientOffer.Create(Calc(s), s.Proposal ?? Proposal.Empty, null, Day, draft ? "Рабочая редакция" : "Редакция 1", draft, system);

    private static readonly string[] Marks = ["ЗАМЕТКА-7731", "ПОСТАВЩИК-7732", "РАБОТНИК-7733", "ПРАВКА-7734", "ИСТОЧНИК-7735"];
    /// <summary>Контрольные числа: закупка 1234,56; ставка 4321; прибыль и себестоимость считаются из них.</summary>
    private static ProjectState D25()
    {
        var s = EstimateSamples.Scenario4b(Pdf);
        var id = First(s).Id;
        string key = Calc(s).Rows.Single(r => r.Section == Section.Equipment && r.Name.Contains("Камера")).Key;
        var model = s.Devices.Values.First(d => d.Info.Supply == Supply.Purchase && d.Type == DeviceType.Camera).Info.ModelId;
        s = EstimateSamples.CustomerCable(s);
        s = EstimateEditor.SetPrice(s, id, new($"model:{model}", 1234.56m, null, Marks[1], "KZT", 1234.56m, 1, Day, null, "", null, Marks[4]));
        s = EstimateEditor.SetEdit(s, id, key, e => e with { Markup = 37.77m, Note = Marks[3] });
        s = s.Update(id, v => v with { Tasks = [new(Guid.NewGuid(), "Монтаж", 1, [new(Marks[2], 7, 4321)])], Extras = [new(Guid.NewGuid(), "Подъёмник внутренний", "ч", 1, 7654.32m, null, true, null, null, Marks[4])] });
        return s with { Proposal = Proposal.Empty with { Bin = "123456789012", Customer = "Клиент <А> & Б", ServiceNotes = Marks[0], Terms = "Первая строка\nВторая строка с очень длинным словом сверхвысокопревосходительствоименование и текстом для переноса по нескольким строкам документа" } };
    }

    private static string Solid(string t) => new([.. t.Where(c => !char.IsWhiteSpace(c) && c != '\u00ad')]);
    /// <summary>Все распакованные части файла одной строкой: независимая проверка без кода программы.</summary>
    private static string Everything(byte[] file, ReportFormat f)
    {
        var text = new StringBuilder();
        if (f == ReportFormat.Pdf)
        {
            using var pdf = new PdfDocument(file);
            for (int i = 0; i < pdf.PageCount; i++) text.Append(pdf.PageText(i));
            foreach (var p in pdf.Inspect().Properties) text.Append(p.Value);
            // Случайные номера документа и время создания могут сами содержать цифры «4321», это не утечка.
            text.Append(System.Text.RegularExpressions.Regex.Replace(Encoding.UTF8.GetString(file),
                @"[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12}|/ID\s*\[\s*<[0-9A-Fa-f]{32}>\s*<[0-9A-Fa-f]{32}>\s*\]|\(D:\d{14}", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase));
            text.Append(Encoding.BigEndianUnicode.GetString(file));
        }
        else
        {
            using var zip = new ZipArchive(new MemoryStream(file));
            foreach (var e in zip.Entries) { text.Append(e.FullName); using var r = new StreamReader(e.Open(), Encoding.UTF8); text.Append(r.ReadToEnd()); }
        }
        return Solid(text.ToString());
    }

    [Fact]
    public void D25_client_files_contain_nothing_internal()
    {
        var s = D25();
        var r = Calc(s);
        var p = s.Proposal!;
        Assert.Equal(7 * 4321m, r.Finance.Salary);
        var secrets = InternalSecrets.From(r, p, First(s));
        foreach (var m in Marks) Assert.Contains(m, secrets.Texts);
        // Внутренняя копия содержит контрольные значения.
        var inner = Releases.Build(InternalDocument.Create(r, p, Day, "Рабочая редакция", [], Check(s), []), "Внутренняя", All, null);
        string[] numbers = ["1234.56", "4321", "37.77", r.Finance.Profit.ToString(System.Globalization.CultureInfo.InvariantCulture), r.Finance.Cost.ToString(System.Globalization.CultureInfo.InvariantCulture), "7654.32"];
        string control = Everything(inner[0].Data, ReportFormat.Xlsx);
        Assert.All(Marks.Concat(numbers), x => Assert.Contains(x, control));

        foreach (var logo in new[] { null, Logo })
        {
            var offer = ClientOffer.Create(r, p, logo, Day, "Рабочая редакция", true);
            foreach (var f in Releases.Build(offer.ToReport(), "КП", All, secrets))
            {
                Assert.True(f.Verdict!.Clean, f.Verdict.Text);
                string all = Everything(f.Data, Enum.Parse<ReportFormat>(Path.GetExtension(f.Name)[1..], true));
                foreach (var x in Marks.Concat(numbers).Concat(numbers.Select(n => n.Replace('.', ',')))) Assert.DoesNotContain(x, all);
                Assert.Contains("123456789012", all);
                Assert.Contains(f.Name.EndsWith("xlsx") ? offer.Total.ToString(System.Globalization.CultureInfo.InvariantCulture) : Solid(Report.Show(offer.Total)), all);
                Assert.Contains("ЧЕРНОВИК", all);
            }
        }
    }

    [Fact]
    public void Offer_has_no_terms_until_the_user_enters_them()
    {
        var s = D25();
        var v = First(s);
        bool Terms(Proposal p, params PaymentPart[] payments) => ClientOffer.Create(Calc(s.Update(v.Id, x => x with { Settings = x.Settings with { Payments = [.. payments] } })), p, null, Day, "", true)
            .ToReport().Blocks.OfType<ReportHeading>().Any(h => h.Text == "Условия");
        Assert.False(Terms(Proposal.Empty));
        Assert.True(Terms(Proposal.Empty, new PaymentPart("Аванс", 100)));
        Assert.True(Terms(Proposal.Empty with { ValidDays = 5 }));
    }

    [Fact]
    public void Landscape_pdf_page_holds_the_whole_table()
    {
        var s = D25();
        using var pdf = new PdfDocument(ReportFiles.Write(InternalDocument.Create(Calc(s), s.Proposal!, Day, "", [], [], []), ReportFormat.Pdf));
        var (w, h) = pdf.PageSize(0);
        Assert.True(w > h && Math.Abs(w - 842) < 1);
        Assert.Contains("Основание и условия", pdf.PageText(1));
    }

    [Fact]
    public void D25_foreign_parts_and_leaks_are_found_in_the_ready_file()
    {
        var s = D25();
        var p = s.Proposal!;
        var secrets = InternalSecrets.From(Calc(s), p, First(s));
        var report = Offer(s).ToReport();
        byte[] Tamper(ReportFormat f, Action<ZipArchive> change)
        {
            var m = new MemoryStream();
            m.Write(ReportFiles.Write(report, f));
            using (var zip = new ZipArchive(m, ZipArchiveMode.Update, true)) change(zip);
            return m.ToArray();
        }
        void Part(ZipArchive z, string name, string text) { using var w = new StreamWriter(z.CreateEntry(name).Open()); w.Write(text); }
        void Replace(ZipArchive z, string name, string from, string to)
        {
            string text; using (var r = new StreamReader(z.GetEntry(name)!.Open())) text = r.ReadToEnd();
            Assert.Contains(from, text);
            z.GetEntry(name)!.Delete(); Part(z, name, text.Replace(from, to));
        }
        FileVerdict X(Action<ZipArchive> c, ReportFormat f = ReportFormat.Xlsx) => ClientFileCheck.Check(Tamper(f, c), f, report, secrets);
        Assert.Contains("xl/comments1.xml", Assert.Single(X(z => Part(z, "xl/comments1.xml", "<a/>")).Unread));
        Assert.Contains("docProps/core.xml", X(z => Part(z, "docProps/core.xml", "<a>автор</a>"), ReportFormat.Docx).Text);
        Assert.False(X(z => Replace(z, "xl/workbook.xml", "sheetId=\"1\"", "sheetId=\"1\" state=\"hidden\"")).Clean);
        Assert.False(X(z => Replace(z, "xl/worksheets/sheet1.xml", "</sheetData>", "<row><c><f>1234.56*2</f><v>2469.12</v></c></row></sheetData>")).Clean);
        Assert.False(X(z => Replace(z, "word/document.xml", "<w:body>", "<w:body><!-- закупка --><w:p><w:r><w:rPr><w:vanish/></w:rPr><w:t>ПОСТАВЩИК</w:t></w:r></w:p>"), ReportFormat.Docx).Clean);
        Assert.False(ClientFileCheck.Check(ReportFiles.Write(report with { Blocks = [.. report.Blocks, new ReportText("прибыль 30 %")] }, ReportFormat.Pdf), ReportFormat.Pdf, report, secrets).Clean);
        Assert.NotEmpty(ClientFileCheck.Check([1, 2, 3], ReportFormat.Pdf, report, secrets).Unread);
        // Служебная заметка, вставленная в условия предложения, не выпускается.
        var bad = s with { Proposal = p with { Terms = $"Условия. {Marks[0]}" } };
        Assert.Contains(Marks[0], Assert.Throws<VisitFileException>(() => Releases.Build(Offer(bad).ToReport(), "КП", All, secrets)).Message);
    }

    // ---------- Д26 ----------

    [Fact]
    public void D26_rounding_markup_and_undefined_percent()
    {
        Assert.Equal((1.01m, -1.01m, 1.00m), (Money.Round(1.005m), Money.Round(-1.005m), Money.Round(1.0049m)));
        var s = Bare();
        (s, var id) = EstimateEditor.Create(s, "Стандарт", EstimateDefaults.Template() with { Settings = new() { MaterialMarkup = 10, Discount = 10 } });
        string sys = Systems.Name(SystemKind.Cctv);
        s = EstimateEditor.AddManual(s, id, new(Guid.NewGuid(), Section.Material, sys, "Позиция", "шт", 1, 100, null, null, ""));
        string key = Calc(s).Rows.Single().Key;
        Assert.Equal(99, Calc(s).Finance.Total);
        s = EstimateEditor.SetEdit(s, id, key, e => e with { Markup = 20 });
        var f = Calc(s).Finance;
        Assert.Equal((108m, 8m, 8m, 7.41m), (f.Total, f.Profit, f.Markup!.Value, Money.Round(f.Margin!.Value)));

        // Нулевая себестоимость и нулевая выручка.
        Assert.Null(Calc(EstimateEditor.SetEdit(s, id, key, e => e with { Cost = 0, Price = 50 })).Finance.Markup);
        var free = Calc(EstimateEditor.SetEdit(s, id, key, e => e with { Price = 0 })).Finance;
        Assert.Null(free.Margin);
        Assert.Equal("Не определено", Money.Percent(free.Margin));

        // Налог сверху и в цене; график платежей сходится с итогом до тиына.
        s = EstimateEditor.SetEdit(s, id, key, e => e with { Price = 100.01m, Discount = 0 });
        var top = s.Update(id, v => v with { Settings = v.Settings with { Tax = TaxMode.OnTop, TaxRate = 10 } });
        Assert.Equal((100.01m, 10.00m, 110.01m), (Calc(top).Finance.Revenue, Calc(top).Finance.Tax, Calc(top).Finance.Total));
        Assert.Empty(Offer(top).Payments);
        top = top.Update(id, v => v with { Settings = v.Settings with { Payments = [new("Аванс", 70), new("После сдачи работ", 30)] } });
        Assert.Equal([77.01m, 33.00m], Offer(top).Payments.Select(p => p.Amount));
        var inside = Calc(s.Update(id, v => v with { Settings = v.Settings with { Tax = TaxMode.Inside, TaxRate = 10 } })).Finance;
        Assert.Equal((90.92m, 9.09m, 100.01m), (inside.Revenue, inside.Tax, inside.Total));
        Assert.Contains(Check(s.Update(id, v => v with { Settings = v.Settings with { Payments = [new("Аванс", 60)] } })), i => i.Reason.Contains("100 %"));
    }

    // ---------- Д27 ----------

    [Fact]
    public void D27_condition_is_charged_once_and_problems_are_found()
    {
        var template = EstimateDefaults.Template().Edit(WorkBasis.CableMeter, 500, 0.1m).Factor("Выше 3 м", 1.5m).Factor("Выше 5 м", 2);
        var (s, segment) = Straight(10, template);
        var id = First(s).Id;
        s = Mark(s, segment, "Выше 3 м");
        Assert.Equal(7500, Calc(s).Finance.Total);
        var high = First(s).Condition("Выше 3 м").Id;
        var included = s.Update(id, v => v with { Rates = [.. v.Rates.Select(r => r.Basis == WorkBasis.CableMeter ? r with { IncludedConditions = [high] } : r)] });
        var row = Calc(included).Rows.Single();
        Assert.Equal((5000m, 1m), (row.Amount, row.Factor));
        Assert.Contains("учтено в ставке", row.Reasons);

        // Вышка: отдельной строкой или в цене работ; внутренняя аренда ровно один раз.
        ExtraCost Lift(bool inside) => new(Guid.NewGuid(), "Автовышка", "ч", 2, 3000, inside ? null : 3000, inside, null, high, "проверка");
        var apart = Calc(s.Update(id, v => v with { Extras = [Lift(false)] }));
        Assert.Equal((11000m, 6000m), (apart.Finance.Total, apart.Finance.Extras));
        Assert.Contains("оплачено отдельной строкой", apart.Rows.Single(r => r.Section == Section.Work).Reasons);
        var within = Calc(s.Update(id, v => v with { Extras = [Lift(true)] }));
        Assert.Equal((5000m, 6000m), (within.Finance.Total, within.Finance.Extras));

        // Норма времени меняет трудозатраты, а не цену.
        Assert.Equal(1, Calc(s).Labor.NormHours);
        Assert.Equal((2m, 7500m), (Calc(s.Update(id, v => v.Edit(WorkBasis.CableMeter, 500, 0.2m))).Labor.NormHours, Calc(s.Update(id, v => v.Edit(WorkBasis.CableMeter, 500, 0.2m))).Finance.Total));

        // Два условия одной группы: сумма не выдумывается, проверка просит выбрать.
        var clash = Mark(s, segment, "Выше 5 м", keep: true);
        Assert.Null(Calc(clash).Rows.Single().Amount);
        Assert.Contains(Check(clash), i => i.Code == IssueCode.EstimateRule && i.Severity == Severity.Critical && i.Reason.Contains("взаимоисключающие"));
        Assert.Equal(10000, Calc(Mark(s, segment, "Выше 5 м")).Finance.Total);

        // Удаление, правка количества и дубль видны вместе с исходным количеством.
        string key = Calc(s).Rows.Single().Key;
        var removed = EstimateEditor.RemoveRow(s, id, key);
        Assert.Contains(Check(removed), i => i.Code == IssueCode.EstimateMissing && i.Limit == "в проекте 10 м");
        var edited = EstimateEditor.SetEdit(s, id, key, e => e with { Quantity = 8 });
        Assert.Contains(Check(edited), i => i.Code == IssueCode.EstimateQuantity && i.Fact == "8 м" && i.Limit == "10 м");
        Assert.Equal((8m, 10m), (Calc(edited).Rows.Single().Quantity, Calc(edited).Rows.Single().ProjectQuantity!.Value));
        var twice = EstimateEditor.AddManual(s, id, new(Guid.NewGuid(), Section.Work, Calc(s).Rows.Single().System, "Прокладка кабеля", "м", 10, null, 500, key, ""));
        var duplicate = Check(twice).Single(i => i.Code == IssueCode.EstimateDuplicate);
        Assert.Equal(7500, Calc(Fixes.For(twice, duplicate, []).Single().Apply(twice)).Finance.Total);
        var trips = s.Update(id, v => v with { Extras = [Lift(true), Lift(true)] });
        Assert.Contains(Check(trips), i => i.Code == IssueCode.EstimateDuplicate && i.Object.Contains("Автовышка"));

        // Удалённое условие: коэффициент исчезает, ошибки расчёта нет.
        Assert.Equal(5000, Calc(s.Update(id, v => v with { Conditions = [.. v.Conditions.Where(c => c.Id != high)] })).Finance.Total);
    }

    [Fact]
    public void Work_is_split_by_height_walls_and_missing_conditions()
    {
        var template = EstimateDefaults.Template().Edit(WorkBasis.CableMeter, 100).Edit(WorkBasis.WallPass, 1000).Edit(WorkBasis.Install, 2000).Factor("Выше 3 м", 2).Factor("Бетон", 1.5m);
        var s = Bare();
        var f = s.Floors.Keys.Single();
        (s, var a) = ProjectCommands.AddDevice(s, DeviceType.Cabinet, f, new(0, 0), 1);
        (s, var b) = ProjectCommands.AddDevice(s, DeviceType.Camera, f, new(10, 0), 1);
        s = RouteEditor.AddLine(s, f, [new AtDevice(a), new AtDevice(b)], s.CableTypes.Values.First(c => c.Medium == CableMedium.Twisted).Id, 5).State;
        (s, var wall) = ProjectCommands.AddObject(s, PlanObjectKind.Wall, f, [new(5, -5), new(5, 5)]);
        s = s with { PlanObjects = s.PlanObjects.SetItem(wall, s.PlanObjects[wall] with { Height = 6 }) };
        s = EstimateEditor.Create(EstimateSamples.CustomerCable(s), "Стандарт", template).State;
        var cable = Calc(s).Rows.Where(r => r.Key.Contains("|CableMeter|")).ToList();
        // 10 м на высоте 5 м и по 1,99 м подъёмов выше 3,01 м; остальное внизу.
        Assert.Equal([4.02m, 13.98m], cable.Select(r => r.Quantity));
        var pass = Calc(s).Rows.Single(r => r.Key.Contains("|WallPass|"));
        Assert.Contains("не указано условие «Материал стен»", pass.Problem);
        Assert.Contains(Check(s), i => i.Code == IssueCode.EstimatePrice && i.Severity == Severity.NotChecked && i.Reason.Contains("Материал стен"));
        pass = Calc(Mark(s, wall, "Бетон")).Rows.Single(r => r.Key.Contains("|WallPass|"));
        Assert.Equal((1500m, (string?)null), (pass.Amount, pass.Problem));
    }

    // ---------- Д28 ----------

    [Fact]
    public void D28_two_offers_differ_only_by_the_device()
    {
        var s = Bare();
        var f = s.Floors.Keys.Single();
        var model = CatalogSeed.TestModels.Single(m => m.Name == "Камера 4 Мп, 4 мм").With(Param.PurchasePrice, 25000, "проверка").With(Param.SalePrice, (double?)null, "");
        (s, var cam) = ProjectCommands.AddDevice(s, DeviceType.Camera, f, new(5, 5), 3);
        s = EquipmentEditor.SetModel(s, cam, model);
        (s, var old) = ProjectCommands.AddDevice(s, DeviceType.Camera, f, new(9, 5), 3);
        s = Info(s, old, i => i with { Supply = Supply.Existing, Condition = Condition.Working, Work = Work.Dismantle });
        var template = EstimateDefaults.Template().Edit(WorkBasis.Install, 55000).Edit(WorkBasis.Dismantle, 5000);
        (s, var provided) = EstimateEditor.Create(s, "Поставка заказчика", template with { Settings = new() { CustomerSupplies = true } });
        (s, var bought) = EstimateEditor.Create(s, "С закупкой", template);
        EstimateResult a = Calc(s, provided), b = Calc(s, bought);
        Assert.Equal((60000m, 85000m), (a.Finance.Total, b.Finance.Total));
        Assert.Equal(25000, EstimateEditor.Compare(a, b).Single().Delta);
        Assert.Equal(5000, Assert.Single(b.Rows, r => r.Key.Contains("|Dismantle|")).Amount);
        Assert.Contains("4 Мп", a.Provided.Single().Name);

        // Замена модели в одном варианте не меняет остальные; обзор считается по модели варианта.
        (s, _) = ProjectCommands.AddObject(s, PlanObjectKind.Zone, f, [new(6, 2), new(14, 2), new(14, 8), new(6, 8)]);
        (s, var economy) = EstimateEditor.Create(s, "Эконом", s.Estimates[bought]);
        var wide = CatalogSeed.TestModels.Single(m => m.Name == "Камера 2 Мп, 2,8 мм").With(Param.PurchasePrice, 10000, "проверка").With(Param.SalePrice, (double?)null, "");
        string kept = Json(Calc(s, bought));
        s = EstimateEditor.Substitute(s, economy, model.Id, wide);
        Assert.Equal(70000, Calc(s, economy).Finance.Total);
        Assert.Equal(kept, Json(Calc(s, bought)));
        var zone = s.PlanObjects.Values.Single(o => o.Kind == PlanObjectKind.Zone);
        Assert.NotEqual(Coverage.Of(s, zone).Map.Covered, Coverage.Of(EstimateEditor.Applied(s, s.Estimates[economy]), zone).Map.Covered);
        var comparison = VariantComparison.Create(s, [.. s.Estimates.Values.OrderBy(v => v.Order).Select(v => (v, Estimator.Calculate(s, v)))], Proposal.Empty, null, Day, true);
        Assert.Contains("С нужной плотностью, %", comparison.Texts());
        Assert.All(Releases.Build(comparison, "Сравнение", All, new([])), x => Assert.True(x.Verdict!.Clean));
    }

    // ---------- Д29 ----------

    [Fact]
    public void D29_whole_coils_remainders_and_existing_materials()
    {
        ProjectState Make(double extra)
        {
            var s = EstimateSamples.CablePrice(Samples.Scenario15(Pdf), 100) with { Stock = ImmutableDictionary<Guid, CableStock>.Empty.Add(new(1, 0, 0, new byte[8]), new(new(1, 0, 0, new byte[8]), true, null, 305, null, "")) };
            if (extra > 0)
            {
                var end = s.Nodes.Values.Single(n => n.DeviceId is null && Math.Abs(n.X - 26) < 1e-6 && Math.Abs(n.Y - 14.5) < 1e-6).Id;
                s = RouteEditor.SetSegmentPlanLength(s, s.Segments.Values.Single(x => x.Kind == SegmentKind.Cable && (x.NodeA == end || x.NodeB == end) && Math.Abs(Calculator.PlanLength(s, x) - 10) < 1e-6).Id, 10 + extra);
            }
            return EstimateEditor.Create(s, "Стандарт", EstimateDefaults.Template()).State;
        }
        foreach (var (extra, cut, rest) in new[] { (0.0, 8500m, 22000m), (5.0, 9050m, 21450m) })
        {
            var r = Calc(Make(extra));
            var coil = r.Purchases.Single(p => p.Key.StartsWith("cable:"));
            Assert.Equal((305m, 30500m, rest), (coil.Quantity, coil.Cost, coil.RemainderCost));
            Assert.Equal(cut, r.Rows.Single(x => x.Key.StartsWith("cable|")).Amount); // клиент платит за отрезанные метры
        }

        // Десять единиц материала: три есть у исполнителя, две даёт заказчик.
        var s = Bare();
        for (int i = 0; i < 10; i++) (s, _) = ProjectCommands.AddDevice(s, DeviceType.Camera, s.Floors.Keys.Single(), new(i, 0), 3);
        var norm = new MaterialNorm(Guid.NewGuid(), "Коробка", "шт", NormBasis.Device, 1, null, "проверка", 1);
        s = s with { Norms = s.Norms.Add(norm.Id, norm) };
        s = EstimateEditor.Create(s, "Стандарт", EstimateDefaults.Template() with { Prices = [new($"norm:{norm.Id}", 200, null, "", "KZT", 200, 1, null, null, "", null, "проверка")] }).State;
        string key = Calc(s).Rows.Single(r => r.Section == Section.Material).Key;
        s = EstimateEditor.SetSupply(s, key, 3, 2, "");
        var box = Calc(s);
        var line = box.Rows.Single(r => r.Section == Section.Material);
        Assert.Equal((8m, 3m, 1600m), (line.Quantity, line.OwnQuantity, line.CostTotal));
        Assert.Equal((5m, 1000m), (box.Purchases.Single(p => p.Name == "Коробка").Quantity, box.Purchases.Single(p => p.Name == "Коробка").Cost));
        Assert.Equal((600m, 2m), (box.Finance.OwnCost, box.Provided.Single().Quantity));
    }

    [Fact]
    public void D29_shared_tray_is_counted_once_and_parts_equal_the_summary()
    {
        var s = EstimateSamples.CablePrice(Samples.Scenario15(Pdf), 100) with { Norms = ImmutableDictionary<Guid, MaterialNorm>.Empty };
        s = s with { TrayTypes = s.TrayTypes.SetItems(s.TrayTypes.Values.Select(t => KeyValuePair.Create(t.Id, t with { Price = 1000 }))) };
        var second = s.Devices.Values.Last(d => d.Type == DeviceType.Camera);
        s = s with { Devices = s.Devices.SetItem(second.Id, second with { OwnSystem = SystemKind.Access }) };
        s = EstimateEditor.Create(s, "Стандарт", EstimateSamples.Priced() with { Settings = new() { Tax = TaxMode.OnTop, TaxRate = 7.77m } }).State;
        var r = Calc(s);
        Assert.Equal(["Видеонаблюдение", "СКС", "СКУД", Materials.Shared], r.Systems.Select(x => x.System));
        Assert.Equal(20, r.Rows.Where(x => x.Key.StartsWith("tray|")).Sum(x => x.Quantity));
        Assert.Equal((Materials.Shared, 20m), (r.Rows.Single(x => x.Key.Contains("|TrayMeter|")).System, r.Rows.Single(x => x.Key.Contains("|TrayMeter|")).Quantity));
        Assert.Equal(r.Finance.Total, r.Systems.Sum(x => Offer(s, system: x.System).Total));
        Assert.Equal(r.Rows.Sum(x => x.Amount), r.Systems.Sum(x => x.Net));
        Assert.Equal((100m, 10000m), (r.Purchases.Single(p => p.Key.StartsWith("cable:")).Quantity, r.Purchases.Single(p => p.Key.StartsWith("cable:")).Cost)); // одна бухта на обе системы

        // Существующий лоток не покупается и не монтируется.
        var kept = s with { Segments = s.Segments.ToImmutableDictionary(x => x.Key, x => x.Value with { Existing = x.Value.Kind == SegmentKind.Tray }) };
        Assert.DoesNotContain(Calc(Reopen(kept)).Rows, x => x.Key.StartsWith("tray|") || x.Key.Contains("|TrayMeter|"));
    }

    // ---------- Д30 ----------

    [Fact]
    public void D30_full_check_and_release_policy()
    {
        var s = EstimateSamples.Scenario11b(Pdf);
        // Критическая ошибка на скрытом этаже и пустой обязательный параметр во втором здании.
        (s, var attic) = ProjectCommands.AddFloor(s, "Этаж 2", 3);
        (s, var ground) = ProjectCommands.AddBuilding(s, "Пристройка", "Этаж 1", 0);
        var small = EquipmentModel.Create(DeviceType.Switch, "Тест", "Слабый", "проверка", (Param.Ports, 8), (Param.PoePorts, 8), (Param.PoePerPortW, 30), (Param.PoeBudgetW, 10), (Param.PortMbps, 1000), (Param.PurchasePrice, 1000));
        var heavy = s.ModelOf(s.Devices.Values.First(d => d.Type == DeviceType.Camera))!;
        (s, var sw) = ProjectCommands.AddDevice(s, DeviceType.Switch, attic, new(5, 5), 3);
        s = EquipmentEditor.SetModel(s, sw, small);
        (s, var cam) = ProjectCommands.AddDevice(s, DeviceType.Camera, attic, new(8, 5), 3);
        s = EquipmentEditor.SetModel(s, cam, heavy);
        (s, var line) = RouteEditor.AddLine(s, attic, [new AtDevice(cam), new AtDevice(sw)], s.CableTypes.Values.Single(c => c.Name == "UTP Cat.5e").Id, 3);
        s = NetworkEditor.SetPort(s, line, false, new(sw, 1));
        (s, var blank) = ProjectCommands.AddDevice(s, DeviceType.Switch, ground, new(5, 5), 1);
        var report = CheckReport.Create(s);
        Assert.Contains(report.Issues, i => i.Severity == Severity.Critical && i.Id == sw);
        Assert.Contains(report.Issues, i => i.Severity == Severity.NotChecked && i.Id == blank);
        var verdict = ReleasePolicy.Evaluate(s, report);
        Assert.False(verdict.Final);

        // Черновик с пометкой возможен.
        (var drafted, var draft) = EstimateEditor.Approve(s, First(s).Id, report, "", Now);
        Assert.False(draft.Final);
        Assert.Contains("ЧЕРНОВИК", Everything(Releases.Build(Offer(drafted).ToReport(), "КП", [ReportFormat.Docx], new([]))[0].Data, ReportFormat.Docx));

        // Исправление во время проверки: прежний результат устарел и не заменяет новый.
        var fixedState = RouteEditor.DeleteDevice(RouteEditor.DeleteDevice(RouteEditor.DeleteDevice(s, cam), sw), blank);
        Assert.Contains("устарела", ReleasePolicy.Evaluate(fixedState, report).Blocks.Single());
        Assert.Null(CheckReport.Newer(null, report, fixedState));
        var fresh = CheckReport.Create(fixedState);
        Assert.Same(fresh, CheckReport.Newer(report, fresh, fixedState));
        Assert.DoesNotContain(fresh.Issues, i => i.Severity == Severity.Critical);

        // Предупреждения и необязательные проверки закрывает решение инженера, критические — только исправление.
        Assert.Throws<DomainException>(() => ReleasePolicy.Decide(s, report.Issues.First(i => i.Severity == Severity.Critical), "ладно", Now));
        var done = fixedState;
        // Рекомендация решения не требует: в примере наценка не задана.
        var undecided = fresh.Issues.Where(i => i.Severity != Severity.Advice).ToList();
        Assert.All(undecided, i => Assert.True(ReleasePolicy.NeedsDecision(i), $"{i.SeverityName}: {i.Object}. {i.Reason}"));
        foreach (var i in undecided) done = ReleasePolicy.Decide(done, i, "принято", Now);
        Assert.Equal(undecided.Count == 0, ReleasePolicy.Evaluate(fixedState, fresh).Final);
        Assert.True(ReleasePolicy.Evaluate(done, fresh).Final, string.Join("; ", ReleasePolicy.Evaluate(done, fresh).Blocks));
        (done, var final) = EstimateEditor.Approve(done, First(done).Id, fresh, VisitFile.Fingerprint(done), Now);
        Assert.True(final.Final);
        Assert.Equal(VisitFile.Fingerprint(Reopen(done)), final.Fingerprint);
        var offer = ClientOffer.Create(final.Result, final.Proposal, null, Day, final.Title, !final.Final);
        Assert.Equal(Calc(done).Finance.Total, offer.Total);
        Assert.DoesNotContain("ЧЕРНОВИК", offer.ToReport().Texts());

        // Любая правка после проверки снова запрещает окончательный выпуск.
        var touched = EstimateEditor.SetSupply(done, "x", 1, 0, "");
        Assert.False(ReleasePolicy.Evaluate(touched, fresh).Final);
    }

    // ---------- Файл и история ----------

    [Fact]
    public void Estimate_survives_saving_and_records_survive_undo()
    {
        var s = EstimateSamples.Stage4(Pdf);
        var logo = new Attachment(Guid.NewGuid(), "logo.png", VisitFile.Hash(Logo), Logo.Length) { Data = Logo };
        s = s with { Attachments = s.Attachments.Add(logo.Id, logo), Proposal = s.Proposal! with { LogoId = logo.Id } };
        var e = new ProjectEditor(s);
        e.Execute("цена", x => EstimateEditor.SetEdit(x, First(x).Id, Calc(x).Rows[0].Key, r => r with { Discount = 5, Note = "скидка" }));
        e.Record("утверждение", x => EstimateEditor.Approve(x, First(x).Id, null, VisitFile.Fingerprint(x), Now).State);
        e.Undo();
        Assert.Single(e.State.Revisions);
        Assert.NotEqual(e.State.Revisions.Values.Single().Result.Finance.Total, Calc(e.State).Finance.Total);
        e.Redo();
        var again = Reopen(e.State);
        Assert.Equal(VisitFile.Canonical(e.State), VisitFile.Canonical(again));
        foreach (var v in e.State.Estimates.Values) Assert.Equal(Json(Estimator.Calculate(e.State, v)), Json(Estimator.Calculate(again, again.Estimates[v.Id])));
        Assert.Equal(Logo, again.Attachments[logo.Id].Data);
        // Из утверждённой открывается новая рабочая редакция с теми же суммами.
        var (reopened, id) = EstimateEditor.Reopen(again, again.Revisions.Keys.Single());
        Assert.Equal(again.Revisions.Values.Single().Result.Finance.Total, Calc(reopened, id).Finance.Total);
        Assert.False(Calc(again).Incomplete, string.Join("; ", Calc(again).Finance.Missing));
    }

    [Fact]
    public void Format_4_project_opens_and_keeps_its_data()
    {
        var path = Path.Combine(_dir, "старый.visit");
        File.Copy(Path.Combine(AppContext.BaseDirectory, "format-4.visit"), path);
        var s = VisitFile.Load(path).State;
        Assert.Equal((12, 0), (s.Devices.Values.Count(d => d.Type == DeviceType.Camera), s.Estimates.Count));
        Assert.All(s.Segments.Values, x => Assert.False(x.Existing));
        VisitFile.Save(path, s, Path.Combine(_dir, "копии"));
        Assert.Contains(" v4 ", Assert.Single(Directory.GetFiles(Path.Combine(_dir, "копии", s.Id.ToString("D"), "BeforeUpgrade"))));
        Assert.Equal(VisitFile.Canonical(s), VisitFile.Canonical(VisitFile.Load(path).State));
    }
}
