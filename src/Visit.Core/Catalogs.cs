using System.Collections.Immutable;

namespace Visit.Core;

/// <summary>Системы объекта по разделу 12 ТЗ. Каждой соответствует слой плана.</summary>
public enum SystemKind { Cctv, Scs, Access, Intercom, Wifi, Fire, Security, Paging, Telephony, Fiber, ServerRoom, Ups, Power }

public static class Systems
{
    public static readonly IReadOnlyList<SystemKind> All = Enum.GetValues<SystemKind>();

    public static string Name(SystemKind k) => k switch
    {
        SystemKind.Cctv => "Видеонаблюдение", SystemKind.Scs => "СКС", SystemKind.Access => "СКУД", SystemKind.Intercom => "Домофония",
        SystemKind.Wifi => "Wi-Fi", SystemKind.Fire => "Пожарная сигнализация", SystemKind.Security => "Охранная сигнализация",
        SystemKind.Paging => "Оповещение", SystemKind.Telephony => "IP-телефония", SystemKind.Fiber => "Оптоволоконная сеть",
        SystemKind.ServerRoom => "Серверная", SystemKind.Ups => "Бесперебойное питание", _ => "Электроснабжение",
    };

    /// <summary>Обозначение системы в маркировке линий.</summary>
    public static string Code(SystemKind k) => k switch
    {
        SystemKind.Cctv => "ВН", SystemKind.Scs => "СКС", SystemKind.Access => "СКУД", SystemKind.Intercom => "ДФ", SystemKind.Wifi => "WF",
        SystemKind.Fire => "ПС", SystemKind.Security => "ОС", SystemKind.Paging => "СО", SystemKind.Telephony => "ТЛ", SystemKind.Fiber => "ВОЛС",
        SystemKind.ServerRoom => "СРВ", SystemKind.Ups => "ИБП", _ => "ЭС",
    };

    public static string Color(SystemKind k) => k switch
    {
        SystemKind.Cctv => "#1F7A4D", SystemKind.Scs => "#1F6FEB", SystemKind.Access => "#7A3EB1", SystemKind.Intercom => "#0E8A92",
        SystemKind.Wifi => "#2B9FD9", SystemKind.Fire => "#C62828", SystemKind.Security => "#AD5B00", SystemKind.Paging => "#B03A78",
        SystemKind.Telephony => "#5B6B1F", SystemKind.Fiber => "#D18F00", SystemKind.ServerRoom => "#44546A", SystemKind.Ups => "#6D4C41", _ => "#8A1C1C",
    };

    public static SystemKind Default(DeviceType t) => t switch
    {
        DeviceType.Camera => SystemKind.Cctv, DeviceType.AccessPoint => SystemKind.Wifi, DeviceType.Reader => SystemKind.Access,
        DeviceType.DoorPhone => SystemKind.Intercom, DeviceType.FireDetector => SystemKind.Fire, DeviceType.MotionDetector => SystemKind.Security,
        DeviceType.Speaker => SystemKind.Paging, DeviceType.Phone => SystemKind.Telephony, DeviceType.PowerPoint => SystemKind.Power,
        DeviceType.Recorder => SystemKind.Cctv, DeviceType.Server => SystemKind.ServerRoom, DeviceType.Ups or DeviceType.Battery => SystemKind.Ups, DeviceType.OpticalCross or DeviceType.Sfp => SystemKind.Fiber,
        _ => SystemKind.Scs,
    };

    /// <summary>Система линии: выбранная инженером либо система оконечного устройства, а не шкафа или коммутатора.</summary>
    public static SystemKind Of(ProjectState s, CableLine l)
    {
        if (l.OwnSystem is { } own) return own;
        Device a = s.Devices[l.FromDeviceId], b = s.Devices[l.ToDeviceId];
        return (a.Type is DeviceType.Cabinet or DeviceType.Switch ? b : a).System;
    }
}

