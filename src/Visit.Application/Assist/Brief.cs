using System.Collections.Immutable;
using System.Text.RegularExpressions;
using Visit.Core;

namespace Visit.Application.Assist;

/// <summary>Строка задания: сколько каких устройств и где.</summary>
/// <param name="Place">Название помещения из задания; пусто — не указано.</param>
/// <param name="Floor">Номер этажа из задания; null — текущий.</param>
/// <param name="Source">Фраза, из которой строка получена.</param>
public sealed record BriefItem(DeviceType Type, int Count, string Place, int? Floor, string Source)
{
    /// <summary>Этаж взят из предыдущей фразы: помещение с таким названием на другом этаже важнее.</summary>
    public bool FloorAssumed { get; init; }
}

/// <summary>Разобранное техническое задание. Непонятые фразы не отбрасываются, а перечисляются.</summary>
public sealed record ProjectBrief(IReadOnlyList<BriefItem> Items, double? ArchiveDays, double? SlackPercent, IReadOnlyList<string> Unclear);

/// <summary>Разбор задания заказчика по правилам и превращение его в предложения.</summary>
public static partial class BriefParser
{
    [GeneratedRegex(@"(?<!\d)[.;\n\r]+|[.;]+(?!\d)")] private static partial Regex Sentences();

    public static ProjectBrief Parse(string text)
    {
        var items = new List<BriefItem>();
        var unclear = new List<string>();
        double? days = null, slack = null;
        int? floor = null;
        foreach (var (raw, sentence) in Sentences().Split(text).Select(x => x.Trim(' ', '-', '•', '\t', '*')).SelectMany(Clauses))
        {
            var w = Words.Split(raw);
            if (w.Count == 0) continue;
            bool Has(string stem) => w.Any(x => x.StartsWith(stem));
            var used = new bool[w.Count];
            void Use(int from, int to) { for (int i = Math.Max(0, from); i <= Math.Min(to, w.Count - 1); i++) used[i] = true; }

            for (int i = 1; i < w.Count; i++)
                if (Words.Number(w[i - 1]) is { } n)
                {
                    if ((Has("архив") || Has("хран") || Has("запись")) && Days(w[i], n) is { } d) { days = d; Use(i - 1, i); }
                    if (Has("запас") && (w[i] == "%" || w[i].StartsWith("процент"))) { slack = n; Use(i - 1, i); }
                }
            if (days is null && (Has("архив") || Has("хран") || Has("запис")))
                for (int i = 0; i < w.Count; i++)
                    if (w[i].StartsWith("месяц") || w[i].StartsWith("недел")) { days = w[i].StartsWith("месяц") ? 30 : 7; Use(i, i); }
            for (int i = 0; i < w.Count; i++) if (w[i].StartsWith("архив") || w[i].StartsWith("хран") || w[i].StartsWith("запис") || w[i].StartsWith("запас") || w[i].StartsWith("кабел")) used[i] = slack is not null || days is not null || used[i];

            // Этаж действует до следующего упоминания этажа.
            var floors = new List<(int At, int Number)>();
            for (int i = 0; i < w.Count; i++)
            {
                if (!w[i].StartsWith("этаж")) continue;
                int at = i > 0 && Words.Number(w[i - 1]) is not null ? i - 1 : i + 1 < w.Count && Words.Number(w[i + 1]) is not null ? i + 1 : -1;
                if (at < 0) continue;
                floors.Add((Math.Min(i, at), (int)Words.Number(w[at])!.Value));
                Use(Math.Min(i, at), Math.Max(i, at));
            }

            var devices = new List<(int At, int End, DeviceType Type, int Count, bool Each)>();
            for (int i = 0; i < w.Count; i++)
            {
                if (Words.Device(w, i) is not { } d) continue;
                // «Регистратор в шкаф»: шкаф здесь — место.
                if (d.Type == DeviceType.Cabinet && i > 0 && w[i - 1] is "в") continue;
                int end = i + d.Used - 1, count = 0, from = i;
                // Между числом и видом допускаются определения: «4 уличные камеры».
                for (int k = i - 1; k >= 0 && k >= i - 3 && !(devices.Count > 0 && k <= devices[^1].End); k--)
                {
                    if (Words.Number(w[k]) is { } n) { if (!used[k] && n is >= 1 and <= 500 && n == Math.Floor(n) && !Unit(w, k)) { count = (int)n; from = k; } break; }
                    if (w[k] is "в" or "на" or "и") break;
                }
                if (count == 0 && end + 2 < w.Count && Words.Number(w[end + 1]) is { } after && w[end + 2].StartsWith("шт")) { count = (int)after; end += 2; }
                if (count > 0) used[from] = true;
                Use(i, end);
                devices.Add((from, end, d.Type, Math.Max(count, 1), from > 0 && w[from - 1] == "по"));
                i = end;
            }

            // Количество после места: «извещатели на складе, 6 штук».
            for (int i = 0; i + 1 < w.Count; i++)
            {
                if (!w[i + 1].StartsWith("шт") || used[i] || Words.Number(w[i]) is not (>= 1 and <= 500) || devices.FindLastIndex(d => d.End < i) is not (>= 0 and var of) || devices[of].Count != 1) continue;
                devices[of] = devices[of] with { Count = (int)Words.Number(w[i])!.Value };
                Use(i, i + 1);
            }
            // Место каждого устройства — слова до следующего; общее место — в начале или в конце фразы.
            var own0 = Enumerable.Range(0, devices.Count).Select(k => Places(w, used, devices[k].End + 1, k + 1 < devices.Count ? devices[k + 1].At : w.Count)).ToList();
            var ahead = devices.Count > 0 ? Places(w, used, 0, devices[0].At) : [];
            for (int k = 0; k < devices.Count; k++)
            {
                // «Холл — 2 камеры»: место стоит перед тире.
                int dash = devices[k].At - 1, begin = k > 0 ? devices[k - 1].End + 1 : 0;
                if (dash <= begin || w[dash] != "—") continue;
                var words = Enumerable.Range(begin, dash - begin).Where(i => !used[i] && !w[i].StartsWith("видеонаблюд")).ToList();
                if (words.Count is 0 or > 4) continue;
                own0[k] = [string.Join(' ', words.Select(i => w[i]))];
                foreach (int i in words) used[i] = true;
            }

            for (int k = 0; k < devices.Count; k++)
            {
                var d = devices[k];
                int stop = k + 1 < devices.Count ? devices[k + 1].At : w.Count;
                var places = own0[k].Count > 0 ? own0[k] : ahead.Count > 0 ? ahead : own0[^1];
                int? own = floors.Where(f => f.At > d.End && f.At < stop).Select(f => (int?)f.Number).FirstOrDefault() ?? floors.Where(f => f.At < d.At).Select(f => (int?)f.Number).LastOrDefault() ?? floors.Select(f => (int?)f.Number).FirstOrDefault() ?? floor;
                bool each = d.Each || w.Any(x => x.StartsWith("кажд"));
                if (places.Count > 1 && !each) { unclear.Add($"{sentence}: названо мест {places.Count}, а количество одно. Напишите «по {d.Count} …» или количество для каждого места."); continue; }
                foreach (var place in places.Count == 0 ? [""] : places) items.Add(new(d.Type, d.Count, place, own, sentence) { FloorAssumed = floors.Count == 0 && own is not null });
            }
            if (floors.Count > 0) floor = floors[^1].Number;
            // Число, которое ни к чему не отнесено, может быть количеством: такую фразу нельзя принять наполовину.
            var numbers = Enumerable.Range(0, w.Count).Where(i => !used[i] && Words.Number(w[i]) is not null && !Unit(w, i)).Select(i => w[i]).ToList();
            if (devices.Count == 0 && !used.Any(x => x)) unclear.Add(sentence);
            else if (devices.Count > 0 && numbers.Count > 0)
            {
                items.RemoveAll(i => ReferenceEquals(i.Source, sentence));
                unclear.Add($"{sentence}{Doubt}{string.Join(", ", numbers)}");
            }
            else
            {
                string[] small = ["и", "в", "во", "на", "по", "с", "со", "у", "к", "для", "от", "до", "за", "нужно", "нужны", "нужна", "надо", "поставить", "поставь", "установить", "установи", "добавь", "добавить", "размести", "разместить", "требуется", "требуются", "шт", "каждом", "каждый", "каждой", "срок", "не", "менее", "пожалуйста", "еще", "предусмотреть", "глубина", "—", "видеонаблюдение", "запись", "дней", "дня"];
                var rest = Enumerable.Range(0, w.Count).Where(i => !used[i] && !small.Contains(w[i])).Select(i => w[i]).ToList();
                if (rest.Count > 0) unclear.Add($"Не учтено в «{sentence}»: {string.Join(' ', rest)}");
            }
        }
        return new(items, days, slack, unclear);
    }

