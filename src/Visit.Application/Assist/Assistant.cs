using System.Text;
using System.Text.Json;
using Visit.Core;

namespace Visit.Application.Assist;

/// <summary>Понятая команда и то, как её прочитала модель.</summary>
/// <param name="Reading">Команда в форме, которую понимает программа; null — разобрано без модели.</param>
/// <param name="Trouble">Сбой модели: команда разобрана только правилами.</param>
public sealed record Understood(Command Command, string? Reading = null, string? Trouble = null);

/// <summary>Ответ на вопрос. Факты считает ядро, пояснение пишет модель.</summary>
/// <param name="Unsupported">Числа пояснения, которых нет в фактах.</param>
public sealed record Answer(Explanation? Facts, string? Note, IReadOnlyList<string> Unsupported, string? Trouble = null);

/// <summary>
/// Соединяет разбор по правилам и локальную модель. Модель только переводит свободный текст в известную команду,
/// читает надписи и пересказывает факты. Чисел проекта она не вычисляет, а правок сама не делает.
/// </summary>
public sealed class Assistant(ILocalModel? model)
{
    public ILocalModel? Model => model;

    // ---------- Команды ----------

    private const string CommandSchema = """{"type":"object","properties":{"command":{"type":"string"},"unclear":{"type":"boolean"}},"required":["command","unclear"],"additionalProperties":false}""";

    private const string CommandGuide = """
        Ты переводишь просьбу инженера в одну команду программы проектирования. Верни JSON: command — команда, unclear — true, если просьба неясна или таких команд нет.
        Команды пишутся так, с настоящими номерами, числами и названиями из просьбы:
        покажи 2 этаж; открой план; открой модель; покажи здание целиком в модели; вид с камеры 5; выдели шкаф 1; проверь проект
        поставь 2 розетки в кабинет 101; удали розетку 7; перенеси шкаф 1 на 0.5 метра влево; поверни камеру 5 на 30 градусов; поверни камеру 5 до 90 градусов
        наклон камеры 5 20 градусов; высота камеры 5 2.5 метра; подними камеру 5 на 0.3 метра; опусти камеру 5 на 0.3 метра; переименуй камеру 5 в «Вход»
        архив 45 дней; запас 12 процентов; отмени; повтори
        сколько кабеля; почему такая длина у линии 7; хватает ли PoE; на сколько дней хватит архива; какая стоимость; какая площадь кабинет 101; что не так в проекте; сколько камер; есть ли слепые зоны
        Примеры:
        «шкаф номер два чуть левее, на полметра» → {"command":"перенеси шкаф 2 на 0.5 метра влево","unclear":false}
        «седьмую розетку убирай, не нужна» → {"command":"удали розетку 7","unclear":false}
        «пятую бы пониже, до двух метров от пола» → {"command":"высота камеры 5 2 метра","unclear":false}
        «сделай красиво» → {"command":"","unclear":true}
        Не добавляй чисел и названий, которых нет в просьбе. Не выбирай устройство за инженера. Если действий несколько, верни unclear.
        """;

    /// <summary>Вид устройства, который модель подставила сама: «четвёртую чуть правее» может относиться и к камере, и к розетке.</summary>
    private static Command.Clarify? Guessed(string read, IReadOnlyList<string> asked, ProjectState s, Guid? selected)
    {
        static IEnumerable<(int At, DeviceType Type, int Used)> Kinds(IReadOnlyList<string> w) =>
            Enumerable.Range(0, w.Count).Select(i => (i, Words.Device(w, i))).Where(x => x.Item2 is not null).Select(x => (x.i, x.Item2!.Value.Type, x.Item2.Value.Used));
        var words = Words.Split(read);
        var known = Kinds(asked).Select(k => k.Type).ToHashSet();
        var (at, type, used) = Kinds(words).FirstOrDefault(k => !known.Contains(k.Type), (-1, default, 0));
        if (at < 0 || s.Devices.Values.Any(d => d.Type == type && Words.Mentions(asked, d.Name))) return null;
        if (selected is { } id && s.Devices.TryGetValue(id, out var sel) && sel.Type == type) return null;
        int next = at + used;
        double? number = next < words.Count ? Words.Number(words[next]) : null;
        List<string> options = number is null ? [] : [.. s.Devices.Values.Where(d => Words.Split(d.Name) is [.., var last] && Words.Number(last) == number).OrderBy(d => d.Type).Take(8)
            .Select(d => string.Join(' ', words.Take(at).Append(d.Name).Concat(words.Skip(next + 1)).Select(x => x.Replace('.', ','))))];
        return new("В просьбе не назван вид устройства. Уточните, о чём речь.", options.Count > 0 ? options : [read]);
    }

