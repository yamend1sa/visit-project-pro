using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;

namespace Visit.Core;

/// <summary>
/// Тип и характеристики товара из раздела, названия и описания. Берётся только то, что написано прямо или следует из стандарта PoE.
/// Остальное остаётся неизвестным: проверки проекта скажут, чего не хватает.
/// </summary>
public static class GoodsSpecs
{
    private static readonly ConcurrentDictionary<string, Regex> Cache = new();
    private static Regex Rx(string pattern) => Cache.GetOrAdd(pattern, p => new(p, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled, TimeSpan.FromSeconds(1)));

    /// <summary>Чем товар станет на плане; null — на план он не ставится.</summary>
    public static DeviceType? TypeOf(IReadOnlyList<string> path, string name)
    {
        if (path.Count == 0) return null;
        string last = path[^1].Trim(), all = string.Join('/', path);
        bool Is(string pattern) => Rx(pattern).IsMatch(name);
        bool In(string part) => all.Contains(part, StringComparison.OrdinalIgnoreCase);
        if (last.EndsWith("видеокамеры", StringComparison.OrdinalIgnoreCase)) return last.StartsWith("WEB", StringComparison.Ordinal) || Is("штатив|пластина|ручной тепловизор") ? null : DeviceType.Camera;
        // Цена комплекта — за несколько устройств, на одно место его не поставить.
        if (In("Комплекты") || Is(@"комплект|\bkit\b|набор|demostand")) return null;
        if (In("Беспроводная система"))
            return Is("sirene?|сирена|speakerphone") ? DeviceType.Speaker
                : Is("fireprotect|manualcallpoint|дымов|датчик дыма|угарн|датчик тепла|повышения темпер") ? DeviceType.FireDetector
                : Is("motionprotect|motioncam|curtain|doorprotect|combiprotect|glassprotect|датчик движ|ик-датчик|ик.?свч|смк-датчик|магнитоконт|pir|потолочный оптич|разбит") ? DeviceType.MotionDetector : null;
        return last switch
        {
            "IP видеорегистраторы" or "TVI видеорегистраторы" or "Специализированные видеорегистраторы" => DeviceType.Recorder,
            "Жесткие диски" => DeviceType.Disk,
            "Неуправляемые" or "Управляемые" or "Уличные" when In("Коммутаторы") => DeviceType.Switch,
            "SFP модули" => DeviceType.Sfp,
            "Беспроводные мосты" => DeviceType.RadioBridge,
            "Wi-Fi Точки доступа" or "Wi-Fi Маршрутизаторы" => Is("wi-?fi|беспровод|точка доступа") && !Is(@"\([2-9] устройств") ? DeviceType.AccessPoint : null,
            "Отдельные телефоны" => DeviceType.Phone,
            "Шкафы телекоммуникационные" => DeviceType.Cabinet,
            "Комплектующие для коммутаторов" => Is("удлинитель poe") ? DeviceType.PoeExtender : null,
            "Комплектующие для шкафов" => Is("патч.?панел") ? DeviceType.PatchPanel : Is("полка") ? DeviceType.Shelf : Is("вентилятор") ? DeviceType.Fan : Is("органайзер|кабельный ввод") ? DeviceType.Organizer : Is("розетк") ? DeviceType.Pdu : null,
            "Бесперебойные источники питания 220В" => DeviceType.Ups,
            "Аккумуляторы" => DeviceType.Battery,
            "Вызывные панели" => Is("модуль|рамка|козыр") ? null : DeviceType.DoorPhone,
            "Терминалы" or "Считыватели" or "Считыватели биометрические" or "Считыватели ИСБ" or "Кодонаборные панели" or "Контроллеры со считывателем" => Is(@"настольн|козыр|ручной|\busb\b|программир") ? null : DeviceType.Reader,
            "Акустические системы" => Is("усилител|мегафон|микрофон") ? null : DeviceType.Speaker,
            _ when last.StartsWith("Оповещател", StringComparison.Ordinal) => DeviceType.Speaker,
            _ when last.StartsWith("Извещател", StringComparison.Ordinal) => last.Contains("технолог", StringComparison.Ordinal) ? null : Is("оповещатель") ? DeviceType.Speaker
                : Rx("дым|тепл|плам|пожарн|автоном").IsMatch(last) || last.Contains("взрыв", StringComparison.Ordinal) && !Is("охранн|магнитоконт") ? DeviceType.FireDetector : DeviceType.MotionDetector,
            _ when last.EndsWith("извещатели", StringComparison.Ordinal) && In("охраны периметра") => DeviceType.MotionDetector,
            _ => null,
        };
    }

