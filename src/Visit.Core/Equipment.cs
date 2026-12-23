using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace Visit.Core;

/// <summary>Характеристика модели. Имя хранится в файлах, поэтому не переименовывается.</summary>
public enum Param
{
    ResolutionX, ResolutionY, FocalMin, FocalMax, HfovWide, HfovTele, VfovWide, VfovTele, IrRange, MinLux, BitrateMbps, Fps,
    PowerType, PoePortW, PoeInputW, IpRating, IkRating,
    Ports, PoePorts, PoePerPortW, PoeBudgetW, PortMbps, SfpPorts, SfpMbps, BncPorts,
    Channels, InputMbps, DiskBays, DiskMaxTb, RaidLevels, CpuPerStream, RamGb, RamBaseGb, RamPerStreamGb,
    CapacityTb, DiskFormat,
    Units, DepthMm, MaxLoadKg, CoolingW, SupplyW, Mounting,
    HeightU, MassKg, MainsW, HeatW,
    EnergyWh, OutputW, Outlets,
    RangeM, LinkMbps, Fiber,
    TxPowerDbm, GainDbi, FrequencyMhz,
    PurchasePrice, SalePrice,
}

/// <param name="Text">Значение — текст, а не число.</param>
public sealed record ParamInfo(Param Key, string Name, string Unit, bool Text, DeviceType[] Types);

/// <summary>Значение характеристики и его источник. Отсутствие записи означает «неизвестно», а не ноль.</summary>
public sealed record Spec(double? Value, string? Text, string Source)
{
    public string Show(string unit) => Value is { } v ? $"{v:0.###} {unit}".TrimEnd() : Text ?? "";
}

/// <summary>У кого товар покупают. Служебные сведения: в документы заказчика они не попадают.</summary>
/// <param name="Article">Артикул поставщика, по которому делают заказ.</param>
public sealed record SupplierRef(string Name, string Article);

/// <summary>Модель оборудования. В проекте хранится снимок: правка каталога его не меняет.</summary>
public sealed record EquipmentModel(Guid Id, DeviceType Type, string Brand, string Name, ImmutableSortedDictionary<Param, Spec> Specs) : IEntity
{
    public string Note { get; init; } = "";
    /// <summary>Вложение проекта с фотографией.</summary>
    public Guid? PhotoId { get; init; }
    /// <summary>Фотография карточки в каталоге. В проекте она становится вложением.</summary>
    public string? PhotoFile { get; init; }
    /// <summary>Поставщик карточки из его каталога; null — своя карточка.</summary>
    /// <remarks>Пустое поле не пишется, поэтому отпечатки редакций, утверждённых в прежних версиях, остаются действительными.</remarks>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public SupplierRef? Supplier { get; init; }

    [JsonIgnore] public string Title => $"{Brand} {Name}".Trim();
    public double? this[Param p] => Specs.GetValueOrDefault(p)?.Value;
    public string? Text(Param p) => Specs.GetValueOrDefault(p) is { } s ? s.Text ?? s.Value?.ToString("0.###") : null;
    public string SourceOf(Param p) => Specs.GetValueOrDefault(p)?.Source ?? "";
    public EquipmentModel With(Param p, double? value, string source) => this with { Specs = value is null ? Specs.Remove(p) : Specs.SetItem(p, new(value, null, source)) };
    public EquipmentModel With(Param p, string? text, string source) => this with { Specs = string.IsNullOrWhiteSpace(text) ? Specs.Remove(p) : Specs.SetItem(p, new(null, text.Trim(), source)) };

    public static EquipmentModel Create(DeviceType type, string brand, string name, string source, params (Param Key, object Value)[] specs)
    {
        var m = new EquipmentModel(Guid.NewGuid(), type, brand, name, ImmutableSortedDictionary<Param, Spec>.Empty);
        foreach (var (key, value) in specs) m = value is string t ? m.With(key, t, source) : m.With(key, Convert.ToDouble(value, System.Globalization.CultureInfo.InvariantCulture), source);
        return m;
    }
}

