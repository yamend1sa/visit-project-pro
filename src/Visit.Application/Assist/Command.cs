using Visit.Core;

namespace Visit.Application.Assist;

/// <summary>Что инженер попросил сделать или показать.</summary>
public abstract record Command(string Text)
{
    /// <summary>Правка проекта. Ждёт подтверждения.</summary>
    public sealed record Propose(string Text, SuggestionSet Set) : Command(Text);
    /// <summary>Показ без изменения данных. Выполняется сразу.</summary>
    public sealed record Show(string Text, ShowWhat What, Guid Id = default) : Command(Text);
    /// <summary>Отмена или повтор последней правки. Меняет проект, поэтому ждёт подтверждения.</summary>
    public sealed record History(string Text, bool Undo) : Command(Text);
    public sealed record Explain(string Text, Topic Topic, Guid Id = default) : Command(Text);
    /// <summary>Команда понята не полностью: нужно выбрать вариант или дополнить.</summary>
    /// <param name="Options">Готовые уточнённые команды; пусто — нужно дописать самому.</param>
    public sealed record Clarify(string Text, IReadOnlyList<string> Options) : Command(Text);
    public sealed record Unknown(string Text) : Command(Text);
}

public enum ShowWhat { Floor, Plan, Model, Camera, Select, Check, Building }
public enum Topic { Overview, Cable, Line, Tray, Archive, Poe, Ups, Estimate, Area, Checks, Coverage, Equipment, Scale }

/// <summary>
/// Разбор русских команд по правилам, без нейросети. Команда выполняется, только если понята целиком;
/// при нескольких толкованиях инженер выбирает сам.
/// </summary>
public static class CommandParser
{
    public const string Examples =
        "Показать: «покажи второй этаж», «открой модель», «вид с камеры 4», «выдели шкаф 1», «проверь проект».\n" +
        "Изменить: «поставь две камеры в холле», «перенеси камеру 4 на 2 метра вправо», «поверни камеру 4 на 90 градусов», «высота камеры 4 — 3 метра», «архив 30 дней», «удали камеру 4», «отмени».\n" +
        "Спросить: «почему такая длина у линии 4», «сколько кабеля», «хватает ли PoE», «на сколько дней хватит архива», «какая площадь холла», «что не так в проекте».";

