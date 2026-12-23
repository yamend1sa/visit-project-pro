using System.IO;
using Visit.Application;
using Visit.Core;
using Visit.Infrastructure;

namespace Visit.Desktop;

/// <summary>
/// Расчёты всех проверок П01–П15 на установленной программе, её же библиотеками и без сети:
/// VisitProjectPro.exe --selfcheck папка отчёт.txt. В папке лежат проекты «Проверка …», они не меняются. Окно этим не проверяется.
/// </summary>
public static class SelfCheck
{
    /// <returns>Текст отчёта и признак, что всё совпало.</returns>
    public static (string Text, bool Passed) Run(string folder)
    {
        var text = new List<string> { $"{App.ProductName} {typeof(SelfCheck).Assembly.GetName().Version?.ToString(3)}, {Path.GetDirectoryName(Environment.ProcessPath)}", $"{DateTime.Now:dd.MM.yyyy HH:mm}, {Computer.Read().System}", "" };
        bool passed = true;
        int count = 0;
        void Check(string name, object expected, object got)
        {
            bool same = Equals(expected, got);
            passed &= same;
            count++;
            static object Show(object x) => x is bool b ? b ? "да" : "нет" : x;
            text.Add($"{(same ? "совпало  " : "НЕ СОВПАЛО")} {name}: ожидалось {Show(expected)}, получено {Show(got)}");
        }
        string output = Directory.CreateDirectory(Path.Combine(folder, "Результат")).FullName;

        ProjectState Open(string name) => VisitFile.Load(Path.Combine(folder, name + ".visit")).State;
        // Нет одного проекта или он не читается — остальные проверки идут дальше.
        void Part(string code, Action run)
        {
            try { run(); }
            catch (Exception x) when (x is VisitFileException or DomainException or InvalidOperationException or KeyNotFoundException) { passed = false; text.Add($"НЕ ВЫПОЛНЕНА {code}: {Tr.Text(x.Message)}"); }
        }
        static EstimateResult Sum(ProjectState x) => Estimator.Calculate(x, x.Estimates.Values.MinBy(v => v.Order)!);
        static IReadOnlyList<Issue> Issues(ProjectState x) => CheckReport.Create(x).Issues;

        Part("П01", () =>
        {
            var r = Calculator.Calculate(Open("Проверка 1"));
            Check("П01, строк в отчёте о лотках", 1, r.Trays.Count);
            Check("П01, лоток, м", 20.0, Math.Round(r.TrayLength, 6));
            Check("П01, проходов на участке", 30, r.Trays[0].Cables.Count);
            Check("П01, кабель, м", 600.0, Math.Round(r.Net, 6));
        });
        Part("П02", () => Check("П02, 50 м с запасом, м", 59.0, Math.Round(Calculator.Calculate(Open("Проверка 2")).Total, 6)));
        Part("П03", () =>
        {
            var x = ThreeLines();
            var plan = Cutting.Plan(x, Calculator.Calculate(x)).Single().Plan;
            Check("П03, новых бухт", 3, plan.Sources.Count(b => b.IsNew));
            Check("П03, закупка, расход, остаток, м", (915.0, 480.0, 435.0), (plan.Bought, Math.Round(plan.Used, 6), Math.Round(plan.Remainder, 6)));
        });
        Part("П04а", () =>
        {
            var x = Open("Проверка 4а");
            var b = new NetworkMap(x).Balance(x.Devices.Values.Single(d => d.Type == DeviceType.Cabinet));
            Check("П04а, нужно портов, свободно, не хватает", (8, 5, 3), (b.Need, b.Free, b.Deficit));
        });
        Part("П04б", () =>
        {
            var x = Open("Проверка 4б");
            var r = Sum(x);
            Check("П04б, камер в проекте", 12, x.Devices.Values.Count(d => d.Type == DeviceType.Camera));
            Check("П04б, камер в закупке", 6m, r.Rows.Single(i => i.Section == Section.Equipment && i.Name.Contains("Камера")).Quantity);
            Check("П04б, монтажей камер", 8m, r.Rows.Single(i => i.Section == Section.Work && i.Name.StartsWith("Монтаж камеры", StringComparison.Ordinal)).Quantity);
            Check("П04б, дефицит портов сохранён", true, Issues(x).Any(i => i.Code == IssueCode.PortDeficit));
        });
        Part("П05", () =>
        {
            var x = Open("Проверка 5");
            var r = Sum(x);
            var camera = x.Devices.Values.Single(d => d.Type == DeviceType.Camera);
            Check("П05, камер в закупке", 0, r.Rows.Count(i => i.Section == Section.Equipment));
            Check("П05, работ по переносу", 1m, r.Rows.Single(i => i.Key.Contains("|Move|")).Quantity);
            Check("П05, место «До» отличается от «После»", true, camera.Info.MovedFrom is { } from && (from.X, from.Y) != (camera.X, camera.Y));
        });
        Part("П07 и П08", () =>
        {
            string crm = Path.Combine(Path.GetTempPath(), $"visit-selfcheck-{Guid.NewGuid():N}");
            try { Clients(CrmStore.Restore(Path.Combine(folder, "Проверки 7 и 8.visitcrm"), crm).State, Check); }
            finally { if (Directory.Exists(crm)) Directory.Delete(crm, true); }
        });
        Part("П09", () =>
        {
            ProjectState a = ThreeLines(), b = a;
            var piece = new CableStock(Guid.NewGuid(), false, null, 170, 1, "");
            a = a with { Stock = a.Stock.Add(piece.Id, piece) };
            CutPlan Cut(string name, ProjectState x)
            {
                string file = Path.Combine(output, name);
                VisitFile.Save(file, x);
                x = VisitFile.Load(file).State;
                return Cutting.Plan(x, Calculator.Calculate(x)).Single().Plan;
            }
            var (pa, pb) = (Cut("Проверка 9, проект А.visit", a), Cut("Проверка 9, проект Б.visit", b));
            Check("П09, проект А: остатки, м", "10; 145; 145", string.Join("; ", pa.Sources.Select(i => Math.Round(i.Remainder, 6)).Order()));
            Check("П09, новых бухт в А и Б", (2, 3), (pa.Sources.Count(i => i.IsNew), pb.Sources.Count(i => i.IsNew)));
        });
        Part("П10", () =>
        {
            var x = Open("Пример этапа 6");
            string before = VisitFile.Fingerprint(x);
            var camera = x.Devices.Values.First(d => d.Type == DeviceType.Camera && x.Floors[d.FloorId].Order == x.Floors.Values.Max(f => f.Order));
            var shape = Scene3D.Build(x, new NetworkMap(x), new(camera.FloorId, false, SceneDetail.Normal)).Items.Single(i => i.Kind == SceneKind.Device && i.Id == camera.Id);
            Check("П10, камера в 3D на месте из 2D", new Point3(camera.X, -camera.Y, x.Floors[camera.FloorId].Elevation + camera.Z), shape.Anchor);
            Check("П10, вид с камеры построен", true, Coverage.View(x, camera).View is not null);
            Check("П10, проект не изменился", before, VisitFile.Fingerprint(x));
        });
        Part("П11а", () =>
        {
            var editor = new ProjectEditor(Open("Проверка 11а"));
            var sw = editor.State.Devices.Values.Single(d => d.Type == DeviceType.Switch);
            (double, double) Power() => new NetworkMap(editor.State).Budget(editor.State.Devices[sw.Id]) is { } b ? (b.Need, b.Remainder ?? double.NaN) : default;
            Check("П11а, нагрузка и остаток, Вт", (144.0, -24.0), Power());
            var issue = Issues(editor.State).Single(i => i.Code == IssueCode.PoeBudget);
            Check("П11а, замечание указывает на коммутатор", sw.Id, issue.Id);
            var fix = Fixes.For(editor.State, issue, [Switch150(editor.State.ModelOf(sw)!)]).Single();
            Check("П11а, до подтверждения модель прежняя", (144.0, -24.0), Power());
            editor.Execute(fix.Title, fix.Apply);
            Check("П11а, после замены", (144.0, 6.0), Power());
            editor.Undo();
            Check("П11а, после отмены", (144.0, -24.0), Power());
        });
        Part("П11б", () =>
        {
            var editor = new ProjectEditor(Open("Проверка 11б, рабочая копия"));
            string approved = Json(editor.State.Revisions.Values.Single());
            decimal was = Sum(editor.State).Finance.Total;
            var fix = Fixes.For(editor.State, Issues(editor.State).Single(i => i.Code == IssueCode.PoeBudget), [.. editor.State.Models.Values]).Single(f => f.Title.Contains("150"));
            editor.Preview(fix.Apply);
            editor.CancelPreview();
            Check("П11б, просмотр смету не меняет, ₸", was, Sum(editor.State).Finance.Total);
            editor.Execute(fix.Title, fix.Apply);
            Check("П11б, замена добавляет, ₸", 10000m, Sum(editor.State).Finance.Total - was);
            editor.Undo();
            Check("П11б, после отмены, ₸", was, Sum(editor.State).Finance.Total);
            Check("П11б, утверждённая редакция не изменилась", true, approved == Json(editor.State.Revisions.Values.Single()));
        });
        Part("П12", () =>
        {
            var editor = new ProjectEditor(Open("Проверка 12"));
            var issues = Issues(editor.State);
            var missing = issues.Single(i => i.Code == IssueCode.EstimateMissing);
            string customer = editor.State.Devices.Values.Single(d => d.Info.Supply == Supply.Customer).Name;
            Check("П12, у камеры заказчика отдельно отмечена неполная проверка питания", 1, issues.Count(i => i.Severity == Severity.NotChecked && i.Object.StartsWith(customer, StringComparison.Ordinal) && i.Reason.Contains("PoE")));
            var fix = Fixes.For(editor.State, missing, []).Single();
            editor.Execute(fix.Title, fix.Apply);
            var after = Issues(editor.State);
            // Возвращённая камера идёт по закупочной цене, поэтому взамен появляется рекомендация задать наценку.
            var added = after.Where(i => issues.All(x => x.Key != i.Key)).ToList();
            Check("П12, после возврата строки исчезло одно замечание", issues.Count - 1, after.Count - added.Count);
            Check("П12, новое замечание одно — рекомендация задать наценку", "Рекомендация: Смета «Стандарт»: наценка", string.Join("; ", added.Select(i => $"{i.SeverityName}: {i.Object}")));
            Check("П12, замечание о закупке исчезло", false, after.Any(i => i.Code == IssueCode.EstimateMissing));
        });
        Part("П13 и П14", () =>
        {
            var r = Sum(Open("Проверки 13 и 14"));
            Check("П13, прокладка, ₸", "40000; 18000", string.Join("; ", r.Rows.Where(i => i.Section == Section.Work).Select(i => $"{i.Amount:0.##}")));
            Check("П13, кабеля с запасом, м", 110m, r.Provided.Single().Quantity);
            Check("П14, часов, чел.-ч, зарплата ₸", (6m, 12m, 30000m), (r.Labor.Duration, r.Labor.ManHours, r.Labor.Salary));
            Check("П14, цена, себестоимость, прибыль, ₸", (58000m, 35000m, 23000m), (r.Finance.Total, r.Finance.Cost, r.Finance.Profit));
            Check("П14, маржинальность, %", 39.66m, Money.Round(r.Finance.Margin!.Value));
        });
        Part("П15", () => Branch(output, Open("Проверка 15"), Check));
        Part("П06", () => Offer(output, Open("Проверка 6"), Check));
        text.Add("");
        text.Add(passed ? $"Все значения совпали: {count}. Файлы: {output}" : "ЕСТЬ РАСХОЖДЕНИЯ");
        return (string.Join(Environment.NewLine, text), passed);
    }