public static class Params
{
    private static readonly DeviceType[] Recorders = [DeviceType.Recorder, DeviceType.Server];
    private static readonly DeviceType[] Rack = [DeviceType.Switch, DeviceType.Recorder, DeviceType.Server, DeviceType.Ups, DeviceType.PatchPanel, DeviceType.Organizer, DeviceType.OpticalCross, DeviceType.Pdu, DeviceType.Fan, DeviceType.Shelf];
    private static readonly DeviceType[] Loads = [DeviceType.Camera, DeviceType.AccessPoint, DeviceType.DoorPhone, DeviceType.Phone, DeviceType.RadioBridge, DeviceType.PoeExtender];
    private static readonly DeviceType[] Any = [.. Enum.GetValues<DeviceType>().Append(DeviceType.Sfp).Distinct()];

    public static readonly IReadOnlyList<ParamInfo> All =
    [
        new(Param.ResolutionX, "Разрешение по ширине", "пикс.", false, [DeviceType.Camera]), new(Param.ResolutionY, "Разрешение по высоте", "пикс.", false, [DeviceType.Camera]),
        new(Param.FocalMin, "Фокусное расстояние, наименьшее", "мм", false, [DeviceType.Camera]), new(Param.FocalMax, "Фокусное расстояние, наибольшее", "мм", false, [DeviceType.Camera]),
        new(Param.HfovWide, "Угол по горизонтали, широкий", "°", false, [DeviceType.Camera]), new(Param.HfovTele, "Угол по горизонтали, узкий", "°", false, [DeviceType.Camera]),
        new(Param.VfovWide, "Угол по вертикали, широкий", "°", false, [DeviceType.Camera]), new(Param.VfovTele, "Угол по вертикали, узкий", "°", false, [DeviceType.Camera]),
        new(Param.IrRange, "Дальность подсветки", "м", false, [DeviceType.Camera]), new(Param.MinLux, "Наименьшая освещённость", "лк", false, [DeviceType.Camera]),
        new(Param.BitrateMbps, "Битрейт основного потока", "Мбит/с", false, [DeviceType.Camera]), new(Param.Fps, "Частота кадров", "к/с", false, [DeviceType.Camera]),
        new(Param.PowerType, "Тип питания", "", true, Loads), new(Param.PoePortW, "Мощность PoE на порту коммутатора", "Вт", false, Loads), new(Param.PoeInputW, "Мощность PoE на входе устройства", "Вт", false, Loads),
        new(Param.IpRating, "Класс IP", "", true, Loads), new(Param.IkRating, "Класс IK", "", true, Loads),
        new(Param.Ports, "Порты RJ-45", "шт", false, [DeviceType.Switch, .. Recorders, DeviceType.PatchPanel, DeviceType.OpticalCross, .. Loads, DeviceType.Socket]),
        new(Param.PoePorts, "Из них с PoE", "шт", false, [DeviceType.Switch, .. Recorders]), new(Param.PoePerPortW, "Предел PoE на порт", "Вт", false, [DeviceType.Switch, .. Recorders, DeviceType.PoeExtender]),
        new(Param.PoeBudgetW, "Общий бюджет PoE", "Вт", false, [DeviceType.Switch, .. Recorders]), new(Param.PortMbps, "Скорость порта", "Мбит/с", false, [DeviceType.Switch, .. Recorders, .. Loads]),
        new(Param.SfpPorts, "Порты SFP", "шт", false, [DeviceType.Switch, .. Recorders]), new(Param.SfpMbps, "Скорость порта SFP", "Мбит/с", false, [DeviceType.Switch, .. Recorders]),
        new(Param.BncPorts, "Входы BNC", "шт", false, [DeviceType.Recorder]),
        new(Param.Channels, "Каналы записи", "шт", false, Recorders), new(Param.InputMbps, "Входящий поток, предел", "Мбит/с", false, Recorders), new(Param.DiskBays, "Места для дисков", "шт", false, Recorders),
        new(Param.DiskMaxTb, "Наибольший диск", "ТБ", false, Recorders), new(Param.RaidLevels, "Поддерживаемые RAID", "", true, Recorders), new(Param.CpuPerStream, "Загрузка процессора на поток", "%", false, [DeviceType.Server]),
        new(Param.RamGb, "Память", "ГБ", false, [DeviceType.Server]), new(Param.RamBaseGb, "Память для системы и программы", "ГБ", false, [DeviceType.Server]), new(Param.RamPerStreamGb, "Память на поток", "ГБ", false, [DeviceType.Server]),
        new(Param.CapacityTb, "Ёмкость", "ТБ", false, [DeviceType.Disk]), new(Param.DiskFormat, "Форм-фактор", "", true, [DeviceType.Disk]),
        new(Param.Units, "Высота шкафа", "U", false, [DeviceType.Cabinet]), new(Param.DepthMm, "Глубина", "мм", false, [DeviceType.Cabinet, .. Rack]), new(Param.MaxLoadKg, "Допустимая нагрузка", "кг", false, [DeviceType.Cabinet]),
        new(Param.Mounting, "Исполнение", "", true, [DeviceType.Cabinet]), new(Param.CoolingW, "Отвод тепла", "Вт", false, [DeviceType.Cabinet, DeviceType.Fan]), new(Param.SupplyW, "Подведённая мощность", "Вт", false, [DeviceType.Cabinet, DeviceType.Pdu]),
        new(Param.HeightU, "Высота в стойке", "U", false, Rack), new(Param.MassKg, "Масса", "кг", false, Rack), new(Param.MainsW, "Потребление от сети", "Вт", false, Rack), new(Param.HeatW, "Тепловыделение", "Вт", false, Rack),
        new(Param.EnergyWh, "Доступная энергия на выходе", "Вт·ч", false, [DeviceType.Ups, DeviceType.Battery]), new(Param.OutputW, "Наибольшая нагрузка", "Вт", false, [DeviceType.Ups]), new(Param.Outlets, "Розетки", "шт", false, [DeviceType.Pdu]),
        new(Param.RangeM, "Дальность", "м", false, [DeviceType.Sfp, DeviceType.RadioBridge]), new(Param.LinkMbps, "Скорость канала", "Мбит/с", false, [DeviceType.Sfp, DeviceType.RadioBridge]), new(Param.Fiber, "Тип волокна", "", true, [DeviceType.Sfp]),
        new(Param.TxPowerDbm, "Мощность передатчика", "дБм", false, [DeviceType.AccessPoint]), new(Param.GainDbi, "Усиление антенны", "дБи", false, [DeviceType.AccessPoint]), new(Param.FrequencyMhz, "Частота", "МГц", false, [DeviceType.AccessPoint]),
        new(Param.PurchasePrice, "Закупочная цена", "₸", false, Any), new(Param.SalePrice, "Продажная цена", "₸", false, Any),
    ];