    /// <summary>Признак фразы, в которой осталось непонятое число.</summary>
    internal const string Doubt = ": не понято, к чему относится число ";

    [GeneratedRegex(@",(?!\d)|\s+[аи]\s+")] private static partial Regex Commas();

    /// <summary>
    /// Раскрывает сокращённые перечисления: «на складе 4 извещателя, в офисе 2», «Датчики движения: коридор 4, архив 2»,
    /// «Серверная: шкаф, коммутатор». Если строение фразы другое, она остаётся целой. Второе значение — исходная фраза.
    /// </summary>
    private static IEnumerable<(string Text, string Source)> Clauses(string sentence)
    {
        static List<(int At, int End)> Kinds(IReadOnlyList<string> w)
        {
            var found = new List<(int, int)>();
            for (int i = 0; i < w.Count; i++) if (Words.Device(w, i) is { } d) { found.Add((i, i + d.Used)); i += d.Used - 1; }
            return found;
        }
        static bool Place(string x) => x is "в" or "во" or "на" or "у" or "около";
        (string, string)[] whole = [(sentence, sentence)];
        int colon = sentence.IndexOf(':');
        if (colon > 0 && colon < sentence.Length - 1)
        {
            var (head, tail) = (Words.Split(sentence[..colon]), sentence[(colon + 1)..]);
            var kinds = Kinds(head);
            // «Датчики движения: коридор 4, архив 2» — вид один, дальше места с количеством.
            if (kinds is [(0, var end)] && end == head.Count)
            {
                var parts = Commas().Split(tail).Select(Words.Split).Where(p => p.Count > 0).ToList();
                if (parts.All(p => p.Count is >= 2 and <= 5 && Kinds(p).Count == 0 && Words.Number(p[^1]) is >= 1 and <= 500 && !Place(p[0]) && p.Take(p.Count - 1).Any(x => Words.Number(x) is null)))
                    return parts.Select(p => ($"{p[^1]} {string.Join(' ', head)} в {string.Join(' ', p.Take(p.Count - 1).Where(x => x != "—"))}", sentence));
            }
            // «Серверная: шкаф, коммутатор» — место одно, дальше оборудование без своих мест.
            if (kinds.Count == 0 && head.Count is >= 1 and <= 3 && !head.Any(x => x.StartsWith("этаж") || Verbs.Any(x.StartsWith)) && Words.Split(tail) is var rest && Kinds(rest).Count > 0 && !rest.Any(Place))
                return [($"{(Place(head[0]) ? "" : "в ")}{string.Join(' ', head)} {tail}", sentence)];
            return whole;
        }
        // «На складе 4 извещателя, в офисе 2»: вид назван один раз, у каждой части своё место и количество.
        var clauses = Commas().Split(sentence).Select(Words.Split).Where(p => p.Count > 0).ToList();
        if (clauses.Count < 2 || Kinds(clauses[0]) is not [var named]) return whole;
        bool Counted(IReadOnlyList<string> p) => p.Any(Place) && p.Count(x => Words.Number(x) is >= 1 and < 100) == 1 && !p.Any(x => x.StartsWith("этаж") || x.StartsWith("архив") && !p.Any(Place) || x == "%" || x.StartsWith("процент") || x.StartsWith("шт"));
        if (!clauses.All(Counted) || !clauses.Skip(1).All(p => Kinds(p).Count == 0 && Place(p[0]))) return whole;
        string word = string.Join(' ', clauses[0].Skip(named.At).Take(named.End - named.At));
        return clauses.Select((p, i) => (i == 0 ? string.Join(' ', p) : string.Join(' ', p.Select(x => Words.Number(x) is >= 1 and < 100 ? $"{x} {word}" : x)), sentence));
    }