    private static string Json<T>(T v) => System.Text.Json.JsonSerializer.Serialize(v);

    /// <summary>Условия П03: три линии по 160 м, запасов нет, бухты по 305 м.</summary>
    private static ProjectState ThreeLines()
    {
        var s = ProjectState.CreateNew("Проверка 3") with { Slack = new(SlackMode.Combined, 0, 0, 0, 0, 0, 0, 0) };
        var floor = s.Floors.Keys.Single();
        var cable = s.CableTypes.Values.MinBy(c => c.Order)!.Id;
        for (int i = 0; i < 3; i++)
        {
            (s, var a) = ProjectCommands.AddDevice(s, DeviceType.Socket, floor, new(0, i * 5), 0);
            (s, var b) = ProjectCommands.AddDevice(s, DeviceType.Socket, floor, new(160, i * 5), 0);
            s = RouteEditor.AddLine(s, floor, [new RouteTarget.AtDevice(a), new RouteTarget.AtDevice(b)], cable, 0).State;
        }
        var reel = new CableStock(Guid.NewGuid(), true, null, 305, null, "");
        return s with { Stock = System.Collections.Immutable.ImmutableDictionary<Guid, CableStock>.Empty.Add(reel.Id, reel) };
    }

    /// <summary>Та же модель с бюджетом 150 Вт.</summary>
    private static EquipmentModel Switch150(EquipmentModel m) => (m with { Id = Guid.NewGuid(), Name = "Коммутатор 8 портов, PoE 150 Вт" }).With(Param.PoeBudgetW, 150, "условие П11а");

