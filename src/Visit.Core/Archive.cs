namespace Visit.Core;

/// <param name="Bytes">Объём за срок хранения; null — битрейт неизвестен.</param>
/// <param name="Always">Объём того же расписания без учёта доли движения.</param>
public sealed record StreamVolume(VideoStream Stream, double SecondsPerWeek, double Share, double? Bytes, double? Always);

/// <summary>Потребность и ёмкость хранилища. Байты; 1 ТБ = 10¹² байт.</summary>
public sealed record ArchiveResult(Device Recorder, Storage? Storage, double Days, IReadOnlyList<StreamVolume> Streams, double Sum, double Overhead, double Reserve, double? Usable, IReadOnlyList<string> Missing)
{
    public double Need => Sum + Overhead + Reserve;
    public double? Remainder => Usable - Need;
    /// <summary>Нехватка доказана уже известными потоками.</summary>
    public bool Short => Remainder is { } r && r < -1;
    public bool Estimated => Streams.Any(v => v.Stream.OnMotion);
}

/// <summary>Показатель нагрузки сервера или регистратора.</summary>
/// <param name="Load">null — часть исходных данных неизвестна, нулём не заменяется.</param>
public sealed record ServerLoad(string Name, string Unit, double? Load, double? Limit, IReadOnlyList<string> Missing)
{
    public bool Exceeded => Load is { } a && Limit is { } b && a > b + 1e-9;
}

public sealed record StorageOption(EquipmentModel Disk, int Count, RaidLevel Raid, double UsableBytes, double? Cost, string? Problem);

public static class Schedule
{
    private static readonly string[] Days = ["пн", "вт", "ср", "чт", "пт", "сб", "вс"];

    /// <summary>Разбирает запись вида «пн-пт 08:00-20:00; сб,вс 10:00-14:00». Пустая строка — круглосуточно.</summary>
    public static System.Collections.Immutable.ImmutableArray<RecordWindow> Parse(string text)
    {
        var list = new List<RecordWindow>();
        foreach (var part in text.ToLowerInvariant().Replace('–', '-').Replace('—', '-').Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            DomainException Wrong() => new($"Расписание «{part}» не распознано. Пример: пн-пт 08:00-20:00; сб,вс 10:00-14:00.");
            string rest = part.Replace(" - ", "-").Replace("- ", "-").Replace(" -", "-").Replace(", ", ",");
            var words = rest.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (words.Length is < 1 or > 2) throw Wrong();
            int days = words.Length == 1 || words[0] == "ежедневно" ? 127 : 0;
            if (days == 0)
                foreach (var d in words[0].Split(','))
                {
                    var ends = d.Split('-');
                    int a = Array.IndexOf(Days, ends[0]), b = Array.IndexOf(Days, ends[^1]);
                    if (a < 0 || b < 0 || ends.Length > 2) throw Wrong();
                    for (int i = a; ; i = (i + 1) % 7) { days |= 1 << i; if (i == b) break; }
                }
            var time = words[^1].Split('-');
            if (time.Length != 2 || Minutes(time[0]) is not { } from || Minutes(time[1]) is not { } to || from == to || from == 1440) throw Wrong();
            // Интервал через полночь делится на два: вторая часть относится к следующему дню.
            if (from < to) { list.Add(new(days, from, to)); continue; }
            list.Add(new(days, from, 1440));
            if (to > 0) list.Add(new((days << 1 | days >> 6) & 127, 0, to));
        }
        return [.. list];

        static int? Minutes(string t)
        {
            var p = t.Split(':');
            return p.Length == 2 && int.TryParse(p[0], out int h) && int.TryParse(p[1], out int m) && h is >= 0 and <= 24 && m is >= 0 and < 60 && h * 60 + m <= 1440 ? h * 60 + m : null;
        }
    }

    public static string Show(IReadOnlyCollection<RecordWindow> windows) => string.Join("; ", windows.Select(w =>
    {
        string days = w.Days == 127 ? "" : w.Days == 31 ? "пн-пт " : string.Join(",", Enumerable.Range(0, 7).Where(i => (w.Days >> i & 1) == 1).Select(i => Days[i])) + " ";
        return $"{days}{w.From / 60:00}:{w.From % 60:00}-{w.To / 60:00}:{w.To % 60:00}";
    }));
}

