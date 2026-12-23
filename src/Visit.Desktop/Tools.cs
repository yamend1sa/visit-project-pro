using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Visit.Application;
using Visit.Core;

namespace Visit.Desktop;

/// <summary>Названия, значки и пояснения инструментов — одни для ленты, командной строки и чертежа.</summary>
public static class Tools
{
    /// <summary>Название инструмента на языке окна.</summary>
    public static string Title(Tool t) => t switch
    {
        Tool.Select => Tr.T("Выбор"), Tool.Auto => Tr.T("Автотрасса"), Tool.Tray => Tr.T("Лоток"), Tool.Line => Tr.T("Кабельная линия"), Tool.Shaft => Tr.T("Переход этажей"),
        Tool.Wall => Tr.T("Стена"), Tool.Door => Tr.T("Дверь"), Tool.Window => Tr.T("Окно"), Tool.Column => Tr.T("Колонна"), Tool.Stairs => Tr.T("Лестница"), Tool.Room => Tr.T("Помещение"),
        Tool.Forbidden => Tr.T("Запретная зона"), Tool.Passage => Tr.T("Проход"), Tool.Zone => Tr.T("Зона наблюдения"), Tool.Obstacle => Tr.T("Препятствие обзору"), Tool.WifiPoint => Tr.T("Точка Wi-Fi"),
        Tool.Calibrate => Tr.T("Масштаб"), Tool.Check => Tr.T("Контрольный размер"), Tool.Ruler => Tr.T("Рулетка"), Tool.Perspective => Tr.T("Исправление перспективы"),
        _ => Tr.Text(EquipmentEditor.TypeName(Enum.Parse<DeviceType>(t.ToString()))),
    };

    private static string? About(Tool t) => t switch
    {
        Tool.Auto => Tr.T("Варианты трассы между двумя устройствами"), Tool.Shaft => Tr.T("Стояк между этажами или линия между корпусами"), Tool.Column => Tr.T("Обходится автотрассой"),
        Tool.Forbidden => Tr.T("Автотрасса не проходит через неё"), Tool.Passage => Tr.T("Разрешает кабелю пересечь зону или колонну"), Tool.Zone => Tr.T("Покрытие, слепые части и подбор камер"),
        Tool.Obstacle => Tr.T("Закрывает обзор до своей высоты, кабелю не мешает"), Tool.WifiPoint => Tr.T("Измеренный или расчётный уровень сигнала"), Tool.Check => Tr.T("Сверить масштаб с другим известным размером"),
        _ => null,
    };

    /// <summary>Значок устройства: в ленте, списках и на чертеже он один и тот же.</summary>
    public static string Icon(DeviceType t) => t switch
    {
        DeviceType.Camera => "camera", DeviceType.Cabinet => "cabinet", DeviceType.Switch => "switch", DeviceType.Socket => "rj45", DeviceType.AccessPoint => "wifi", DeviceType.Reader => "reader",
        DeviceType.DoorPhone => "doorphone", DeviceType.FireDetector => "smoke", DeviceType.MotionDetector => "motion", DeviceType.Speaker => "speaker", DeviceType.Phone => "phone", DeviceType.PowerPoint => "power",
        DeviceType.Recorder => "recorder", DeviceType.Server => "server", DeviceType.Ups => "ups", DeviceType.PatchPanel => "patch", DeviceType.Organizer => "organizer", DeviceType.OpticalCross => "optic",
        DeviceType.Pdu => "plug", DeviceType.Fan => "fan", DeviceType.Shelf => "shelf", DeviceType.RadioBridge => "radio", DeviceType.PoeExtender => "poe", DeviceType.Disk => "disk", DeviceType.Battery => "battery", _ => "sfp",
    };

    public static string Icon(Tool t) => t switch
    {
        Tool.Select => "cursor", Tool.Auto => "auto", Tool.Tray => "tray", Tool.Line => "cableline", Tool.Shaft => "shaft", Tool.Wall => "wall", Tool.Door => "door", Tool.Window => "window", Tool.Column => "pillar",
        Tool.Stairs => "stairs", Tool.Room => "room", Tool.Forbidden => "forbidden", Tool.Passage => "passage", Tool.Zone => "zone", Tool.Obstacle => "obstacle", Tool.WifiPoint => "point",
        Tool.Calibrate => "scale", Tool.Check => "size", Tool.Ruler => "ruler", Tool.Perspective => "perspective",
        _ => Icon(Enum.Parse<DeviceType>(t.ToString())),
    };

    public static object Tip(string title, string keys, string? about)
    {
        var head = new TextBlock { Text = keys.Length > 0 ? $"{title}   {keys}" : title, FontWeight = FontWeights.SemiBold };
        return about is null ? head : new StackPanel { Children = { head, new TextBlock { Text = about } } };
    }

    public static object Tip(Tool t) => Tip(Title(t), HotKeys.Of($"tool.{t}"), About(t));
}
