using System.Windows.Media.Imaging;
using Visit.Application;
using Visit.Core;

namespace Visit.Desktop;

/// <summary>Строка списка каталога: товар поставщика или своя модель.</summary>
public sealed class GoodsRow(MainViewModel vm, Goods? goods, EquipmentModel? model)
{
    public Goods? Goods => goods;
    public EquipmentModel? Model => model;
    public DeviceType Type => model?.Type ?? DeviceType.Socket;

    public string Title => model?.Title ?? goods!.Name;
    /// <summary>Пояснение под названием: остаток названия из прайса, вид своей модели или раздел товара.</summary>
    public string About => goods is null ? Tr.Text(EquipmentEditor.TypeName(model!.Type)) : model?.Note is { Length: > 0 } note ? note : vm.Goods.Path(goods).LastOrDefault() ?? "";
    public decimal? Cost => goods is not null ? vm.Goods.Cost(goods) : model?[Param.PurchasePrice] is { } p ? (decimal)p : null;
    public string Price => Cost is { } p ? Show(p) : goods is null ? "" : Tr.T("цена по запросу");
    public static string Show(decimal price) => $"{price:#,0.##} ₸";

    public bool HasPhoto => goods?.Photo is not null || model is { PhotoFile: not null } or { PhotoId: not null };
    // Привязка запрашивает фото только у видимых строк.
    public BitmapSource? Photo => Data is { } data ? CatalogWindow.Bitmap(data) : null;
    private byte[]? Data => goods is not null ? vm.GoodsPhoto(goods) : (vm.Photo(model!) ?? (model!.PhotoId is { } id ? vm.State.Attachments.GetValueOrDefault(id) : null))?.Data;

    /// <summary>Полное название: в узкой панели видно только его начало.</summary>
    public string Hint => goods?.Name ?? $"{Title}, {Tr.Low(About)}";
    public override string ToString() => string.Join(", ", new[] { Title, About, Price }.Where(t => t.Length > 0));
}

/// <summary>Полка каталога: раздел поставщика, распродажа или свои модели.</summary>
/// <param name="Section">Раздел поставщика; null — особая полка.</param>
public sealed record Shelf(string Name, string Icon, int Count, int? Section, bool Own = false)
{
    public override string ToString() => $"{Name}, {Count}";

    /// <summary>Значок раздела по его названию. Вложенные разделы без своего значка показаны папкой.</summary>
    public static string IconOf(string name, bool top)
    {
        // Первое подходящее слово решает: «Блоки питания для извещателей» — питание, а «Охранно-пожарные кабели» — кабель.
        (string Key, string Icon)[] keys =
        [
            ("блоки питания", "power"), ("видеорегистратор", "recorder"), ("видео", "camera"), ("пожаротуш", "flame"), ("огнетуш", "flame"), ("извещатели пожар", "smoke"), ("извещатели дым", "smoke"), ("извещатели тепл", "smoke"),
            ("извещатели плам", "smoke"), ("извещатели автоном", "smoke"), ("оповещател", "speaker"), ("извещател", "motion"), ("периметр", "motion"), ("оповещ", "speaker"), ("провода", "cableline"), ("акустич", "speaker"),
            ("домофон", "doorphone"), ("вызывные", "doorphone"), ("интегрирован", "links"), ("беспроводн", "radio"), ("wi-fi", "wifi"), ("шкаф", "cabinet"), ("телекоммуник", "switch"), ("коммутатор", "switch"), ("управляемые", "switch"),
            ("sfp", "sfp"), ("телефон", "phone"), ("лотки", "tray"), ("кабельный канал", "tray"), ("кабеленесущ", "tray"), ("кабел", "cableline"), ("аккумулятор", "battery"), ("бесперебойн", "ups"), ("питани", "power"),
            ("управления доступом", "reader"), ("управление доступом", "reader"), ("скуд", "reader"), ("терминалы", "reader"), ("считывател", "reader"), ("охранно-пожарн", "smoke"), ("опс", "smoke"), ("ворот", "door"), ("доводчик", "door"),
            ("турникет", "door"), ("автоматизац", "building"), ("умный дом", "building"), ("диски", "disk"), ("хранения данных", "disk"),
        ];
        return keys.FirstOrDefault(k => name.Contains(k.Key, StringComparison.CurrentCultureIgnoreCase)).Icon ?? (top ? "catalog" : "folder");
    }
}