    public async Task<Understood> Understand(string text, ProjectState s, Guid floor, Guid? selected, IReadOnlyCollection<EquipmentModel> models, CancellationToken stop = default)
    {
        var rules = CommandParser.Parse(text, s, floor, selected, models);
        if (rules is not Command.Unknown || model is null) return new(rules);
        var names = new StringBuilder();
        names.AppendLine($"Этажи: {string.Join(", ", s.Floors.Values.OrderBy(f => f.Order).Select(f => f.Name))}.");
        var rooms = s.PlanObjects.Values.Where(o => o.Kind is PlanObjectKind.Room or PlanObjectKind.Zone && o.FloorId == floor).Select(o => o.Name).Distinct().Take(40).ToList();
        if (rooms.Count > 0) names.AppendLine($"Помещения: {string.Join(", ", rooms)}.");
        names.AppendLine($"Устройства: {string.Join(", ", s.Devices.Values.Where(d => d.FloorId == floor).OrderBy(d => d.Type).ThenBy(d => d.Number).Take(60).Select(d => d.Name))}.");
        if (selected is { } id && s.Devices.TryGetValue(id, out var sel)) names.AppendLine($"Выделено: {sel.Name}.");
        try
        {
            using var json = Json(await model.Ask(new(CommandGuide, $"{names}Просьба: {text}") { Schema = CommandSchema, MaxTokens = 120 }, stop));
            string read = Text(json, "command");
            if (json.RootElement.TryGetProperty("unclear", out var u) && u.ValueKind == JsonValueKind.True || read.Length == 0) return new(rules);
            // Число или название, которого не было в просьбе, — догадка модели. Такую команду показываем для правки, но не выполняем.
            var asked = Words.Split(text);
            // «На метр», «на неделю»: число не названо, но следует из слова.
            double? Meant(string word) => Words.Number(word) ?? (word is "метр" or "градус" or "день" or "сутки" ? 1 : word.StartsWith("недел") ? 7 : word.StartsWith("месяц") ? 30 : word.StartsWith("полметра") ? 0.5 : null);
            var added = Words.Split(read).Where(w => Words.Number(w) is { } n && !asked.Any(a => Meant(a) == n)).ToList();
            if (added.Count > 0) return new(new Command.Clarify($"Модель добавила число, которого не было в просьбе: {string.Join(", ", added)}. Проверьте команду.", [read]), read);
            if (Guessed(read, asked, s, selected) is { } doubt) return new(doubt, read);
            var command = CommandParser.Parse(read, s, floor, selected, models);
            return command switch
            {
                Command.Unknown => new(rules),
                Command.Propose p => new(p with { Set = p.Set with { Items = [.. p.Set.Items.Select(i => i with { Origin = Origin.Model })] } }, read),
                _ => new(command, read),
            };
        }
        catch (ModelException e) { return new(rules, null, e.Message); }
    }

    // ---------- Вопросы ----------

    private const string AnswerGuide = """
        Ты помощник инженера по видеонаблюдению и слаботочным сетям. Отвечай по-русски, коротко, до пяти предложений, без разметки.
        Используй только факты из сообщения. Не вычисляй новых чисел и не придумывай данных. Если фактов не хватает, так и скажи.
        """;

    /// <summary>Пояснение вопроса. Без модели остаются факты ядра.</summary>
    public async Task<Answer> Reply(string text, Command command, ProjectState s, ProjectResult r, IReadOnlyList<ModelTurn> history, CancellationToken stop = default)
    {
        var facts = command is Command.Explain e ? Explainer.Explain(s, r, e.Topic, e.Id) : null;
        if (model is null) return new(facts, null, []);
        // Вопрос без известной темы получает краткую сводку по всему проекту.
        var known = facts?.Text ?? string.Join("\n", new[] { Topic.Overview, Topic.Cable, Topic.Poe, Topic.Archive, Topic.Checks }.Select(t => Explainer.Explain(s, r, t).Text));
        if (known.Length > 6000) known = known[..6000];
        try
        {
            var note = (await model.Ask(new(AnswerGuide, $"Факты из расчёта:\n{known}\n\nВопрос: {text}") { History = history, MaxTokens = 350 }, stop)).Trim();
            return new(facts, note.Length > 0 ? note : null, Explainer.Unsupported(note, known, text));
        }
        catch (ModelException x) { return new(facts, null, [], x.Message); }
    }