    public static Command Parse(string text, ProjectState s, Guid floor, Guid? selected, IReadOnlyCollection<EquipmentModel> models)
    {
        var w = Words.Split(text).Where(x => x != "—").ToList();
        if (w.Count == 0) return new Command.Clarify("Введите команду или вопрос.", []);
        bool Has(params string[] stems) => w.Any(x => stems.Any(x.StartsWith));
        bool Is(params string[] words) => w.Any(words.Contains);

        if (w.Where((x, i) => x == "не" && !(i + 1 < w.Count && w[i + 1].StartsWith("нужн"))).Any() && Has("удал", "постав", "добав", "перенес", "переме", "сдвин", "поверн", "отмен", "меняй"))
            return new Command.Clarify("Команда содержит «не». Напишите её без отрицания, чтобы ничего не изменить по ошибке.", []);

        bool question = Has("почему", "сколько", "какой", "какая", "какое", "какие", "каков", "объясн", "поясн", "хватает", "хватит", "зачем", "откуда") || w[0] == "как" || text.TrimEnd().EndsWith('?');
        // «Что видит камера 2» — просьба показать вид, если камера названа точно.
        if (question && !Has("слеп", "почему", "сколько", "хват", "мест") && Has("снима", "видит", "показывает") && Mentions(w) && Find(w, s, floor, selected, DeviceType.Camera) is { Problem: null } seen && s.Devices[seen.Id].Type == DeviceType.Camera)
            return new Command.Show($"Расчётный вид: {s.Devices[seen.Id].Name}", ShowWhat.Camera, seen.Id);
        if (question || Is("расскажи")) return Question(text, w, s, floor, selected);

        if (Has("еще") && Is("раз") && Has("отмен") || Has("верни") && w.Any(x => x.StartsWith("отменил")) || Is("повтори", "повторить")) return new Command.History("Повторить отменённую правку", false);
        if (Has("отмени", "верни") && !Has("камер", "шкаф", "этаж", "план")) return new Command.History("Отменить последнюю правку", true);

        bool delete = Has("удали", "убери", "убрать", "сотри"), move = Has("перенес", "перемес", "передвин", "сдвин", "подвин", "пододвин"), turn = Has("поверн", "разверн", "поворот"), add = Has("постав", "добав", "размест", "установи", "расстав", "повес"),
            tilt = Has("наклон"), height = Has("высот", "подними", "приподними", "опусти"), rename = Has("переименуй", "назови"), archive = Has("архив", "хранен", "хранить"), slack = Has("запас"), show = Has("покажи", "открой", "перейди", "выдели", "найди") || Is("вид", "виду", "где");

        int actions = new[] { delete, move, turn, add && !archive && !slack, rename, tilt }.Count(x => x);
        if (actions > 1) return new Command.Clarify("В одной фразе несколько действий. Дайте их по очереди.", []);

        if (delete) return Delete(w, s, floor, selected);
        if (move) return Move(w, s, floor, selected);
        if (turn) return Turn(w, s, floor, selected);
        if (tilt) return Tilt(w, s, floor, selected);
        if (rename) return Rename(text, w, s, floor, selected);
        if (archive && !show) return Retention(w, s);
        if (slack && !show) return Slack(w, s);
        if (height) return Height(w, s, floor, selected);
        if (add) return BriefParser.Place(text, s, floor, models);

        if (Has("проверь", "проверк", "проверить")) return new Command.Show("Проверка проекта", ShowWhat.Check);
        if (Has("модел", "3d", "3д") || Is("трехмерный", "объемный")) return Has("здани") ? new Command.Show("Здание целиком в 3D", ShowWhat.Building) : new Command.Show("Модель 3D", ShowWhat.Model);
        if (Has("этаж"))
        {
            var found = Floors(w, s);
            return found.Count switch
            {
                1 => new Command.Show($"Показан {s.FloorTitle(found[0])}", ShowWhat.Floor, found[0]),
                0 => new Command.Clarify("Такого этажа нет. Выберите этаж.", [.. s.Floors.Values.OrderBy(f => f.Order).Select(f => $"Покажи «{f.Name}»")]),
                _ => new Command.Clarify("Подходят несколько этажей.", [.. found.Select(f => $"Покажи {s.FloorTitle(f)}")]),
            };
        }
        bool view = Is("вид", "виду", "глазами");
        if (show || view)
        {
            var target = Find(w, s, floor, selected, view ? DeviceType.Camera : null);
            if (target.Problem is { } p) return !Mentions(w) && Is("план", "плане", "2d") ? new Command.Show("План", ShowWhat.Plan) : p;
            return view ? new Command.Show($"Расчётный вид: {s.Devices[target.Id].Name}", ShowWhat.Camera, target.Id) : new Command.Show($"Выделено: {s.Devices[target.Id].Name}", ShowWhat.Select, target.Id);
        }
        if (Is("план") && w.Count <= 2) return new Command.Show("План", ShowWhat.Plan);
        return new Command.Unknown(text);
    }

    // ---------- Поиск устройства ----------

    private static bool Mentions(IReadOnlyList<string> w) => Enumerable.Range(0, w.Count).Any(i => Words.Device(w, i) is not null);

    private static List<Guid> Floors(IReadOnlyList<string> w, ProjectState s)
    {
        var all = s.Floors.Values.OrderBy(f => f.Order).ToList();
        int at = Enumerable.Range(0, w.Count).FirstOrDefault(i => w[i].StartsWith("этаж"), -1);
        double? n = null;
        foreach (int i in (int[])[at - 1, at + 1]) if (n is null && i >= 0 && i < w.Count) n = Words.Number(w[i]);
        if (n is null && w.Any(x => x.StartsWith("верхн") || x.StartsWith("последн")) && all.Count > 0) return [all[^1].Id];
        if (n is null && w.Any(x => x.StartsWith("нижн")) && all.Count > 0) return [all[0].Id];
        if (n is null) return [.. all.Where(f => Words.Split(f.Name).Any(p => !p.StartsWith("этаж") && w.Contains(p))).Select(f => f.Id)];
        var named = all.Where(f => Words.Split(f.Name).Any(p => Words.Number(p) == n)).Select(f => f.Id).ToList();
        return named;
    }