    private static bool Unit(IReadOnlyList<string> w, int i) => i + 1 < w.Count && (w[i + 1] is "мп" or "mp" or "м" or "%" or "мм" || w[i + 1].StartsWith("мегапикс") || w[i + 1].StartsWith("метр") || w[i + 1].StartsWith("этаж"));

    private static double? Days(string unit, double n) => unit.StartsWith("дн") || unit.StartsWith("ден") || unit.StartsWith("сут") ? n : unit.StartsWith("недел") ? n * 7 : unit.StartsWith("месяц") ? n * 30 : null;

    private static readonly string[] Numbered = ["кабинет", "комнат", "помещен", "офис", "зал", "касс", "склад", "аудитор", "палат"];
    private static readonly string[] Verbs = ["установ", "постав", "размест", "предусм", "смонтир", "нужн", "требу", "добав"];

    /// <summary>Слова после предлога места до следующего предлога, союза или устройства.</summary>
    private static List<string> Places(IReadOnlyList<string> w, bool[] used, int from, int to)
    {
        var list = new List<string>();
        for (int i = from; i < to; i++)
        {
            bool next = list.Count > 0 && w[i] is "и";
            if (!(w[i] is "в" or "во" or "на" or "у" or "около" || next)) continue;
            int end = i + 1;
            // Номер относится к месту, если он трёхзначный или стоит после «кабинет», «комната» и подобных слов.
            bool Fits(int k) => Words.Number(w[k]) is not { } n || n >= 100 || k > i + 1 && Numbered.Any(w[k - 1].StartsWith);
            // «Кабинеты 201, 202»: после номера начинается следующее помещение.
            while (end < to && !used[end] && Fits(end) && !(Words.Number(w[end]) is not null && end > i + 1 && Words.Number(w[end - 1]) is not null) && w[end] is not ("в" or "во" or "на" or "и" or "у" or "с" or "по" or "для" or "около" or "от" or "до" or "—") && !Verbs.Any(w[end].StartsWith) && end - i <= 4) end++;
            if (end == i + 1 || w[i + 1].StartsWith("кажд") || w[i + 1].StartsWith("срок")) continue;
            var name = string.Join(' ', w.Skip(i + 1).Take(end - i - 1));
            // «В кабинетах 101 и 102»: второй номер относится к тому же слову.
            if (next && Words.Number(name) is not null && list[^1].LastIndexOf(' ') is > 0 and var cut) name = $"{list[^1][..cut]} {name}";
            list.Add(name);
            for (int k = i; k < end; k++) used[k] = true;
            for (; end < to && !used[end] && Words.Number(w[end]) is >= 100 && Words.Number(w[end - 1]) is >= 100 && name.LastIndexOf(' ') is > 0 and var head; end++)
            {
                list.Add($"{name[..head]} {w[end]}");
                used[end] = true;
            }
            i = end - 1;
        }
        return list;
    }

