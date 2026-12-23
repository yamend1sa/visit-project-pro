using System.IO.Compression;
using Visit.Application;
using Visit.Core;
using Visit.Infrastructure;
using Visit.Tool;

namespace Visit.Tests;

/// <summary>Пробелы требований, найденные сверкой: итоговая строка, страницы PDF, печать, история версий, большие вложения.</summary>
public sealed class Stage8GapTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("visit-s8-").FullName;
    public void Dispose() => Directory.Delete(_dir, true);

    private static ProjectCost Cost(ProjectState s, EstimateVariant? v) => ProjectCost.Of(s, Calculator.Calculate(s), v);

    [Fact]
    public void D41_reason_with_line_names_is_translated()
    {
        string text = "Не хватает портов: 2 — в шкафу нет коммутатора (Л1, Л2). Соединения между коммутаторами не учтены";
        Assert.Equal("Not enough ports: 2 — there is no switch in the cabinet (Л1, Л2). Links between switches are not counted", Visit.Application.Language.Phrases.Load("en").Text(text));
        Assert.Contains("шкафта коммутатор жоқ (Л1, Л2)", Visit.Application.Language.Phrases.Load("kk").Text(text));
        var en = Visit.Application.Language.Phrases.Load("en");
        Assert.Equal("not checked: Tray 1 — Fill: the tray type is not set", en.Block("проверка не выполнена: Лоток 1 — Заполнение: не задан тип лотка"));
        Assert.StartsWith("critical error: Шкаф 1 — Not enough ports: 2", en.Block("критическая ошибка: Шкаф 1 — " + text));
        const string plain = "критическая ошибка: Шкаф 1 — порт";
        Assert.Equal(plain, Visit.Application.Language.Phrases.Load("ru").Block(plain));
    }

    [Fact]
    public void D06_BottomLineEqualsWorkingEstimateTotal()
    {
        foreach (var s in new[] { EstimateSamples.Stage4(RouteTests.Pdf), EstimateSamples.Scenario6(RouteTests.Pdf) })
            foreach (var v in s.Estimates.Values)
            {
                var e = Estimator.Calculate(s, v);
                var c = Cost(s, v);
                Assert.Equal(e.Finance.Total, c.Total);
                Assert.Equal(e.Rows.Count(r => r.Amount is null), c.Unpriced);
                Assert.Contains(Money.Show(e.Finance.Total), c.Text);
                Assert.Equal(e.Incomplete, c.Text.Contains("сумма неполная"));
            }
    }

    [Fact]
    public void D06_CostWithoutEstimateCountsEquipmentAndSaysWhatIsMissing()
    {
        var s = ProjectState.CreateNew("Без сметы");
        Assert.Equal("Стоимость: пока нечего считать", Cost(s, null).Text);

        var floor = s.Floors.Keys.Single();
        s = s with { Norms = s.Norms.Clear() };
        var model = EquipmentModel.Create(DeviceType.Camera, "Тест", "Камера", "прайс", (Param.PurchasePrice, 25000));
        s = s with { Models = s.Models.Add(model.Id, model) };
        Guid priced;
        (s, priced) = ProjectCommands.AddDevice(s, DeviceType.Camera, floor, new(1, 1), 3);
        s = ProjectCommands.AddDevice(s, DeviceType.Camera, floor, new(5, 1), 3).State;
        Assert.Equal(new ProjectCost(0, 1, null), Cost(s, null));
        Assert.Contains("цены не заданы", Cost(s, null).Text);

        s = s with { Devices = s.Devices.SetItem(priced, s.Devices[priced] with { Info = s.Devices[priced].Info with { ModelId = model.Id } }) };
        var c = Cost(s, null);
        Assert.Equal(new ProjectCost(25000, 1, null), c);
        Assert.Contains("без работ", c.Text);
        Assert.Contains("позиций без цены: 1", c.Text);
    }

    [Fact]
    public void D01_SeveralPdfPagesGoToFloorsInOneEdit()
    {
        var e = new ProjectEditor(ProjectState.CreateNew("Страницы"));
        var before = e.State;
        var first = e.State.Floors.Values.Single();
        var file = new Attachment(Guid.NewGuid(), "этажи.pdf", "x", 3) { Data = [1, 2, 3] };
        IReadOnlyList<Guid> floors = [];
        e.Execute("Планы этажей", s => { (s, floors) = ProjectCommands.SetPages(s, file, first.BuildingId, [new(0, 800, 600, first.Id), new(2, 900, 700, null, "Этаж 2", 3.5)]); return s; });
        var t = e.State;
        Assert.Equal(first.Id, floors[0]);
        Assert.Equal(("Этаж 2", 3.5, first.BuildingId), (t.Floors[floors[1]].Name, t.Floors[floors[1]].Elevation, t.Floors[floors[1]].BuildingId));
        Assert.Equal([0, 2], floors.Select(f => t.PlanOf(f)!.PageIndex));
        Assert.Equal(900, t.PlanOf(floors[1])!.Width);
        // Файл хранится один раз.
        Assert.Single(t.Attachments);
        Assert.Empty(RouteEditor.CheckIntegrity(t));
        e.Undo();
        Assert.Same(before, e.State);
        Assert.Null(e.UndoTitle);
    }

    [Fact]
    public void D01_PdfPagesWithMistakesAreRefused()
    {
        var s = ProjectState.CreateNew("Страницы");
        var f = s.Floors.Values.Single();
        var file = new Attachment(Guid.NewGuid(), "этажи.pdf", "x", 1) { Data = [1] };
        void Refused(string text, params PageTarget[] pages) => Assert.Contains(text, Assert.Throws<DomainException>(() => ProjectCommands.SetPages(s, file, f.BuildingId, pages)).Message);
        Refused("Не выбрана ни одна");
        Refused("несколько страниц: 1, 3", new PageTarget(0, 8, 6, f.Id), new PageTarget(2, 8, 6, f.Id));
        Refused("Страница 2", new PageTarget(1, 8, 6, null, " "));
    }

    [Fact]
    public void D33_PrintKeepsActualSizeAndFindsPaper()
    {
        // Лазерный принтер 600 × 300 точек на дюйм, поля 5 мм: А3 на боку.
        var a3 = new PrintDevice(600, 300, 9921, 3508, 118, 59, 9685, 3390);
        var (x, y, w, h) = PrintLayout.Place(a3, 420, 297, false);
        Assert.Equal((-118, -59), (x, y));
        Assert.InRange(100.0 / 420 * w * 25.4 / 600, 99.9, 100.1);
        Assert.InRange(100.0 / 297 * h * 25.4 / 300, 99.9, 100.1);
        Assert.True(PrintLayout.Matches(a3, 420, 297));
        // Драйвер подставил А4.
        var a4 = new PrintDevice(600, 600, 4961, 7016, 100, 100, 4761, 6816);
        Assert.False(PrintLayout.Matches(a4, 420, 297));
        var small = PrintLayout.Place(a4, 420, 297, true);
        Assert.Equal((4761, 0), (small.Width, small.X));
        Assert.InRange((double)small.Width / small.Height, 1.413, 1.415);
        // Меньший лист при уменьшении не растягивается.
        Assert.Equal((int)Math.Round(100 / 25.4 * 600), PrintLayout.Place(a4, 100, 100, true).Width);

        Paper[] papers = [new(9, "A4", 209.9, 296.9), new(8, "A3", 297, 420), new(0, "A1", 594, 841)];
        Assert.Equal(["A4", "A3", "A1", null], new[] { (210d, 297d), (420, 297), (841, 594), (594, 420) }.Select(s => PrintLayout.Find(papers, s.Item1, s.Item2)?.Name));
        Assert.True(PrintLayout.Landscape(papers[1], 420, 297));
        Assert.False(PrintLayout.Landscape(papers[0], 210, 297));
    }

    [Fact]
    public void D33_ControlSheetHasHundredMillimetresBothWays()
    {
        var sheet = SheetLayout.ControlSheet();
        var long2 = sheet.Items.OfType<SheetPath>().Select(p => (X: Math.Abs(p.Points[1].X - p.Points[0].X), Y: Math.Abs(p.Points[1].Y - p.Points[0].Y))).ToList();
        Assert.Contains((100d, 0d), long2);
        Assert.Contains((0d, 100d), long2);
        using var pdf = new PdfDocument(DrawingFiles.Write(sheet, DrawingFormat.Pdf));
        var (w, h) = pdf.PageSize(0);
        Assert.Equal((210d, 297d), (Math.Round(w * 25.4 / 72, 1), Math.Round(h * 25.4 / 72, 1)));
    }

    private string InFolder(string name) => Path.Combine(_dir, name);

    /// <summary>Пример этапа 4 и ещё этажи с планами заданного размера.</summary>
    private static ProjectState House(int floors, int bytes)
    {
        var s = EstimateSamples.Stage4(RouteTests.Pdf);
        var random = new Random(8);
        for (int i = 0; i < floors; i++)
        {
            var data = new byte[bytes];
            random.NextBytes(data);
            var file = new Attachment(Guid.NewGuid(), $"этаж {i + 2}.png", VisitFile.Hash(data), data.LongLength) { Data = data };
            (s, _) = ProjectCommands.SetPages(s, file, s.Buildings.Keys.First(), [new(0, 800, 600, null, $"Этаж {i + 2}", 3.5 * (i + 1))]);
        }
        return s;
    }

    [Fact]
    public async Task D08_FloorsAreReadWhenNeededAndTotalsIncludeUnopenedOnes()
    {
        var s = House(4, 50_000);
        string file = InFolder("дом.visit");
        VisitFile.Save(file, s);
        // Планы двух этажей испорчены: проект открывается и считает всё, о планах сообщает проверка.
        var bad = s.Attachments.Values.Where(a => a.FileName is "этаж 3.png" or "этаж 5.png").ToList();
        using (var zip = ZipFile.Open(file, ZipArchiveMode.Update))
        {
            zip.GetEntry($"attachments/{bad[0].Id:D}")!.Delete();
            zip.GetEntry($"attachments/{bad[1].Id:D}")!.Delete();
            using var w = zip.CreateEntry($"attachments/{bad[1].Id:D}").Open();
            w.Write(new byte[50_000]);
        }
        var (p, warnings) = OpenProject.Load(file, file, false, new(InFolder("копии")));
        using (p)
        {
            Assert.Empty(warnings);
            Assert.Null(p.Stamp);
            Assert.Equal(VisitFile.Canonical(s), VisitFile.Canonical(p.Editor.State));
            Assert.Equal(Calculator.Calculate(s).Total, Calculator.Calculate(p.Editor.State).Total);
            Assert.Equal(5, p.Editor.State.Floors.Count);
            // Нужный этаж читается сразу, не дожидаясь остальных.
            var second = p.Editor.State.Attachments.Values.Single(a => a.FileName == "этаж 2.png");
            Assert.Equal(second.Sha256, VisitFile.Hash(second.Data!));
            var found = await p.Finish();
            Assert.Equal(2, found.Count);
            Assert.All(bad, b => Assert.Contains(found, f => f.Contains(b.FileName)));
            Assert.Equal(VisitFile.Stamp(file), p.Stamp);
            Assert.Null(p.Editor.State.Attachments[bad[1].Id].Data);
        }
    }

    [Fact]
    public void D05_SavingRightAfterOpeningKeepsPlansNobodyLookedAt()
    {
        var s = House(3, 200_000);
        string file = InFolder("дом.visit"), other = InFolder("другой.visit"), backups = InFolder("резерв");
        VisitFile.Save(file, s);
        foreach (var target in new[] { file, other })
        {
            var (p, _) = OpenProject.Load(file, file, false, new(InFolder("копии")));
            p.Editor.Execute("Имя", x => x with { Name = target });
            Assert.Null(p.Save(target, p.Editor.State, backups, false));
            // Исходный файл проекту больше не нужен.
            if (target == other) File.Delete(file);
            var (again, warnings) = VisitFile.Load(target);
            Assert.Empty(warnings);
            Assert.All(s.Attachments.Values, a => Assert.Equal(a.Data, again.Attachments[a.Id].Data));
            Assert.All(p.Editor.State.Attachments.Values, a => Assert.NotNull(a.Data));
            p.Dispose();
        }
    }

    [Fact]
    public async Task D05_FileThatCouldNotBeReadToTheEndIsNotOverwritten()
    {
        var s = House(2, 1000);
        string file = InFolder("дом.visit");
        VisitFile.Save(file, s);
        var before = File.ReadAllBytes(file);
        var (p, _) = OpenProject.Load(file, file, false, new(InFolder("копии")));
        // Диск отключён сразу после открытия.
        ((IDisposable)typeof(OpenProject).GetField("_files", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(p)!).Dispose();
        Assert.Contains("не до конца", Assert.Single(await p.Finish()));
        p.Editor.Execute("Имя", x => x with { Name = "Правка" });
        Assert.Contains("не перезаписан", Assert.Throws<VisitFileException>(() => p.Save(file, p.Editor.State, InFolder("резерв"), false)).Message);
        Assert.Equal(before, File.ReadAllBytes(file));
        Assert.True(p.Editor.IsDirty);
        // Правки уходят в новый файл, о недостающих планах сказано.
        string warning = p.Save(InFolder("новый.visit"), p.Editor.State, InFolder("резерв"), true)!;
        Assert.Contains("этаж 2.png", warning);
        Assert.Contains("этаж 3.png", warning);
        Assert.Equal("Правка", VisitFile.Load(InFolder("новый.visit")).State.Name);
        p.Dispose();
    }

    [Fact]
    public void D42_HistoryListsCopiesAndComparesThemWithTheCurrentState()
    {
        var s = EstimateSamples.Scenario6(RouteTests.Pdf);
        string file = InFolder("дом.visit"), backups = InFolder("резерв");
        Assert.Empty(VersionHistory.List(backups, s.Id));
        VisitFile.Save(file, s, backups);
        var branch = s.Segments.Values.Single(x => x.Kind == SegmentKind.Cable && Math.Abs(Calculator.PlanLength(s, x) - 10) < 1e-6);
        var next = RouteEditor.SetSegmentPlanLength(s, branch.Id, 15);
        (next, var added) = ProjectCommands.AddDevice(next, DeviceType.Socket, next.Floors.Keys.First(), new(1, 1), 0.3);
        VisitFile.Save(file, next, backups);
        // Копия другого проекта в список не попадает.
        VisitFile.Save(InFolder("чужой.visit"), EstimateSamples.Scenario5(RouteTests.Pdf), backups);

        var copy = Assert.Single(VersionHistory.List(backups, s.Id));
        Assert.Null(copy.Format);
        Assert.True(copy.Size > 0 && copy.SavedAt <= DateTime.Now && copy.SavedAt > DateTime.Now.AddMinutes(-5));
        var bytes = File.ReadAllBytes(copy.Path);
        var then = VersionHistory.Read(copy.Path);
        Assert.Equal(VisitFile.Canonical(s), VisitFile.Canonical(then));
        var d = VersionHistory.Compare(then, next);
        VersionFigure Figure(string name) => d.Figures.Single(f => f.Name == name);
        Assert.Equal((85.0, 90.5), (Figure("Кабель с запасом, м").Then, Figure("Кабель с запасом, м").Now));
        Assert.Equal((35000.0, 2500.0), (d.Figures.Single(f => f.Name.StartsWith("Смета")).Then, d.Figures.Single(f => f.Name.StartsWith("Смета")).Change));
        Assert.Equal([next.Devices[added].Name], d.Added);
        Assert.Empty(d.Removed);
        // Удлинение ветви передвинуло одну камеру; остальные устройства те же.
        Assert.Single(d.Changed);
        Assert.Equal(d.Added, VersionHistory.Compare(next, then).Removed);
        var same = VersionHistory.Compare(then, VisitFile.Load(copy.Path).State);
        Assert.All(same.Figures, f => Assert.Equal(0, f.Change));
        Assert.Empty(same.Changed);
        // Просмотр копию не меняет и не удерживает.
        Assert.Equal(bytes, File.ReadAllBytes(copy.Path));
        File.WriteAllText(copy.Path, "не проект");
        Assert.Throws<VisitFileException>(() => VersionHistory.Read(copy.Path));
    }

    [Fact]
    public void D42_CopyMadeBeforeFormatUpgradeIsMarkedInHistory()
    {
        string file = InFolder("старый.visit"), backups = InFolder("резерв");
        File.Copy(Path.Combine(AppContext.BaseDirectory, "format-3.visit"), file);
        var s = VisitFile.Load(file).State;
        VisitFile.Save(file, s, backups);
        Assert.Contains(VersionHistory.List(backups, s.Id), v => v.Format == 3);
        Assert.Contains(VersionHistory.List(backups, s.Id), v => v.Format is null);
    }

    [Fact]
    public async Task D41_SecondStartHandsItsFilesToTheRunningProgram()
    {
        string name = $"visit-test-{Guid.NewGuid():N}";
        var patience = TimeSpan.FromSeconds(10);
        var got = new System.Collections.Concurrent.BlockingCollection<IReadOnlyList<string>>();
        using var first = SingleInstance.Start(name, [], patience);
        Assert.NotNull(first);
        // Второй запуск раньше, чем первый начал слушать: файлы не теряются.
        var early = Task.Run(() => SingleInstance.Start(name, [InFolder("первый план.visit")], patience));
        await Task.Delay(300);
        var listening = first.Listen(got.Add);
        Assert.Null(await early);
        Assert.Null(await Task.Run(() => SingleInstance.Start(name, ["два.visit", "три.visit"], patience)));
        Assert.Null(await Task.Run(() => SingleInstance.Start(name, [], patience)));
        Assert.Equal([InFolder("первый план.visit")], got.Take());
        Assert.Equal([Path.GetFullPath("два.visit"), Path.GetFullPath("три.visit")], got.Take());
        Assert.Empty(got.Take());
        // Закрывающаяся программа файлы не принимает: следующий запуск работает сам.
        first.Dispose();
        await listening;
        using var next = await Task.Run(() => SingleInstance.Start(name, ["четыре.visit"], patience));
        Assert.NotNull(next);
        Assert.Empty(got);
    }

    [Fact]
    public async Task D41_ProgramThatDoesNotAnswerDoesNotBlockTheNextStart()
    {
        string name = $"visit-test-{Guid.NewGuid():N}";
        using var stuck = SingleInstance.Start(name, [], TimeSpan.FromSeconds(1));
        using var next = await Task.Run(() => SingleInstance.Start(name, ["а.visit"], TimeSpan.FromSeconds(1)));
        Assert.NotNull(next);
    }

    [Theory]
    [InlineData("en", "Cost by estimate “Стандарт”", "incomplete total")]
    [InlineData("kk", "«Стандарт» сметасы", "толық емес")]
    public void D41_CostLineIsTranslatedWithItsTail(string language, string head, string tail)
    {
        var text = Visit.Application.Language.Phrases.Load(language).Text(new ProjectCost(1500, 3, "Стандарт").Text);
        Assert.StartsWith(head, text);
        Assert.Contains(tail, text);
        Assert.DoesNotContain("Стоимость", text);
        Assert.DoesNotContain("сумма", text);
    }
}