    /// <summary>Характеристики, которые удалось прочитать.</summary>
    public static ImmutableSortedDictionary<Param, Spec> Read(DeviceType type, string name, string text, string source)
    {
        var r = new Reader(Clean(name), Clean(text), source);
        switch (type)
        {
            case DeviceType.Camera: Camera(r); Load(r); break;
            case DeviceType.Switch: Switch(r); break;
            case DeviceType.Recorder: Recorder(r); break;
            case DeviceType.AccessPoint: Wifi(r); Load(r); break;
            case DeviceType.RadioBridge: Bridge(r); Load(r); break;
            case DeviceType.Reader or DeviceType.DoorPhone or DeviceType.Phone: Load(r); break;
            // Мощность на входе удлинителя — это питание следующих за ним устройств, а не его собственное потребление.
            case DeviceType.PoeExtender: Load(r); r.Specs.Remove(Param.PoeInputW); break;
            case DeviceType.Disk:
                // «VX1,8TB» — это модель VX1 и 8 ТБ: запятая разделяет, а не отделяет дробную часть.
                r.Put(Param.CapacityTb, r.Num(@"(\d{1,2}) ?(?:TB|ТБ)\b", true));
                r.Put(Param.DiskFormat, r.Num(@"\b([23]\.5)\b", true) is { } inch ? $"{inch:0.0}″".Replace('.', ',') : null);
                break;
            case DeviceType.Sfp:
                r.Put(Param.RangeM, Distance(r));
                r.Put(Param.LinkMbps, r.Has(@"\b10G|10 ?Гбит|SFP\+") ? 10000 : r.Has(@"1\.25 ?G|1\.25 ?Гбит|1000|гигабит|1 ?Гбит") ? 1000 : null);
                r.Put(Param.Fiber, r.Has("многомод|multi-?mode|MMF") ? "многомодовое" : r.Has("одномод|single-?mode|SMF") ? "одномодовое" : null);
                break;
            case DeviceType.Cabinet:
                r.Put(Param.Units, r.Num(@"\b(\d{1,2})U\b", true));
                r.Put(Param.DepthMm, r.Num(@"\b\d{3,4}x(\d{3,4})x\d{3,4}", true));
                r.Put(Param.MaxLoadKg, r.Num(@"грузопод[^\n\d]{0,30}(\d{2,4})"));
                r.Put(Param.Mounting, r.Has("настенн", true) ? "настенный" : r.Has("серверный|напольн", true) ? "напольный" : null);
                break;
            case DeviceType.Ups: r.Put(Param.OutputW, r.Num(@"(\d{3,5}) ?(?:Вт|W)\b")); Rack(r); break;
            case DeviceType.PatchPanel: r.Put(Param.Ports, r.Num(@"(\d{1,2}) ?-?портов", true) ?? r.Num(@"(\d{1,2}) ?ports", true)); Rack(r); break;
            case DeviceType.Pdu: r.Put(Param.Outlets, r.Num(@"(\d{1,2}) ?(?:розет|раз[ъь]?ем)", true)); Rack(r); break;
            case DeviceType.Organizer or DeviceType.Shelf or DeviceType.Fan: Rack(r); break;
        }
        return r.Specs.ToImmutable();
    }

    /// <summary>Приводит запись чисел и знаков к одному виду: «1920(H)*1080(V)» и «1920 × 1080» — одно и то же.</summary>
    private static string Clean(string text)
    {
        text = text.Replace('\u00A0', ' ').Replace('\u202F', ' ').Replace('\u2009', ' ').Replace("\r", "").Replace('º', '°').Replace('˚', '°').Replace('–', '-').Replace('—', '-').Replace('−', '-').Replace('‒', '-').Replace('～', '~').Replace('：', ':').Replace('≥', '>').Replace('≤', '<');
        text = Rx(@"\([HVГВ]\)").Replace(text, "");
        text = Rx(@"\((\d{1,2})\)(?= \d)").Replace(text, "$1").Replace('×', 'x').Replace('✕', 'x');
        text = Rx(@"(?<=\d) ?[хx*] ?(?=\d)").Replace(text, "x");
        text = Rx(@"(?<=\d) ?[хx*] (?=\S)").Replace(text, "x ");
        text = Rx(@"(?<=\d),(?=\d)").Replace(text, ".");
        text = Rx("(?<![а-яёa-z])[PР][oоOО0][EЕeе](?![а-яё])").Replace(text, "PoE");
        text = Rx(@"(?<=\d ?)[BВ][тt](?![а-яё])").Replace(text, "Вт");
        return Rx("[ \t]+").Replace(text, " ");
    }