    /// <summary>П07 и П08 на восстановленной копии базы с условными клиентами.</summary>
    private static void Clients(CrmState s, Action<string, object, object> check)
    {
        var day = new DateOnly(2026, 12, 22);
        var c = s.Contracts.Values.Single(x => x.Number == "7");
        ContractBalance Balance() => CrmFinance.Balance(s, s.Contracts[c.Id], day);
        check("П07, остаток и просрочка до приёмки, ₸", (300_000m, 0m), (Balance().Remainder, Balance().Overdue));
        var act = new Acceptance(Guid.NewGuid(), c.Id, null, 1_000_000, day, "", "");
        s = CrmEditor.PutAcceptance(s, act);
        s = CrmEditor.PutCost(s, new(Guid.NewGuid(), c.Id, CostKind.Equipment, "Оборудование", 500_000, day, "", []));
        s = CrmEditor.PutCost(s, new(Guid.NewGuid(), c.Id, CostKind.Salary, "Зарплата", 300_000, day, "", []));
        s = CrmEditor.TakeOpenCosts(s, act.Id);
        check("П07, прибыль после приёмки, ₸", 200_000m, CrmFinance.Profit(s, s.Contracts[c.Id], day).Profit);
        s = CrmEditor.PutMovement(s, new(Guid.NewGuid(), c.Id, MovementKind.Payment, 300_000, day, "", "", [new(c.Stages[1].Id, 300_000)]));
        check("П07, остаток и прибыль после доплаты, ₸", (0m, 200_000m), (Balance().Remainder, CrmFinance.Profit(s, s.Contracts[c.Id], day).Profit));

        var client = s.Clients.Values.Single(x => x.Name == "Клиент проверки 8");
        var (rows, total) = CrmFinance.BySite(s, client.Id, new(2026, 1, 1), new(2026, 12, 31), day);
        check("П08, к оплате по объектам, ₸", "500000; 400000", string.Join("; ", rows.Select(r => $"{r.Remainder:0.##}")));
        check("П08, всего по клиенту, ₸", 900_000m, total.Remainder);
        var over = CrmCalendar.Overlaps(s).Single();
        var site = s.Sites.Values.First(x => x.ClientId == client.Id);
        check("П08, пересечение работ", "11:00–12:00", $"{site.Local(over.From):HH:mm}–{site.Local(over.To):HH:mm}");
        check("П08, пропущенное напоминание доступно", 1, CrmCalendar.Missed(s, new(2026, 12, 22, 9, 0, 0, TimeSpan.FromHours(5))).Count);
    }