public enum PlanObjectKind
{
    Wall, Door, Window, Column, Stairs, Room, Forbidden, Passage,
    /// <summary>Мебель, стеллаж: закрывает обзор, кабелю не мешает.</summary>
    Obstacle,
    /// <summary>Зона наблюдения. Высота — высота наблюдения.</summary>
    Zone,
    /// <summary>Контрольная точка Wi-Fi, одна точка.</summary>
    WifiPoint,
}

/// <summary>
/// Подтверждённая инженером геометрия этажа; подложка в расчётах не участвует. Стена, дверь, окно и проход — две точки,
/// колонна, лестница, помещение и запретная зона — многоугольник.
/// </summary>
/// <param name="Size">Толщина стены или ширина прохода, м.</param>
/// <param name="Height">Высота от пола этажа, м.</param>
public sealed record PlanObject(Guid Id, Guid FloorId, PlanObjectKind Kind, string Name, ImmutableArray<Point2> Points, double Height, double Size) : IEntity
{
    /// <summary>Назначение зоны наблюдения.</summary>
    public ViewLevel Purpose { get; init; } = ViewLevel.Recognition;
    /// <summary>Зона без постоянного освещения: видимость ограничена подсветкой камеры.</summary>
    public bool Dark { get; init; }
    /// <summary>Измеренный уровень Wi-Fi, дБм; null — оценка по модели.</summary>
    public double? MeasuredDbm { get; init; }

    public bool IsLine => Kind is PlanObjectKind.Wall or PlanObjectKind.Door or PlanObjectKind.Window or PlanObjectKind.Passage;
    public double Length => Points.Length > 1 ? Points[0].DistanceTo(Points[1]) : 0;
    public double Area => IsLine ? 0 : Shapes.Area(Points);

    public static string KindName(PlanObjectKind k) => k switch
    {
        PlanObjectKind.Wall => "Стена", PlanObjectKind.Door => "Дверь", PlanObjectKind.Window => "Окно", PlanObjectKind.Column => "Колонна",
        PlanObjectKind.Stairs => "Лестница", PlanObjectKind.Room => "Помещение", PlanObjectKind.Forbidden => "Запретная зона", PlanObjectKind.Obstacle => "Препятствие обзору", PlanObjectKind.Zone => "Зона наблюдения", PlanObjectKind.WifiPoint => "Точка Wi-Fi",
        _ => "Разрешённый проход",
    };
}

public interface IEntity { Guid Id { get; } }

public enum TrayKind { Tray, Duct, Corrugated, PndPipe, PvcPipe }

/// <param name="Section">Полезное сечение, мм².</param>
/// <param name="FillLimit">Предел заполнения, %.</param>
/// <param name="SupportStep">Шаг креплений, м.</param>
/// <param name="PieceLength">Длина одного изделия, м.</param>
/// <param name="Price">Цена, ₸/м; null — не задана.</param>
public sealed record TrayType(Guid Id, string Name, TrayKind Kind, double Section, double FillLimit, double SupportStep, double PieceLength, double? Price, int Order) : IEntity
{
    public static string KindName(TrayKind k) => k switch
    {
        TrayKind.Tray => "Лоток", TrayKind.Duct => "Кабельный канал", TrayKind.Corrugated => "Гофра", TrayKind.PndPipe => "Труба ПНД", _ => "Труба ПВХ",
    };
}

/// <summary>Основание нормы расхода.</summary>
public enum NormBasis { Support, TrayMeter, Joint, Elbow, Tee, CableMeter, TwistedEnd, Line, Device }

/// <param name="Device">Тип устройства для основания Device; null — любое.</param>
public sealed record MaterialNorm(Guid Id, string Name, string Unit, NormBasis Basis, double Rate, DeviceType? Device, string Source, int Order) : IEntity
{
    public static string BasisName(NormBasis b) => b switch
    {
        NormBasis.Support => "крепление", NormBasis.TrayMeter => "м лотка", NormBasis.Joint => "стык лотка", NormBasis.Elbow => "угол",
        NormBasis.Tee => "тройник", NormBasis.CableMeter => "м кабеля", NormBasis.TwistedEnd => "конец витой пары", NormBasis.Line => "линия", _ => "устройство",
    };
}