    private static readonly Dictionary<Param, ParamInfo> Index = All.ToDictionary(p => p.Key);
    public static ParamInfo Info(Param p) => Index[p];
    public static string Name(Param p) => Index[p].Name;
    public static IEnumerable<ParamInfo> For(DeviceType t) => All.Where(p => p.Types.Contains(t));
    public static string Unit(Param p) => Index[p].Unit;
}

/// <summary>Откуда берётся оборудование.</summary>
public enum Supply { Purchase, Existing, Customer, Contractor }
/// <summary>Текущее состояние независимо от источника и назначенной работы.</summary>
public enum Condition { New, Working, Faulty, Unknown }
/// <summary>Работа, назначенная инженером. Replace — устройство снимается, его место занимает новое.</summary>
public enum Work { None, Install, Move, Setup, Dismantle, Replace }

/// <summary>Место установки до переноса.</summary>
public sealed record Placement(Guid FloorId, double X, double Y, double Z);

/// <summary>Порт: владелец и номер, начиная с 1.</summary>
public readonly record struct PortRef(Guid DeviceId, int Number);

/// <summary>Инженерные данные устройства. Значения по умолчанию означают «не задано».</summary>
public sealed record DeviceInfo
{
    public Guid? ModelId { get; init; }

    // Камера
    /// <summary>Наклон вниз от горизонтали, °.</summary>
    public double TiltDeg { get; init; } = 15;
    /// <summary>Выбранное фокусное расстояние, мм; null — наименьшее.</summary>
    public double? FocalMm { get; init; }