    /// <summary>Команда «поставь…»: то же задание из одной фразы, но неясности задаются вопросом.</summary>
    internal static Command Place(string text, ProjectState s, Guid floor, IReadOnlyCollection<EquipmentModel> models)
    {
        var brief = Parse(text);
        if (brief.Items.Count == 0) return new Command.Clarify(brief.Unclear.Count > 0 && Words.Split(text).Any(w => Words.Device([w, ""], 0) is not null) ? brief.Unclear[0] : "Не понял, что поставить. Например: «поставь две камеры в холле».", []);
        if (brief.Unclear.FirstOrDefault(u => !u.StartsWith("Не учтено")) is { } unclear) return new Command.Clarify(unclear, []);
        foreach (var i in brief.Items)
        {
            var (at, found) = Where(s, floor, i);
            string count = i.Count > 1 ? $"{i.Count} " : "", name = $"{count}{EquipmentEditor.TypeName(i.Type).ToLowerInvariant()}";
            if (found.Count > 1) return new Command.Clarify($"Подходят несколько мест: {i.Place}.", [.. found.Take(8).Select(r => $"Поставь {name} в «{r.Name}», этаж {s.Floors[r.FloorId].Order}")]);
            if (found.Count == 0 && !(Rack.Fits(i.Type) && (i.Place.Length == 0 || i.Place.StartsWith("шкаф") || i.Place.StartsWith("стойк"))))
            {
                var rooms = s.PlanObjects.Values.Where(o => o.Kind == PlanObjectKind.Room && o.FloorId == (at ?? floor)).OrderBy(o => o.Name, StringComparer.CurrentCulture).Take(8).ToList();
                string why = i.Place.Length > 0 ? $"Помещения «{i.Place}» на плане нет." : "Не указано помещение.";
                return new Command.Clarify($"{why} {(rooms.Count > 0 ? "Выберите место." : "Начертите помещение или дайте ему название на плане, либо поставьте устройство инструментом слева.")}", [.. rooms.Select(r => $"Поставь {name} в «{r.Name}»")]);
            }
        }
        var set = Suggest(s, floor, brief, models, "Расстановка по команде");
        return set.Items.Length > 0 ? new Command.Propose(set.Title, set) : new Command.Clarify(string.Join(" ", set.Notes), []);
    }