    /// <summary>Устройство по виду и номеру, по названию или выделенное. Если подходит несколько, возвращаются варианты.</summary>
    internal static (Guid Id, Command? Problem) Find(IReadOnlyList<string> w, ProjectState s, Guid floor, Guid? selected, DeviceType? only = null)
    {
        int at = Enumerable.Range(0, w.Count).FirstOrDefault(i => Words.Device(w, i) is not null, -1);
        if (at < 0)
        {
            var named = s.Devices.Values.Where(d => (only is null || d.Type == only) && Words.Mentions(w, d.Name)).ToList();
            if (named.Count == 1) return (named[0].Id, null);
            if (named.Count > 1) return (default, Several(w, named));
            if (selected is { } id && s.Devices.TryGetValue(id, out var d0) && (only is null || d0.Type == only) && (only is not null || w.Any(x => x is "ее" or "его" or "это" or "эту" or "этот" or "выделенную" or "выделенный" or "выделенное"))) return (id, null);
            return (default, new Command.Clarify("Не понял, какое устройство. Назовите вид и номер, например «камеру 4».", []));
        }
        var (type, used) = Words.Device(w, at)!.Value;
        var same = s.Devices.Values.Where(d => d.Type == type).OrderBy(d => d.Number).ToList();
        string name = EquipmentEditor.TypeName(type);
        if (same.Count == 0) return (default, new Command.Clarify($"В проекте нет таких устройств: {name.ToLowerInvariant()}.", []));
        int next = at + used;
        if (next < w.Count && w[next] is "номер" or "под") next++;
        if (next < w.Count && w[next] == "номером") next++;
        if (next < w.Count && Words.Number(w[next]) is { } n && !(next + 1 < w.Count && IsUnit(w[next + 1])))
        {
            var exact = same.Where(d => Words.Split(d.Name) is [.., var last] && Words.Number(last) == n).ToList();
            if (exact.Count == 0) exact = [.. same.Where(d => d.Number == n && !same.Any(o => o != d && Words.Split(o.Name) is [.., var last] && Words.Number(last) == n))];
            return exact.Count switch
            {
                1 => (exact[0].Id, null),
                0 => (default, new Command.Clarify($"Устройства «{name} {n:0.##}» нет.", Options(w, same))),
                _ => (default, Several(w, exact)),
            };
        }
        // «Вторую камеру»: число перед словом в единственном числе — номер. «Две камеры» и «одну камеру» — количество.
        if (at > 0 && Words.Number(w[at - 1]) is { } order and > 1 && Singular(type, w[at]))
        {
            // «Вторую и третью камеры» называет несколько устройств.
            var exact = at > 1 && w[at - 2] is "и" ? [] : same.Where(d => Words.Split(d.Name) is [.., var last] && Words.Number(last) == order).ToList();
            return exact.Count == 1 ? (exact[0].Id, null) : (default, Several(w, same));
        }
        var called = same.Where(d => Words.Split(d.Name).Any(p => Words.Number(p) is null && Words.Device([p, ""], 0) is null && w.Any(x => p.Length > 2 && x.StartsWith(Words.Stem(p)) && Math.Abs(x.Length - p.Length) <= 3))).ToList();
        if (called.Count == 1) return (called[0].Id, null);
        if (called.Count > 1) return (default, Several(w, called));
        if (selected is { } sel && same.Any(d => d.Id == sel)) return (sel, null);
        return same.Count == 1 ? (same[0].Id, null) : (default, Several(w, same));
    }

