using System.Collections.Immutable;
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;
using Visit.Core;

namespace Visit.Application.Assist;

// Координаты разметки — метры от левого верхнего угла страницы или изображения.
public sealed record WallLabel(double X0, double Y0, double X1, double Y1);
public sealed record OpeningLabel(PlanObjectKind Kind, double X, double Y, double Width);
/// <param name="X">Любая точка внутри помещения.</param>
public sealed record RoomLabel(string Name, double X, double Y, double Area);
public sealed record SizeLabel(double X0, double Y0, double X1, double Y1, double Meters);

/// <param name="Kind">Вид плана для отчёта: «PDF с текстом», «скан» и другие.</param>
/// <param name="MetersWide">Ширина всей страницы или изображения в метрах.</param>
public sealed record PlanLabel(string File, PlanKind Format, string Kind, double MetersWide, IReadOnlyList<WallLabel> Walls, IReadOnlyList<OpeningLabel> Openings, IReadOnlyList<RoomLabel> Rooms, IReadOnlyList<SizeLabel> Sizes);
/// <param name="Expect">Ожидаемый результат в виде <see cref="Quality.Signature"/>.</param>
public sealed record PhraseLabel(string Text, string Expect);
public sealed record BriefLine(DeviceType Type, int Count, string Place, int? Floor);
public sealed record BriefLabel(string Text, IReadOnlyList<BriefLine> Items, double? ArchiveDays, double? SlackPercent);
/// <param name="Facts">Числа и слова, которые обязаны быть в ответе.</param>
public sealed record QuestionLabel(string Text, Topic Topic, IReadOnlyList<string> Facts);
/// <param name="Devices">Модели из тестового каталога и их количество.</param>
public sealed record NeedLabel(string Name, IReadOnlyDictionary<string, int> Devices, IReadOnlyList<string> Expect);
/// <param name="File">Запись WAV, 16 кГц, моно.</param>
public sealed record VoiceLabel(string File, string Text, string Expect);

/// <summary>Размеченный набор: примеры и правильные ответы. Хранится в папке рядом с файлами примеров.</summary>
/// <param name="Synthetic">Примеры созданы программой, а не взяты из реальной работы.</param>
/// <param name="Project">Файл проекта, к которому относятся команды и вопросы.</param>
public sealed record LabelSet(string Name, bool Synthetic, string Note, string Project)
{
    public const string FileName = "набор.json";
    public IReadOnlyList<PlanLabel> Plans { get; init; } = [];
    public IReadOnlyList<PhraseLabel> Commands { get; init; } = [];
    public IReadOnlyList<BriefLabel> Briefs { get; init; } = [];
    public IReadOnlyList<QuestionLabel> Questions { get; init; } = [];
    public IReadOnlyList<NeedLabel> Needs { get; init; } = [];
    public IReadOnlyList<VoiceLabel> Voices { get; init; } = [];

    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() }, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };
    public string ToJson() => JsonSerializer.Serialize(this, Options);
    public static LabelSet Read(string json)
    {
        try { return JsonSerializer.Deserialize<LabelSet>(json, Options) ?? throw new DomainException("Файл набора пуст."); }
        catch (JsonException e) { throw new DomainException($"Файл набора не прочитан: {e.Message}"); }
    }
}

/// <summary>Результат по одному виду задач.</summary>
/// <param name="Right">Верно. <paramref name="Missed"/> — пропущено или не понято. <paramref name="False"/> — предложено лишнее или неверное.</param>
/// <param name="Examples">Примеров: планов, фраз, записей.</param>
/// <param name="Expected">Проверяемых ответов в них: стен, размеров, строк.</param>
public sealed record TaskScore(string Task, int Examples, int Expected, int Right, int Missed, int False, IReadOnlyList<double> Seconds, IReadOnlyList<string> Errors)
{
    /// <summary>Доля найденного верно от ожидаемого.</summary>
    public double? Recall => Expected > 0 ? 100.0 * Right / Expected : null;
    /// <summary>Доля верного среди предложенного.</summary>
    public double? Precision => Right + False > 0 ? 100.0 * Right / (Right + False) : null;
    public double? Median => Seconds.Count == 0 ? null : Seconds.Order().ElementAt(Seconds.Count / 2);
    public double? Longest => Seconds.Count == 0 ? null : Seconds.Max();
}