public static class Archive
{
    public const double Tb = 1e12, Gb = 1e9;
    public static string RaidName(RaidLevel r) => r switch { RaidLevel.None => "Без RAID", RaidLevel.Mirror => "Зеркало (RAID 1)", RaidLevel.Raid5 => "RAID 5", RaidLevel.Raid6 => "RAID 6", _ => "RAID 10" };
    public static string CodecName(Codec c) => c switch { Codec.H264 => "H.264", Codec.H265 => "H.265", _ => "H.265+" };
    public static string Show(double bytes) => bytes >= Tb ? $"{bytes / Tb:0.##} ТБ" : $"{bytes / Gb:0.##} ГБ";

    /// <summary>Секунды записи по дням недели. Пересечения расписаний одного потока объединяются.</summary>
    public static double[] SecondsByDay(IReadOnlyCollection<RecordWindow> windows)
    {
        if (windows.Count == 0) return [.. Enumerable.Repeat(86400.0, 7)];
        return [.. Enumerable.Range(0, 7).Select(day =>
        {
            double total = 0;
            int end = 0;
            foreach (var w in windows.Where(w => (w.Days >> day & 1) == 1).OrderBy(w => w.From))
            {
                int from = Math.Max(w.From, end);
                if (w.To > from) { total += (w.To - from) * 60; end = w.To; }
            }
            return total;
        })];
    }

    /// <summary>Наибольшая длительность записи за любые подряд идущие сутки срока хранения.</summary>
    public static double Seconds(IReadOnlyCollection<RecordWindow> windows, double days)
    {
        var week = SecondsByDay(windows);
        int whole = (int)Math.Floor(days);
        double rest = days - whole;
        return Enumerable.Range(0, 7).Max(start => whole / 7 * week.Sum() + Enumerable.Range(0, whole % 7).Sum(i => week[(start + i) % 7]) + rest * week[(start + whole) % 7]);
    }

    /// <summary>бит/с × секунды × доля активности / 8.</summary>
    public static double Bytes(double bitsPerSecond, double seconds, double share) => bitsPerSecond * seconds * share / 8;

    public static int MinDisks(RaidLevel r) => r switch { RaidLevel.None => 1, RaidLevel.Mirror => 2, RaidLevel.Raid5 => 3, _ => 4 };

    /// <summary>Полезная ёмкость одинаковых дисков, байт.</summary>
    public static double Usable(double diskTb, int count, RaidLevel raid)
    {
        if (count < MinDisks(raid)) throw new DomainException($"{RaidName(raid)}: нужно не меньше {MinDisks(raid)} дисков.");
        if (raid == RaidLevel.Raid10 && count % 2 == 1) throw new DomainException("RAID 10: число дисков должно быть чётным.");
        int data = raid switch { RaidLevel.None => count, RaidLevel.Mirror => 1, RaidLevel.Raid5 => count - 1, RaidLevel.Raid6 => count - 2, _ => count / 2 };
        return diskTb * data * Tb;
    }

    public static IReadOnlyList<Device> Recorders(ProjectState s) => [.. s.Devices.Values.Where(d => d.Type is DeviceType.Recorder or DeviceType.Server && d.IsActive()).OrderBy(d => d.Type).ThenBy(d => d.Number)];

    private static List<VideoStream> StreamsOf(ProjectState s, Guid recorder) =>
        [.. s.Streams.Values.Where(v => v.RecorderId == recorder && s.Devices.TryGetValue(v.CameraId, out var c) && c.IsActive()).OrderBy(v => v.Name, StringComparer.CurrentCulture)];