    /// <summary>Слово стоит в единственном числе: «камеру», «коммутатор», но не «камеры» и «коммутатора».</summary>
    private static bool Singular(DeviceType type, string word) =>
        type is DeviceType.Camera or DeviceType.Socket or DeviceType.AccessPoint or DeviceType.PatchPanel or DeviceType.DoorPhone && !word.StartsWith("домофон")
            ? word[^1] is 'а' or 'у' or 'й' or 'ю' or 'ь' || word[^1] == 'е' && !word.EndsWith("ые") && !word.EndsWith("ие")
            : word[^1] is not ('а' or 'я' or 'ы' or 'и' or 'в' or 'х' or 'й');

    private static bool IsUnit(string w) => w is "м" or "%" or "°" || w.StartsWith("метр") || w.StartsWith("град") || w.StartsWith("сантим") || w is "см";

    private static Command.Clarify Several(IReadOnlyList<string> w, IReadOnlyList<Device> found) => new("Подходят несколько устройств. Выберите одно.", Options(w, found));

    // Готовые варианты — исходная команда с точным названием устройства.
    private static List<string> Options(IReadOnlyList<string> w, IReadOnlyList<Device> found)
    {
        int at = Enumerable.Range(0, w.Count).FirstOrDefault(i => Words.Device(w, i) is not null, -1);
        if (at < 0) return [];
        int used = Words.Device(w, at)!.Value.Used, rest = at + used;
        if (rest < w.Count && Words.Number(w[rest]) is not null && !(rest + 1 < w.Count && IsUnit(w[rest + 1]))) rest++;
        // Слова между названием и предлогом относятся к имени, которое заменяется точным.
        return [.. found.Take(8).Select(d => string.Join(' ', w.Take(at).Append(d.Name).Concat(w.Skip(rest)).Select(x => x.Replace('.', ','))))];
    }

    // ---------- Правки ----------

    private static Command One(string title, string why, Func<ProjectState, ProjectState> change) =>
        new Command.Propose(title, new(title, [new ChangeSuggestion(title, why, Origin.Rules, change)], []));

    private static ProjectState Edit(ProjectState s, Guid id, Func<Device, Device> change) =>
        s.Devices.TryGetValue(id, out var d) ? s with { Devices = s.Devices.SetItem(id, change(d)) } : throw new DomainException("Устройство уже удалено.");

    private static Command Delete(IReadOnlyList<string> w, ProjectState s, Guid floor, Guid? selected)
    {
        if (w.Any(x => x is "все" or "всё" or "всех")) return new Command.Clarify("Массовое удаление голосом и текстом не выполняется. Удаляйте устройства по одному или выделите их на плане.", []);
        var (id, problem) = Find(w, s, floor, selected);
        if (problem is not null) return problem;
        var d = s.Devices[id];
        int lines = s.Lines.Values.Count(l => l.FromDeviceId == id || l.ToDeviceId == id);
        return One($"Удалить: {d.Name}", lines > 0 ? $"Вместе с устройством удалятся его кабельные линии: {lines}." : "К устройству не подходят кабельные линии.", x => x.Devices.ContainsKey(id) ? RouteEditor.DeleteDevice(x, id) : throw new DomainException("Устройство уже удалено."));
    }

    /// <summary>Расстояние с единицей; без единицы — метры.</summary>
    private static double? Distance(IReadOnlyList<string> w, int from = 0)
    {
        for (int i = w.Count - 1; i >= from; i--)
            if (Words.Number(w[i]) is { } n && i + 1 < w.Count && IsUnit(w[i + 1]) && !w[i + 1].StartsWith("град") && w[i + 1] is not ("%" or "°"))
                return w[i + 1].StartsWith("сантим") || w[i + 1] == "см" ? n / 100 : n;
        for (int i = from + 1; i < w.Count; i++) if (w[i].StartsWith("метр") && (Words.Number(w[i - 1]) is null)) return 1;
        return null;
    }

