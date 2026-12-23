using Visit.Application;
using Visit.Application.Assist;
using System.Globalization;
using Visit.Core;
using Visit.Infrastructure;
using Visit.Infrastructure.Ai;
using Visit.Tool;

// samples <план.pdf> <каталог>  — создать примеры;  report <файл.visit>  — независимый отчёт по сохранённому файлу.
CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("ru-RU");
switch (args)
{
    case ["samples", var pdfPath, var dir]:
        var pdf = File.ReadAllBytes(pdfPath);
        VisitFile.Save(Path.Combine(dir, "Проверка 1.visit"), Samples.Scenario1(pdf));
        VisitFile.Save(Path.Combine(dir, "Проверка 2.visit"), Samples.Scenario2(pdf));
        VisitFile.Save(Path.Combine(dir, "Проверка 15.visit"), Samples.Scenario15(pdf));
        VisitFile.Save(Path.Combine(dir, "Пример этапа 2.visit"), Samples.Stage2(pdf));
        VisitFile.Save(Path.Combine(dir, "Проверка 4а.visit"), Samples.Scenario4a(pdf));
        VisitFile.Save(Path.Combine(dir, "Проверка 11а.visit"), Samples.Scenario11a(pdf));
        VisitFile.Save(Path.Combine(dir, "Пример этапа 3.visit"), Samples.Stage3(pdf));
        VisitFile.Save(Path.Combine(dir, "Проверка 4б.visit"), EstimateSamples.Scenario4b(pdf));
        VisitFile.Save(Path.Combine(dir, "Проверка 5.visit"), EstimateSamples.Scenario5(pdf));
        VisitFile.Save(Path.Combine(dir, "Проверка 6.visit"), EstimateSamples.Scenario6(pdf));
        VisitFile.Save(Path.Combine(dir, "Проверка 11б.visit"), EstimateSamples.Scenario11b(pdf));
        VisitFile.Save(Path.Combine(dir, "Проверка 11б, рабочая копия.visit"), EstimateSamples.Scenario11bWorking(pdf));
        VisitFile.Save(Path.Combine(dir, "Проверка 12.visit"), EstimateSamples.Scenario12(pdf));
        VisitFile.Save(Path.Combine(dir, "Проверки 13 и 14.visit"), EstimateSamples.Scenario13(pdf));
        VisitFile.Save(Path.Combine(dir, "Пример этапа 4.visit"), EstimateSamples.Stage4(pdf));
        File.WriteAllBytes(Path.Combine(dir, "Пример прайса поставщика.xlsx"), EstimateSamples.PriceList());
        VisitFile.Save(Path.Combine(dir, "Проверка печати 10 м.visit"), CrmSamples.TenMetres());
        var stage5 = CrmSamples.Stage5(pdf);
        VisitFile.Save(Path.Combine(dir, "Пример этапа 5.visit"), stage5);
        VisitFile.Save(Path.Combine(dir, "Пример этапа 6.visit"), SceneSamples.Stage6(pdf));
        VisitFile.Save(Path.Combine(dir, "Проверка 37.visit"), LabelMaker.Scenario37());
        var temp = Directory.CreateTempSubdirectory("visit-crm-").FullName;
        try
        {
            var store = new CrmStore(temp);
            store.Open();
            store.Apply("Условные данные проверок", _ => CrmSamples.Linked(stage5));
            store.AddFile(store.State.Sites.Values.Single(x => x.Name == "Объект А").Id, "Фото объекта А.png", DrawingFiles.Png(new PdfDocument(pdf).Render(0, 1, 1200), 96), "Условное изображение", new(2026, 12, 1));
            store.Backup(Path.Combine(dir, "Проверки 7 и 8.visitcrm"));
        }
        finally { Directory.Delete(temp, true); }
        return 0;
    // neutral <план.pdf> <каталог> — образцы для установщика: без цен, смет и клиентов.
    case ["neutral", var clean, var cleanDir]:
        Directory.CreateDirectory(cleanDir);
        VisitFile.Save(Path.Combine(cleanDir, "Образец. Видеонаблюдение и сеть.visit"), Samples.Neutral(SceneSamples.Stage6(File.ReadAllBytes(clean))) with { Name = "Образец. Видеонаблюдение и сеть" });
        VisitFile.Save(Path.Combine(cleanDir, "Образец. План с масштабом.visit"), Samples.Blank("Образец. План с масштабом", File.ReadAllBytes(clean)));
        return 0;
    // load <план.pdf> <каталог> — нагрузочные наборы для замеров.
    case ["load", var loadPlan, var loadDir]:
        Directory.CreateDirectory(loadDir);
        foreach (int count in new[] { 32, 128, 500, 2000 }) VisitFile.Save(Path.Combine(loadDir, $"Нагрузка {count}.visit"), SceneSamples.Load(File.ReadAllBytes(loadPlan), count));
        return 0;
    // set <файл.visit> <каталог> <customer|engineer|installer> [A4..A0] [масштаб] — выпустить полный комплект со всеми форматами.
    case ["set", var file, var target, var who, .. var rest]:
        var opened = VisitFile.Load(file).State;
        var audience = Enum.Parse<Audience>(who, true);
        var rev = opened.Revisions.Values.MaxBy(r => r.Number);
        var chosen = rev?.Source ?? opened.Estimates.Values.MinBy(v => v.Order);
        var sum = rev?.Result ?? (chosen is null ? null : Estimator.Calculate(opened, chosen));
        var from = rev?.Proposal ?? opened.Proposal ?? Proposal.Empty;
        var info = new SetInfo(new(2026, 12, 22), rev is null ? "Рабочая редакция" : $"Редакция {rev.Number}", VisitFile.Fingerprint(opened), rev is not { Final: true } || rev.Fingerprint != VisitFile.Fingerprint(opened), null,
            Format: rest.Length > 0 ? Enum.Parse<SheetFormat>(rest[0]) : null, Scale: rest.Length > 1 ? double.Parse(rest[1], CultureInfo.InvariantCulture) : null);
        var set = ProjectSet.Create(opened, chosen, sum, from, audience, [.. Enum.GetValues<SetDocument>()], info, DrawingFiles.Underlay, CheckReport.Create(opened), out var missed);
        Directory.CreateDirectory(target);
        var built = Releases.Build(set, [ReportFormat.Pdf, ReportFormat.Docx], [ReportFormat.Xlsx, ReportFormat.Pdf], Enum.GetValues<DrawingFormat>(), audience == Audience.Engineer || sum is null ? null : InternalSecrets.From(sum, from, chosen));
        Releases.Save(target, built);
        Console.WriteLine($"{ProjectSet.AudienceName(audience)}: файлов {built.Count}, проверено {built.Count(f => f.Verdict is { Clean: true })}. Не сформировано: {(missed.Count == 0 ? "нет" : string.Join(" ", missed))}");
        return 0;
    // documents <файл.visit> <каталог> — выпустить клиентские и внутренние документы первого варианта.
    case ["documents", var source, var target]:
        var project = VisitFile.Load(source).State;
        var variant = project.Estimates.Values.MinBy(v => v.Order)!;
        var calculated = Estimator.Calculate(project, variant);
        var proposal = project.Proposal ?? Proposal.Empty;
        var checks = CheckReport.Create(project);
        var day = DateOnly.FromDateTime(DateTime.Today);
        var formats = Enum.GetValues<ReportFormat>();
        Directory.CreateDirectory(target);
        Releases.Save(target, Releases.Build(ClientOffer.Create(calculated, proposal, null, day, "Рабочая редакция", true).ToReport(), "КП", formats, InternalSecrets.From(calculated, proposal, variant)));
        Releases.Save(target, Releases.Build(InternalDocument.Create(calculated, proposal, day, "Рабочая редакция", ReleasePolicy.Evaluate(project, checks).Blocks, checks.Issues, [.. project.Decisions.Values]), "Внутренняя смета", formats, null));
        Releases.Save(target, Releases.Build(VariantComparison.Create(project, [.. project.Estimates.Values.OrderBy(v => v.Order).Select(v => (v, Estimator.Calculate(project, v)))], proposal, null, day, true), "Сравнение вариантов", formats, new([])));
        return 0;
    // labels <план.pdf> <каталог> [число] [control]  — создать настроечный или контрольный набор
    case ["labels", var pdfFile, var folder, .. var rest]:
        LabelMaker.Create(folder, rest.Length > 0 ? int.Parse(rest[0]) : 500, SceneSamples.Stage6(File.ReadAllBytes(pdfFile)), rest is [_, "control"]);
        return 0;
    // quality <каталог набора> [каталог установленных наборов ИИ или -] [части через запятую]  — измерить качество
    case ["quality", var folder, .. var rest]:
        return await AiTool.Measure(folder, rest.Length > 0 && rest[0] != "-" ? rest[0] : null, rest.Length > 1 ? rest[1] : null);
    // ai-pack <папка>  — дописать контрольные суммы в visit-ai.json; ai-install <папка или zip> <каталог>
    case ["ai-pack", var folder]:
        var packed = AiStore.Seal(folder, AiManifest.Read(File.ReadAllText(Path.Combine(folder, AiManifest.FileName))));
        Console.WriteLine($"{packed.Title}: файлов {packed.Files.Count}, {packed.Size / 1e9:0.00} ГБ");
        return 0;
    case ["ai-install", var source, var target]:
        Console.WriteLine($"Установлено: {new AiStore(target).Install(source).Title}");
        return 0;
    case ["fake-engine", .. var options]:
        return await AiTool.FakeEngine(options);
    // Тот же подставной движок под именем llama-server.exe внутри проверочного набора.
    case [var first, ..] when first.StartsWith("-") && Path.GetFileNameWithoutExtension(Environment.ProcessPath) == "llama-server":
        return await AiTool.FakeEngine(args);
    // crm-restore <копия.visitcrm> <новая папка> — развернуть базу; crm <папка> — число записей и суммы.
    case ["crm-restore", var copy, var place]:
        CrmStore.Restore(copy, place);
        return 0;
    case ["crm", var place]:
        var clients = new CrmStore(place);
        clients.Open();
        Console.WriteLine($"клиентов {clients.State.Clients.Count}, объектов {clients.State.Sites.Count}, договоров {clients.State.Contracts.Count} на {clients.State.Contracts.Values.Sum(c => c.Total):0.00}");
        return 0;
    // check-release <публикация> <папка выпуска> <корень исходников> — лицензии, образцы, утечки. Код 1, если что-то найдено.
    case ["check-release", var published, var release, var root]:
        string[] harmless = File.ReadAllLines(Path.Combine(root, "scripts", "release-allowed.txt")).Where(l => l.Length > 0 && l[0] != '#').ToArray();
        string[] found = [.. ReleaseCheck.Licensed(published, Path.Combine(root, "docs", "THIRD_PARTY_NOTICES.txt")), .. ReleaseCheck.Samples(Path.Combine(root, "samples", "installer")),
            .. ReleaseCheck.Leaks(published, Path.GetFullPath(root).TrimEnd('/', '\\'), harmless), .. ReleaseCheck.Leaks(release, Path.GetFullPath(root).TrimEnd('/', '\\'), harmless)];
        foreach (var x in found) Console.WriteLine($"! {x}");
        Console.WriteLine(found.Length == 0 ? "Состав выпуска: замечаний нет" : $"Состав выпуска: замечаний {found.Length}");
        return found.Length == 0 ? 0 : 1;
    // listing <папка> <файл> — перечень с размерами и SHA-256.
    case ["listing", var listed, var into]:
        File.WriteAllText(into, ReleaseCheck.Listing(listed, Path.GetRelativePath(listed, into).Replace('\\', '/')), new System.Text.UTF8Encoding(true));
        return 0;
    // Открыть и сохранить на месте: проверка обновления файлов прежних версий и обрыва записи.
    case ["resave", var old, var copies]:
        VisitFile.Save(old, VisitFile.Load(old).State, copies);
        return 0;
    case ["report", var file]:
        var (s, warnings) = VisitFile.Load(file);
        foreach (var w in warnings) Console.WriteLine($"! {w}");
        Console.WriteLine($"{s.Name}  {s.Id}");
        foreach (var p in s.Plans.Values)
            Console.WriteLine($"план: {s.Attachments[p.AttachmentId].FileName} стр. {p.PageIndex + 1}, {p.MetersPerUnit:0.######} м/ед., поворот {p.RotationDeg:0.#}°, масштаб {(p.ScaleConfirmed ? "подтверждён" : "предварительный")}");
        foreach (var d in s.Devices.Values.OrderBy(d => d.Type).ThenBy(d => d.Number)) Console.WriteLine($"{d.Name}  x={d.X:0.###} y={d.Y:0.###} z={d.Z:0.###}  {d.Id}");
        var r = Calculator.Calculate(s);
        foreach (var l in r.Lines)
            Console.WriteLine($"{l.Line.Name}: {l.From} → {l.To}; план {l.Run:0.###} + верт. {l.Vertical:0.###} = {l.Net:0.###}; запас {l.PercentSlack:0.###} + {l.EndA:0.##} + {l.EndB:0.##}; итого {l.Total:0.###}");
        Console.WriteLine($"лоток {r.TrayLength:0.###}; чистая {r.Net:0.###}; всего {r.Total:0.###}");
        foreach (var t in r.Trays) Console.WriteLine($"{t.Name} {t.Type?.Name}: {t.Length:0.###} м, заполнение {t.Fill:0.##} %");
        var materials = Materials.Calculate(s, r);
        var cuts = Cutting.Plan(s, r);
        foreach (var m in materials) Console.WriteLine($"  {m.System} | {m.Name}: {m.Calculated:0.##} {m.Adjustment:+0.##;-0.##;} = {m.Total:0.##} {m.Unit} ({m.Basis})");
        foreach (var (cable, plan) in cuts) Console.WriteLine($"раскрой {cable.Name}: закупить {plan.Bought:0.##} м, остаток {plan.Remainder:0.##} м, не размещено {plan.Unplaced.Count}");
        var net = new NetworkMap(s);
        foreach (var d in s.Devices.Values.Where(d => d.IsActive()).OrderBy(d => d.Type).ThenBy(d => d.Number))
        {
            if (NetworkMap.NeedsPort(d.Type)) Console.WriteLine($"путь: {net.Trace(d.Id).Text}");
            if (d.Type == DeviceType.Cabinet || d.Type == DeviceType.Switch && d.CabinetId is null) { var b = net.Balance(d); Console.WriteLine($"порты {d.Name}: нужно {b.Need}, подходит {b.Free}, назначить {b.Assigned}, не хватает {b.Deficit}"); }
            if (net.Budget(d) is { } p) Console.WriteLine($"PoE {d.Name}: {p.Known:0.##} + {p.Other:0.##} + {p.Reserve:0.##} = {p.Need:0.##} из {p.Budget:0.##}, остаток {p.Remainder:0.##}, неполно {p.Missing.Count}");
            if (d.Type == DeviceType.Cabinet) { var k = Rack.Report(s, d); Console.WriteLine($"шкаф {d.Name}: {k.Used}U из {k.Height}U, свободно {k.Free}U, ждёт {k.Waiting}U, не хватает {k.Lack}U"); }
            if (d.Type == DeviceType.Ups) { var u = Ups.Calculate(s, net, d); Console.WriteLine($"ИБП {d.Name}: {u.Need:0.##} Вт, {u.EnergyWh:0.##} Вт·ч, {u.Hours:0.###} ч"); }
        }
        foreach (var d in Archive.Recorders(s)) { var a = Archive.Calculate(s, d); Console.WriteLine($"архив {d.Name}: {a.Streams.Count} потоков, нужно {Archive.Show(a.Need)}, полезно {(a.Usable is { } u ? Archive.Show(u) : "?")}"); }
        foreach (var z in s.PlanObjects.Values.Where(o => o.Kind == PlanObjectKind.Zone)) { var c = Coverage.Of(s, z).Map; Console.WriteLine($"зона {z.Name}: {c.Area:0.##} м², видно {c.Percent:0.##} %, слепая {c.Blind:0.##}, перекрытие {c.Overlap:0.##}, {Coverage.LevelName(z.Purpose)} {c.AtLeast(z.Purpose):0.##} м²"); }
        foreach (var n in EquipmentEditor.Need(s)) Console.WriteLine($"потребность {n.Type} {n.Model}: всего {n.Total}, на объекте {n.Existing}, от заказчика {n.Customer}, купить {n.Buy}, снять {n.Removed}");
        foreach (var v in s.Estimates.Values.OrderBy(v => v.Order))
        {
            var e = Estimator.Calculate(s, r, materials, cuts, v);
            Console.WriteLine($"смета «{v.Name}»");
            foreach (var x in e.Rows) Console.WriteLine($"  {x.System} | {x.Name}: {x.Quantity:0.##} {x.Unit} × {x.Price:0.####} = {x.Amount:0.00}; закупка {x.CostTotal:0.00}; {x.Reasons} {x.Problem}");
            foreach (var x in e.Provided) Console.WriteLine($"  предоставляет заказчик: {x.Name} {x.Quantity:0.##} {x.Unit}");
            foreach (var x in e.Purchases) Console.WriteLine($"  закупить {x.Name}: {x.Quantity:0.##} {x.Unit} = {x.Cost:0.00}, остаток {x.Remainder:0.##} = {x.RemainderCost:0.00}");
            var f = e.Finance;
            Console.WriteLine($"  всего {f.Total:0.00}, налог {f.Tax:0.00}, выручка {f.Revenue:0.00}, себестоимость {f.Cost:0.00}, зарплата {f.Salary:0.00}, прибыль {f.Profit:0.00}, наценка {Money.Percent(f.Markup)}, маржинальность {Money.Percent(f.Margin)}, {e.Labor.Duration:0.##} ч, {e.Labor.ManHours:0.##} чел.-ч");
        }
        foreach (var x in s.Revisions.Values.OrderBy(x => x.Number)) Console.WriteLine($"{x.Title}: {x.Result.Finance.Total:0.00}, {(x.Final ? "окончательная" : "черновик")}");
        foreach (var i in ProjectCheck.Run(s, r, materials, cuts)) Console.WriteLine($"{i.SeverityName}: {i.Object}. {i.Reason}. {i.Fact}");
        return 0;
    default:
        Console.Error.WriteLine("visit-tool samples <план.pdf> <каталог> | load <план.pdf> <каталог> | report <файл.visit> | documents <файл.visit> <каталог>");
        return 2;
}