    public static ArchiveResult Calculate(ProjectState s, Device recorder)
    {
        var storage = s.Storages.Values.FirstOrDefault(x => x.RecorderId == recorder.Id);
        double days = storage?.RetentionDays ?? 0;
        var missing = new List<string>();
        var rows = new List<StreamVolume>();
        foreach (var v in StreamsOf(s, recorder.Id))
        {
            double seconds = Seconds(v.Windows, days), share = v.OnMotion ? v.ActivityPercent / 100 : 1;
            if (v.BitsPerSecond is null) missing.Add($"битрейт потока «{v.Name}»");
            rows.Add(new(v, SecondsByDay(v.Windows).Sum(), share, v.BitsPerSecond is { } b ? Bytes(b, seconds, share) : null, v.BitsPerSecond is { } a ? Bytes(a, seconds, 1) : null));
        }
        double sum = rows.Sum(r => r.Bytes ?? 0), overhead = sum * (s.Get(RuleKey.ArchiveOverhead) ?? 0) / 100, reserve = (sum + overhead) * (s.Get(RuleKey.ArchiveReserve) ?? 0) / 100;
        double? usable = null;
        if (storage is null) missing.Add("срок хранения и диски");
        else if (storage.DiskModelId is not { } id || !s.Models.TryGetValue(id, out var disk)) missing.Add("модель диска");
        else if (disk[Param.CapacityTb] is not { } tb) missing.Add("ёмкость диска");
        else if (storage.DiskCount < MinDisks(storage.Raid) || storage.Raid == RaidLevel.Raid10 && storage.DiskCount % 2 == 1) missing.Add($"допустимое число дисков для «{RaidName(storage.Raid)}»");
        else usable = Usable(tb, storage.DiskCount, storage.Raid);
        return new(recorder, storage, days, rows, sum, overhead, reserve, usable, missing);
    }

    /// <summary>Нагрузка на каналы, сеть, процессор и память.</summary>
    public static IReadOnlyList<ServerLoad> Loads(ProjectState s, Device recorder)
    {
        var m = s.ModelOf(recorder);
        var streams = StreamsOf(s, recorder.Id);
        string[] unknown = [.. streams.Where(v => v.BitsPerSecond is null).Select(v => $"битрейт потока «{v.Name}»")];
        string[] Lack(params Param[] p) => [.. p.Where(x => m?[x] is null).Select(x => Params.Name(x).ToLowerInvariant())];
        var list = new List<ServerLoad>
        {
            new("Каналы", "шт", streams.Select(v => v.CameraId).Distinct().Count(), m?[Param.Channels], Lack(Param.Channels)),
            new("Входящий поток", "Мбит/с", unknown.Length > 0 ? null : streams.Sum(v => v.BitsPerSecond!.Value) / 1e6, m?[Param.InputMbps], [.. Lack(Param.InputMbps), .. unknown]),
        };
        if (recorder.Type != DeviceType.Server) return list;
        list.Add(new("Процессор", "%", m?[Param.CpuPerStream] * streams.Count, 100, Lack(Param.CpuPerStream)));
        list.Add(new("Память", "ГБ", m?[Param.RamBaseGb] + m?[Param.RamPerStreamGb] * streams.Count, m?[Param.RamGb], Lack(Param.RamBaseGb, Param.RamPerStreamGb, Param.RamGb)));
        return list;
    }

    /// <summary>Несовместимость дисков с регистратором словами; null — противоречий в известных данных нет.</summary>
    public static string? Mismatch(EquipmentModel? recorder, EquipmentModel disk, int count, RaidLevel raid)
    {
        if (recorder?[Param.DiskBays] is { } bays && count > bays) return $"дисков {count}, мест {bays:0}";
        if (recorder?[Param.DiskMaxTb] is { } max && disk[Param.CapacityTb] is { } tb && tb > max) return $"диск {tb:0.##} ТБ больше предела {max:0.##} ТБ";
        if (raid != RaidLevel.None && recorder?.Text(Param.RaidLevels) is { } levels)
        {
            string number = raid switch { RaidLevel.Mirror => "1", RaidLevel.Raid5 => "5", RaidLevel.Raid6 => "6", _ => "10" };
            if (!System.Text.RegularExpressions.Regex.Matches(levels, @"\d+").Any(x => x.Value == number)) return $"регистратор не поддерживает {RaidName(raid)}";
        }
        return null;
    }

    /// <summary>Наименьшее число дисков каждой модели для нужного объёма.</summary>
    public static IReadOnlyList<StorageOption> Options(ProjectState s, Device recorder, IEnumerable<EquipmentModel> disks, RaidLevel raid)
    {
        double need = Calculate(s, recorder).Need;
        var list = new List<StorageOption>();
        foreach (var d in disks.Where(d => d.Type == DeviceType.Disk && d[Param.CapacityTb] > 0))
        {
            double tb = d[Param.CapacityTb]!.Value;
            int count = MinDisks(raid), step = raid == RaidLevel.Raid10 ? 2 : 1;
            while (raid != RaidLevel.Mirror && Usable(tb, count, raid) < need - 1 && count < 200) count += step;
            double usable = Usable(tb, count, raid);
            list.Add(new(d, count, raid, usable, d[Param.PurchasePrice] * count, usable < need - 1 ? "ёмкости не хватает" : Mismatch(s.ModelOf(recorder), d, count, raid)));
        }
        return [.. list.OrderBy(o => o.Problem is not null).ThenBy(o => o.Cost ?? double.MaxValue).ThenBy(o => o.Count)];
    }