/// <summary>Речь в текст на этом компьютере. На входе — 16 кГц, моно, 16 бит.</summary>
public interface ISpeech : IDisposable
{
    string Name { get; }
    Task<string> Recognize(ReadOnlyMemory<short> samples, CancellationToken stop);
}

/// <summary>Измеряет качество помощника на размеченном наборе. Каждый вид задач считается отдельно.</summary>
public static class Quality
{
    private sealed class Tally(string task)
    {
        public int Examples, Expected, Right, Missed, False;
        public readonly List<double> Seconds = [];
        public readonly List<string> Errors = [];
        public TaskScore Done() => new(task, Examples, Expected, Right, Missed, False, [.. Seconds], [.. Errors]);
    }

    /// <summary>Однозначная запись результата команды для сравнения с разметкой.</summary>
    public static string Signature(Command c, ProjectState s) => c switch
    {
        Command.Propose p when p.Set.Items.Length > 1 => $"изменить: {string.Join("; ", p.Set.Items.GroupBy(i => Short(i, s)).Select(g => g.Count() > 1 ? $"{g.Key} × {g.Count()}" : g.Key))}",
        Command.Propose p => $"изменить: {Short(p.Set.Items[0], s)}",
        Command.Show { What: ShowWhat.Floor } x => $"показать: этаж {s.Floors[x.Id].Name}",
        Command.Show { What: ShowWhat.Camera } x => $"показать: вид {s.Devices[x.Id].Name}",
        Command.Show { What: ShowWhat.Select } x => $"показать: {s.Devices[x.Id].Name}",
        Command.Show x => $"показать: {x.What}",
        Command.History x => x.Undo ? "отменить" : "повторить",
        Command.Explain x => $"вопрос: {x.Topic}{(s.Lines.TryGetValue(x.Id, out var l) ? $" {l.Name}" : s.PlanObjects.TryGetValue(x.Id, out var o) ? $" {o.Name}" : "")}",
        Command.Clarify => "уточнить",
        _ => "не понято",
    };

    private static string Short(Suggestion i, ProjectState s) => i is DeviceSuggestion d
        ? $"{EquipmentEditor.TypeName(d.Type)} в {(d.CabinetId is { } c && s.Devices.TryGetValue(c, out var home) ? home.Name : s.PlanObjects.Values.Where(o => o.Kind is PlanObjectKind.Room or PlanObjectKind.Zone && o.FloorId == d.FloorId && Shapes.Contains(Outline(o), d.At)).Select(o => o.Name).Order(StringComparer.Ordinal).FirstOrDefault() ?? "—")}"
        : i.Title;

    private static IReadOnlyList<Point2> Outline(PlanObject o) => o.Points.Length == 2 ? [o.Points[0], new(o.Points[1].X, o.Points[0].Y), o.Points[1], new(o.Points[0].X, o.Points[1].Y)] : o.Points;