    private static (Guid? Floor, List<PlanObject> Found) Where(ProjectState s, Guid current, BriefItem i)
    {
        Guid? floor = i.Floor is { } n ? s.Floors.Values.Where(f => Words.Split(f.Name).Any(p => Words.Number(p) == n)).Select(f => (Guid?)f.Id).FirstOrDefault() ?? s.Floors.Values.Where(f => f.Order == n).Select(f => (Guid?)f.Id).FirstOrDefault() : null;
        if (i.Floor is not null && floor is null) return (null, []);
        if (i.Place.Length == 0) return (floor ?? current, []);
        var words = Words.Split(i.Place);
        var here = CommandParser.Rooms(words, s, floor ?? current);
        return here.Count > 0 || floor is not null && !i.FloorAssumed ? (floor ?? current, here) : (null, CommandParser.Rooms(words, s, null));
    }

    // ---------- Предложения ----------

    /// <summary>Обычная высота установки, м. Правится в предложении.</summary>
    public static double Height(DeviceType t) => t switch
    {
        DeviceType.Camera or DeviceType.AccessPoint or DeviceType.FireDetector => 3, DeviceType.MotionDetector or DeviceType.Speaker => 2.4,
        DeviceType.Socket => 0.3, DeviceType.Reader => 1.2, DeviceType.DoorPhone or DeviceType.Cabinet => 1.5, _ => 1,
    };