    // ---------- Задание ----------

    private static readonly DeviceType[] Placed = [DeviceType.Camera, DeviceType.AccessPoint, DeviceType.Socket, DeviceType.Cabinet, DeviceType.Switch, DeviceType.Recorder, DeviceType.Ups, DeviceType.Server, DeviceType.Reader, DeviceType.DoorPhone,
        DeviceType.FireDetector, DeviceType.MotionDetector, DeviceType.Speaker, DeviceType.Phone];

    private static readonly string BriefSchema = """
        {"type":"object","properties":{"items":{"type":"array","items":{"type":"object","properties":{"device":{"enum":[@]},"count":{"type":"integer"},"place":{"type":"string"},"floor":{"type":"integer"}},"required":["device","count","place","floor"],"additionalProperties":false}},"archiveDays":{"type":"number"},"slackPercent":{"type":"number"}},"required":["items","archiveDays","slackPercent"],"additionalProperties":false}
        """.Replace("@", string.Join(",", Placed.Select(t => $"\"{t}\"")));

    private static readonly string BriefGuide = $"""
        Ты разбираешь фразу из технического задания на слаботочные системы. Верни JSON.
        items — устройства: device — вид, count — количество в каждом месте, place — помещение словами задания в именительном падеже или пустая строка, floor — номер этажа или 0, если не указан.
        archiveDays — срок архива в днях или 0. slackPercent — запас кабеля в процентах или 0.
        Виды: {string.Join(", ", Placed.Select(t => $"{t} — {EquipmentEditor.TypeName(t).ToLowerInvariant()}"))}.
        Не добавляй того, чего нет во фразе. Если количества нет, ставь count 1.
        """;

    /// <summary>Разбирает задание правилами, а непонятые фразы отдаёт модели.</summary>
    public async Task<(ProjectBrief Brief, Origin Origin, string? Trouble)> ReadBrief(string text, CancellationToken stop = default)
    {
        var rules = BriefParser.Parse(text);
        var hard = rules.Unclear.Where(u => !u.StartsWith("Не учтено")).ToList();
        if (model is null || hard.Count == 0) return (rules, Origin.Rules, null);
        var items = rules.Items.ToList();
        var left = rules.Unclear.Except(hard).ToList();
        double? days = rules.ArchiveDays, slack = rules.SlackPercent;
        foreach (var phrase in hard)
        {
            string source = phrase.Split(": названо мест")[0].Split(BriefParser.Doubt)[0];
            try
            {
                using var json = Json(await model.Ask(new(BriefGuide, source) { Schema = BriefSchema, MaxTokens = 500 }, stop));
                var numbers = Words.Split(source).Select(Words.Number).ToHashSet();
                var said = Words.Split(source);
                var kinds = Enumerable.Range(0, said.Count).Select(i => Words.Device(said, i)?.Type).Where(x => x is not null).ToHashSet();
                int found = 0;
                foreach (var i in json.RootElement.GetProperty("items").EnumerateArray())
                {
                    if (!Enum.TryParse<DeviceType>(i.GetProperty("device").GetString(), out var type) || !Placed.Contains(type)) continue;
                    int count = i.GetProperty("count").GetInt32(), floor = i.GetProperty("floor").GetInt32();
                    // Количество больше одного обязано быть в тексте.
                    if (count is < 1 or > 500 || count > 1 && !numbers.Contains(count)) { left.Add($"{source}: модель назвала количество {count}, которого нет в тексте."); found++; continue; }
                    // «Серверную — одной» модель читает как «видеосервер». Вида оборудования, которого нет во фразе, не добавляем.
                    if (kinds.Count > 0 && !kinds.Contains(type)) { left.Add($"{source}: модель назвала оборудование, которого нет в тексте: {EquipmentEditor.TypeName(type).ToLowerInvariant()}."); found++; continue; }
                    items.Add(new(type, count, i.GetProperty("place").GetString()?.Trim() ?? "", floor > 0 && numbers.Contains(floor) ? floor : null, source));
                    found++;
                }
                double d = json.RootElement.GetProperty("archiveDays").GetDouble(), p = json.RootElement.GetProperty("slackPercent").GetDouble();
                if (d > 0 && days is null) { days = d; found++; }
                if (p > 0 && slack is null) { slack = p; found++; }
                if (found == 0) left.Add(phrase);
            }
            catch (ModelException e) { return (rules, Origin.Rules, e.Message); }
            catch (Exception e) when (e is KeyNotFoundException or InvalidOperationException or FormatException) { left.Add(phrase); }
        }
        return (new(items, days, slack, left), Origin.Model, null);
    }