    private static void Branch(string output, ProjectState s, Action<string, object, object> Check)
    {
        var e = new ProjectEditor(s);
        double Total(ProjectState x) => Math.Round(Calculator.Calculate(x).Total, 6);
        Check("П15, кабель с запасом, м", 85.0, Total(e.State));
        Extend(e);
        Check("П15, вторая ветвь длиннее на 5 м", 90.5, Total(e.State));
        e.Undo();
        Check("П15, отмена", 85.0, Total(e.State));
        e.Redo();
        Check("П15, повтор", 90.5, Total(e.State));
        string saved = Path.Combine(output, "Проверка 15, после правки.visit");
        VisitFile.Save(saved, e.State);
        var opened = VisitFile.Load(saved).State;
        Check("П15, после сохранения и открытия", 90.5, Total(opened));
        Check("П15, лоток, м", 20.0, Math.Round(Calculator.Calculate(opened).TrayLength, 6));
        Check("П15, данные файла совпали", true, VisitFile.Canonical(opened) == VisitFile.Canonical(e.State));
        Check("П15, план показан", true, DrawingFiles.Underlay(opened, opened.Floors.Keys.First()) is not null);
    }

    private static void Offer(string output, ProjectState s, Action<string, object, object> Check)
    {
        var e = new ProjectEditor(s);
        var id = s.Estimates.Values.MinBy(v => v.Order)!.Id;
        EstimateResult Estimate() => Estimator.Calculate(e.State, e.State.Estimates[id]);
        Check("П06, сумма КП до правки, ₸", 35000m, Math.Round(Estimate().Finance.Total, 2));
        Extend(e);
        var after = Estimate();
        Check("П06, сумма КП после правки, ₸", 37500m, Math.Round(after.Finance.Total, 2));
        var proposal = e.State.Proposal ?? Proposal.Empty;
        var report = ClientOffer.Create(after, proposal, null, DateOnly.FromDateTime(DateTime.Today), "Рабочая редакция", true).ToReport();
        var files = Releases.Build(report, "Проверка 6, КП", Enum.GetValues<ReportFormat>(), InternalSecrets.From(after, proposal, e.State.Estimates[id]));
        Releases.Save(output, files);
        Check("П06, файлов КП без внутренних сведений", 3, files.Count(f => f.Verdict is { Clean: true }));
    }

    /// <summary>Удлиняет вторую ветвь П15 с 10 до 15 м: участок от развилки (26; 14,5).</summary>
    private static void Extend(ProjectEditor e)
    {
        var s = e.State;
        var fork = s.Nodes.Values.Single(n => n.DeviceId is null && Math.Abs(n.X - 26) < 1e-6 && Math.Abs(n.Y - 14.5) < 1e-6).Id;
        var branch = s.Segments.Values.Single(x => x.Kind == SegmentKind.Cable && (x.NodeA == fork || x.NodeB == fork) && Math.Abs(Calculator.PlanLength(s, x) - 10) < 1e-6);
        e.Execute("Длина участка", x => RouteEditor.SetSegmentPlanLength(x, branch.Id, 15));
    }
}