/// <summary>Ручная поправка к расчётному количеству. Basis — количество, при котором поправка была задана.</summary>
public sealed record MaterialAdjustment(Guid Id, string Key, double Delta, double Basis, string Note) : IEntity;

/// <summary>Источник для раскроя: размер новой бухты или имеющийся на объекте отрезок.</summary>
/// <param name="CableTypeId">Тип кабеля; null — размер доступен для любого типа.</param>
/// <param name="Quantity">Доступное количество; null — без ограничения.</param>
public sealed record CableStock(Guid Id, bool IsNew, Guid? CableTypeId, double Length, int? Quantity, string Note) : IEntity
{
    /// <summary>Отрезок предоставил заказчик: его метры не покупаются и клиенту не выставляются.</summary>
    public bool Customer { get; init; }
}

/// <summary>Расценки проходов для сравнения трасс, ₸.</summary>
public sealed record RouteCosts(double Wall = 0, double Slab = 0);

public static class CatalogDefaults
{
    private const string Typical = "типовая норма, уточните";

    public static string FloorTitle(this ProjectState s, Guid floorId)
    {
        var f = s.Floors[floorId];
        return s.Buildings.Count > 1 ? $"{s.Buildings[f.BuildingId].Name} · {f.Name}" : f.Name;
    }