    /// <summary>Превращает задание в предложения. Координаты камер считает ядро по обзору, остальные устройства ставятся внутри помещения.</summary>
    public static SuggestionSet Suggest(ProjectState s, Guid floor, ProjectBrief brief, IReadOnlyCollection<EquipmentModel> models, string title = "Предложения по заданию", Origin origin = Origin.Rules)
    {
        var items = new List<Suggestion>();
        var notes = new List<string>(brief.Unclear);
        var next = s.Devices.Values.GroupBy(d => d.Type).ToDictionary(g => g.Key, g => g.Max(d => d.Number));
        string Name(DeviceType t) { next[t] = next.GetValueOrDefault(t) + 1; return $"{EquipmentEditor.TypeName(t)} {next[t]}"; }

        foreach (var i in brief.Items)
        {
            var (at, found) = Where(s, floor, i);
            string what = $"{EquipmentEditor.TypeName(i.Type)}, {i.Count} шт";
            if (i.Floor is not null && !i.FloorAssumed && at is null) { notes.Add($"{what}: этажа {i.Floor} в проекте нет."); continue; }
            var cabinets = s.Devices.Values.Where(d => d.Type == DeviceType.Cabinet && d.IsActive()).OrderBy(d => d.Number).ToList();
            if (Rack.Fits(i.Type) && (found.Count == 0 && (i.Place.Length == 0 || i.Place.StartsWith("шкаф") || i.Place.StartsWith("стойк"))))
            {
                if (cabinets.Count == 0) { notes.Add($"{what}: в проекте нет шкафа и место не указано. Сначала поставьте шкаф."); continue; }
                var home = cabinets.Count == 1 ? cabinets[0] : cabinets.FirstOrDefault(c => Words.Mentions(Words.Split(i.Source), c.Name));
                if (home is null) { notes.Add($"{what}: шкафов несколько, укажите какой."); continue; }
                for (int k = 0; k < i.Count; k++) items.Add(new DeviceSuggestion(i.Type, home.FloorId, new(home.X, home.Y), home.Z, 0, null, Name(i.Type), $"«{i.Source}». Место — {home.Name}. Модель нужно выбрать.", origin) { CabinetId = home.Id });
                continue;
            }
            if (found.Count != 1) { notes.Add($"{what}: {(i.Place.Length == 0 ? "помещение не указано" : found.Count == 0 ? $"помещения «{i.Place}» нет {(i.Floor is { } n ? $"на этаже {n}" : "на плане")}" : $"мест «{i.Place}» несколько")}. Не размещено."); continue; }
            var room = found[0];
            if (i.Type == DeviceType.Camera)
            {
                var (places, model, note) = Cameras(s, room, i.Count, models);
                notes.AddRange(note);
                foreach (var p in places)
                    items.Add(new DeviceSuggestion(DeviceType.Camera, room.FloorId, p.At, p.Z, p.RotationDeg, model, $"{Name(DeviceType.Camera)} — {room.Name}",
                        $"«{i.Source}». {(model is null ? "Угол помещения, направление к центру." : $"{model.Title}: место выбрано расчётом обзора.")}", origin) { TiltDeg = p.TiltDeg, FocalMm = p.FocalMm });
                continue;
            }
            foreach (var p in Spread(room.Points, i.Count))
                items.Add(new DeviceSuggestion(i.Type, room.FloorId, p, Height(i.Type), 0, null, $"{Name(i.Type)} — {room.Name}", $"«{i.Source}». Высота {Height(i.Type):0.##} м — обычная для этого вида. Модель нужно выбрать.", origin));
        }
        if (brief.ArchiveDays is { } days)
        {
            if (days is <= 0 or > 3650) notes.Add($"Срок архива {days:0.##} дн. недопустим.");
            else if (CommandParser.RetentionOf(s, days) is { } r) items.Add(r with { Origin = origin });
            else notes.Add($"Архив {days:0.##} дн.: в проекте ещё нет регистратора, срок не к чему отнести.");
        }
        if (brief.SlackPercent is { } p1)
        {
            if (p1 is < 0 or > 100) notes.Add($"Запас {p1:0.##} % недопустим.");
            else if (p1 != s.Slack.Percent) items.Add(new ChangeSuggestion($"Запас кабеля {s.Slack.Percent:0.##} → {p1:0.##} %", "Общий процент проекта.", origin, x => x with { Slack = x.Slack with { Percent = p1 } }));
        }
        return new(title, [.. items], [.. notes.Distinct()]);
    }