    /// <param name="plan">Загружает изображение плана и надписи из файла набора.</param>
    /// <param name="voice">Загружает запись голоса.</param>
    public static async Task<IReadOnlyList<TaskScore>> Run(LabelSet set, ProjectState project, Assistant assistant, ISpeech? speech, IReadOnlyCollection<EquipmentModel> models,
        Func<PlanLabel, (GrayImage Image, IReadOnlyList<TextMark> Texts)> plan, Func<VoiceLabel, short[]> voice, IProgress<string>? progress = null, CancellationToken stop = default)
    {
        var scores = new List<TaskScore>();
        if (set.Plans.Count > 0) scores.AddRange(await Plans(set.Plans, assistant, plan, progress, stop));
        var floor = project.Floors.Values.MinBy(f => f.Order)!.Id;
        var result = Calculator.Calculate(project);

        if (set.Commands.Count > 0)
        {
            var t = new Tally("Команды в чате");
            foreach (var p in set.Commands)
            {
                progress?.Report($"Команды: {t.Examples + 1} из {set.Commands.Count}");
                var time = Stopwatch.StartNew();
                var u = await assistant.Understand(p.Text, project, floor, null, models, stop);
                t.Seconds.Add(time.Elapsed.TotalSeconds);
                Mark(t, p.Text, p.Expect, Signature(u.Command, project));
            }
            scores.Add(t.Done());
        }
        if (set.Briefs.Count > 0)
        {
            var t = new Tally("Разбор задания");
            foreach (var b in set.Briefs)
            {
                progress?.Report($"Задания: {t.Examples + 1} из {set.Briefs.Count}");
                var time = Stopwatch.StartNew();
                var (read, _, _) = await assistant.ReadBrief(b.Text, stop);
                t.Seconds.Add(time.Elapsed.TotalSeconds);
                t.Examples++;
                static string Line(DeviceType type, int count, string place, int? at) => $"{type} × {count} | {place} | {at}";
                var want = b.Items.Select(i => Line(i.Type, i.Count, i.Place, i.Floor)).ToList();
                // Окончания в названии места не важны: «в торговом зале» — это «торговый зал».
                var got = read.Items.Select(i => Line(i.Type, i.Count, b.Items.FirstOrDefault(x => x.Place == i.Place || Words.Mentions(Words.Split(i.Place), x.Place))?.Place ?? i.Place, i.Floor)).ToList();
                if (b.ArchiveDays is { } d) want.Add($"архив {d}");
                if (read.ArchiveDays is { } d1) got.Add($"архив {d1}");
                if (b.SlackPercent is { } q) want.Add($"запас {q}");
                if (read.SlackPercent is { } q1) got.Add($"запас {q1}");
                t.Expected += want.Count;
                foreach (var x in want) if (got.Remove(x)) t.Right++; else { t.Missed++; t.Errors.Add($"«{b.Text}»: нет строки «{x}»"); }
                foreach (var x in got) { t.False++; t.Errors.Add($"«{b.Text}»: лишняя строка «{x}»"); }
            }
            scores.Add(t.Done());
        }
        if (set.Questions.Count > 0)
        {
            var t = new Tally("Объяснение расчётов");
            foreach (var q in set.Questions)
            {
                progress?.Report($"Вопросы: {t.Examples + 1} из {set.Questions.Count}");
                var time = Stopwatch.StartNew();
                var u = await assistant.Understand(q.Text, project, floor, null, models, stop);
                var a = await assistant.Reply(q.Text, u.Command, project, result, [], stop);
                t.Seconds.Add(time.Elapsed.TotalSeconds);
                t.Examples++;
                t.Expected++;
                string text = $"{a.Facts?.Text}\n{a.Note}";
                var lost = q.Facts.Where(f => !text.Contains(f, StringComparison.OrdinalIgnoreCase)).ToList();
                bool topic = u.Command is Command.Explain e && e.Topic == q.Topic;
                if (a.Unsupported.Count > 0) { t.False++; t.Errors.Add($"«{q.Text}»: числа не из расчёта: {string.Join(", ", a.Unsupported)}"); }
                else if (lost.Count == 0 && (topic || a.Note is not null)) t.Right++;
                else { t.Missed++; t.Errors.Add($"«{q.Text}»: {(topic ? "" : "тема не определена; ")}нет: {string.Join(", ", lost)}"); }
            }
            scores.Add(t.Done());
        }
        if (set.Needs.Count > 0)
        {
            var t = new Tally("Предложение оборудования");
            foreach (var n in set.Needs)
            {
                var time = Stopwatch.StartNew();
                var got = Advisor.Suggest(Loaded(n, models), models).Items.OfType<DeviceSuggestion>().GroupBy(i => i.Model!.Name).Select(g => $"{g.Key} × {g.Count()}").ToList();
                t.Seconds.Add(time.Elapsed.TotalSeconds);
                t.Examples++;
                t.Expected += n.Expect.Count;
                foreach (var x in n.Expect) if (got.Remove(x)) t.Right++; else { t.Missed++; t.Errors.Add($"{n.Name}: нет «{x}»"); }
                foreach (var x in got) { t.False++; t.Errors.Add($"{n.Name}: лишнее «{x}»"); }
            }
            scores.Add(t.Done());
        }
        if (set.Voices.Count > 0 && speech is not null)
        {
            Tally words = new("Голос: слова"), commands = new("Голос: команды целиком");
            foreach (var v in set.Voices)
            {
                progress?.Report($"Голос: {words.Examples + 1} из {set.Voices.Count}");
                var samples = voice(v);
                var time = Stopwatch.StartNew();
                var text = await speech.Recognize(samples, stop);
                double spent = time.Elapsed.TotalSeconds;
                words.Seconds.Add(spent);
                words.Examples++;
                IReadOnlyList<string> want = Words.Split(v.Text), got = Words.Split(text);
                var (right, missed, extra) = Align(want, got);
                words.Expected += want.Count; words.Right += right; words.Missed += missed; words.False += extra;
                if (right < want.Count || extra > 0) words.Errors.Add($"«{v.Text}» → «{text}»");
                var u = await assistant.Understand(text, project, floor, null, models, stop);
                commands.Seconds.Add(time.Elapsed.TotalSeconds);
                Mark(commands, $"{v.Text}» → «{text}", v.Expect, Signature(u.Command, project));
            }
            scores.Add(words.Done());
            scores.Add(commands.Done());
        }
        return scores;
    }

