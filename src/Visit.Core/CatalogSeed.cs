namespace Visit.Core;

/// <summary>Начальное содержимое каталога: тестовые карточки для проверки подбора. Это не изделия производителей.</summary>
public static class CatalogSeed
{
    public static readonly string[] Brands = ["Hikvision", "HiWatch", "Dahua", "Imou", "Uniview", "EZVIZ", "Axis", "Tiandy"];
    public const string TestBrand = "Тест", Source = "тестовая карточка, не паспорт изделия";

    // Идентификаторы постоянны: одинаковые карточки на разных компьютерах совпадают.
    private static int _next;
    private static EquipmentModel M(DeviceType t, string name, params (Param, object)[] specs) =>
        EquipmentModel.Create(t, TestBrand, name, Source, specs) with { Id = new Guid(0x7E57, 5, 0, 0, 0, 0, 0, 0, 0, (byte)(++_next >> 8), (byte)_next) };

    private static EquipmentModel Switch(int ports, int poe, double budget, int sfp, double speed = 1000, double each = 30) => M(DeviceType.Switch, $"Коммутатор {ports} портов, {(poe > 0 ? $"PoE {budget:0} Вт" : "без PoE")}",
        (Param.Ports, ports), (Param.PoePorts, poe), (Param.PoePerPortW, poe > 0 ? each : 0), (Param.PoeBudgetW, budget), (Param.PortMbps, speed), (Param.SfpPorts, sfp), (Param.SfpMbps, 1000),
        (Param.HeightU, 1), (Param.DepthMm, ports > 16 ? 300 : 200), (Param.MassKg, ports > 16 ? 4 : 2), (Param.MainsW, ports > 16 ? 30 : 12), (Param.HeatW, ports > 16 ? 60 : 25));

    private static EquipmentModel Camera(string name, int w, int h, double fmin, double fmax, double wide, double? tele, double vwide, double? vtele, double ir, double poe, double mbps)
    {
        var m = M(DeviceType.Camera, name, (Param.ResolutionX, w), (Param.ResolutionY, h), (Param.FocalMin, fmin), (Param.FocalMax, fmax), (Param.HfovWide, wide), (Param.VfovWide, vwide),
            (Param.IrRange, ir), (Param.PowerType, "PoE"), (Param.PoePortW, poe), (Param.IpRating, "IP67"), (Param.BitrateMbps, mbps), (Param.Fps, 25), (Param.PortMbps, 100));
        return m.With(Param.HfovTele, tele, Source).With(Param.VfovTele, vtele, Source);
    }

    private static EquipmentModel Box(string name, int units, double depth, double load, double cooling, string mount) => M(DeviceType.Cabinet, name, (Param.Units, units), (Param.DepthMm, depth), (Param.MaxLoadKg, load), (Param.CoolingW, cooling), (Param.SupplyW, 2000), (Param.Mounting, mount));