    private sealed class Reader(string name, string text, string source)
    {
        public string Name { get; } = name;
        public string All { get; } = name + "\n" + text;
        public string[] Lines { get; } = [.. text.Split('\n').Select(l => l.Trim(' ', '\t', '\r', '•', '◦', '▪', '·', '●')).Where(l => l.Length > 0)];
        public ImmutableSortedDictionary<Param, Spec>.Builder Specs { get; } = ImmutableSortedDictionary.CreateBuilder<Param, Spec>();

        public void Put(Param p, double? value, string note = "") { if (value is { } v && double.IsFinite(v)) Specs[p] = new(v, null, note.Length == 0 ? source : $"{source}: {note}"); }
        public void Put(Param p, string? value) { if (!string.IsNullOrWhiteSpace(value)) Specs[p] = new(null, value, source); }
        public bool Has(string pattern, bool title = false) => Rx(pattern).IsMatch(title ? Name : All);
        public double? Num(string pattern, bool title = false) => Value(Rx(pattern).Match(title ? Name : All));
        /// <summary>Число из первой строки описания, где есть ключ и нет помехи.</summary>
        public double? Num(string key, string pattern, string? not = null) => Lines.Where(l => Rx(key).IsMatch(l) && (not is null || !Rx(not).IsMatch(l))).Select(l => Value(Rx(pattern).Match(l))).FirstOrDefault(v => v is not null);
        public static double? Value(Match m, int group = 1)
        {
            if (!m.Success) return null;
            // У образца с вариантами число стоит в той группе, которая сработала.
            if (!m.Groups[group].Success && group == 1) group = Enumerable.Range(1, m.Groups.Count - 1).FirstOrDefault(i => m.Groups[i].Success, 1);
            return m.Groups[group].Success && double.TryParse(m.Groups[group].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : null;
        }
    }

    private static void Camera(Reader r)
    {
        var size = Rx(@"разреш[^\n]{0,60}?\b(\d{3,4})x(\d{3,4})\b").Match(r.All);
        if (!size.Success) size = Rx(@"\b(\d{4})x(\d{3,4})\b").Match(r.All);
        if (size.Success) { r.Put(Param.ResolutionX, Reader.Value(size)); r.Put(Param.ResolutionY, Reader.Value(size, 2)); }
        // У 4 и 5 Мп бывают разные кадры, у 2 и 8 Мп — один.
        else if (r.Num(@"(?<![\d.])([28]) ?-?(?:Мп|MP|Мр)\b", true) is { } mp) { r.Put(Param.ResolutionX, mp == 2 ? 1920 : 3840, $"{mp:0} Мп"); r.Put(Param.ResolutionY, mp == 2 ? 1080 : 2160, $"{mp:0} Мп"); }

        const string mm = @"(\d{1,3}(?:\.\d{1,2})?)", to = @" ?(?:мм|mm)? ?(?:-|~|до|to|\.\.\.?) ?";
        var zoom = Rx(mm + to + mm + @" ?(?:мм|mm)\b").Match(r.Name);
        var one = Rx(@"(?<![\d.])" + mm + @" ?(?:мм|mm)\b").Match(r.Name);
        string lens = string.Join('\n', r.Lines.Where(l => Rx("объектив|фокус").IsMatch(l) && !Rx("крепл|глубин|диафр").IsMatch(l)));
        // В названии бывает одно число и у объектива с переменным фокусом: «(2.8mm)» при 2,8–12 мм в описании.
        if (one.Success && !zoom.Success && Rx("вариоф|моториз|motor").IsMatch(lens) && Rx(mm + to + mm + @" ?(?:мм|mm)\b").Match(lens) is { Success: true } whole && Reader.Value(whole) == Reader.Value(one)) zoom = whole;
        if (!zoom.Success && !one.Success)
        {
            zoom = Rx("(?:от )?" + mm + to + mm + @" ?(?:мм|mm)\b").Match(lens);
            var fixes = Rx(@"(?<![\d.])" + mm + @" ?(?:мм|mm)\b").Matches(lens);
            // Несколько объективов на выбор: какой в этом товаре, прайс не говорит.
            if (!zoom.Success && fixes.Select(m => m.Groups[1].Value).Distinct().Count() == 1) one = fixes[0];
        }
        double? near = Reader.Value(zoom), far = Reader.Value(zoom, 2), only = zoom.Success ? null : Reader.Value(one);
        if (near is not null && far > near) { r.Put(Param.FocalMin, near); r.Put(Param.FocalMax, far); }
        else if (only is not null) { r.Put(Param.FocalMin, only); r.Put(Param.FocalMax, only); }

        Angles(r, "гориз", Param.HfovWide, Param.HfovTele, only, near is not null);
        Angles(r, "вертик", Param.VfovWide, Param.VfovTele, only, near is not null);

        r.Put(Param.IrRange, r.Lines.Where(l => Rx(@"подсвет|\bик\b|\bir\b|exir|вспомогательного света|дополнительного света|иллюмин").IsMatch(l) && !Rx("DORI|волн").IsMatch(l))
            .SelectMany(l => Rx(@"(?<![\d.x])(\d{1,3}(?:\.\d)?) ?(?:м|m)(?![а-яёa-z²])").Matches(l)).Select(m => Reader.Value(m)).Where(v => v is >= 3).DefaultIfEmpty().Max());
        r.Put(Param.MinLux, r.Num(@"освещ[её]нн|чувствит|цвет", @"(\d\.\d{1,5}|\d) ?(?:лк|люкс|lux)") );
        r.Put(Param.Fps, r.Num(@"\b(\d{2}) ?(?:к/с|к/c|кадр|fps)"));
    }