    private static Command Move(IReadOnlyList<string> w, ProjectState s, Guid floor, Guid? selected)
    {
        var (id, problem) = Find(w, s, floor, selected);
        if (problem is not null) return problem;
        var d = s.Devices[id];
        if (d.CabinetId is not null) return new Command.Clarify($"{d.Name} стоит в шкафу. Место в шкафу меняется в окне шкафа.", []);
        var sides = new[] { ("вправо", 1, 0), ("правее", 1, 0), ("влево", -1, 0), ("левее", -1, 0), ("вверх", 0, -1), ("выше", 0, -1), ("вниз", 0, 1), ("ниже", 0, 1) }.Where(x => w.Contains(x.Item1)).ToList();
        var room = Rooms(w, s, null);
        if (sides.Count == 0 && room.Count > 0)
        {
            if (room.Count > 1) return new Command.Clarify("Подходят несколько помещений.", [.. room.Select(r => $"Перенеси {d.Name} в «{r.Name}»")]);
            if (room[0].FloorId != d.FloorId) return new Command.Clarify($"«{room[0].Name}» на другом этаже. Перенос между этажами делается в свойствах устройства.", []);
            var to = Center(room[0].Points);
            return One($"{d.Name}: перенести в центр «{room[0].Name}»", $"Новые координаты X {to.X:0.##}, Y {to.Y:0.##} м.", x => RouteEditor.MoveDevice(x, id, to));
        }
        if (sides.Count == 0) return new Command.Clarify("Куда перенести? Укажите сторону плана и расстояние или помещение.", [.. new[] { "вправо", "влево", "вверх", "вниз" }.Select(x => $"Перенеси {d.Name} на {Distance(w) ?? 1:0.##} метра {x}")]);
        if (sides.Count > 1) return new Command.Clarify("Указано несколько сторон. Перенесите по одной.", []);
        if (Distance(w) is not { } m || m <= 0) return new Command.Clarify("На сколько метров перенести?", [.. new[] { "0,5", "1", "2" }.Select(x => $"Перенеси {d.Name} на {x} метра {sides[0].Item1}")]);
        var (_, dx, dy) = sides[0];
        string side = dx > 0 ? "вправо" : dx < 0 ? "влево" : dy > 0 ? "вниз" : "вверх";
        Point2 At(Device x) => new(x.X + dx * m, x.Y + dy * m);
        return One($"{d.Name}: перенести {side} на {m:0.##} м", $"X {d.X:0.##} → {At(d).X:0.##}, Y {d.Y:0.##} → {At(d).Y:0.##} м по плану.",
            x => RouteEditor.MoveDevice(x, id, At(x.Devices.TryGetValue(id, out var now) ? now : throw new DomainException("Устройство уже удалено."))));
    }

    private static Command Turn(IReadOnlyList<string> w, ProjectState s, Guid floor, Guid? selected)
    {
        var (id, problem) = Find(w, s, floor, selected);
        if (problem is not null) return problem;
        var d = s.Devices[id];
        int at = Enumerable.Range(1, Math.Max(0, w.Count - 1)).FirstOrDefault(i => (w[i].StartsWith("град") || w[i] == "°") && Words.Number(w[i - 1]) is not null, -1);
        if (at < 0) at = Enumerable.Range(1, Math.Max(0, w.Count - 1)).LastOrDefault(i => Words.Number(w[i]) is not null && w[i - 1] is "на" or "до", -1) + 1;
        if (at < 1) return new Command.Clarify("На сколько градусов повернуть?", [.. new[] { 45, 90, 180 }.Select(x => $"Поверни {d.Name} на {x} градусов")]);
        double angle = Words.Number(w[at - 1])!.Value;
        bool to = at >= 2 && w[at - 2] == "до", left = w.Any(x => x is "влево" or "против"), down = w.Any(x => x is "вправо" or "часовой");
        double next = to ? angle : d.RotationDeg + (left ? -angle : angle);
        next = ((next % 360) + 360) % 360;
        // «Против часовой» содержит оба признака; без стороны поворот идёт по часовой стрелке, как в свойствах.
        return One($"{d.Name}: поворот {d.RotationDeg:0.#}° → {next:0.#}°", to ? "Угол задан точно." : $"Поворот {(left ? "против часовой стрелки" : down ? "по часовой стрелке" : "по часовой стрелке (сторона не названа)")} на {angle:0.#}°.", x => Edit(x, id, v => v with { RotationDeg = next }));
    }

