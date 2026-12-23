using System.Collections.Immutable;
using System.IO.Compression;
using Microsoft.Data.Sqlite;
using Visit.Application;
using Visit.Core;
using Visit.Infrastructure;
using Visit.Tool;
using static Visit.Core.RouteTarget;

namespace Visit.Tests;

/// <summary>Договоры, платежи, прибыль, календарь и база CRM: проверки П07, П08, Д31, Д32, Д34, Д35. Все данные вымышлены.</summary>
public sealed class Stage5CrmTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("visit-s5-").FullName;
    public void Dispose() => Directory.Delete(_dir, true);
    private static readonly DateTimeOffset Now = CrmSamples.Now;
    private static ContractBalance Balance(CrmState s, Guid c, DateOnly on) => CrmFinance.Balance(s, s.Contracts[c], on);
    private static ContractProfit Profit(CrmState s, Guid c, DateOnly on) => CrmFinance.Profit(s, s.Contracts[c], on);

    [Fact]
    public void P07_payments_and_profit()
    {
        var (s, c) = CrmSamples.Scenario7(CrmState.Empty);
        var day = new DateOnly(2026, 12, 22);
        Assert.Equal((300_000m, 0m, 0m), (Balance(s, c, day).Remainder, Balance(s, c, day).Overdue, Balance(s, c, day).Overpayment));
        // Аванс — только поступление, прибыли он не даёт.
        Assert.Equal(0, Profit(s, c, day).Profit);
        (s, var act) = CrmSamples.Accept(s, c, 1_000_000, day);
        s = CrmSamples.Spend(s, c, CostKind.Equipment, "Оборудование", 500_000, day);
        s = CrmSamples.Spend(s, c, CostKind.Salary, "Зарплата", 300_000, day);
        s = CrmEditor.TakeOpenCosts(s, act);
        Assert.Equal((1_000_000m, 800_000m, 200_000m), (Profit(s, c, day).Accepted, Profit(s, c, day).AcceptedCost, Profit(s, c, day).Profit));
        s = CrmSamples.Pay(s, c, 1, 300_000, day);
        Assert.Equal((0m, 0m, 200_000m), (Balance(s, c, day).Remainder, Balance(s, c, day).Overdue, Profit(s, c, day).Profit));
        // Повторное отнесение не создаёт вторых долей.
        Assert.Equal(800_000, Profit(CrmEditor.TakeOpenCosts(s, act), c, day).AcceptedCost);
    }

    [Fact]
    public void P08_two_sites_of_one_client()
    {
        var (s, client, a, b, _) = CrmSamples.Scenario8(CrmState.Empty);
        var day = new DateOnly(2026, 12, 22);
        var (rows, total) = CrmFinance.BySite(s, client, new(2026, 1, 1), new(2026, 12, 31), day);
        Assert.Equal([500_000m, 400_000m], rows.Select(r => r.Remainder));
        Assert.Equal(900_000, total.Remainder);
        Assert.Equal(total.Remainder, CrmFinance.ByClient(s, new(2026, 1, 1), new(2026, 12, 31), day).Rows.Single().Remainder);
        // Каждая сумма раскрывается до исходных записей.
        Assert.Equal(total.Remainder, total.Sources.Where(x => x.Kind is "Остаток" or "Просрочка").Sum(x => x.Amount));
        Assert.Equal(100_000, total.Sources.Single(x => x.Kind == "Оплата").Amount);
        var o = Assert.Single(CrmCalendar.Overlaps(s));
        Assert.Equal(("11:00", "12:00"), ($"{s.Sites[a].Local(o.From):HH:mm}", $"{s.Sites[b].Local(o.To):HH:mm}"));
        // Программа была закрыта: срок прошёл, напоминание ждёт пользователя.
        var missed = Assert.Single(CrmCalendar.Missed(s, Now));
        Assert.Contains(CrmCalendar.Agenda(s, day, day, Now), x => x.Id == missed.Id && x.Late);
        s = CrmEditor.Put(s, missed with { DoneAt = Now });
        Assert.Empty(CrmCalendar.Missed(s, Now));
    }

    [Fact]
    public void D31_overdue_refund_and_overpayment()
    {
        var (s, c) = CrmSamples.Scenario7(CrmState.Empty);
        s = CrmSamples.Pay(s, c, 1, 100_000, new(2027, 1, 20), "п/п 2");
        DateOnly due = new(2027, 1, 31), next = due.AddDays(1);
        Assert.Equal((0m, 200_000m), (Balance(s, c, due).Overdue, Balance(s, c, next).Overdue));
        s = CrmSamples.Pay(s, c, 1, 20_000, next, "возврат 1", MovementKind.Refund);
        Assert.Equal((220_000m, 780_000m), (Balance(s, c, next).Overdue, Balance(s, c, next).Net));
        s = CrmSamples.Pay(s, c, 1, 250_000, next, "п/п 3");
        var b = Balance(s, c, next);
        Assert.Equal((1_030_000m, 0m, 0m, 30_000m), (b.Net, b.Remainder, b.Overdue, b.Overpayment));
        Assert.Throws<DomainException>(() => CrmSamples.Pay(s, c, 1, 250_000, next, "п/п 3"));
        Assert.Throws<DomainException>(() => CrmSamples.Pay(s, c, 0, 700_001, next, "", MovementKind.Refund));
        // День наступает по часовому поясу объекта, а не компьютера.
        var site = s.Sites[s.Contracts[c].SiteId];
        Assert.Equal((due, next), (site.Today(new(2027, 1, 31, 18, 59, 0, TimeSpan.Zero)), site.Today(new(2027, 1, 31, 19, 0, 0, TimeSpan.Zero))));
        // Переплата первого этапа не закрывает второй, пока её не распределили.
        var (t, k) = CrmSamples.Scenario7(CrmState.Empty);
        t = CrmSamples.Pay(t, k, 0, 50_000, due, "лишнее");
        Assert.Equal((250_000m, 300_000m, 50_000m), (Balance(t, k, next).Remainder, Balance(t, k, next).Overdue, Balance(t, k, next).Undistributed));
    }

    [Fact]
    public void D32_partial_acceptance_and_forecast()
    {
        var (s, client) = CrmSamples.Client(CrmState.Empty, "К");
        (s, var site) = CrmSamples.Site(s, client, "О");
        (s, var c) = CrmSamples.Contract(s, site, "32", new(2026, 11, 1), ("Аванс", 700_000, new(2026, 11, 5)), ("Расчёт", 300_000, new(2026, 12, 31)));
        s = CrmEditor.PutContract(s, s.Contracts[c] with { Plan = [new(CostKind.Materials, 500_000), new(CostKind.Salary, 300_000)] });
        s = CrmSamples.Pay(s, c, 0, 700_000, new(2026, 11, 3));
        DateOnly m1 = new(2026, 11, 28), m2 = new(2026, 12, 20);
        (s, var first) = CrmSamples.Accept(s, c, 400_000, m1);
        // Общая закупка 250 000: к первой сдаче относится 200 000, остаток ждёт второй.
        s = CrmSamples.Spend(s, c, CostKind.Materials, "Материалы", 250_000, new(2026, 11, 10), new CostShare(first, 200_000));
        s = CrmSamples.Spend(s, c, CostKind.Salary, "Зарплата", 100_000, new(2026, 11, 27), new CostShare(first, 100_000));
        var p = Profit(s, c, new(2026, 11, 30));
        Assert.Equal((100_000m, 600_000m, 500_000m, 100_000m), (p.Profit, p.OpenRevenue, p.ForecastCost, p.Forecast));
        (s, var second) = CrmSamples.Accept(s, c, 600_000, m2);
        s = CrmSamples.Spend(s, c, CostKind.Materials, "Материалы 2", 250_000, new(2026, 12, 5));
        s = CrmSamples.Spend(s, c, CostKind.Salary, "Зарплата 2", 200_000, new(2026, 12, 18));
        s = CrmEditor.TakeOpenCosts(s, second);
        var months = CrmFinance.ByPeriod(s, [s.Contracts[c]], false, m2);
        Assert.Equal([(100_000m, 700_000m), (100_000m, 0m)], months.Select(m => (m.Profit, m.Received)));
        Assert.Equal((200_000m, 0m), (Profit(s, c, m2).Profit, Profit(s, c, m2).Forecast!.Value));
        Assert.Equal(200_000, CrmFinance.ByPeriod(s, [s.Contracts[c]], true, m2).Single().Profit);
        // Прошлый месяц не меняется от записей следующего.
        Assert.Equal(100_000, Profit(s, c, new(2026, 11, 30)).Profit);
        Assert.Throws<DomainException>(() => CrmSamples.Accept(s, c, 1, m2));
        Assert.Throws<DomainException>(() => CrmSamples.Spend(s, c, CostKind.Other, "Лишнее", 10, m2, new CostShare(first, 11)));
    }

    [Fact]
    public void D35_labor_service_and_warranty()
    {
        var (s, _, a, _, worker) = CrmSamples.Scenario8(CrmState.Empty);
        var other = new Worker(Guid.NewGuid(), "Монтажник 2", "");
        s = CrmEditor.Put(s, other);
        DateTimeOffset At(int h) => new(2026, 12, 25, h, 0, 0, TimeSpan.FromHours(5));
        Assignment Work(Guid w, int from) => new(Guid.NewGuid(), a, "Монтаж", w, At(from), At(from + 4), "", false, "");
        Assert.Equal((8m, 4m), CrmCalendar.Labor([Work(worker, 9), Work(other.Id, 9)]));
        Assert.Equal((8m, 8m), CrmCalendar.Labor([Work(worker, 9), Work(other.Id, 13)]));
        s = CrmSamples.Service(s, a, worker);
        Assert.Equal(new DateOnly(2027, 11, 30), s.Units.Values.Single().WarrantyTo);
        Assert.Equal(new DateOnly(2027, 6, 10), CrmCalendar.Next(s, s.Plans.Values.Single()));
        var agenda = CrmCalendar.Agenda(s, new(2026, 12, 1), new(2027, 12, 31), Now, a);
        Assert.Equal([AgendaKind.Reminder, AgendaKind.Work, AgendaKind.Payment, AgendaKind.Service, AgendaKind.Warranty], agenda.Select(i => i.Kind));
        Assert.Throws<DomainException>(() => CrmEditor.Put(s, Work(worker, 9) with { End = At(9) }));
    }

    // ---------- База ----------

    private CrmStore Store(string name = "CRM") { var s = new CrmStore(Path.Combine(_dir, name)); s.Open(); return s; }

    [Fact]
    public void Store_keeps_everything_and_detects_another_window()
    {
        var store = Store();
        store.Apply("проверка", _ => CrmSamples.Demo());
        var same = Store();
        Assert.Equal(CrmStore.Counts(store.State), CrmStore.Counts(same.State));
        Assert.Equal(System.Text.Json.JsonSerializer.Serialize(store.State.All().OrderBy(e => e.Id).Select(e => (object)e)), System.Text.Json.JsonSerializer.Serialize(same.State.All().OrderBy(e => e.Id).Select(e => (object)e)));
        store.Apply("клиент", s => CrmSamples.Client(s, "Новый").State);
        // Второе окно не затирает чужую правку, а получает свежие данные.
        Assert.Contains("другом окне", Assert.Throws<VisitFileException>(() => same.Apply("клиент", s => CrmSamples.Client(s, "Другой").State)).Message);
        Assert.Contains(same.State.Clients.Values, c => c.Name == "Новый");
        same.Apply("клиент", s => CrmSamples.Client(s, "Другой").State);
        Assert.Equal(4, Store().State.Clients.Count);
        Assert.Equal(["клиент", "клиент", "проверка"], store.Journal(10).Select(j => j.Title));
        // Недопустимая правка ничего не записывает.
        Assert.Throws<DomainException>(() => same.Apply("x", s => s with { Clients = s.Clients.Clear() }));
        Assert.Equal(4, Store().State.Clients.Count);
    }

    [Fact]
    public void Older_database_is_copied_and_migrated_newer_is_untouched()
    {
        var store = Store();
        store.Apply("проверка", _ => CrmSamples.Demo());
        string db = Path.Combine(store.Directory, "crm.db");
        void Sql(string text) { using var c = new SqliteConnection($"Data Source={db};Pooling=False"); c.Open(); using var q = c.CreateCommand(); q.CommandText = text; q.ExecuteNonQuery(); }
        Sql("DROP TABLE journal; PRAGMA user_version=1");
        var opened = Store();
        Assert.Equal(CrmStore.Totals(store.State), CrmStore.Totals(opened.State));
        Assert.Single(Directory.GetFiles(opened.BackupsPath, "crm до обновления с версии 1*"));
        opened.Apply("после обновления", s => CrmSamples.Client(s, "Новый").State);
        Assert.Single(opened.Journal(10));
        Sql("PRAGMA user_version=99");
        var hash = VisitFile.Hash(File.ReadAllBytes(db));
        Assert.Contains("более новой", Assert.Throws<VisitFileException>(() => Store()).Message);
        Assert.Equal(hash, VisitFile.Hash(File.ReadAllBytes(db)));
        File.WriteAllBytes(db, [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17, 18, 19, 20]);
        Assert.Throws<VisitFileException>(() => Store());
        Assert.Equal(20, new FileInfo(db).Length);
    }

    [Fact]
    public void D34_backup_restore_and_relink()
    {
        var store = Store();
        var (state, client, a, b, _) = CrmSamples.Scenario8(CrmState.Empty);
        store.Apply("проверка 8", _ => state);
        byte[] photo = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "plan.pdf"));
        var file = store.AddFile(a, "фото.jpg", photo, "до монтажа", new(2026, 12, 20));

        // Проект с утверждённой редакцией связан с объектом Б и договором.
        var p = EstimateSamples.Stage4(RouteTests.Pdf);
        (p, var approved) = EstimateEditor.Approve(p, p.Estimates.Values.MinBy(v => v.Order)!.Id, null, VisitFile.Fingerprint(p), Now);
        string visit = Path.Combine(_dir, "объект Б.visit");
        VisitFile.Save(visit, p);
        store.Apply("связь", s => CrmEditor.LinkProject(s, b, p, visit, Now));
        Guid contract = default;
        store.Apply("договор", s => { (s, contract) = CrmEditor.CreateContract(s, p.Id, approved.Id, "8-П", new(2026, 12, 21)); return s; });
        // Второй договор по той же редакции удвоил бы долг.
        Assert.Throws<DomainException>(() => CrmEditor.CreateContract(store.State, p.Id, approved.Id, "8-П2", new(2026, 12, 21)));
        decimal sum = store.State.Contracts[contract].Total;
        Assert.Equal(approved.Result.Finance.Total, sum);

        string backup = Path.Combine(_dir, "копия.visitcrm");
        var manifest = store.Backup(backup);
        Assert.Empty(manifest.Missing);
        // Правка после копии в неё не входит.
        store.Apply("позже", s => CrmSamples.Client(s, "После копии").State);

        // «Отдельное рабочее место»: другая папка.
        var other = CrmStore.Restore(backup, Path.Combine(_dir, "другой компьютер"));
        Assert.Equal(manifest.Counts, CrmStore.Counts(other.State));
        Assert.Equal(manifest.Totals, CrmStore.Totals(other.State));
        Assert.Equal(photo, other.ReadFile(other.State.Files[file.Id]));
        Assert.Equal([500_000m, 400_000m + sum], CrmFinance.BySite(other.State, client, new(2026, 1, 1), new(2026, 12, 31), new(2026, 12, 22)).Rows.Select(r => r.Remainder));

        // Проект открывается без CRM, рабочая смета меняется, связь восстанавливается по идентификатору без второй записи.
        var alone = VisitFile.Load(visit).State;
        Assert.Equal(p.Id, alone.Id);
        var v = alone.Estimates.Values.MinBy(x => x.Order)!;
        alone = alone.Update(v.Id, x => x with { Settings = x.Settings with { EquipmentMarkup = x.Settings.EquipmentMarkup + 50 } }) with { Name = "Новое имя" };
        Assert.NotEqual(sum, Estimator.Calculate(alone, alone.Estimates[v.Id]).Finance.Total);
        string moved = Path.Combine(_dir, "перенесён.visit");
        VisitFile.Save(moved, alone);
        other.Apply("повторная связь", s => CrmEditor.LinkProject(s, b, VisitFile.Load(moved).State, moved, Now));
        var link = Assert.Single(other.State.Projects.Values);
        Assert.Equal((moved, "Новое имя", 1), (link.Path, link.Name, link.Offers.Length));
        Assert.Equal((sum, p.Id), (other.State.Contracts[contract].Total, other.State.Contracts[contract].ProjectId));
        Assert.Throws<DomainException>(() => CrmEditor.LinkProject(other.State, a, alone, moved, Now));

        // В .visit нет ни CRM, ни сведений другого объекта.
        using (var zip = ZipFile.OpenRead(moved))
            foreach (var e in zip.Entries)
            {
                using var m = new MemoryStream();
                using (var from = e.Open()) from.CopyTo(m);
                var text = System.Text.Encoding.UTF8.GetString(m.ToArray());
                Assert.DoesNotContain("Объект А", text);
                Assert.DoesNotContain("Клиент проверки 8", text);
                Assert.DoesNotContain("8-П", text);
            }

        // Замена рабочей базы сохраняет прежнюю папку.
        string kept = CrmStore.Replace(store.Directory, CrmStore.Restore(backup, Path.Combine(_dir, "проверка копии")).Directory);
        Assert.DoesNotContain(Store().State.Clients.Values, c => c.Name == "После копии");
        var previous = new CrmStore(kept);
        previous.Open();
        Assert.Contains(previous.State.Clients.Values, c => c.Name == "После копии");
    }

    [Fact]
    public void Damaged_database_is_told_apart_from_a_newer_one()
    {
        string dir = Path.Combine(_dir, "порча");
        Directory.CreateDirectory(dir);
        File.WriteAllBytes(Path.Combine(dir, "crm.db"), [.. Enumerable.Range(0, 6000).Select(i => (byte)(i * 31))]);
        Assert.True(CrmStore.IsDamaged(Assert.Throws<VisitFileException>(() => new CrmStore(dir).Open())));
        Assert.Equal(6000, new FileInfo(Path.Combine(dir, "crm.db")).Length);
        Assert.False(CrmStore.IsDamaged(new("создана более новой версией")));
    }

    [Fact]
    public void Broken_backup_is_refused_and_leaves_nothing()
    {
        var store = Store();
        store.Apply("проверка", _ => CrmSamples.Demo());
        store.AddFile(store.State.Sites.Keys.First(), "фото.jpg", [1, 2, 3], "", new(2026, 12, 20));
        string good = Path.Combine(_dir, "a.visitcrm"), bad = Path.Combine(_dir, "b.visitcrm"), target = Path.Combine(_dir, "восстановление");
        store.Backup(good);
        foreach (var part in new[] { "crm.db", "files/", "manifest.json" })
        {
            File.Copy(good, bad, true);
            using (var zip = ZipFile.Open(bad, ZipArchiveMode.Update))
            {
                var e = zip.Entries.First(x => x.FullName.StartsWith(part, StringComparison.Ordinal));
                string name = e.FullName;
                e.Delete();
                using var w = zip.CreateEntry(name).Open();
                w.Write([9, 9, 9]);
            }
            Assert.Throws<VisitFileException>(() => CrmStore.Restore(bad, target));
            Assert.False(Directory.Exists(target));
        }
        Directory.CreateDirectory(target);
        File.WriteAllText(Path.Combine(target, "важное.txt"), "x");
        Assert.Throws<VisitFileException>(() => CrmStore.Restore(good, target));
        Assert.True(File.Exists(Path.Combine(target, "важное.txt")));
        // Пропавшее вложение не скрывается ни при открытии, ни в копии.
        File.Delete(store.FilePath(store.State.Files.Keys.Single()));
        Assert.Contains("фото.jpg", Assert.Single(Store().Open()));
        Assert.Contains("фото.jpg", Assert.Single(store.Backup(good).Missing));
        for (int i = 1; i <= 12; i++) Assert.NotNull(store.DailyBackup(new DateOnly(2026, 12, 1).AddDays(i)));
        Assert.Null(store.DailyBackup(new(2026, 12, 13)));
        Assert.Equal(10, Directory.GetFiles(store.BackupsPath, "CRM *.visitcrm").Length);
    }
}