    // Уточняющий вопрос вместо действия — пропуск; другое действие — ложный ответ.
    private static void Mark(Tally t, string text, string want, string got)
    {
        t.Examples++;
        t.Expected++;
        if (want == got) { t.Right++; return; }
        if (got is "уточнить" or "не понято") t.Missed++; else t.False++;
        t.Errors.Add($"«{text}»: ожидалось «{want}», получено «{got}»");
    }

    /// <summary>Сопоставление слов: верные, пропущенные или заменённые и лишние.</summary>
    public static (int Right, int Missed, int Extra) Align(IReadOnlyList<string> want, IReadOnlyList<string> got)
    {
        var d = new int[want.Count + 1, got.Count + 1];
        for (int i = 1; i <= want.Count; i++) for (int j = 1; j <= got.Count; j++) d[i, j] = want[i - 1] == got[j - 1] ? d[i - 1, j - 1] + 1 : Math.Max(d[i - 1, j], d[i, j - 1]);
        int right = d[want.Count, got.Count];
        return (right, want.Count - right, got.Count - right);
    }

    private static ProjectState Loaded(NeedLabel n, IReadOnlyCollection<EquipmentModel> models)
    {
        var s = ProjectState.CreateNew("Набор");
        var floor = s.Floors.Keys.First();
        (s, _) = ProjectCommands.AddDevice(s, DeviceType.Cabinet, floor, new(1, 1), 1.5);
        int k = 0;
        foreach (var (name, count) in n.Devices)
        {
            var m = models.FirstOrDefault(m => m.Name == name) ?? throw new DomainException($"В каталоге нет модели «{name}».");
            for (int i = 0; i < count; i++) { (s, var id) = ProjectCommands.AddDevice(s, m.Type, floor, new(3 + k++, 5), 3); s = EquipmentEditor.SetModel(s, id, m); }
        }
        return s;
    }

    // ---------- Планы ----------