    public static readonly IReadOnlyList<EquipmentModel> TestModels =
    [
        Camera("Камера 2 Мп, 2,8 мм", 1920, 1080, 2.8, 2.8, 107, null, 57, null, 30, 6, 4), Camera("Камера 4 Мп, 4 мм", 2560, 1440, 4, 4, 82, null, 44, null, 30, 7, 6),
        Camera("Камера 4 Мп, 2,8–12 мм", 2560, 1440, 2.8, 12, 102, 28, 55, 16, 50, 12, 6), Camera("Камера 8 Мп, 2,8 мм", 3840, 2160, 2.8, 2.8, 105, null, 56, null, 40, 9, 10), Camera("Камера с подогревом, 18 Вт", 2560, 1440, 4, 4, 82, null, 44, null, 60, 18, 6),
        Switch(4, 4, 60, 0, 100), Switch(8, 8, 60, 2), Switch(8, 8, 120, 2), Switch(8, 8, 150, 2), Switch(16, 16, 230, 2), Switch(24, 24, 370, 4), Switch(48, 48, 740, 4), Switch(24, 0, 0, 4),
        M(DeviceType.Recorder, "Регистратор 16 каналов", (Param.Channels, 16), (Param.InputMbps, 160), (Param.DiskBays, 2), (Param.DiskMaxTb, 10), (Param.RaidLevels, "нет"), (Param.Ports, 1), (Param.PoePorts, 0), (Param.PortMbps, 1000), (Param.HeightU, 1), (Param.DepthMm, 320), (Param.MassKg, 3), (Param.MainsW, 20), (Param.HeatW, 20)),
        M(DeviceType.Recorder, "Регистратор 32 канала, RAID", (Param.Channels, 32), (Param.InputMbps, 320), (Param.DiskBays, 8), (Param.DiskMaxTb, 16), (Param.RaidLevels, "RAID 1, 5, 6, 10"), (Param.Ports, 2), (Param.PoePorts, 0), (Param.PortMbps, 1000), (Param.HeightU, 2), (Param.DepthMm, 450), (Param.MassKg, 9), (Param.MainsW, 60), (Param.HeatW, 60)),
        M(DeviceType.Recorder, "Гибридный XVR 16 BNC", (Param.Channels, 24), (Param.InputMbps, 128), (Param.DiskBays, 2), (Param.DiskMaxTb, 10), (Param.RaidLevels, "нет"), (Param.Ports, 1), (Param.PoePorts, 0), (Param.PortMbps, 1000), (Param.BncPorts, 16), (Param.HeightU, 1), (Param.DepthMm, 320), (Param.MassKg, 3), (Param.MainsW, 20), (Param.HeatW, 20)),
        M(DeviceType.Server, "Видеосервер 2U", (Param.Ports, 2), (Param.PoePorts, 0), (Param.PortMbps, 1000), (Param.Channels, 128), (Param.InputMbps, 800), (Param.DiskBays, 12), (Param.DiskMaxTb, 20), (Param.RaidLevels, "RAID 1, 5, 6, 10"), (Param.CpuPerStream, 0.6), (Param.RamGb, 32), (Param.RamBaseGb, 8), (Param.RamPerStreamGb, 0.1), (Param.HeightU, 2), (Param.DepthMm, 650), (Param.MassKg, 22), (Param.MainsW, 350), (Param.HeatW, 350)),
        M(DeviceType.Disk, "Диск 2 ТБ", (Param.CapacityTb, 2), (Param.DiskFormat, "3,5″")), M(DeviceType.Disk, "Диск 4 ТБ", (Param.CapacityTb, 4), (Param.DiskFormat, "3,5″")), M(DeviceType.Disk, "Диск 8 ТБ", (Param.CapacityTb, 8), (Param.DiskFormat, "3,5″")), M(DeviceType.Disk, "Диск 16 ТБ", (Param.CapacityTb, 16), (Param.DiskFormat, "3,5″")),
        Box("Шкаф настенный 4U", 4, 400, 25, 60, "настенный"), Box("Шкаф настенный 6U", 6, 450, 40, 100, "настенный"), Box("Шкаф настенный 9U", 9, 450, 50, 140, "настенный"), Box("Шкаф настенный 12U", 12, 600, 60, 180, "настенный"), Box("Шкаф настенный 18U", 18, 600, 60, 220, "настенный"),
        Box("Шкаф напольный 24U", 24, 800, 400, 500, "напольный"), Box("Шкаф напольный 32U", 32, 800, 500, 700, "напольный"), Box("Шкаф напольный 42U", 42, 1000, 800, 1000, "напольный"), Box("Шкаф напольный 48U", 48, 1000, 800, 1100, "напольный"),
        M(DeviceType.PatchPanel, "Патч-панель 24 порта", (Param.Ports, 24), (Param.HeightU, 1), (Param.DepthMm, 100), (Param.MassKg, 1), (Param.MainsW, 0), (Param.HeatW, 0)), M(DeviceType.PatchPanel, "Патч-панель 48 портов", (Param.Ports, 48), (Param.HeightU, 2), (Param.DepthMm, 100), (Param.MassKg, 1.8), (Param.MainsW, 0), (Param.HeatW, 0)),
        M(DeviceType.OpticalCross, "Оптический кросс 24 порта", (Param.Ports, 24), (Param.HeightU, 1), (Param.DepthMm, 250), (Param.MassKg, 2.5), (Param.MainsW, 0), (Param.HeatW, 0)), M(DeviceType.Organizer, "Органайзер 1U", (Param.HeightU, 1), (Param.DepthMm, 80), (Param.MassKg, 0.5), (Param.MainsW, 0), (Param.HeatW, 0)),
        M(DeviceType.Shelf, "Полка 1U", (Param.HeightU, 1), (Param.DepthMm, 350), (Param.MassKg, 2), (Param.MainsW, 0), (Param.HeatW, 0)), M(DeviceType.Pdu, "Блок розеток 8, 1U", (Param.HeightU, 1), (Param.DepthMm, 60), (Param.MassKg, 1), (Param.MainsW, 0), (Param.HeatW, 0), (Param.Outlets, 8), (Param.SupplyW, 3500)),
        M(DeviceType.Fan, "Вентиляторная панель 1U", (Param.HeightU, 1), (Param.DepthMm, 150), (Param.MassKg, 1.5), (Param.MainsW, 30), (Param.HeatW, 30), (Param.CoolingW, 300)),
        M(DeviceType.Ups, "ИБП 1 кВА, 200 Вт·ч", (Param.EnergyWh, 200), (Param.OutputW, 800), (Param.HeightU, 2), (Param.DepthMm, 410), (Param.MassKg, 14), (Param.MainsW, 15), (Param.HeatW, 40)), M(DeviceType.Ups, "ИБП 2 кВА, 450 Вт·ч", (Param.EnergyWh, 450), (Param.OutputW, 1600), (Param.HeightU, 2), (Param.DepthMm, 600), (Param.MassKg, 28), (Param.MainsW, 25), (Param.HeatW, 80)),
        M(DeviceType.Battery, "Батарейный модуль 300 Вт·ч", (Param.EnergyWh, 300)),
        M(DeviceType.Sfp, "SFP 1 Гбит/с, 550 м", (Param.LinkMbps, 1000), (Param.RangeM, 550), (Param.Fiber, "многомодовое")), M(DeviceType.Sfp, "SFP 1 Гбит/с, 20 км", (Param.LinkMbps, 1000), (Param.RangeM, 20000), (Param.Fiber, "одномодовое")),
        M(DeviceType.RadioBridge, "Радиомост 300 Мбит/с, 1 км", (Param.LinkMbps, 300), (Param.RangeM, 1000), (Param.PortMbps, 100), (Param.PowerType, "PoE"), (Param.PoePortW, 8)), M(DeviceType.PoeExtender, "Удлинитель PoE", (Param.Ports, 2), (Param.PoePerPortW, 25), (Param.PortMbps, 100), (Param.PowerType, "PoE"), (Param.PoePortW, 3)),
        M(DeviceType.AccessPoint, "Точка доступа 5 ГГц", (Param.TxPowerDbm, 20), (Param.GainDbi, 3), (Param.FrequencyMhz, 5200), (Param.PowerType, "PoE"), (Param.PoePortW, 13), (Param.PortMbps, 1000)),
    ];
}