    /// <summary>Углы обзора. Если в описании несколько объективов, берётся угол своего; угол другого объектива не берётся вовсе.</summary>
    private static void Angles(Reader r, string side, Param wide, Param tele, double? focal, bool zoom)
    {
        const string deg = @"(\d{1,3}(?:\.\d+)?) ?°";
        (double A, double? B, int Rank)? best = null;
        for (int i = 0; i < r.Lines.Length; i++)
        {
            string line = r.Lines[i], context = string.Join(' ', r.Lines[Math.Max(0, i - 3)..(i + 1)]);
            if (!Rx("обзор|зрен|fov|фокус|угол|объектив").IsMatch(context) || Rx("скорост|панорам|поворот|вращ|регулир|перемещ|движен|наклон|предустан").IsMatch(line)) continue;
            // «103° (гориз.)» и «по горизонтали: 103°».
            string pattern = Rx(@"° ?\(" + side).IsMatch(line) ? deg + @" ?\(" + side : side + @"\w*\.?[^0-9\n]{0,45}?" + deg + @"(?: ?(?:до|to|-|~|\.\.\.) ?" + deg + ")?";
            foreach (Match m in Rx(pattern).Matches(line))
            {
                double a = Reader.Value(m)!.Value;
                // 360° — это поворот, а несколько градусов у короткого объектива — опечатка прайса.
                if (a is < 1 or > 200 || focal is <= 4 && a < 30) continue;
                double? b = m.Groups.Count > 2 ? Reader.Value(m, 2) : null;
                // «От 40° до 50°» у постоянного объектива — разброс, а не угол.
                if (focal is not null && b is not null) continue;
                var lens = Rx(@"(\d{1,3}(?:\.\d+)?) ?(?:мм|mm)\b").Matches(line[..m.Index]).LastOrDefault();
                if (focal is { } f && lens is not null && Math.Abs(Reader.Value(lens)!.Value - f) > 0.06) continue;
                // У поворотной камеры со второй, неподвижной, угол трансфокатора — это диапазон.
                int rank = lens is not null && focal is not null ? 2 : zoom && b is not null ? 1 : 0;
                if (best is null || rank > best.Value.Rank) best = (a, b, rank);
            }
        }
        if (best is not { } x) return;
        r.Put(wide, x.B is { } to ? Math.Max(x.A, to) : x.A);
        if (x.B is { } c && Math.Abs(c - x.A) > 0.05) r.Put(tele, Math.Min(x.A, c));
    }