    public static ProjectState SetStorage(ProjectState s, Guid recorder, Func<Storage, Storage> change)
    {
        var old = s.Storages.Values.FirstOrDefault(x => x.RecorderId == recorder) ?? new(Guid.NewGuid(), recorder, 30, null, 1, RaidLevel.None);
        var next = change(old);
        if (!(next.RetentionDays > 0) || next.RetentionDays > 3650) throw new DomainException("Срок хранения — от 1 до 3650 дней.");
        if (next.DiskCount < 0) throw new DomainException("Число дисков не может быть отрицательным.");
        return s with { Storages = s.Storages.SetItem(next.Id, next) };
    }

    /// <summary>Создаёт потоки камерам, у которых их нет. Параметры берутся из модели; неизвестные остаются пустыми.</summary>
    public static ProjectState AddStreams(ProjectState s, Guid recorder)
    {
        var have = s.Streams.Values.Select(v => v.CameraId).ToHashSet();
        var streams = s.Streams.ToBuilder();
        foreach (var c in s.Devices.Values.Where(d => d.Type == DeviceType.Camera && d.IsActive() && !have.Contains(d.Id)))
        {
            var m = s.ModelOf(c);
            var v = new VideoStream(Guid.NewGuid(), c.Id, c.Name, m?[Param.BitrateMbps] * 1e6, (int?)m?[Param.ResolutionX], (int?)m?[Param.ResolutionY], m?[Param.Fps], Codec.H265, false, 100, recorder);
            streams.Add(v.Id, v);
        }
        return s with { Streams = streams.ToImmutable() };
    }
}

/// <param name="Hours">Время работы; null — энергия или нагрузка неизвестны.</param>
/// <param name="Missing">Недостающие данные. Неизвестная нагрузка не заменяется нулём.</param>
public sealed record UpsResult(Device Ups, double LoadW, double ReserveW, double? EnergyWh, double? LimitW, double? TargetHours, IReadOnlyList<string> Missing)
{
    public double Need => LoadW + ReserveW;
    public double? Hours => EnergyWh is { } e && Need > 0 ? e / Need : null;
    public double? Shortage => Hours is { } h && TargetHours is { } t && h < t - 1e-9 ? t - h : null;
    public bool Overloaded => LimitW is { } l && Need > l + 1e-9;
}

public static class Ups
{
    /// <summary>Потребление устройства от сети, включая отдаваемую нагрузку PoE.</summary>
    public static double? Mains(ProjectState s, NetworkMap net, Device d) =>
        s.ModelOf(d)?[Param.MainsW] is { } own ? own + (d.Type is DeviceType.Switch or DeviceType.Recorder && net.Budget(d) is { } b ? b.Load : 0) : null;

    public static UpsResult Calculate(ProjectState s, NetworkMap net, Device ups)
    {
        var m = s.ModelOf(ups);
        var missing = new List<string>();
        double load = ups.Info.OtherLoadW;
        foreach (var d in s.Devices.Values.Where(d => d.Info.UpsId == ups.Id && d.IsActive()).OrderBy(d => d.Name, StringComparer.CurrentCulture))
            if (Mains(s, net, d) is { } w) load += w; else missing.Add($"потребление «{d.Name}»");
        double? energy = m?[Param.EnergyWh];
        if (energy is null) missing.Add("доступная энергия ИБП");
        if (ups.Info.BatteryCount > 0)
        {
            if (ups.Info.BatteryModelId is { } id && s.Models.GetValueOrDefault(id)?[Param.EnergyWh] is { } each) energy += each * ups.Info.BatteryCount;
            else { missing.Add("энергия дополнительного аккумулятора"); energy = null; }
        }
        if (m?[Param.OutputW] is null) missing.Add("наибольшая нагрузка ИБП");
        if (ups.Info.TargetHours is null) missing.Add("требуемое время работы");
        return new(ups, load, load * (s.Get(RuleKey.UpsReserve) ?? 0) / 100, energy, m?[Param.OutputW], ups.Info.TargetHours, missing);
    }
}