    private static Command Tilt(IReadOnlyList<string> w, ProjectState s, Guid floor, Guid? selected)
    {
        var (id, problem) = Find(w, s, floor, selected, DeviceType.Camera);
        if (problem is not null) return problem;
        var d = s.Devices[id];
        if (d.Type != DeviceType.Camera) return new Command.Clarify("Наклон есть только у камер.", []);
        if (Value(w) is not { } tilt || tilt is < -90 or > 90) return new Command.Clarify("Укажите наклон вниз от горизонтали, от −90 до 90 градусов.", []);
        return One($"{d.Name}: наклон {d.Info.TiltDeg:0.#}° → {tilt:0.#}°", "Наклон отсчитывается вниз от горизонтали.", x => Edit(x, id, v => v with { Info = v.Info with { TiltDeg = tilt } }));
    }

    // Последнее число фразы, если оно не номер устройства.
    private static double? Value(IReadOnlyList<string> w)
    {
        int device = Enumerable.Range(0, w.Count).FirstOrDefault(i => Words.Device(w, i) is not null, -1);
        int number = device < 0 ? -1 : device + Words.Device(w, device)!.Value.Used;
        for (int i = w.Count - 1; i >= 0; i--) if (Words.Number(w[i]) is { } n && (i != number || i + 1 < w.Count && IsUnit(w[i + 1]))) return n;
        return null;
    }

    private static Command Height(IReadOnlyList<string> w, ProjectState s, Guid floor, Guid? selected)
    {
        var (id, problem) = Find(w, s, floor, selected);
        if (problem is not null) return problem;
        var d = s.Devices[id];
        if (Distance(w) is not { } m) { if (Value(w) is not { } v) return new Command.Clarify("Укажите высоту в метрах.", [.. new[] { "2,5", "3" }.Select(x => $"Высота {d.Name} {x} метра")]); m = v; }
        bool relative = w.Contains("на") && !w.Contains("до") && w.Any(x => x.StartsWith("подними") || x.StartsWith("приподними") || x.StartsWith("опусти")) && !w.Any(x => x.StartsWith("высот"));
        double z = relative ? d.Z + (w.Any(x => x.StartsWith("опусти")) ? -m : m) : m;
        if (z is < 0 or > 50) return new Command.Clarify($"Высота {z:0.##} м недопустима: от 0 до 50 м от пола.", []);
        return One($"{d.Name}: высота {d.Z:0.##} → {z:0.##} м", "Высота от пола этажа. Кабель пересчитается.", x => Edit(x, id, v => v with { Z = z }));
    }

    private static Command Rename(string text, IReadOnlyList<string> w, ProjectState s, Guid floor, Guid? selected)
    {
        int cut = text.LastIndexOf(" в ", StringComparison.OrdinalIgnoreCase);
        string? name = text.Contains('«') && text.Contains('»') ? text[(text.LastIndexOf('«') + 1)..text.LastIndexOf('»')] : cut > 0 ? text[(cut + 3)..] : null;
        var head = cut > 0 ? Words.Split(text[..cut]) : w;
        var (id, problem) = Find(head, s, floor, selected);
        if (problem is not null) return problem;
        var d = s.Devices[id];
        name = name?.Trim(' ', '.', '"', '«', '»');
        if (string.IsNullOrEmpty(name)) return new Command.Clarify($"Как назвать? Например: переименуй {d.Name} в «Вход».", []);
        return One($"{d.Name}: новое название «{name}»", "Связи, линии и номер не меняются.", x => Edit(x, id, v => v with { Name = name }));
    }