    /// <summary>Питание, защита корпуса и скорость порта оконечного устройства.</summary>
    private static void Load(Reader r)
    {
        bool poe = r.Has(@"\bPoE|802\.3 ?(?:af|at|bt)") && !r.Has(@"без PoE|PoE[^\n]{0,14}: ?нет"), dc = r.Has(@"\b12 ?(?:В|V|B|Volt)|DC ?12\b|12 ?-? ?24 ?(?:В|V)");
        r.Put(Param.PowerType, r.Has(@"\bPoC\b") && !poe ? "PoC" : poe ? dc ? "PoE, 12 В" : "PoE" : dc ? "12 В" : null);
        if (poe)
        {
            const string watt = @"(\d{1,2}(?:\.\d+)?) ?(?:Вт|W)\b", load = "ожидан|звук|громк|передат|выход|антенн";
            if (r.Lines.Select(l => Rx(@"\bPoE.{0,110}?" + watt).Match(l)).FirstOrDefault(m => m.Success) is { } own) r.Put(Param.PoeInputW, Reader.Value(own));
            else if ((r.Num("потребл|энергопотр|мощность", @"макс\w*\.?[^\n\d]{0,30}" + watt, load) ?? r.Num("потребл|энергопотр|мощность", watt, load)) is { } common) r.Put(Param.PoeInputW, common, "общая потребляемая мощность");
        }
        if (Rx(@"\bIP ?-?([2-6]\d)(?:K)?\b").Match(r.All) is { Success: true } ip) r.Put(Param.IpRating, "IP" + ip.Groups[1].Value);
        if (Rx(@"\bIK ?-?(\d{2})\b").Match(r.All) is { Success: true } ik) r.Put(Param.IkRating, "IK" + ik.Groups[1].Value);
        if (r.Lines.FirstOrDefault(l => Rx(@"RJ-?45|ethernet|сетев\w+ интерф|\bLAN\b|10/100|10M/100M").IsMatch(l)) is { } net)
            r.Put(Param.PortMbps, Rx(@"1000|гигабит|1 ?Гбит|1 ?GE").IsMatch(net) ? 1000 : Rx("100").IsMatch(net) ? 100 : (double?)null);
    }

    private static void Wifi(Reader r)
    {
        // Расчёт покрытия ведётся на 2,4 ГГц: эта волна проходит дальше, её мощность и усиление и нужны.
        r.Put(Param.TxPowerDbm, r.Num(@"2\.4", @"(?<![\d.])(\d{1,2}(?:\.\d+)?) ?(?:±|\+/-)? ?[\d.]* ?(?:дБм|dBm)") ?? r.Num("мощност|power|дБм", @"(?<![\d.])(\d{1,2}(?:\.\d+)?) ?(?:±|\+/-)? ?[\d.]* ?(?:дБм|dBm)", "чувств|прием|приём"));
        r.Put(Param.GainDbi, r.Num(@"2\.4", @"(?<![\d.])(\d{1,2}(?:\.\d+)?) ?(?:дБи|dBi)") ?? r.Num("усилен|антенн|gain", @"(?<![\d.])(\d{1,2}(?:\.\d+)?) ?(?:дБи|dBi)"));
        if (r.Has(@"2\.4 ?(?:-|до|~)? ?[\d.]* ?(?:ГГц|GHz|G\b)|\b2400")) r.Put(Param.FrequencyMhz, 2400);
        Ports(r);
        // Точка доступа питается от PoE сама, а не питает других.
        r.Specs.Remove(Param.PoePorts);
        r.Specs.Remove(Param.SfpPorts);
        r.Specs.Remove(Param.SfpMbps);
    }

    private static void Bridge(Reader r)
    {
        r.Put(Param.RangeM, Distance(r));
        r.Put(Param.LinkMbps, r.Num("скорост|пропускн|wi-?fi|мгц|ггц|802", @"(\d{2,4}) ?(?:Мбит|Мб/с|Mbps)"));
    }

    /// <summary>Дальность связи, м: «20KM», «до 5 км», «500 м».</summary>
    private static double? Distance(Reader r) => r.Num(@"(?<![\d.])(\d{1,3}(?:\.\d+)?) ?-?(?:км|km)\b", true) * 1000 ?? r.Num(@"(?<![\d.])(\d{2,4}) ?(?:м|m)(?![а-яёa-z])", true)
        ?? r.Num("дальн|расстоян|дистанц", @"(?<![\d.])(\d{1,3}(?:\.\d+)?) ?(?:км|km)\b") * 1000 ?? r.Num("дальн|расстоян|дистанц", @"(?<![\d.])(\d{2,4}) ?(?:м|m)(?![а-яёa-z])");

    private static void Rack(Reader r)
    {
        r.Put(Param.HeightU, r.Num(@"(?<![\d.])(\d{1,2}(?:\.5)?) ?U\b"));
        r.Put(Param.MassKg, r.Num("вес|масса", @"(\d{1,3}(?:\.\d+)?) ?кг", "нагруз|грузопод"));
    }