    private static async Task<IEnumerable<TaskScore>> Plans(IReadOnlyList<PlanLabel> plans, Assistant assistant, Func<PlanLabel, (GrayImage, IReadOnlyList<TextMark>)> load, IProgress<string>? progress, CancellationToken stop)
    {
        Tally walls = new("План: стены"), openings = new("План: двери и окна"), rooms = new("План: помещения"), names = new("План: названия помещений"), lines = new("План: размерные линии"), sizes = new("План: чтение размеров"), scene = new("Черновая 3D-модель");
        var byKind = new Dictionary<string, Tally>();
        foreach (var p in plans)
        {
            progress?.Report($"Планы: {walls.Examples + 1} из {plans.Count}");
            var (image, texts) = load(p);
            var time = Stopwatch.StartNew();
            var draft = PlanReader.Read(image, texts, null, stop);
            if (assistant.Model is not null && (draft.Dimensions.Any(d => d.Meters is null) || draft.Rooms.Any(r => r.Name.Length == 0)))
            {
                var (more, _) = await assistant.ReadLabels(image, draft, progress, stop);
                if (more.Count > 0) draft = PlanReader.Read(image, [.. texts, .. more], null, stop);
            }
            // Геометрия оценивается отдельно от чтения: без масштаба план распознаётся ещё раз с подтверждённым размером, как это делает инженер.
            double k = p.MetersWide / image.Width;
            var measured = draft.MetersPerPixel is { } m && Math.Abs(m / k - 1) < 0.02 ? draft : PlanReader.Read(image, texts, k, stop);
            double spent = time.Elapsed.TotalSeconds;
            var kind = byKind.TryGetValue(p.Kind, out var known) ? known : byKind[p.Kind] = new($"— {p.Kind}: стены, проёмы и помещения");
            foreach (var t in new[] { walls, openings, rooms, names, lines, sizes, scene, kind }) { t.Examples++; t.Seconds.Add(spent); }

            Count(p.Walls.Count, p.Walls.Count(w => Cover(w, measured.Walls, k) >= 0.8), measured.Walls.Count(w => Cover(new(w.A.X * k, w.A.Y * k, w.B.X * k, w.B.Y * k), p.Walls) < 0.5), walls, "стены");
            var free = measured.Openings.ToList();
            int hit = 0;
            foreach (var o in p.Openings)
            {
                int at = free.FindIndex(f => f.Kind == o.Kind && new Point2((f.A.X + f.B.X) / 2 * k, (f.A.Y + f.B.Y) / 2 * k).DistanceTo(new(o.X, o.Y)) < 0.4 && Math.Abs(f.A.DistanceTo(f.B) * k - o.Width) < 0.3 * o.Width);
                if (at >= 0) { hit++; free.RemoveAt(at); }
            }
            Count(p.Openings.Count, hit, free.Count, openings, "двери и окна");
            int area = 0, name = 0;
            foreach (var r in p.Rooms)
            {
                var f = measured.Rooms.FirstOrDefault(x => Shapes.Contains(x.Points, new(r.X / k, r.Y / k)));
                if (f is not null && Math.Abs(Shapes.Area(f.Points) * k * k - r.Area) <= 0.1 * r.Area) area++;
                var read = draft.Rooms.FirstOrDefault(x => Shapes.Contains(x.Points, new(r.X / k, r.Y / k)))?.Name;
                if (string.Equals(read, r.Name, StringComparison.OrdinalIgnoreCase)) name++; else if (!string.IsNullOrEmpty(read)) { names.False++; names.Errors.Add($"{p.File}: «{r.Name}» прочитано как «{read}»"); }
            }
            Count(p.Rooms.Count, area, measured.Rooms.Count - area, rooms, "помещения");
            names.Expected += p.Rooms.Count; names.Right += name; names.Missed += p.Rooms.Count - name;
            bool Same(ReadDimension d, SizeLabel z) => new Point2(z.X0 / k, z.Y0 / k) is var a && new Point2(z.X1 / k, z.Y1 / k) is var b && Math.Min(Math.Max(d.A.DistanceTo(a), d.B.DistanceTo(b)), Math.Max(d.A.DistanceTo(b), d.B.DistanceTo(a))) * k < 0.2;
            int line = p.Sizes.Count(z => draft.Dimensions.Any(d => Same(d, z)));
            Count(p.Sizes.Count, line, draft.Dimensions.Count(d => !p.Sizes.Any(z => Same(d, z))), lines, "размерные линии");
            int value = p.Sizes.Count(z => draft.Dimensions.Any(d => Same(d, z) && d.Meters is { } v && Math.Abs(v - z.Meters) < 0.005)), wrong = draft.Dimensions.Count(d => d.Meters is { } v && p.Sizes.FirstOrDefault(z => Same(d, z)) is var z && (z is null || Math.Abs(v - z.Meters) >= 0.005));
            Count(p.Sizes.Count, value, wrong, sizes, "чтение размеров");

            // Модель собирается теми же предложениями, что увидит инженер, и сверяется с разметкой в метрах.
            var (built, floor) = Blank(p, image);
            var (after, failed) = SuggestionSet.Apply(built, PlanReader.Suggest(built, floor, measured, 1, Origin.Rules).Items.Where(i => i is ObjectSuggestion));
            var solid = Scene3D.Build(after, new NetworkMap(after), new(floor, false, SceneDetail.Normal)).Items.Select(i => i.Id).ToHashSet();
            var stood = after.PlanObjects.Values.Where(o => solid.Contains(o.Id)).ToList();
            int total = p.Walls.Count + p.Openings.Count, ok = p.Walls.Count(w => Cover(w, [.. stood.Where(o => o.Kind == PlanObjectKind.Wall).Select(o => new WallLabel(o.Points[0].X, o.Points[0].Y, o.Points[1].X, o.Points[1].Y))]) >= 0.8)
                + p.Openings.Count(o => stood.Any(x => x.Kind == o.Kind && new Point2((x.Points[0].X + x.Points[1].X) / 2, (x.Points[0].Y + x.Points[1].Y) / 2).DistanceTo(new(o.X, o.Y)) < 0.4));
            Count(total, ok, Math.Max(0, stood.Count(o => o.Kind is PlanObjectKind.Wall or PlanObjectKind.Door or PlanObjectKind.Window) - measured.Walls.Count - hit), scene, "объекты модели");
            foreach (var (item, reason) in failed) scene.Errors.Add($"{p.File}: {item.Title}: {reason}");

            void Count(int expected, int right, int extra, Tally t, string what)
            {
                foreach (var x in t == walls || t == openings || t == rooms ? new[] { t, kind } : [t]) { x.Expected += expected; x.Right += right; x.Missed += expected - right; x.False += extra; }
                if (right < expected || extra > 0) t.Errors.Add($"{p.File}: {what}: верно {right} из {expected}, лишних {extra}");
            }
        }
        return new[] { walls, openings, rooms, names, lines, sizes, scene }.Concat(byKind.Values).Select(t => t.Done());
    }