    // ---------- Надписи плана ----------

    private const string ReadSchema = """{"type":"object","properties":{"text":{"type":"string"}},"required":["text"],"additionalProperties":false}""";
    private const string DimensionGuide = "На изображении фрагмент чертежа с размерной линией. Прочитай число размера точно, как написано, вместе с единицей, если она есть. Верни JSON с полем text. Если числа нет или оно неразборчиво, верни пустую строку.";
    private const string RoomGuide = "На изображении помещение с плана здания. Прочитай надпись внутри: название или номер помещения и площадь, если она есть. Верни JSON с полем text. Если надписи нет или она неразборчива, верни пустую строку.";

    /// <summary>Читает моделью надписи у размерных линий и в помещениях, которых нет в файле плана.</summary>
    public async Task<(IReadOnlyList<TextMark> Texts, string? Trouble)> ReadLabels(GrayImage image, PlanDraft draft, IProgress<string>? progress = null, CancellationToken stop = default)
    {
        var found = new List<TextMark>();
        if (model is null) return (found, null);
        // Начинаем с длинных размеров: они точнее задают масштаб.
        var dims = draft.Dimensions.Where(d => d.Meters is null).OrderByDescending(d => d.Length).Take(12).ToList();
        var rooms = draft.Rooms.Where(r => r.Name.Length == 0).Take(40).ToList();
        int n = 0, all = dims.Count + rooms.Count;
        try
        {
            foreach (var d in dims)
            {
                progress?.Report($"Чтение надписей: {++n} из {all}");
                var a = d.TextArea;
                var text = await Read(Crops.Cut(image, a.X, a.Y, a.W, a.H, d.Vertical), DimensionGuide);
                if (PlanReader.ParseMeters(text) is null) continue;
                // Надпись ставится к середине размерной линии, где её и ищет разбор.
                var c = new Point2((d.A.X + d.B.X) / 2, (d.A.Y + d.B.Y) / 2);
                found.Add(d.Vertical ? new(text, c.X - 8, c.Y - 1, 6, 2) : new(text, c.X - 1, c.Y - 8, 2, 6));
            }
            foreach (var r in rooms)
            {
                progress?.Report($"Чтение надписей: {++n} из {all}");
                int x0 = (int)r.Points.Min(p => p.X), y0 = (int)r.Points.Min(p => p.Y), x1 = (int)r.Points.Max(p => p.X), y1 = (int)r.Points.Max(p => p.Y);
                var text = Words.Cyrillic(await Read(Crops.Shrink(Crops.Cut(image, x0, y0, x1 - x0, y1 - y0, false, Math.Min(500, (y1 - y0) * 2)), 900), RoomGuide));
                if (text.Length is 0 or > 80) continue;
                var c = CommandParser.Center(r.Points);
                found.Add(new(text, c.X - 1, c.Y - 1, 2, 2));
            }
        }
        catch (ModelException e) { return (found, e.Message); }
        return (found, null);

        async Task<string> Read(GrayImage crop, string guide)
        {
            using var json = Json(await model.Ask(new(guide, "Прочитай надпись.") { Png = Crops.Png(crop), Schema = ReadSchema, MaxTokens = 60 }, stop));
            return Text(json, "text").Replace('\n', ' ');
        }
    }

    // ---------- Ответ модели ----------

    private static JsonDocument Json(string text)
    {
        // Модель может обернуть JSON пояснением или разметкой.
        int a = text.IndexOf('{'), b = text.LastIndexOf('}');
        try { return JsonDocument.Parse(a >= 0 && b > a ? text[a..(b + 1)] : text); }
        catch (JsonException e) { throw new ModelException("Модель вернула неразборчивый ответ. Повторите или введите команду точнее.", e); }
    }

    private static string Text(JsonDocument json, string name) => json.RootElement.ValueKind == JsonValueKind.Object && json.RootElement.TryGetProperty(name, out var v) ? v.ValueKind == JsonValueKind.String ? v.GetString()!.Trim() : v.ValueKind == JsonValueKind.Number ? v.GetRawText() : "" : "";

}