    private static void Recorder(Reader r)
    {
        r.Put(Param.Channels, r.Num(@"(\d{1,3})(?: ?-?(?:ти|и|х|ми))? ?-?(?:кан|ch\b)", true) ?? r.Num(@"(\d{1,3}) IP ка", true)
            ?? r.Num(@"IP[- ]?(?:видео)?[- ]?(?:вход|видеовход)[^\d\n]{0,30}(\d{1,3}) ?-?(?:х )?(?:кан|\n|$)") ?? r.Num(@"(?:вход IP-видео|видео ?вход|IP-вход видео)[^\d\n]{0,20}(\d{1,3}) ?-?кан") ?? r.Num(@"(\d{1,3}) ?-?(?:канал|кан\b)"));
        r.Put(Param.InputMbps, r.Num(@"входящ[^\n]{0,60}?(\d{2,4}) ?(?:Мбит|Мб/с|Mbps)") ?? r.Num(@"входн\w+ пропускн[^\n]{0,30}?(\d{2,4}) ?(?:Мбит|Мб/с)"));
        r.Put(Param.DiskBays, r.Num(@"(\d{1,2}) ?(?:x )?(?:интерфейс\w* )?(?:SATA|HDD)\b") ?? r.Num(@"SATA[^\d\n]{0,14}(\d{1,2}) ?(?:интерф|порт|шт|SATA|слот|от)|SATA ?x ?(\d)\b"));
        r.Put(Param.DiskMaxTb, r.Num("SATA|HDD|диск|[её]мкост|вместим|об[ъь]ем|накопит", @"до (\d{1,2}) ?(?:ТБ|TB)"));
        double? poe = r.Num(@"/(\d{1,2})P\b", true) ?? r.Num(@"(\d{1,2})[^\n\d]{0,30}PoE[^\n]{0,20}(?:порт|интерф)|PoE[^\n\d]{0,14}(\d{1,2}) ?(?:порт|интерф|x)");
        if (poe is null && r.Has(@"PoE[^\n]{0,14}: ?нет")) poe = 0;
        double? lan = r.Num(@"(\d)[ ,x]*(?:интерфейс\w* )?RJ-?45") ?? r.Num(@"RJ-?45[^\n\d]{0,12}(\d)\b");
        r.Put(Param.PoePorts, poe);
        if (lan is not null) r.Put(Param.Ports, lan + (poe is > 0 && lan < poe ? poe : 0));
        if (poe is > 0) Poe(r);
        if (r.Lines.FirstOrDefault(l => Rx("RJ-?45").IsMatch(l)) is { } net) r.Put(Param.PortMbps, Rx("1000|гигабит|1 ?Гбит").IsMatch(net) ? 1000 : Rx("100").IsMatch(net) ? 100 : (double?)null);
        r.Put(Param.RaidLevels, r.Has(@"RAID[^\n]{0,14}: ?нет") ? "нет" : Rx(@"RAID ?\d[\d, /и+RAID]*").Match(r.All) is { Success: true } raid ? raid.Value.Trim(' ', ',', '/', 'и') : null);
        r.Put(Param.BncPorts, r.Num(@"аналогов\w* (?:видео ?вход|вход видео)[^\d\n]{0,10}(\d{1,2})") ?? r.Num(@"(?:аналогов|HDTVI|TVI)[^\n]{0,40}?(\d{1,2})[^\n]{0,24}BNC"));
        Rack(r);
    }