    // Сеть и питание
    public string? Ip { get; init; }
    /// <summary>Сеть; null — первая сеть проекта.</summary>
    public Guid? NetworkId { get; init; }
    /// <summary>Порты, занятые оборудованием, которого нет в проекте.</summary>
    public ImmutableArray<int> BusyPorts { get; init; } = [];
    /// <summary>Нагрузка PoE или ИБП от оборудования, которого нет в проекте, Вт.</summary>
    public double OtherLoadW { get; init; }
    /// <summary>ИБП, от которого питается устройство.</summary>
    public Guid? UpsId { get; init; }
    public Guid? BatteryModelId { get; init; }
    public int BatteryCount { get; init; }
    /// <summary>Требуемое время автономной работы ИБП, ч.</summary>
    public double? TargetHours { get; init; }

    // Место в шкафу
    /// <summary>Нижний юнит, начиная с 1 снизу; null — не размещено.</summary>
    public int? RackU { get; init; }
    /// <summary>Крепится к задним стойкам.</summary>
    public bool RackRear { get; init; }

    // Модернизация
    public Supply Supply { get; init; }
    public Condition Condition { get; init; }
    public Work Work { get; init; } = Work.Install;
    /// <summary>Идентификатор оборудования в учёте заказчика.</summary>
    public string? ExternalId { get; init; }
    public string Place { get; init; } = "";
    /// <summary>Устройство, которое заменяет это.</summary>
    public Guid? ReplacesId { get; init; }
    public Placement? MovedFrom { get; init; }
}

/// <summary>Признак состояния: цвет всегда сопровождается подписью.</summary>
public sealed record StatusMark(string Text, string Color);

public static class Statuses
{
    public static string Name(Supply x) => x switch { Supply.Purchase => "Закупка", Supply.Existing => "Уже на объекте", Supply.Customer => "Поставка заказчика", _ => "В наличии у исполнителя" };
    public static string Name(Condition x) => x switch { Condition.New => "Новое", Condition.Working => "Исправно", Condition.Faulty => "Неисправно", _ => "Не проверено" };
    public static string Name(Work x) => x switch { Work.None => "Не требуется", Work.Install => "Монтаж", Work.Move => "Перенос", Work.Setup => "Настройка", Work.Dismantle => "Демонтаж", _ => "Замена" };

    /// <summary>Источник и назначенная работа показываются отдельными признаками.</summary>
    public static IReadOnlyList<StatusMark> Marks(DeviceInfo d)
    {
        var list = new List<StatusMark>
        {
            d.Supply switch
            {
                Supply.Purchase => new("Закупка", "#1F7A4D"), Supply.Existing => new("Уже установлено", "#1F6FEB"),
                Supply.Customer => new("Поставка заказчика", "#B58900"), _ => new("У исполнителя", "#7A3EB1"),
            },
        };
        if (d.Work == Work.Move) list.Add(new("Перенос", "#D9680F"));
        if (d.Work is Work.Dismantle or Work.Replace) list.Add(new(Name(d.Work), "#C62828"));
        if (d.Condition == Condition.Faulty) list.Add(new("Неисправно", "#C62828"));
        return list;
    }

    /// <summary>Остаётся ли устройство на объекте после работ.</summary>
    public static bool IsActive(this Device d) => d.Info.Work is not (Work.Dismantle or Work.Replace);
    /// <summary>Было ли устройство на объекте до работ.</summary>
    public static bool WasBefore(this Device d) => d.Info.Supply == Supply.Existing;
}