    private static (IReadOnlyList<CameraPlace> Places, EquipmentModel? Model, List<string> Notes) Cameras(ProjectState s, PlanObject room, int count, IReadOnlyCollection<EquipmentModel> models)
    {
        var notes = new List<string>();
        // Модель берётся из проекта: чаще всего выбранная. Новую модель помощник сам не назначает, если вариантов несколько.
        var used = s.Devices.Values.Where(d => d.Type == DeviceType.Camera && s.ModelOf(d) is not null).GroupBy(d => d.Info.ModelId!.Value).OrderByDescending(g => g.Count()).ThenBy(g => g.Key).Select(g => s.Models[g.Key]).FirstOrDefault();
        var catalog = models.Where(m => m.Type == DeviceType.Camera).ToList();
        var model = used ?? (catalog.Count == 1 ? catalog[0] : null);
        var places = new List<CameraPlace>();
        if (model is null) notes.Add("Модель камеры не выбрана: камеры поставлены по углам, обзор не рассчитан.");
        else
            try
            {
                var zone = room.Kind == PlanObjectKind.Zone ? room : room with { Kind = PlanObjectKind.Zone, Height = 1.5 };
                places.AddRange(CameraPlanner.Place(s, zone, model, Height(DeviceType.Camera), 100, count).Cameras);
                if (places.Count < count) notes.Add($"{room.Name}: расчёту обзора хватило камер: {places.Count}. Остальные поставлены по углам.");
            }
            catch (DomainException e) { notes.Add($"{e.Message} Камеры поставлены по углам."); }
        var center = CommandParser.Center(room.Points);
        var corners = room.Points.OrderByDescending(p => p.DistanceTo(center)).ToList();
        for (int k = 0; places.Count < count; k++)
        {
            var corner = corners[k % corners.Count];
            double part = 0.3 / Math.Max(0.6, corner.DistanceTo(center)) + 0.12 * (k / corners.Count);
            var at = new Point2(Math.Round(corner.X + (center.X - corner.X) * part, 2), Math.Round(corner.Y + (center.Y - corner.Y) * part, 2));
            if (places.Any(p => p.At.DistanceTo(at) < 0.2) && k < corners.Count) continue;
            double angle = Math.Atan2(center.Y - at.Y, center.X - at.X) * 180 / Math.PI;
            places.Add(new(at, Height(DeviceType.Camera), Math.Round((angle + 360) % 360), 15, null));
        }
        return (places, model, notes);
    }

    /// <summary>Равномерные точки внутри помещения: одна — в центре, несколько — по сетке.</summary>
    public static IReadOnlyList<Point2> Spread(IReadOnlyList<Point2> room, int count)
    {
        if (count == 1) return [CommandParser.Center(room)];
        double x0 = room.Min(p => p.X), x1 = room.Max(p => p.X), y0 = room.Min(p => p.Y), y1 = room.Max(p => p.Y), w = x1 - x0, h = y1 - y0;
        for (int scale = 1; scale < 40; scale++)
        {
            int columns = Math.Max(1, (int)Math.Round(Math.Sqrt(count * scale * w / Math.Max(h, 1e-6)))), rows = (int)Math.Ceiling((double)count * scale / columns);
            var inside = (from r in Enumerable.Range(0, rows) from c in Enumerable.Range(0, columns) let p = new Point2(Math.Round(x0 + w * (c + 0.5) / columns, 2), Math.Round(y0 + h * (r + 0.5) / rows, 2)) where Shapes.Contains(room, p) select p).ToList();
            if (inside.Count >= count) return [.. Enumerable.Range(0, count).Select(i => inside[(int)((i + 0.5) * inside.Count / count)])];
        }
        return [.. Enumerable.Repeat(CommandParser.Center(room), count)];
    }
}