    private static Command Retention(IReadOnlyList<string> w, ProjectState s)
    {
        double? days = null;
        for (int i = 0; i + 1 < w.Count; i++)
            if (Words.Number(w[i]) is { } n)
                days = w[i + 1] is var u && (u.StartsWith("дн") || u.StartsWith("ден") || u.StartsWith("сут")) ? n : u.StartsWith("недел") ? n * 7 : u.StartsWith("месяц") ? n * 30 : days;
        if (days is null && w.Any(x => x is "неделя" or "неделю")) days = 7;
        if (days is null && w.Any(x => x is "месяц")) days = 30;
        if (days is not { } d) return new Command.Clarify("Укажите срок хранения архива в днях.", ["Архив 14 дней", "Архив 30 дней"]);
        return RetentionOf(s, d) is { } x ? new Command.Propose(x.Title, new(x.Title, [x], [])) : new Command.Clarify("В проекте нет регистратора или видеосервера: срок хранения не к чему отнести.", []);
    }

    internal static ChangeSuggestion? RetentionOf(ProjectState s, double days)
    {
        var recorders = Archive.Recorders(s);
        if (recorders.Count == 0) return null;
        var before = recorders.Select(r => $"{r.Name}: {(s.Storages.Values.FirstOrDefault(x => x.RecorderId == r.Id)?.RetentionDays is { } d ? $"{d:0.##}" : "не задан")} → {days:0.##} дн.");
        return new($"Срок хранения архива {days:0.##} дн.", string.Join("; ", before), Origin.Rules, x => Archive.Recorders(x).Aggregate(x, (a, r) => Archive.SetStorage(a, r.Id, v => v with { RetentionDays = days })));
    }

    private static Command Slack(IReadOnlyList<string> w, ProjectState s)
    {
        int at = Enumerable.Range(1, Math.Max(0, w.Count - 1)).FirstOrDefault(i => (w[i] == "%" || w[i].StartsWith("процент")) && Words.Number(w[i - 1]) is not null, -1);
        if (at < 0) return new Command.Clarify("Укажите запас кабеля в процентах, например «запас 10 процентов».", []);
        double p = Words.Number(w[at - 1])!.Value;
        if (p is < 0 or > 100) return new Command.Clarify("Запас — от 0 до 100 %.", []);
        return One($"Запас кабеля {s.Slack.Percent:0.##} → {p:0.##} %", "Меняется общий процент проекта. Профили типов кабеля и отдельных линий прежние.", x => x with { Slack = x.Slack with { Percent = p } });
    }

    // ---------- Вопросы ----------

    private static Command Question(string text, IReadOnlyList<string> w, ProjectState s, Guid floor, Guid? selected)
    {
        bool Has(params string[] stems) => w.Any(x => stems.Any(x.StartsWith));
        if (Has("архив", "хранен", "диск", "запис", "запиш")) return new Command.Explain(text, Topic.Archive);
        if (Has("poe", "пое", "питани", "ватт", "мощност") || w.Contains("по") && w.Contains("е")) return new Command.Explain(text, Has("ибп", "бесперебойн", "автоном") ? Topic.Ups : Topic.Poe);
        if (Has("ибп", "бесперебойн", "автоном", "электричеств") || Has("отключ", "пропад") && Has("свет", "питан", "ток")) return new Command.Explain(text, Topic.Ups);
        if (w.Contains("где") && Mentions(w) && Find(w, s, floor, selected) is { Problem: null } there) return new Command.Show($"Выделено: {s.Devices[there.Id].Name}", ShowWhat.Select, there.Id);
        if (Has("смет", "стоимост", "стоит", "цен", "прибыл", "деньг", "денег", "итог", "обойдет", "обойдут", "бюджет")) return new Command.Explain(text, Topic.Estimate);
        if (Has("площад", "помещен", "квадрат")) return Rooms(w, s, null) is [var r] ? new Command.Explain(text, Topic.Area, r.Id) : new Command.Explain(text, Topic.Area);
        if (Has("масштаб", "размер")) return new Command.Explain(text, Topic.Scale, floor);
        if (Has("лоток", "лотк")) return new Command.Explain(text, Topic.Tray);
        if (Has("ошиб", "замечан", "проблем") || w.Contains("так") && w.Contains("не")) return new Command.Explain(text, Topic.Checks);
        if (Has("обзор", "видно", "видит", "видят", "просматрива", "слеп", "покрыт")) return new Command.Explain(text, Topic.Coverage);
        if (Has("лини", "кабел", "длин", "метр", "запас"))
        {
            var lines = s.Lines.Values.OrderBy(l => l.Number).ToList();
            var named = lines.Where(l => text.Contains(l.Name, StringComparison.OrdinalIgnoreCase)).ToList();
            if (named.Count == 0 && Has("лини") && w.Select(Words.Number).FirstOrDefault(n => n is not null) is { } number) named = [.. lines.Where(l => l.Number == number)];
            if (named.Count == 0 && Mentions(w) && Find(w, s, floor, selected) is { Problem: null } f) named = [.. lines.Where(l => l.FromDeviceId == f.Id || l.ToDeviceId == f.Id)];
            if (named.Count == 0 && selected is { } id && s.Lines.ContainsKey(id) && Has("лини", "почему", "объясн", "такая")) named = [s.Lines[id]];
            if (named.Count == 1) return new Command.Explain(text, Topic.Line, named[0].Id);
            if (named.Count > 1) return new Command.Clarify("Подходят несколько линий.", [.. named.Take(8).Select(l => $"Объясни длину {l.Name}")]);
            return new Command.Explain(text, Topic.Cable);
        }
        if (Mentions(w) || Has("оборудован", "устройств")) return new Command.Explain(text, Topic.Equipment);
        if (Has("проект", "объект", "систем")) return new Command.Explain(text, Topic.Overview);
        return new Command.Unknown(text);
    }

    // ---------- Помещения ----------

    internal static List<PlanObject> Rooms(IReadOnlyList<string> w, ProjectState s, Guid? floor)
    {
        var rooms = s.PlanObjects.Values.Where(o => o.Kind is PlanObjectKind.Room or PlanObjectKind.Zone && (floor is null || o.FloorId == floor)).ToList();
        var found = rooms.Where(r => Words.Mentions(w, r.Name)).ToList();
        // Одноимённые помещение и зона наблюдения — одно место, зона важнее: у неё есть назначение.
        return [.. found.GroupBy(r => (r.FloorId, string.Join(' ', Words.Split(r.Name)))).Select(g => g.OrderByDescending(r => r.Kind == PlanObjectKind.Zone).First()).OrderBy(r => r.Name, StringComparer.CurrentCulture)];
    }

    internal static Point2 Center(IReadOnlyList<Point2> p)
    {
        // Центр тяжести; у невыпуклого помещения он может оказаться снаружи, тогда берётся ближайшая внутренняя точка сетки.
        double area = 0, x = 0, y = 0;
        for (int i = 0; i < p.Count; i++)
        {
            var (a, b) = (p[i], p[(i + 1) % p.Count]);
            double k = a.X * b.Y - b.X * a.Y;
            area += k; x += (a.X + b.X) * k; y += (a.Y + b.Y) * k;
        }
        var c = Math.Abs(area) < 1e-9 ? p[0] : new Point2(x / (3 * area), y / (3 * area));
        if (Shapes.Contains(p, c)) return Round(c);
        double x0 = p.Min(q => q.X), x1 = p.Max(q => q.X), y0 = p.Min(q => q.Y), y1 = p.Max(q => q.Y);
        var inside = from i in Enumerable.Range(1, 19) from j in Enumerable.Range(1, 19) let q = new Point2(x0 + (x1 - x0) * i / 20, y0 + (y1 - y0) * j / 20) where Shapes.Contains(p, q) select q;
        return Round(inside.DefaultIfEmpty(p[0]).MinBy(q => q.DistanceTo(c)));
        static Point2 Round(Point2 q) => new(Math.Round(q.X, 2), Math.Round(q.Y, 2));
    }
}
