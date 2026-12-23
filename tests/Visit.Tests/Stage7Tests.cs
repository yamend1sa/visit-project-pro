using System.Diagnostics;
using System.IO.Compression;
using Visit.Application;
using Visit.Application.Assist;
using Visit.Core;
using Visit.Infrastructure;
using Visit.Infrastructure.Ai;
using Visit.Tool;

namespace Visit.Tests;

/// <summary>Помощник и локальные модели: проверки Д37 и Д38. Данные вымышленные, вместо модели — подставной движок с тем же протоколом.</summary>
public sealed class Stage7Tests : IDisposable
{
    private static readonly byte[] Pdf = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "plan.pdf"));
    private static readonly ProjectState S = SceneSamples.Stage6(Pdf);
    private static readonly Guid F1 = S.Floors.Values.OrderBy(f => f.Order).First().Id;
    private readonly string _dir = Directory.CreateTempSubdirectory("visit-s7-").FullName;
    public void Dispose() => Directory.Delete(_dir, true);

    private static Command Parse(string text, Guid? selected = null) => CommandParser.Parse(text, S, F1, selected, CatalogSeed.TestModels);
    private static Device Named(ProjectState s, string name) => s.Devices.Values.Single(d => d.Name == name);

    // ---------- Слова и команды ----------

    [Theory]
    [InlineData("Kacca", "Касса")]
    [InlineData("Kacca 2", "Касса 2")]
    [InlineData("Office", "Office")]
    [InlineData("PC", "PC")]
    [InlineData("Холл", "Холл")]
    public void D37_Letters_that_look_the_same_become_russian(string read, string want) => Assert.Equal(want, Words.Cyrillic(read));

    [Theory]
    [InlineData("вторую камеру подвинь левее на три метра", "изменить: Камера 2: перенести влево на 3 м")]
    [InlineData("приподними пятую камеру на 20 сантиметров", "изменить: Камера 5: высота 2,8 → 3 м")]
    [InlineData("удали две камеры", "уточнить")]
    [InlineData("удали одну камеру", "уточнить")]
    [InlineData("сотри вторую и третью камеры", "уточнить")]
    [InlineData("не удаляй камеру 3", "уточнить")]
    [InlineData("где стоит камера 5?", "показать: Камера 5")]
    [InlineData("верни то, что я отменил", "повторить")]
    [InlineData("верни последнее действие", "отменить")]
    public void D38_Number_before_the_device_is_a_name_only_in_the_singular(string text, string want)
    {
        var s = S;
        Assert.Equal(want, Quality.Signature(CommandParser.Parse(text, s, s.Floors.Values.OrderBy(f => f.Order).First().Id, null, CatalogSeed.TestModels), s).Replace('.', ','));
    }

    [Theory]
    [InlineData("На складе 4 извещателя дыма, в офисе 2", "FireDetector 4 складе|FireDetector 2 офисе")]
    [InlineData("Датчики движения: коридор 4, архив 2", "MotionDetector 4 коридор|MotionDetector 2 архив")]
    [InlineData("Серверная: шкаф, коммутатор", "Cabinet 1 серверная|Switch 1 серверная")]
    [InlineData("По одной точке доступа в кабинетах 201, 202 и 203", "AccessPoint 1 кабинетах 201|AccessPoint 1 кабинетах 202|AccessPoint 1 кабинетах 203")]
    [InlineData("Громкоговорители в торговом зале, 6 штук, и телефон на посту охраны", "Speaker 6 торговом зале|Phone 1 посту охраны")]
    public void D38_Short_lists_are_expanded(string text, string want)
    {
        var b = BriefParser.Parse(text);
        Assert.Equal(want, string.Join("|", b.Items.Select(i => $"{i.Type} {i.Count} {i.Place}")));
    }

    [Theory]
    [InlineData("Двадцать пять метров", "25 метров")]
    [InlineData("на полтора метра", "на 1.5 метра")]
    [InlineData("два с половиной", "2.5")]
    [InlineData("сто двадцать, пять", "125")]
    [InlineData("камера 4, 10,5м", "камера 4 10.5 м")]
    [InlineData("пятьсот на сорок", "500 на 40")]
    [InlineData("холл — 2 камеры", "холл — 2 камеры")]
    public void Numbers_are_read_from_words(string text, string expected) => Assert.Equal(expected, string.Join(' ', Words.Split(text)));

    [Fact]
    public void Room_is_not_taken_for_a_device()
    {
        Assert.Null(Words.Device(["серверной"], 0));
        Assert.Equal(DeviceType.Server, Words.Device(["сервера"], 0)!.Value.Type);
        Assert.True(Words.Mentions(Words.Split("камера в торговом зале"), "Торговый зал"));
    }

    [Theory]
    [InlineData("перенеси камеру на 1 метр вправо")]
    [InlineData("удали камеру")]
    [InlineData("удали все камеры")]
    [InlineData("не удаляй камеру 3")]
    [InlineData("удали камеру 40")]
    [InlineData("поверни камеру 4 и перенеси её на метр")]
    [InlineData("поставь камеру")]
    [InlineData("высота камеры 4 200 метров")]
    public void D38_unclear_command_asks_and_does_nothing(string text)
    {
        // Правка появляется только у Propose; неясная команда её не содержит.
        Assert.IsType<Command.Clarify>(Parse(text));
    }

    [Fact]
    public void Clarified_option_is_a_complete_command()
    {
        var ask = Assert.IsType<Command.Clarify>(Parse("перенеси камеру на 1 метр вправо"));
        Assert.Equal(6, ask.Options.Count);
        Assert.All(ask.Options, o => Assert.IsType<Command.Propose>(Parse(o)));
    }

    [Fact]
    public void Accepted_command_is_one_undoable_change()
    {
        var e = new ProjectEditor(S);
        string before = VisitFile.Fingerprint(e.State);
        var p = Assert.IsType<Command.Propose>(Parse("перенеси камеру 4 на 2 метра вправо"));
        // Предложение само ничего не меняет; отклонённое не меняет и при записи.
        p.Set.Decide(p.Set.Items[0].Id, Verdict.Rejected).Commit(e);
        Assert.Equal(before, VisitFile.Fingerprint(e.State));
        Assert.Null(e.UndoTitle);
        p.Set.Decide(p.Set.Items[0].Id, Verdict.Accepted).Commit(e);
        Assert.Equal(Named(S, "Камера 4").X + 2, Named(e.State, "Камера 4").X, 6);
        e.Undo();
        Assert.Equal(before, VisitFile.Fingerprint(e.State));
    }

    [Fact]
    public void Brief_becomes_suggestions_inside_named_rooms()
    {
        var brief = BriefParser.Parse("На втором этаже 2 камеры в холле. Розетка в серверной. Архив 30 дней. Поставить 3 камеры в ангаре. Работы выполнить качественно.");
        var set = BriefParser.Suggest(S, F1, brief, CatalogSeed.TestModels);
        var hall = S.PlanObjects.Values.Single(o => o.Name == "Холл");
        var cameras = set.Items.OfType<DeviceSuggestion>().Where(d => d.Type == DeviceType.Camera).ToList();
        Assert.Equal(2, cameras.Count);
        Assert.All(cameras, c => { Assert.Equal(hall.FloorId, c.FloorId); Assert.NotNull(c.Model); });
        Assert.Single(set.Items.OfType<DeviceSuggestion>(), d => d.Type == DeviceType.Socket);
        Assert.Contains(set.Items, i => i.Title.StartsWith("Срок хранения архива 30"));
        // Нераспознанное не пропадает молча.
        Assert.Contains(set.Notes, n => n.Contains("ангар"));
        Assert.Contains(set.Notes, n => n.Contains("Работы выполнить качественно"));
        var (after, failed) = SuggestionSet.Apply(S, set.Items);
        Assert.Empty(failed);
        Assert.Equal(S.Devices.Count + 3, after.Devices.Count);
    }

    [Fact]
    public void Number_without_meaning_stops_the_phrase()
    {
        var b = BriefParser.Parse("Оборудовать кассовую зону двумя камерами, склад — тремя");
        Assert.Empty(b.Items);
        Assert.Contains("число", Assert.Single(b.Unclear));
    }

    [Fact]
    public void Equipment_is_chosen_by_ports_power_and_channels()
    {
        var s = ProjectState.CreateNew("Подбор");
        var f = s.Floors.Keys.First();
        Assert.Empty(Advisor.Suggest(s, CatalogSeed.TestModels).Items);
        (s, var cabinet) = ProjectCommands.AddDevice(s, DeviceType.Cabinet, f, new(1, 1), 1.5);
        var model = CatalogSeed.TestModels.Single(m => m.Name == "Камера 4 Мп, 4 мм");
        for (int i = 0; i < 8; i++) { (s, var id) = ProjectCommands.AddDevice(s, DeviceType.Camera, f, new(3 + i, 5), 3); s = EquipmentEditor.SetModel(s, id, model); }
        var items = Advisor.Suggest(s, CatalogSeed.TestModels).Items.Cast<DeviceSuggestion>().ToList();
        // 8 камер и регистратор — 9 портов: восьмипортового коммутатора мало.
        Assert.Equal(["Коммутатор 16 портов, PoE 230 Вт", "Регистратор 16 каналов"], items.Select(i => i.Model!.Name));
        var after = SuggestionSet.Apply(s, items).State;
        Assert.All(items, i => Assert.Equal(cabinet, after.Devices[i.Id].CabinetId));
        Assert.Empty(Advisor.Suggest(after, CatalogSeed.TestModels).Items);
    }

    // ---------- Объяснения ----------

    [Fact]
    public void Explanation_takes_numbers_from_the_core()
    {
        var r = Calculator.Calculate(S);
        var line = r.Lines.First();
        var text = Explainer.Explain(S, r, Topic.Line, line.Line.Id).Text;
        Assert.Contains($"= {line.Total:0.##} м", text);
        foreach (var t in Enum.GetValues<Topic>()) Assert.NotEmpty(Explainer.Explain(S, r, t, t == Topic.Line ? line.Line.Id : t == Topic.Scale ? F1 : default).Lines);
        Assert.Empty(Explainer.Unsupported($"Длина {line.Total:0.##} м, это норма.", text));
        Assert.Equal(["777"], Explainer.Unsupported("1. Длина 777 м.", text));
        Assert.Empty(Explainer.Unsupported("Сумма 1 250 000 ₸", "Всего 1250000"));
    }

    // ---------- План ----------

    [Fact]
    public void Plan_with_text_gives_scale_walls_and_named_rooms()
    {
        var (image, texts) = PlanSource.Load(Pdf, PlanKind.Pdf, 0);
        var d = PlanReader.Read(image, texts);
        Assert.Equal(["Кабинет 101", "Кабинет 102", "Кабинет 103", "Коридор", "Приёмка", "Серверная", "Склад", "Торговый зал"], d.Rooms.Select(r => r.Name).Order());
        Assert.Equal([10.0, 40.0], d.Dimensions.Select(x => x.Meters!.Value).Order());
        Assert.Equal(40, d.Dimensions.MaxBy(x => x.Length)!.Length * d.MetersPerPixel!.Value, 0.05);
        // Уже размеченные объекты повторно не предлагаются.
        var s = Samples.Blank("План", Pdf);
        var f = s.Floors.Keys.Single();
        double units = s.PlanOf(f)!.Width / image.Width;
        var set = PlanReader.Suggest(s, f, d, units, Origin.Rules);
        var (built, failed) = SuggestionSet.Apply(s, set.Items);
        Assert.Empty(failed);
        Assert.DoesNotContain(PlanReader.Suggest(built, f, d, units, Origin.Rules).Items, i => i is ObjectSuggestion);
        Assert.True(Scene3D.Build(built, new NetworkMap(built), new(f, false, SceneDetail.Normal)).Items.Count >= 11);
    }

    [Theory]
    [InlineData(WallStyle.Solid)]
    [InlineData(WallStyle.Double)]
    [InlineData(WallStyle.Single)]
    public async Task Wall_styles_and_scan_are_read(WallStyle style)
    {
        var (sheet, label) = new PlanMaker(2026, style).Corridor("скан.png", "скан", 25, 15, 2.4, 4, 4, 1, false, false, true, true);
        var (image, _) = PlanSource.Load(PlanMaker.Raster(sheet, 120, 0, 12, 5), PlanKind.Image, 0);
        var scores = await Quality.Run(new("т", true, "", "") { Plans = [label] }, S, new Assistant(null), null, [], _ => (image, []), _ => []);
        TaskScore Of(string name) => scores.Single(x => x.Task == name);
        Assert.Equal(100, Of("План: стены").Recall);
        Assert.Equal(100, Of("План: помещения").Recall);
        Assert.True(Of("План: двери и окна").Recall >= 90, string.Join('\n', Of("План: двери и окна").Errors));
        // Без модели числа на скане остаются непрочитанными, а не выдуманными.
        Assert.Equal((0, 0), (Of("План: чтение размеров").Right, Of("План: чтение размеров").False));
    }

    [Fact]
    public void Empty_image_and_cancel_are_handled()
    {
        var blank = new GrayImage(400, 300, [.. Enumerable.Repeat((byte)255, 120_000)]);
        var d = PlanReader.Read(blank, []);
        Assert.Empty(d.Walls);
        Assert.NotEmpty(d.Notes);
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        Assert.Throws<OperationCanceledException>(() => PlanReader.Read(blank, [], null, stop.Token));
    }

    [Theory]
    [InlineData("10 000", 10.0)]
    [InlineData("10,5", 10.5)]
    [InlineData("3500 мм", 3.5)]
    [InlineData("12 м", 12.0)]
    [InlineData("950", 0.95)]
    [InlineData("Склад", null)]
    [InlineData("18,5 м²", null)]
    public void Dimension_text_is_read_in_metres(string text, double? expected) => Assert.Equal(expected, PlanReader.ParseMeters(text));

    // ---------- Д37 ----------

    [Fact]
    public void D37_same_confirmed_data_give_same_result_without_a_model()
    {
        var file = Path.Combine(_dir, "Проверка 37.visit");
        VisitFile.Save(file, LabelMaker.Scenario37());
        var e = new ProjectEditor(VisitFile.Load(file).State);
        var f = e.State.Floors.Keys.Single();
        var plan = e.State.PlanOf(f)!;
        string start = VisitFile.Fingerprint(e.State);

        // Распознано: один и тот же размер прочитан как 10 и 11 м.
        var (image, texts) = PlanSource.Load(e.State.Attachments[plan.AttachmentId].Data!, plan.Kind, plan.PageIndex);
        var set = PlanReader.Suggest(e.State, f, PlanReader.Read(image, texts), plan.Width / image.Width, Origin.Model);
        var sizes = set.Items.OfType<ScaleSuggestion>().OrderBy(i => i.Meters).ToList();
        Assert.Equal([10.0, 11.0], sizes.Select(i => i.Meters));
        Assert.Equal(start, VisitFile.Fingerprint(e.State));

        // Второй вариант исправлен вручную; одно предложение отклонено.
        set = set.With(sizes[1].WithMeters(10));
        Assert.True(set.Items.Single(i => i.Id == sizes[1].Id).Corrected);
        var window = set.Items.First(i => i is ObjectSuggestion { Kind: PlanObjectKind.Window });
        set = set.Decide(window.Id, Verdict.Rejected);
        set.Commit(e);
        Assert.Equal(start, VisitFile.Fingerprint(e.State));

        foreach (var i in set.Items.Where(i => i.Verdict == Verdict.Pending)) set = set.Decide(i.Id, Verdict.Accepted);
        set.Commit(e);
        Assert.False(e.State.PlanObjects.ContainsKey(window.Id));
        Assert.Equal(10, e.State.PlanOf(f)!.Calibration!.LengthMeters);
        Assert.True(e.State.PlanOf(f)!.ScaleConfirmed);
        Assert.Equal(10, Assert.Single(e.State.PlanOf(f)!.Checks).LengthMeters);
        string accepted = VisitFile.Fingerprint(e.State);
        e.Undo();
        Assert.Equal(start, VisitFile.Fingerprint(e.State));
        e.Redo();
        Assert.Equal(accepted, VisitFile.Fingerprint(e.State));

        // Тот же план без модели: инженер вводит подтверждённые числа сам.
        var hand = VisitFile.Load(file).State;
        var good = sizes[0];
        hand = PlanGeometry.Calibrate(hand, hand.PlanOf(f)!.Id, good.A, good.B, 10);
        foreach (var o in e.State.PlanObjects.Values.OrderBy(o => o.Kind != PlanObjectKind.Wall)) hand = ProjectCommands.AddObject(hand, o.Kind, f, o.Points).State;

        // П06 на обоих проектах: удлинение на 5 м, прокладка 500 ₸/м; добавлен архив.
        var (with, without) = (Work(e.State), Work(hand));
        Assert.Equal((35000m, 37500m), (with.Before, with.After));
        Assert.Equal(with, without);
        Assert.True(with is { Area: > 50, Archive: > 0 });

        static (double Net, double Total, double Area, double Archive, decimal Before, decimal After) Work(ProjectState s)
        {
            (s, var lengthen) = LabelMaker.WorkOn(s);
            var id = s.Estimates.Keys.Single();
            decimal before = Estimator.Calculate(s, s.Estimates[id]).Finance.Total;
            s = lengthen(s);
            var r = Calculator.Calculate(s);
            return (Math.Round(r.Net, 6), Math.Round(r.Total, 6), Math.Round(s.PlanObjects.Values.Where(o => o.Kind == PlanObjectKind.Room).Sum(o => o.Area), 6),
                Archive.Calculate(s, Archive.Recorders(s).Single()).Need, before, Estimator.Calculate(s, s.Estimates[id]).Finance.Total);
        }
    }

    // ---------- Набор файлов ----------

    private string Package(string folder, Func<AiManifest, AiManifest>? change = null)
    {
        var dir = Path.Combine(_dir, folder);
        Directory.CreateDirectory(Path.Combine(dir, "engine"));
        Directory.CreateDirectory(Path.Combine(dir, "models"));
        bool windows = OperatingSystem.IsWindows();
        string engine = windows ? "engine/llama-server.cmd" : "engine/llama-server", tool = Path.Combine(AppContext.BaseDirectory, "visit-tool.dll"), host = Environment.ProcessPath is { } p && Path.GetFileNameWithoutExtension(p) == "dotnet" ? p : "dotnet";
        File.WriteAllText(Path.Combine(dir, engine), windows ? $"@\"{host}\" \"{tool}\" fake-engine %*\r\n" : $"#!/bin/sh\nexec \"{host}\" \"{tool}\" fake-engine \"$@\"\n");
        File.WriteAllText(Path.Combine(dir, "models/model.gguf"), "вместо модели");
        File.WriteAllText(Path.Combine(dir, "LICENSE.txt"), "Apache 2.0");
        var m = new AiManifest("test-model", AiKind.Model, "Проверочная модель", "1", EngineKind.Llama, "0", engine, "models/model.gguf", null, "Apache-2.0", "MIT", true, "проверка", ["LICENSE.txt"], []);
        AiStore.Seal(dir, change?.Invoke(m) ?? m);
        return dir;
    }

    [Fact]
    public void D38_package_is_installed_from_local_files_and_checked()
    {
        var store = new AiStore(Path.Combine(_dir, "AI"));
        Assert.Empty(store.Installed());
        var source = Package("набор");
        Assert.Equal("Проверочная модель", store.Install(source).Title);
        var zip = Path.Combine(_dir, "набор.zip");
        ZipFile.CreateFromDirectory(source, zip);
        store.Install(zip);
        Assert.Single(store.Installed());

        // Повреждённый файл, чужая лицензия, выход из папки и отмена не трогают установленный набор.
        var bad = Package("повреждён");
        File.AppendAllText(Path.Combine(bad, "models/model.gguf"), "x");
        Assert.Contains("повреждён", Assert.Throws<DomainException>(() => store.Install(bad)).Message);
        Assert.Contains("коммерческое", Assert.Throws<DomainException>(() => store.Install(Package("нельзя", m => m with { CommercialUse = false }))).Message);
        var escape = Package("выход");
        var text = File.ReadAllText(Path.Combine(escape, AiManifest.FileName));
        File.WriteAllText(Path.Combine(escape, AiManifest.FileName), text.Replace("\"LICENSE.txt\",\n      \"Size\"", "\"../../LICENSE.txt\",\n      \"Size\"").Replace("\"Path\": \"LICENSE.txt\"", "\"Path\": \"../LICENSE.txt\""));
        Assert.Contains("путь", Assert.Throws<DomainException>(() => store.Install(escape)).Message);
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        Assert.Throws<OperationCanceledException>(() => store.Install(source, null, stop.Token));
        Assert.Single(store.Installed());
        Assert.DoesNotContain(Directory.EnumerateDirectories(store.Root), d => Path.GetFileName(d).StartsWith('.'));
        store.Remove(AiKind.Model);
        Assert.Null(store.Find(AiKind.Model));
    }

    // ---------- Движок ----------

    private LocalEngine Engine(TimeSpan? idle = null, TimeSpan? answer = null)
    {
        var store = new AiStore(Path.Combine(_dir, "AI"));
        store.Install(Package("движок"));
        var x = store.Find(AiKind.Model)!.Value;
        return new(x.Manifest, x.Folder) { IdleLimit = idle ?? TimeSpan.FromMinutes(5), AnswerLimit = answer ?? TimeSpan.FromMinutes(1) };
    }

    private static bool Alive(int id) { try { using var p = Process.GetProcessById(id); return !p.HasExited; } catch (ArgumentException) { return false; } }

    [Fact]
    public async Task D38_engine_starts_answers_locally_and_frees_memory()
    {
        var log = Path.Combine(_dir, "запуск.txt");
        Environment.SetEnvironmentVariable("FAKE_LOG", log);
        try
        {
            using var engine = Engine();
            Assert.Equal((EngineState.Stopped, (int?)null), (engine.State, engine.ProcessId));
            Assert.Equal("Кабеля 999 м, это немного.", await engine.Ask(new("с", "привет"), default));
            Assert.Equal(EngineState.Ready, engine.State);
            int id = engine.ProcessId!.Value;
            var start = File.ReadAllLines(log);
            Assert.Contains("--host 127.0.0.1", start[0]);
            Assert.Contains("--offline", start[0]);
            // Чужая программа или веб-страница без ключа ответа не получает.
            string port = start[0].Split("--port ")[1].Split(' ')[0];
            using (var http = new HttpClient())
                Assert.Equal(System.Net.HttpStatusCode.Unauthorized, (await http.PostAsync($"http://127.0.0.1:{port}/v1/chat/completions", new StringContent("""{"messages":[{"role":"user","content":"привет"}]}"""))).StatusCode);
            // Путь наружу закрыт даже для самого движка.
            Assert.Contains("HTTPS_PROXY=http://127.0.0.1:9", start);

            // Отмена ответа не ломает движок, а выгрузка завершает процесс.
            using var stop = new CancellationTokenSource(300);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => engine.Ask(new("с", "тишина"), stop.Token));
            Assert.Equal(EngineState.Ready, engine.State);
            Assert.NotEmpty(await engine.Ask(new("с", "ещё раз"), default));
            Assert.Equal(id, engine.ProcessId);
            await engine.Unload();
            Assert.Equal(EngineState.Stopped, engine.State);
            Assert.False(Alive(id));
            // После выгрузки модель запускается снова по запросу.
            Assert.NotEmpty(await engine.Ask(new("с", "снова"), default));
        }
        finally { Environment.SetEnvironmentVariable("FAKE_LOG", null); }
    }

    [Fact]
    public async Task D38_engine_takes_another_port_when_the_first_is_taken()
    {
        using var other = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        other.Start();
        int busy = ((System.Net.IPEndPoint)other.LocalEndpoint).Port, asked = 0;
        using var engine = Engine();
        var free = engine.Port;
        engine.Port = () => asked++ == 0 ? busy : free();
        Assert.NotEmpty(await engine.Ask(new("с", "привет"), default));
        Assert.Equal((2, EngineState.Ready), (asked, engine.State));
    }

    [Fact]
    public async Task D38_engine_failure_is_reported_and_project_stays_available()
    {
        using var engine = Engine(answer: TimeSpan.FromSeconds(3));
        await Assert.ThrowsAsync<ModelException>(() => engine.Ask(new("с", "ошибка движка"), default));
        Assert.True(engine.State == EngineState.Ready, $"{engine.State}: {engine.Failure}");
        await Assert.ThrowsAsync<ModelException>(() => engine.Ask(new("с", "вылет"), default));
        Assert.Equal(EngineState.Failed, engine.State);
        Assert.Contains("завершилась", engine.Failure);
        // Молчание дольше предела останавливает движок.
        await Assert.ThrowsAsync<ModelException>(() => engine.Ask(new("с", "тишина"), default));
        Assert.Null(engine.ProcessId);

        // Команды, расчёт и документы работают без движка.
        var a = new Assistant(engine);
        var u = await a.Understand("перенеси камеру 4 на 2 метра вправо", S, F1, null, CatalogSeed.TestModels);
        Assert.IsType<Command.Propose>(u.Command);
        var broken = await a.Understand("устрой вылет красиво", S, F1, null, CatalogSeed.TestModels);
        Assert.IsType<Command.Unknown>(broken.Command);
        Assert.NotNull(broken.Trouble);
        var reply = await a.Reply("Почему вылет", new Command.Explain("", Topic.Cable), S, Calculator.Calculate(S), []);
        Assert.NotNull(reply.Facts);
        Assert.Null(reply.Note);
        Assert.NotNull(reply.Trouble);
    }

    [Fact]
    public async Task Idle_engine_is_unloaded()
    {
        using var engine = Engine(idle: TimeSpan.FromMilliseconds(300));
        await engine.Ask(new("с", "привет"), default);
        int id = engine.ProcessId!.Value;
        for (int i = 0; i < 50 && engine.State != EngineState.Stopped; i++) await Task.Delay(100);
        Assert.Equal(EngineState.Stopped, engine.State);
        Assert.False(Alive(id));
    }

    [Fact]
    public async Task Broken_installation_is_reported()
    {
        using var missing = new LocalEngine(new("x", AiKind.Model, "Нет", "1", EngineKind.Llama, "0", "engine/none", "m", null, "l", "l", true, "", ["l"], []), _dir);
        Assert.Contains("не найдена", (await Assert.ThrowsAsync<ModelException>(() => missing.Ask(new("с", "п"), default))).Message);
        Environment.SetEnvironmentVariable("FAKE_START", "fail");
        try
        {
            using var engine = Engine();
            Assert.Contains("памяти", (await Assert.ThrowsAsync<ModelException>(() => engine.Ask(new("с", "п"), default))).Message);
        }
        finally { Environment.SetEnvironmentVariable("FAKE_START", null); }
    }

    // ---------- Модель и подтверждение ----------

    [Fact]
    public async Task Model_reading_waits_for_confirmation_and_cannot_add_numbers()
    {
        using var engine = Engine();
        var a = new Assistant(engine);
        string before = VisitFile.Fingerprint(S);
        // Вид устройства не назван: программа спрашивает, а не верит догадке модели.
        var unnamed = Assert.IsType<Command.Clarify>((await a.Understand("четвёртую бы правее на метр один", S, F1, null, CatalogSeed.TestModels)).Command);
        Assert.Contains(unnamed.Options, o => o.Contains("Камера 4"));
        Assert.All(unnamed.Options, o => Assert.IsType<Command.Propose>(CommandParser.Parse(o, S, F1, null, CatalogSeed.TestModels)));
        var ok = await a.Understand("четвёртая камера бы правее на метр один", S, F1, null, CatalogSeed.TestModels);
        // Номер 4 и расстояние 1 есть в просьбе, поэтому команда принята к подтверждению.
        var p = Assert.IsType<Command.Propose>(ok.Command);
        Assert.All(p.Set.Items, i => Assert.Equal((Origin.Model, Verdict.Pending), (i.Origin, i.Verdict)));
        var invented = await a.Understand("четвёртую куда-нибудь вбок", S, F1, null, CatalogSeed.TestModels);
        Assert.Contains("7", Assert.IsType<Command.Clarify>(invented.Command).Text);
        Assert.IsType<Command.Unknown>((await a.Understand("свари кофе", S, F1, null, CatalogSeed.TestModels)).Command);
        Assert.Equal(before, VisitFile.Fingerprint(S));

        // Число, которого нет в расчёте, помечается.
        var r = Calculator.Calculate(S);
        Assert.Equal(["999"], (await a.Reply("Сколько кабеля", new Command.Explain("", Topic.Cable), S, r, [])).Unsupported);

        // Количество, которого нет в тексте задания, не принимается.
        var (brief, origin, _) = await a.ReadBrief("Пусть коридор держат три штуки как-нибудь");
        Assert.Equal(Origin.Model, origin);
        Assert.Equal((DeviceType.Camera, 3, "коридор"), (brief.Items.Single().Type, brief.Items.Single().Count, brief.Items.Single().Place));
        Assert.Contains(brief.Unclear, x => x.Contains("40"));
    }

    [Fact]
    public async Task Labels_of_a_scan_are_read_by_the_model()
    {
        var (sheet, _) = new PlanMaker(1, WallStyle.Solid).TwoSizes("план.png");
        var (image, texts) = PlanSource.Load(PlanMaker.Raster(sheet, 150, 0, 0, 1), PlanKind.Image, 0);
        Assert.Empty(texts);
        var draft = PlanReader.Read(image, texts);
        Assert.Equal(2, draft.Dimensions.Count);
        Assert.Null(draft.MetersPerPixel);
        Environment.SetEnvironmentVariable("FAKE_LABELS", "10 000|10,0 м|Торговый зал 95,5 м²|Склад");
        try
        {
            using var engine = Engine();
            var (read, trouble) = await new Assistant(engine).ReadLabels(image, draft);
            Assert.Null(trouble);
            var again = PlanReader.Read(image, read);
            Assert.Equal([10.0, 10.0], again.Dimensions.Select(d => d.Meters!.Value));
            Assert.NotNull(again.MetersPerPixel);
            Assert.Equal(2, again.Rooms.Count(r => r.Name.Length > 0));
            Assert.Equal(95.5, again.Rooms.Max(r => r.PrintedArea));
        }
        finally { Environment.SetEnvironmentVariable("FAKE_LABELS", null); }
    }

    // ---------- Набор и звук ----------

    [Fact]
    public async Task D38_quality_is_measured_per_task()
    {
        var folder = Path.Combine(_dir, "набор качества");
        LabelMaker.Create(folder, 700, S);
        var set = LabelSet.Read(File.ReadAllText(Path.Combine(folder, LabelSet.FileName)));
        Assert.True(set.Synthetic);
        Assert.True(set is { Plans.Count: 12, Commands.Count: >= 60, Briefs.Count: >= 10, Questions.Count: >= 10, Needs.Count: >= 5 });
        var project = VisitFile.Load(Path.Combine(folder, set.Project)).State;
        var scores = await Quality.Run(set with { Plans = [.. set.Plans.Take(2)] }, project, new Assistant(null), null, CatalogSeed.TestModels, p => PlanSource.Load(File.ReadAllBytes(Path.Combine(folder, p.File)), p.Format, 0), _ => []);
        foreach (var task in new[] { "Команды в чате", "Разбор задания", "Предложение оборудования", "Объяснение расчётов", "Черновая 3D-модель", "План: чтение размеров" })
            Assert.Contains(scores, x => x.Task == task && x.Expected > 0 && x.Right + x.Missed == x.Expected && x.Seconds.Count == x.Examples);
        var report = Quality.Report(set, scores, "проверка", null, null);
        Assert.Contains("искусственный", report);
        Assert.Contains("Пороги приёмки Р14 не заданы", report);
    }

    [Fact]
    public void Wav_is_read_as_16_khz_mono()
    {
        static byte[] Make(int rate, int channels, int n)
        {
            using var m = new MemoryStream();
            using var w = new BinaryWriter(m);
            w.Write("RIFF"u8); w.Write(36 + n * channels * 2); w.Write("WAVEfmt "u8); w.Write(16); w.Write((short)1); w.Write((short)channels); w.Write(rate); w.Write(rate * channels * 2); w.Write((short)(channels * 2)); w.Write((short)16);
            w.Write("data"u8); w.Write(n * channels * 2);
            for (int i = 0; i < n; i++) for (int c = 0; c < channels; c++) w.Write((short)(10000 * Math.Sin(2 * Math.PI * 440 * i / rate)));
            return m.ToArray();
        }
        foreach (var (rate, channels) in new[] { (16000, 1), (44100, 2), (48000, 1), (8000, 1) })
        {
            var x = Wav.Read(Make(rate, channels, rate));
            Assert.InRange(x.Length, 15990, 16010);
            // 440 переходов через ноль снизу вверх за секунду.
            Assert.InRange(Enumerable.Range(1, x.Length - 1).Count(i => x[i - 1] < 0 && x[i] >= 0), 437, 443);
            Assert.InRange(x.Max(), (short)8500, (short)10100);
        }
        Assert.Throws<DomainException>(() => Wav.Read([1, 2, 3]));
    }
}