    /// <summary>Бюджет PoE и предел порта. Если порты разной мощности, берётся меньший предел: он верен для любого порта.</summary>
    private static void Poe(Reader r)
    {
        const string watt = @"(\d{2,4}(?:\.\d+)?) ?(?:Вт|W)\b";
        r.Put(Param.PoeBudgetW, r.Num("PoE|бюджет", @"общ\w*[^\n\d]{0,45}" + watt) ?? r.Num("бюджет", @"бюджет[^\n\d]{0,45}" + watt) ?? r.Num("бюджет", watt + @"[^\n\d]{0,16}бюджет")
            ?? r.Num(@"(?:доступн|максимальн|выходн)\w* мощност\w+ PoE|потенциал PoE", "PoE[^\\n\\d]{0,8}" + watt, "на порт|порта"));
        const string one = @"мощност\w* (?:PoE )?(?:на )?(?:каждый |один |1 )?порт\w*[^\n]{0,30}?(\d{2}(?:\.\d)?) ?(?:Вт|W)\b|(\d{2}(?:\.\d)?) ?(?:Вт|W)[^\n\d]{0,12}(?:на|для) (?:каждый |каждого |один |одного |1 )?порт|PoE порты: (\d{2}(?:\.\d)?) ?(?:Вт|W)\b";
        double[] each = r.Has("Hi-?PoE|HPoE") ? [] : [.. r.Lines.SelectMany(l => Rx(one).Matches(l)).Select(m => Reader.Value(m)).OfType<double>().Where(v => v >= 10)];
        if (each.Length > 0) r.Put(Param.PoePerPortW, each.Min());
        // Стандарт называет предел сам: 802.3af — 15,4 Вт на порту, 802.3at — 30 Вт. У 802.3bt предел зависит от типа.
        else if (r.Has(@"802\.3 ?at|af ?/ ?at|at ?/ ?af")) r.Put(Param.PoePerPortW, 30, "стандарт 802.3at");
        else if (r.Has(@"802\.3 ?af") && !r.Has(@"802\.3 ?bt")) r.Put(Param.PoePerPortW, 15.4, "стандарт 802.3af");
    }

    private static void Switch(Reader r)
    {
        Ports(r);
        bool poe = r.Has("PoE");
        if (poe) Poe(r);
        else if (r.Specs.ContainsKey(Param.Ports)) r.Put(Param.PoePorts, 0);
        // Потребление «с полной нагрузкой» включает питание камер, а программа прибавляет его сама: нужно собственное.
        r.Put(Param.MainsW, poe ? r.Num("ожидан|собственн", @"(?:ожидан|собственн)[^\n\d]{0,20}(\d{1,3}(?:\.\d+)?) ?(?:Вт|W)\b") : r.Num("потребл", @"(\d{1,3}(?:\.\d+)?) ?(?:Вт|W)\b", "ожидан"));
        Rack(r);
    }