/// <summary>Цвета патч-кордов: название хранится в проекте и печатается в таблицах.</summary>
public static class LinkColors
{
    public static readonly Dictionary<string, string> All = new() { [""] = "#5A6873", ["серый"] = "#8A949C", ["синий"] = "#1F6FEB", ["красный"] = "#C62828", ["зелёный"] = "#1F7A4D", ["жёлтый"] = "#D9A400", ["чёрный"] = "#1D2830", ["белый"] = "#BFC7CD" };
    public static string Of(PortState x) => x switch { PortState.Free => "#2E8B57", PortState.Busy => "#1F6FEB", PortState.Reserved => "#8A949C", _ => "#E5392B" };
    public static string Of(Link k) => k.Color.Length == 0 ? "#1F6FEB" : All.GetValueOrDefault(k.Color, "#1F6FEB");
}

/// <summary>Соединение без кабельной линии: патч-корд внутри шкафа или радиоканал.</summary>
public enum LinkKind { Patch, Radio }
/// <param name="Length">Длина патч-корда, заданная вручную, м; null — по расположению в шкафу.</param>
public sealed record Link(Guid Id, LinkKind Kind, PortRef A, PortRef B, double? Length, string Color) : IEntity;

/// <summary>Сеть проекта. Адреса сравниваются только внутри одной сети.</summary>
public sealed record IpNetwork(Guid Id, string Name, string Subnet, string Gateway, int Order) : IEntity;

public enum Codec { H264, H265, H265Plus }

/// <summary>Интервал записи. Days — биты дней недели, понедельник — младший. Минуты от начала суток, конец не входит.</summary>
public readonly record struct RecordWindow(int Days, int From, int To);

/// <param name="BitsPerSecond">Битрейт; null — неизвестен.</param>
/// <param name="ActivityPercent">Принятая доля движения; действует только при записи по движению.</param>
public sealed record VideoStream(Guid Id, Guid CameraId, string Name, double? BitsPerSecond, int? Width, int? Height, double? Fps, Codec Codec, bool OnMotion, double ActivityPercent, Guid? RecorderId) : IEntity
{
    /// <summary>Расписание; пусто — круглосуточно.</summary>
    public ImmutableArray<RecordWindow> Windows { get; init; } = [];
}

public enum RaidLevel { None, Mirror, Raid5, Raid6, Raid10 }

/// <summary>Хранилище регистратора или сервера.</summary>
public sealed record Storage(Guid Id, Guid RecorderId, double RetentionDays, Guid? DiskModelId, int DiskCount, RaidLevel Raid) : IEntity;

public enum RuleKey
{
    DoriDetection, DoriObservation, DoriRecognition, DoriIdentification,
    WifiThreshold, WifiExponent, WifiWallLoss,
    PoeReservePercent, PoeReserveW, PoeCableLoss, TrunkLimit,
    ArchiveOverhead, ArchiveReserve, UpsReserve, RackReserve, PatchSlack,
}

/// <summary>Порог инженерного профиля. Пустое значение: проверка не выполняется.</summary>
public sealed record Rule(Guid Id, RuleKey Key, double? Value, string Source) : IEntity;

/// <summary>Профиль правил объекта. Версия растёт при каждой правке.</summary>
public sealed record RuleProfile(string Name = "Предварительный", int Version = 1, bool Approved = false);

public static class Rules
{
    public sealed record Info(string Name, string Unit, string Base, string Scope);