/// <summary>Чертежи, комплект § 20 и исполнительная документация: проверки Д33 и Д35.</summary>
public sealed class Stage5DocumentTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("visit-s5d-").FullName;
    public void Dispose() => Directory.Delete(_dir, true);
    private static readonly DateOnly Day = new(2026, 12, 22);
    private static readonly SheetSettings Plain = new("Компания", "Заказчик", "Объект", "Проект", "Рабочая редакция", Day, "", "", "", "Р", null, "");
    private static SetInfo Info(ProjectState s, SheetFormat? format = null, double? scale = null) => new(Day, "Рабочая редакция", VisitFile.Fingerprint(s), true, null, Format: format, Scale: scale);
    private static readonly ProjectState Stage4 = EstimateSamples.Stage4(RouteTests.Pdf);
    private static readonly EstimateVariant Variant = Stage4.Estimates.Values.MinBy(v => v.Order)!;

    private static IReadOnlyList<SetPart> Parts(ProjectState s, Audience a, IReadOnlyCollection<SetDocument> documents, SetInfo info, out IReadOnlyList<string> skipped)
    {
        var v = s.Estimates.GetValueOrDefault(Variant.Id);
        return ProjectSet.Create(s, v, v is null ? null : Estimator.Calculate(s, v), s.Proposal ?? Proposal.Empty, a, documents, info, DrawingFiles.Underlay, null, out skipped);
    }

    /// <summary>Прямая линия 10 м между двумя устройствами на одной высоте.</summary>
    private static ProjectState TenMetres(double length = 10)
    {
        var s = ProjectState.CreateNew("10 м") with { Slack = new(SlackMode.Combined, 0, 0, 0, 0, 0, 0, 0) };
        var f = s.Floors.Keys.Single();
        (s, var a) = ProjectCommands.AddDevice(s, DeviceType.Cabinet, f, new(0, 0), 2.5);
        (s, var b) = ProjectCommands.AddDevice(s, DeviceType.Camera, f, new(length, 0), 2.5);
        return RouteEditor.AddLine(s, f, [new AtDevice(a), new AtDevice(b)], s.CableTypes.Values.Single(c => c.Name == "UTP Cat.5e").Id, 2.5).State;
    }

    private static double Length(SheetPath p) => p.Points.Zip(p.Points.Skip(1), (a, b) => a.DistanceTo(b)).Sum();

    [Fact]
    public void D33_ten_metres_are_100_mm_at_1_to_100()
    {
        var s = TenMetres();
        var r = Calculator.Calculate(s);
        var sheet = Drawings.Floor(s, r, s.Floors.Keys.Single(), FloorDrawing.Routes, null, Plain with { Scale = 100 }, 1, 1);
        Assert.Equal((SheetFormat.A3, 100d), (sheet.Format, sheet.Scale));
        Assert.Equal(100, sheet.Items.OfType<SheetPath>().Where(p => p.Layer == Layers.Cables).Sum(Length), 6);
        Assert.Equal(100, sheet.Items.OfType<SheetPath>().Where(p => p.Layer == Layers.Legend).Max(p => p.Points.Count == 2 && p.Width == 0.25 ? Length(p) : 0), 6);

        // Готовые файлы: в PDF и PNG измеряются пиксели контрольного отрезка, в DWG и DXF — длина объекта в миллиметрах.
        double Measured(PageImage p, double dpi)
        {
            // Контрольный отрезок — единственная горизонталь длиной около 100 мм в полосе легенды; деления на концах толще линии.
            int best = 0;
            for (int y = p.Height * 3 / 4; y < p.Height; y++)
                for (int x = 0, run = 0; x < p.Width; x++)
                {
                    int i = (y * p.Width + x) * 4;
                    if (p.Bgra[i] + p.Bgra[i + 1] + p.Bgra[i + 2] < 600) { run++; continue; }
                    // Учитывается только закончившаяся линия: рамка и штамп длиннее.
                    if (run * 25.4 / dpi < 110) best = Math.Max(best, run);
                    run = 0;
                }
            return best * 25.4 / dpi;
        }
        using (var pdf = new PdfDocument(DrawingFiles.Write(sheet, DrawingFormat.Pdf)))
        {
            var (w, h) = pdf.PageSize(0);
            Assert.Equal((420d, 297d), (Math.Round(w * 25.4 / 72, 1), Math.Round(h * 25.4 / 72, 1)));
            Assert.InRange(Measured(pdf.Render(0, 300 / 72.0, 100_000), 300), 100 - SheetLayout.ControlTolerance, 100 + SheetLayout.ControlTolerance);
        }
        foreach (var f in new[] { DrawingFormat.Dwg, DrawingFormat.Dxf })
        {
            var cad = CadImport.Read(DrawingFiles.Write(sheet, f));
            Assert.Equal((0.001, "из файла: миллиметры"), (cad.MetersPerUnit, cad.UnitsNote));
            Assert.Equal(10, cad.Paths.Where(p => p.Layer == Layers.Cables).Sum(p => p.Points.Zip(p.Points.Skip(1), (a, b) => a.DistanceTo(b)).Sum()), 4);
            Assert.Equal((42, 29.7), (Math.Round(cad.Width, 1), Math.Round(cad.Height, 1)));
            Assert.Empty(cad.Losses);
            Assert.Equal(sheet.Texts().Order(), cad.Texts.Select(t => t.Value).Order());
        }
    }

    [Theory, InlineData(SheetFormat.A4, 210, 297), InlineData(SheetFormat.A3, 420, 297), InlineData(SheetFormat.A2, 594, 420), InlineData(SheetFormat.A1, 841, 594), InlineData(SheetFormat.A0, 1189, 841)]
    public void D33_every_format_keeps_content_inside_the_frame(SheetFormat format, double width, double height)
    {
        // Масштаб выбирается автоматически: проверяется отсутствие обрезки на каждом формате.
        var parts = Parts(Stage4, Audience.Engineer, [SetDocument.Plans, SetDocument.Routes, SetDocument.Network, SetDocument.Cabinets], Info(Stage4, format), out var skipped);
        Assert.Empty(skipped);
        var sheets = parts.SelectMany(p => p.Sheets).ToList();
        Assert.Equal(Enumerable.Range(1, sheets.Count).Select(n => $"{n}"), sheets.Select(x => x.Items.OfType<SheetText>().Where(t => t.Layer == Layers.Stamp && t.Side == TextSide.Center && t.Height == 2.8).ElementAt(2).Text));
        foreach (var x in sheets)
        {
            Assert.Equal((format, width, height), (x.Format, x.Width, x.Height));
            var frame = x.Items.OfType<SheetPath>().Single(p => p is { Layer: Layers.Frame, Width: 0.6 });
            double left = frame.Points.Min(p => p.X), top = frame.Points.Min(p => p.Y), right = frame.Points.Max(p => p.X), bottom = frame.Points.Max(p => p.Y);
            void Inside(Point2 p, double pad, string what) => Assert.True(p.X >= left - 0.01 - pad && p.X <= right + 0.01 + pad && p.Y >= top - 0.01 - pad && p.Y <= bottom + 0.01 + pad, $"{x.Name} {format}: {what} за рамкой ({p.X:0.#}; {p.Y:0.#})");
            foreach (var i in x.Items.Where(i => i.Layer is not (Layers.Frame or Layers.Underlay)))
                switch (i)
                {
                    case SheetPath p: foreach (var q in p.Points) Inside(q, 0, i.Layer); break;
                    case SheetCircle c: Inside(c.At, 0, i.Layer); break;
                    case SheetText t:
                        double w = t.Max > 0 ? Math.Min(t.Max, SheetLayout.TextWidth(t.Text, t.Height)) : SheetLayout.TextWidth(t.Text, t.Height), from = t.At.X - (t.Side == TextSide.Left ? 0 : t.Side == TextSide.Center ? w / 2 : w);
                        Inside(new(from, t.At.Y), 0, t.Text); Inside(new(from + w, t.At.Y - t.Height), 0, t.Text);
                        break;
                }
            // Легенда и штамп на месте, содержимое на них не заходит.
            Assert.Contains(x.Texts(), t => t.StartsWith("Контроль печати", StringComparison.Ordinal));
            Assert.Contains(x.Texts(), t => t == $"Формат {format}");
            double stamp = x.Items.OfType<SheetPath>().Where(p => p.Layer == Layers.Stamp).Min(p => p.Points.Min(q => q.Y)), stampLeft = x.Items.OfType<SheetPath>().Where(p => p.Layer == Layers.Stamp).Min(p => p.Points.Min(q => q.X));
            foreach (var p in x.Items.OfType<SheetPath>().Where(p => p.Layer is not (Layers.Frame or Layers.Stamp or Layers.Legend)).SelectMany(p => p.Points)) Assert.False(p.Y > stamp && p.X > stampLeft, $"{x.Name} {format}: содержимое на штампе");
        }
    }

    [Fact]
    public void Content_that_does_not_fit_is_refused_with_advice()
    {
        var s = TenMetres(90);
        var error = Assert.Throws<DomainException>(() => Drawings.Floor(s, Calculator.Calculate(s), s.Floors.Keys.Single(), FloorDrawing.Plan, null, Plain with { Format = SheetFormat.A3, Scale = 100 }, 1, 1));
        Assert.Contains("Выберите A0", error.Message);
        Assert.Contains("масштаб мельче", Assert.Throws<DomainException>(() => Drawings.Floor(s, Calculator.Calculate(s), s.Floors.Keys.Single(), FloorDrawing.Plan, null, Plain with { Format = SheetFormat.A3, Scale = 10 }, 1, 1)).Message);
    }

    [Fact]
    public void D33_full_set_has_every_document_and_customer_files_are_clean()
    {
        var secret = Stage4 with { Proposal = Stage4.Proposal! with { ServiceNotes = "Секретная заметка о скидке поставщика" } };
        var estimate = Estimator.Calculate(secret, Variant);
        var secrets = InternalSecrets.From(estimate, secret.Proposal!, Variant);
        var everything = Enum.GetValues<SetDocument>().Where(d => d < SetDocument.FactJournal).ToList();
        foreach (var a in Enum.GetValues<Audience>())
        {
            var parts = Parts(secret, a, everything, Info(secret), out var skipped);
            Assert.Empty(skipped);
            Assert.Equal(ProjectSet.Allowed(a).Where(everything.Contains), parts.Select(p => p.Document));
            Assert.Equal(a == Audience.Installer ? 11 : 14, parts.Count);
            var files = Releases.Build(parts, [ReportFormat.Pdf, ReportFormat.Docx], [ReportFormat.Xlsx], Enum.GetValues<DrawingFormat>(), a == Audience.Engineer ? null : secrets);
            Assert.All(files, f => Assert.Equal(a == Audience.Engineer, f.Verdict is null));
            Assert.All(files, f => Assert.True(f.Verdict?.Clean ?? true, f.Name));
            // Каждый чертёж вышел в четырёх форматах, документ — в двух, таблица — в Excel.
            Assert.All(parts, p => Assert.All(ProjectSet.IsDrawing(p.Document) ? ["pdf", "png", "dwg", "dxf"] : ProjectSet.IsTable(p.Document) ? ["xlsx"] : (string[])["pdf", "docx"], e => Assert.Contains(files, f => f.Name.Contains(Releases.SafeName(p.Name)) && f.Name.EndsWith(e, StringComparison.Ordinal))));
            var texts = parts.SelectMany(p => p.Report?.Texts() ?? p.Sheets.SelectMany(x => x.Texts())).ToList();
            Assert.Equal(a == Audience.Engineer, texts.Exists(t => t.Contains("Секретная заметка")));
            Assert.Equal(a == Audience.Installer, !texts.Exists(t => t.Contains("₸")));
        }
        // Без отметки «IP-адреса» они не попадают и на схему сети заказчика.
        var ip = Stage4.Devices.Values.Select(d => d.Info.Ip).First(x => !string.IsNullOrEmpty(x))!;
        bool Shows(params SetDocument[] d) => Parts(Stage4, Audience.Customer, d, Info(Stage4), out _).SelectMany(p => p.Sheets).SelectMany(x => x.Texts()).Any(t => t.Contains("192.168."));
        Assert.StartsWith("192.168.", ip);
        Assert.Equal((false, true), (Shows(SetDocument.Network), Shows(SetDocument.Network, SetDocument.Addresses)));
    }

    [Fact]
    public void Sheet_names_are_valid_for_excel()
    {
        Assert.Equal("Смета", ReportFiles.SheetName("Смета", []));
        Assert.Equal("Исполнительная ведомость", ReportFiles.SheetName("Исполнительная ведомость оборудования", []));
        Assert.Equal("Корпус 1 2 план", ReportFiles.SheetName("Корпус 1/2:план", []));
        Assert.Equal("Смета 2", ReportFiles.SheetName("Смета", ["смета"]));
        Assert.Equal(31, ReportFiles.SheetName(new string('я', 60), [new string('я', 31)]).Length);
    }

    [Fact]
    public void Leaks_in_drawings_are_found()
    {
        var part = Parts(Stage4, Audience.Customer, [SetDocument.Plans], Info(Stage4), out _).Single();
        var sheet = part.Sheets[0];
        var leaked = sheet with { Items = [.. sheet.Items, new SheetText(Layers.Labels, new(50, 50), "закупка 12 345", 2)] };
        foreach (var f in new[] { DrawingFormat.Pdf, DrawingFormat.Dwg, DrawingFormat.Dxf })
        {
            Assert.True(ClientFileCheck.Check(DrawingFiles.Write(sheet, f, "x.png"), f, sheet.Name, [sheet], "x.png", new([])).Clean);
            Assert.Contains("закупка", ClientFileCheck.Check(DrawingFiles.Write(leaked, f, "x.png"), f, sheet.Name, [sheet], "x.png", new([])).Text);
        }
        // Любая камера с листа, объявленная внутренним текстом, останавливает выпуск. Демонтируемой камеры 5 на листе нет.
        var names = Stage4.Devices.Values.Where(d => d.Type == DeviceType.Camera).Select(d => d.Name).Order().ToList();
        var drawn = names.Where(n => sheet.Texts().Any(x => x.Contains(n))).ToList();
        Assert.Equal(["Камера 5"], names.Except(drawn));
        foreach (var name in drawn) Assert.Contains("внутренний текст", Assert.Throws<VisitFileException>(() => Releases.Build([part], [], [], [DrawingFormat.Dxf], new([name]))).Message);
        // Сведения о съёмке из фотографии плана не попадают в выдачу.
        byte[] jpeg = [0xFF, 0xD8, 0xFF, 0xE1, 0, 6, 71, 80, 83, 49, 0xFF, 0xDB, 0, 3, 7, 0xFF, 0xDA, 0, 2, 1, 2, 0xFF, 0xD9];
        Assert.Equal([0xFF, 0xD8, 0xFF, 0xDB, 0, 3, 7, 0xFF, 0xDA, 0, 2, 1, 2, 0xFF, 0xD9], DrawingFiles.Bare(jpeg));
    }

    [Fact]
    public void D35_as_built_shows_only_confirmed_facts()
    {
        var s = TenMetres(25);
        var line = s.Lines.Values.Single();
        object?[] Row(ProjectState x) => [.. Parts(x, Audience.Installer, [SetDocument.FactJournal], Info(x), out _).Single().Report!.Blocks.OfType<ReportTable>().Single().Rows.Single().Cells];
        var before = Row(s);
        Assert.Equal((25m, null, null, "не подтверждено"), ((decimal)before[4]!, before[5], before[6], (string)before[7]!));
        Assert.Contains("не введены", Assert.Single(Skipped(s)));
        string print = VisitFile.Fingerprint(s);
        var total = Calculator.Calculate(s).Total;

        InstallFact Fact(double? length, DateOnly day, string source = "метки на кабеле") => new(Guid.NewGuid(), line.Id, day, source, length, true, "", "", "", "", DateTimeOffset.UtcNow);
        s = AsBuilt.Confirm(s, Fact(26, new(2026, 12, 20)), Day);
        var after = Row(s);
        Assert.Equal((25m, 26m, 1m, "20.12.2026", "метки на кабеле"), ((decimal)after[4]!, (decimal)after[5]!, (decimal)after[6]!, (string)after[7]!, (string)after[8]!));
        // Факт не меняет ни расчёт, ни отпечаток утверждённого проекта.
        Assert.Equal((print, total), (VisitFile.Fingerprint(s), Calculator.Calculate(s).Total));
        var sheet = Parts(s, Audience.Engineer, [SetDocument.FactPlans], Info(s), out _).Single().Sheets.Single();
        Assert.Contains(sheet.Texts(), t => t.Contains($"факт {26} м"));
        Assert.DoesNotContain(sheet.Items.OfType<SheetText>(), t => t.Layer == Layers.Labels && t.Text.StartsWith("Камера", StringComparison.Ordinal));

        Assert.Throws<DomainException>(() => AsBuilt.Confirm(s, Fact(26, Day, " "), Day));
        Assert.Throws<DomainException>(() => AsBuilt.Confirm(s, Fact(26, Day.AddDays(1)), Day));
        Assert.Throws<DomainException>(() => AsBuilt.Confirm(s, Fact(null, Day), Day));
        // Более ранний факт, введённый позже, действующим не становится.
        var twice = AsBuilt.Confirm(s, Fact(30, new(2026, 12, 1)), Day);
        Assert.Equal((26d, 2), (AsBuilt.Of(twice, line.Id)!.Length!.Value, twice.Facts.Count));
        string path = Path.Combine(_dir, "факт.visit");
        VisitFile.Save(path, twice);
        Assert.Equal(VisitFile.Canonical(twice), VisitFile.Canonical(VisitFile.Load(path).State));
        Assert.Empty(AsBuilt.Clear(twice, line.Id).Facts);

        IReadOnlyList<string> Skipped(ProjectState x) { Parts(x, Audience.Installer, [SetDocument.FactPlans], Info(x), out var list); return list; }
    }

    [Fact]
    public void Cabinet_cords_are_numbered_and_listed()
    {
        var cabinet = Stage4.Devices.Values.Single(d => d.Type == DeviceType.Cabinet);
        var cords = Drawings.Cords(Stage4, cabinet.Id);
        Assert.Equal(Enumerable.Range(1, 7), cords.Select(c => c.Number));
        var texts = Drawings.Cabinet(Stage4, new NetworkMap(Stage4), cabinet, Plain).Single()(1, 1).Texts().ToList();
        Assert.Contains("Вид спереди", texts);
        Assert.Contains("Вид сзади", texts);
        foreach (var c in cords) Assert.Contains($"{Stage4.Devices[c.From.DeviceId].Name}, порт {c.From.Number}", texts);
    }

    [Fact]
    public void Format_5_project_opens_and_its_approved_edition_stays_valid()
    {
        var path = Path.Combine(_dir, "старый.visit");
        File.Copy(Path.Combine(AppContext.BaseDirectory, "format-5.visit"), path);
        var s = VisitFile.Load(path).State;
        Assert.Equal((2, 0), (s.Revisions.Count, s.Facts.Count));
        // Отпечаток, записанный программой 0.6.0, совпадает с вычисленным сейчас.
        Assert.Equal(s.Revisions.Values.MaxBy(r => r.Number)!.Fingerprint, VisitFile.Fingerprint(s));
        VisitFile.Save(path, s, Path.Combine(_dir, "копии"));
        Assert.Contains(" v5 ", Assert.Single(Directory.GetFiles(Path.Combine(_dir, "копии", s.Id.ToString("D"), "BeforeUpgrade"))));
        Assert.Equal(VisitFile.Canonical(s), VisitFile.Canonical(VisitFile.Load(path).State));
    }
}