    /// <summary>Дополняет проект начальными справочниками. Значения типовые и редактируются инженером.</summary>
    public static ProjectState WithCatalogs(this ProjectState s)
    {
        const string ethernet = "канал Ethernet по витой паре — не более 100 м (ISO/IEC 11801)";
        int order = s.CableTypes.IsEmpty ? 0 : s.CableTypes.Values.Max(c => c.Order);
        var cables = s.CableTypes.ToBuilder();
        void Cable(string name, double area, CableMedium medium)
        {
            if (cables.Values.FirstOrDefault(c => c.Name == name) is { } old) cables[old.Id] = old with { Area = old.Area ?? area, Medium = medium };
            else
            {
                var c = new CableType(Guid.NewGuid(), name, medium == CableMedium.Twisted ? 100 : null, medium == CableMedium.Twisted ? ethernet : null, null, ++order) { Area = area, Medium = medium };
                cables.Add(c.Id, c);
            }
        }
        Cable("UTP Cat.5e", 20.4, CableMedium.Twisted); Cable("UTP Cat.6", 28.3, CableMedium.Twisted); Cable("FTP Cat.6", 38.5, CableMedium.Twisted); Cable("SFTP Cat.6A", 50.3, CableMedium.Twisted);
        Cable("FTP Cat.5e", 28.3, CableMedium.Twisted); Cable("SFTP Cat.5e", 32.2, CableMedium.Twisted); Cable("SFTP Cat.6", 44.2, CableMedium.Twisted); Cable("UTP Cat.6A", 45.4, CableMedium.Twisted); Cable("FTP Cat.6A", 47.8, CableMedium.Twisted);
        Cable("UTP Cat.5e наружный", 33.2, CableMedium.Twisted); Cable("FTP Cat.6 наружный", 50.3, CableMedium.Twisted);
        Cable("Оптический", 19.6, CableMedium.Fiber); Cable("Оптический наружный", 50.3, CableMedium.Fiber); Cable("Коаксиальный", 37.4, CableMedium.Coax);
        Cable("Силовой", 54.1, CableMedium.Other); Cable("Силовой наружный", 95, CableMedium.Other);

        TrayType[] trays =
        [
            new(Guid.NewGuid(), "Лоток 50×50", TrayKind.Tray, 2500, 40, 1.5, 3, null, 1), new(Guid.NewGuid(), "Лоток 100×50", TrayKind.Tray, 5000, 40, 1.5, 3, null, 2),
            new(Guid.NewGuid(), "Лоток 200×50", TrayKind.Tray, 10000, 40, 1.5, 3, null, 3), new(Guid.NewGuid(), "Лоток 300×100", TrayKind.Tray, 30000, 40, 1.5, 3, null, 4),
            new(Guid.NewGuid(), "Кабель-канал 25×16", TrayKind.Duct, 400, 40, 0.5, 2, null, 5), new(Guid.NewGuid(), "Кабель-канал 40×25", TrayKind.Duct, 1000, 40, 0.5, 2, null, 6),
            new(Guid.NewGuid(), "Кабель-канал 100×60", TrayKind.Duct, 6000, 40, 0.5, 2, null, 7),
            new(Guid.NewGuid(), "Гофра 20", TrayKind.Corrugated, 156, 40, 0.5, 100, null, 8), new(Guid.NewGuid(), "Гофра 32", TrayKind.Corrugated, 468, 40, 0.5, 50, null, 9),
            new(Guid.NewGuid(), "Труба ПНД 32", TrayKind.PndPipe, 531, 40, 1, 100, null, 10), new(Guid.NewGuid(), "Труба ПВХ 25", TrayKind.PvcPipe, 380, 40, 0.8, 3, null, 11),
        ];
        MaterialNorm[] norms =
        [
            new(Guid.NewGuid(), "Крепление лотка (профиль)", "шт", NormBasis.Support, 1, null, Typical, 1), new(Guid.NewGuid(), "Шпилька М8, 1 м", "шт", NormBasis.Support, 1, null, Typical, 2),
            new(Guid.NewGuid(), "Анкер забивной М8", "шт", NormBasis.Support, 1, null, Typical, 3),
            new(Guid.NewGuid(), "Соединитель лотка", "шт", NormBasis.Joint, 1, null, Typical, 4), new(Guid.NewGuid(), "Угол лотка", "шт", NormBasis.Elbow, 1, null, Typical, 5),
            new(Guid.NewGuid(), "Тройник лотка", "шт", NormBasis.Tee, 1, null, Typical, 6), new(Guid.NewGuid(), "Разъём RJ-45", "шт", NormBasis.TwistedEnd, 1, null, Typical, 7),
            new(Guid.NewGuid(), "Стяжка кабельная", "шт", NormBasis.CableMeter, 1, null, Typical, 8), new(Guid.NewGuid(), "Клипса с дюбелем и саморезом", "шт", NormBasis.CableMeter, 0, null, "0 — включите для открытой прокладки", 9),
            new(Guid.NewGuid(), "Коробка монтажная камеры", "шт", NormBasis.Device, 1, DeviceType.Camera, Typical, 10), new(Guid.NewGuid(), "Кронштейн точки доступа", "шт", NormBasis.Device, 1, DeviceType.AccessPoint, Typical, 11),
            new(Guid.NewGuid(), "Патч-корд", "шт", NormBasis.Line, 0, null, "0 — патч-корды по портам считаются сами", 12), new(Guid.NewGuid(), "Патч-панель", "шт", NormBasis.Line, 0, null, "0 — панели шкафов входят в оборудование", 13),
        ];
        CableStock[] stock = [new(Guid.NewGuid(), true, null, 100, null, ""), new(Guid.NewGuid(), true, null, 305, null, ""), new(Guid.NewGuid(), true, null, 500, null, "")];
        return s with
        {
            CableTypes = cables.ToImmutable(),
            TrayTypes = s.TrayTypes.IsEmpty ? trays.ToImmutableDictionary(t => t.Id) : s.TrayTypes,
            Norms = s.Norms.IsEmpty ? norms.ToImmutableDictionary(n => n.Id) : s.Norms,
            Stock = s.Stock.IsEmpty ? stock.ToImmutableDictionary(x => x.Id) : s.Stock,
        };
    }
}