    public static Info Of(RuleKey k) => k switch
    {
        RuleKey.DoriDetection => new("Обнаружение", "пикс./м", "плотность на высоте наблюдения", "камеры"),
        RuleKey.DoriObservation => new("Наблюдение", "пикс./м", "плотность на высоте наблюдения", "камеры"),
        RuleKey.DoriRecognition => new("Распознавание", "пикс./м", "плотность на высоте наблюдения", "камеры"),
        RuleKey.DoriIdentification => new("Идентификация", "пикс./м", "плотность на высоте наблюдения", "камеры"),
        RuleKey.WifiThreshold => new("Порог сигнала Wi-Fi", "дБм", "уровень в контрольной точке", "Wi-Fi"),
        RuleKey.WifiExponent => new("Показатель затухания Wi-Fi", "", "10·n·lg(расстояние)", "Wi-Fi"),
        RuleKey.WifiWallLoss => new("Затухание в одной стене", "дБ", "число стен на прямой", "Wi-Fi"),
        RuleKey.PoeReservePercent => new("Резерв PoE", "%", "сверх расчётной нагрузки", "PoE"),
        RuleKey.PoeReserveW => new("Фиксированный резерв PoE", "Вт", "один раз на коммутатор", "PoE"),
        RuleKey.PoeCableLoss => new("Потери PoE в кабеле", "%", "от мощности на порту коммутатора", "PoE"),
        RuleKey.TrunkLimit => new("Предел загрузки магистрали", "%", "от скорости канала", "сеть"),
        RuleKey.ArchiveOverhead => new("Накладные расходы архива", "%", "сверх суммы потоков", "архив"),
        RuleKey.ArchiveReserve => new("Запас архива", "%", "сверх суммы с накладными", "архив"),
        RuleKey.UpsReserve => new("Резерв нагрузки ИБП", "%", "сверх расчётной нагрузки", "ИБП"),
        RuleKey.RackReserve => new("Резерв расширения шкафа", "%", "свободные юниты от высоты шкафа", "шкафы"),
        _ => new("Запас патч-корда", "м", "сверх расстояния между портами", "шкафы"),
    };

    public static double? Get(this ProjectState s, RuleKey k) => s.Rules.Values.FirstOrDefault(r => r.Key == k)?.Value;
    /// <summary>Источник правила для замечания: имя, версия профиля и основание.</summary>
    public static string SourceOf(this ProjectState s, RuleKey k) =>
        $"профиль «{s.Profile.Name}» в. {s.Profile.Version}: {s.Rules.Values.FirstOrDefault(r => r.Key == k)?.Source}{(s.Profile.Approved ? "" : " (не согласован)")}";

    /// <summary>Дополняет проект профилем правил и первой сетью. Значения согласованы решениями Р06 и Р07: резервы нулевые, порог Wi-Fi не задан.</summary>
    public static ProjectState WithEngineering(this ProjectState s)
    {
        const string dori = "IEC 62676-4, решение Р06", open = "решение Р07 от 22.12.2026";
        (RuleKey, double?, string)[] rules =
        [
            (RuleKey.DoriDetection, 25, dori), (RuleKey.DoriObservation, 62.5, dori), (RuleKey.DoriRecognition, 125, dori), (RuleKey.DoriIdentification, 250, dori),
            (RuleKey.WifiThreshold, null, "порог не задан, решение Р06 от 22.12.2026"), (RuleKey.WifiExponent, 3, "типовая модель для помещений, уточните"), (RuleKey.WifiWallLoss, 5, "типовая модель для помещений, уточните"),
            (RuleKey.PoeReservePercent, 0, open), (RuleKey.PoeReserveW, 0, open), (RuleKey.PoeCableLoss, 16, "IEEE 802.3: 15,4 Вт на порту дают 12,95 Вт на входе при 100 м"), (RuleKey.TrunkLimit, 100, "скорость канала"),
            (RuleKey.ArchiveOverhead, 0, open), (RuleKey.ArchiveReserve, 0, open), (RuleKey.UpsReserve, 0, open), (RuleKey.RackReserve, 0, open), (RuleKey.PatchSlack, 0.3, "типовое значение, уточните"),
        ];
        var net = new IpNetwork(Guid.NewGuid(), "Видеонаблюдение", "192.168.1.0/24", "192.168.1.1", 1);
        return s with
        {
            Profile = s.Rules.IsEmpty ? new RuleProfile("Базовый", 1, true) : s.Profile,
            Rules = s.Rules.IsEmpty ? rules.Select(r => new Rule(Guid.NewGuid(), r.Item1, r.Item2, r.Item3)).ToImmutableDictionary(r => r.Id) : s.Rules,
            Networks = s.Networks.IsEmpty ? s.Networks.Add(net.Id, net) : s.Networks,
        };
    }
}