    /// <summary>
    /// Считает порты по строке с их перечнем: «16 PoE 10/100M RJ45, 2 комбо-порта». Комбинированный порт работает как RJ-45 или SFP:
    /// он виден в обоих числах, а источник об этом напоминает.
    /// </summary>
    private static void Ports(Reader r)
    {
        const string count = @"^\W*(\d{1,2})(?![\d./]*\d)(?! ?(?:[MGМГ]\b|[мг]бит|GE|Gb|Вт|W))(?:x| x|-)? ?(?=[^,;]*(?:порт|PoE|RJ|SFP|гигаб|gigabit|комбо|комби|uplink|base|мбит|mbps|\bLAN|\bWAN|слот))",
            range = @"^\W*(\d{1,2}) ?~ ?(\d{1,2}) (?=\d|SFP|RJ|PoE)", noise = @"индикат|светодиод|\bled|\blink|\bpwr|реле|молни|пин|контакт питан";
        var parts = new List<string>();
        var used = new HashSet<int>();
        void Take(int at, string rest)
        {
            if (rest.Length > 0 && used.Add(at)) parts.Add(rest);
            for (int i = at + 1; i < r.Lines.Length && (Rx(count).IsMatch(r.Lines[i]) || Rx(@"^(?:восходящ|uplink)[^\d]*\d+ ?x").IsMatch(r.Lines[i])) && !Rx(noise).IsMatch(r.Lines[i]); i++) if (used.Add(i)) parts.Add(r.Lines[i]);
        }
        void Scan(string key, string not = "\\b\\B")
        {
            for (int i = 0; i < r.Lines.Length; i++)
                if (Rx(key).IsMatch(r.Lines[i]) && !Rx(not).IsMatch(r.Lines[i])) Take(i, Rx(@"^[^\d]*").Replace(r.Lines[i], "", 1));
        }
        int first = 0;
        while (parts.Count == 0 && (first = Array.FindIndex(r.Lines, first, l => Rx(@"^(?:(?:общее )?количество портов|порты|номер порта|интерфейсы?|фиксированные порты|ethernet[- ]порты|порты ethernet|описание портов)\b(?! ?PoE)(?! \(PoE)(?! (?:нисх|восх|downl|upl|каск|управ|для|с |с высок|данных))(?!:? ?\d{1,2} ?(?:-|~|и|по) ?\d)").IsMatch(l))) >= 0)
        {
            Take(first, Rx(@"^[^\d]*").Replace(r.Lines[first], "", 1));
            if (!parts.Any(p => Rx(count).IsMatch(p))) { parts.Clear(); used.Clear(); }
            if (++first >= r.Lines.Length) break;
        }
        if (parts.Count == 0) Scan(@"^(?:нисходящ|восходящ|uplink|порты? (?:нисх|восх|downl|uplink|каскад|для соединен|для подключ))", "скорост|расстоян");
        if (parts.Count == 0) parts.AddRange(r.Lines.Where(l => Rx(count).IsMatch(l) && !Rx(noise + @"|скорост|расстоян|режим|\d ?-? ?портов\w+ [^\n]*коммутатор").IsMatch(l)));
        if (parts.Count == 0 && r.Lines.FirstOrDefault(l => Rx(@"\d{1,2} ?(?:x|порт)[^\n]{0,60}(?:RJ|base|мбит|PoE)").IsMatch(l) && !Rx(noise + "|скорост|расстоян|режим").IsMatch(l)) is { } intro) parts.Add(Rx(@"^[^\d]*").Replace(intro, "", 1));

        double rj = 0, poe = 0, sfp = 0, combo = 0, speed = 0, fast = 0;
        foreach (string p in parts.SelectMany(t => Rx(@"[;,]| \+ | и (?=\d)|(?<=\)) (?=\d)|\. (?=\d)|(?=восходящ)|(?=uplink ports)|комбо с (?=\d)").Split(t)).Select(t => Rx(@"^(?:восходящ|uplink)[^\d]*").Replace(t.Trim(), "", 1)))
        {
            var span = Rx(range).Match(p);
            if ((span.Success ? Reader.Value(span, 2) - Reader.Value(span) + 1 : Reader.Value(Rx(count).Match(p))) is not { } n || n is < 1 or > 60 || Rx(@"консол|управлени|\bMGT|\bUSB|\bWAN/LAN").IsMatch(p)) continue;
            double mbps = Rx(@"10 ?(?:Гбит|G\b|GE|Gb)|SFP\+").IsMatch(p) ? 10000 : Rx(@"2\.5 ?G|2500").IsMatch(p) ? 2500 : Rx(@"1000|гигабит|gigabit|1 ?Гбит|1 ?G(?:E|\b)|\bGE\b").IsMatch(p) ? 1000 : Rx("100").IsMatch(p) ? 100 : 0;
            bool optical = Rx("SFP|оптич|оптовол|base-?[xf]").IsMatch(p), copper = Rx("RJ|ethernet|base-?t").IsMatch(p), both = Rx("комбо|комби").IsMatch(p);
            // «24 порта PoE» после «26 портов RJ45» — это часть уже сосчитанных.
            if (rj >= n && Rx("PoE").IsMatch(p) && mbps == 0 && !copper && !optical) { poe = Math.Max(poe, n); continue; }
            if (both) combo += n;
            if (optical || both) { sfp += n; fast = Math.Max(fast, mbps); }
            if (optical && !(both && copper)) continue;
            rj += n;
            if (Rx("PoE|данные/питани").IsMatch(p)) poe += n;
            // Скорость порта — у первых в перечне: к ним подключаются камеры.
            if (speed == 0) speed = mbps;
        }
        if (rj + sfp == 0) return;
        if (poe == 0 && r.Has("PoE") && (r.Num(@"PoE[- ]?порт\w*:? ?(?:порт\w* )?(?:с )?1 ?(?:-|~|по|до) ?(\d{1,2})|порт\w* PoE ?:? ?(?:PoE: )?(?:порт\w* )?(?:с )?1 ?(?:-|~|по|до) ?(\d{1,2})") ?? r.Num(@"порт\w* 1 ?(?:-|~|по) ?(\d{1,2})[^\n]{0,30}PoE")
            ?? r.Num(@"(\d{1,2}) (?:PoE[- ]порт|порт\w* PoE)|порт\w* PoE: (\d{1,2}) порт") ?? r.Num(@"PoE 1-(\d{1,2}):")) is { } fed && fed <= rj) poe = fed;
        string note = combo > 0 ? $"комбинированных портов {combo}, каждый работает как RJ-45 или SFP" : "";
        r.Put(Param.Ports, rj, note);
        if (poe > 0) r.Put(Param.PoePorts, poe);
        if (speed > 0) r.Put(Param.PortMbps, speed);
        r.Put(Param.SfpPorts, sfp, note);
        if (sfp > 0 && fast > 0) r.Put(Param.SfpMbps, fast);
    }
}