    /// <summary>Пустой проект с планом известного масштаба.</summary>
    private static (ProjectState State, Guid Floor) Blank(PlanLabel p, GrayImage image)
    {
        var s = ProjectState.CreateNew("Набор");
        var floor = s.Floors.Keys.First();
        var file = new Attachment(Guid.NewGuid(), Path.GetFileName(p.File), "");
        s = ProjectCommands.SetPlan(s, floor, file, p.Format, 0, image.Width, image.Height);
        return (PlanGeometry.Calibrate(s, s.PlanOf(floor)!.Id, new(0, 0), new(image.Width, 0), p.MetersWide), floor);
    }

    private static double Cover(WallLabel w, IReadOnlyList<ReadWall> found, double k) => Cover(w, [.. found.Select(f => new WallLabel(f.A.X * k, f.A.Y * k, f.B.X * k, f.B.Y * k))]);
    private static double Cover(WallLabel w, IReadOnlyList<WallLabel> by)
    {
        Point2 a = new(w.X0, w.Y0), b = new(w.X1, w.Y1);
        double length = a.DistanceTo(b);
        int n = Math.Max(2, (int)(length / 0.25)), hit = 0;
        for (int i = 0; i < n; i++)
        {
            double t = (i + 0.5) / n;
            Point2 p = new(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t);
            if (by.Any(o => Math.Abs((o.X1 - o.X0) * (b.X - a.X) + (o.Y1 - o.Y0) * (b.Y - a.Y)) > 0.95 * length * new Point2(o.X0, o.Y0).DistanceTo(new(o.X1, o.Y1)) && Shapes.DistanceTo(p, new(o.X0, o.Y0), new(o.X1, o.Y1)) < 0.25)) hit++;
        }
        return (double)hit / n;
    }

    // ---------- Отчёт ----------

    public static string Report(LabelSet set, IReadOnlyList<TaskScore> scores, string environment, string? model, string? speech)
    {
        var b = new System.Text.StringBuilder();
        b.AppendLine($"Качество помощника. Набор «{set.Name}»{(set.Synthetic ? ", искусственный" : "")}.");
        if (set.Note.Length > 0) b.AppendLine(set.Note);
        b.AppendLine($"Компьютер: {environment}");
        b.AppendLine($"Модель: {model ?? "не подключена, работают правила"}. Голос: {speech ?? "не подключён"}.");
        b.AppendLine("Пороги приёмки Р14 не заданы: таблица показывает измерение, а не соответствие.");
        b.AppendLine();
        b.AppendLine($"{"Вид задачи",-52}{"прим.",7}{"ждали",7}{"верно",7}{"проп.",7}{"ложн.",7}{"найдено",10}{"точность",10}{"медиана",10}{"макс.",9}");
        foreach (var s in scores)
            b.AppendLine($"{s.Task,-52}{s.Examples,7}{s.Expected,7}{s.Right,7}{s.Missed,7}{s.False,7}{(s.Recall is { } r ? $"{r:0.0} %" : "—"),10}{(s.Precision is { } p ? $"{p:0.0} %" : "—"),10}{(s.Median is { } m ? $"{m:0.00} с" : "—"),10}{(s.Longest is { } x ? $"{x:0.00} с" : "—"),9}");
        b.AppendLine();
        b.AppendLine("Ошибки:");
        foreach (var s in scores.Where(s => s.Errors.Count > 0)) { b.AppendLine($"[{s.Task}]"); foreach (var e in s.Errors.Take(60)) b.AppendLine($"  {e}"); }
        return b.ToString();
    }
}
