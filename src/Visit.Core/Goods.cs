using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Visit.Core;

/// <summary>Раздел каталога поставщика.</summary>
public sealed record GoodsSection(int Id, int? Parent, string Name);

/// <summary>Товар каталога поставщика.</summary>
/// <param name="Price">Цена за единицу, ₸; null — «По запросу».</param>
/// <param name="Agsk">Код АГСК.</param>
/// <param name="Sale">Товар с листа «Распродажа».</param>
/// <param name="Photo">Имя фотографии в каталоге.</param>
public sealed record Goods(string Article, string Name, string Unit, decimal? Price, string Text, string Agsk, int Section, bool Sale, string? Photo);

/// <summary>Каталог поставщика: дерево разделов и товары. Собирается из прайс-листа, в проект попадают только выбранные снимки.</summary>
public sealed record GoodsCatalog(string Supplier, DateOnly Date, IReadOnlyList<GoodsSection> Sections, IReadOnlyList<Goods> Items)
{
    public static readonly GoodsCatalog Empty = new("", default, [], []);

    /// <summary>Производители из прайс-листа. По ним товар отбирается и ищется в прайсах других поставщиков.</summary>
    private static readonly string[] Brands =
    [
        "Hikvision", "HiLook", "Ajax", "Болид", "ZKTeco", "Промрукав", "ITC", "ЭиА", "UTEPO", "IP-Com", "Wi-Tek", "Паритет", "Slinex", "Finen", "Экспокабель", "Tenda", "СибАрс", "Homesin", "IronLogic",
        "Forteza", "GSN", "Рубеж", "Fanvil", "Andgood", "Oxgard", "Тунгус", "NICE", "KCEP", "КСС", "SLT", "ВЭРС", "Intant", "ESTAI", "Paradox", "Kaihong", "Dormakaba", "СМД", "PERCo", "Frank Audio", "Lun", "Yale",
        "Магнито-Контакт", "Риэлта", "Evolis", "Starlight", "IMOU", "Полисервис", "Спецприбор", "Comfast", "N-NET", "Эпотос", "DKTech", "TFortis", "MACROSCOP", "Mavili", "Даксис", "Toshiba",
    ];

    /// <summary>Производитель, с которого начинается название; пусто — не указан.</summary>
    public static string Brand(string name) => Brands.FirstOrDefault(b => name.StartsWith(b, StringComparison.OrdinalIgnoreCase) && (name.Length == b.Length || !char.IsLetterOrDigit(name[b.Length]))) ?? "";

    // Слово из букв кириллицей в четыре знака и длиннее — уже описание; цифра есть в самом обозначении.
    private static readonly Regex Model = new("""
        ^(?:(?![А-Яа-яЁё]{4,}(?:\s|$))[^\s("«]+\s){0,2}?(?=[^\s("«]*\d)(?:[^\s("«]|\([^)]*\))+(?:\s(?:\([^)]*\)|"[^"]*"|«[^»]*»|(?:исп|вар|в)\.\s?\S+|(?:Pro|Plus|Lite|Mini|Max|SIP|V\d\S*)(?=\s)|[А-ЯЁ]\d\S*|[А-ЯЁ]{2,4}(?=\s)))*(?=\s|$)
        """, RegexOptions.CultureInvariant);

    /// <summary>
    /// Обозначения моделей: «DS-2CD2043G2-I (2,8 мм) IP видеокамера уличная» в смете — «DS-2CD2043G2-I (2,8 мм)». Если обозначение не отличает товар
    /// от другого, остаётся полное название.
    /// </summary>
    private static Dictionary<string, string> Codes(IEnumerable<(string Article, string Brand, string Name)> goods)
    {
        var all = goods.Select(g => (g.Article, g.Brand, g.Name, Code: Model.Match(g.Name) is { Success: true } m ? m.Value : g.Name)).ToList();
        var used = all.GroupBy(g => (g.Brand, g.Code)).ToDictionary(g => g.Key, g => g.Count());
        return all.ToDictionary(g => g.Article, g => used[(g.Brand, g.Code)] > 1 || all.Any(x => x.Brand == g.Brand && x.Code.Length > g.Code.Length && x.Code.StartsWith(g.Code + " ", StringComparison.Ordinal)) ? g.Name : g.Code);
    }

    /// <summary>Названия разделов от верхнего к нижнему.</summary>
    public IReadOnlyList<string> Path(int section)
    {
        var list = new List<string>();
        for (var s = Sections.FirstOrDefault(x => x.Id == section); s is not null && list.Count < 16; s = Sections.FirstOrDefault(x => x.Id == s.Parent)) list.Insert(0, s.Name);
        return list;
    }

    /// <summary>Модели для плана, подбора и смет. Товар, которому на плане нет места, модели не получает.</summary>
    /// <param name="discount">Скидка поставщика от цены прайса, %.</param>
    public IReadOnlyDictionary<string, EquipmentModel> Models(decimal discount = 0)
    {
        var paths = Sections.ToDictionary(s => s.Id, s => Path(s.Id));
        string source = $"прайс-лист {Supplier} от {Date:dd.MM.yyyy}";
        var found = new List<(Goods G, DeviceType Type, string Brand, string Name)>();
        foreach (var g in Items)
        {
            if (GoodsSpecs.TypeOf(paths.GetValueOrDefault(g.Section, []), g.Name) is not { } type) continue;
            string brand = Brand(g.Name), name = brand.Length > 0 && g.Name.Length > brand.Length + 1 && g.Name[brand.Length] == ' ' ? g.Name[(brand.Length + 1)..] : g.Name;
            found.Add((g, type, name == g.Name ? "" : brand, name));
        }
        var codes = Codes(found.Select(x => (x.G.Article, x.Brand, x.Name)));
        var models = new Dictionary<string, EquipmentModel>();
        foreach (var (g, type, brand, name) in found)
        {
            string code = codes[g.Article];
            var m = new EquipmentModel(Id(Supplier, g.Article), type, brand, code.TrimEnd(','), GoodsSpecs.Read(type, g.Name, g.Text, source)) { PhotoFile = g.Photo, Note = name[code.Length..].Trim(' ', ','), Supplier = new(Supplier, g.Article) };
            models[g.Article] = Cost(g, discount) is { } cost ? m.With(Param.PurchasePrice, (double)cost, $"{source}{(discount == 0 ? "" : $", скидка {discount:0.##} %")}") : m;
        }
        return models;
    }

    /// <summary>Те же товары как предложения поставщика: ими подбираются цены сметы. Цена одна — своя, со скидкой.</summary>
    public IReadOnlyList<SupplierItem> Offers(IReadOnlyDictionary<string, EquipmentModel> models, decimal discount = 0) =>
        [.. Items.Where(g => g.Price is not null).Select(g => new SupplierItem(Id(Supplier, g.Article), Supplier, Brand(g.Name), models.TryGetValue(g.Article, out var m) ? m.Name : "", g.Name, g.Unit, null, Cost(g, discount), Pricing.Tenge,
            "", Date, null, "", $"прайс-лист {Supplier} от {Date:dd.MM.yyyy}, арт. {g.Article}"))];

    public static decimal? Cost(Goods g, decimal discount) => g.Price is { } p ? Money.Round(p * (1 - discount / 100)) : null;

    /// <summary>Один и тот же товар получает один идентификатор на любом компьютере и в любом прайсе.</summary>
    public static Guid Id(string supplier, string article) => new(SHA256.HashData(Encoding.UTF8.GetBytes($"{supplier}|{article}")).AsSpan(0, 16));

    /// <summary>Система проекта, к которой относится товар раздела; null — общая.</summary>
    public static SystemKind? SystemOf(IReadOnlyList<string> path)
    {
        string all = string.Join('/', path).ToLowerInvariant();
        (string Key, SystemKind Kind)[] keys =
        [
            ("домофон", SystemKind.Intercom), ("видеонаблюд", SystemKind.Cctv), ("wi-fi", SystemKind.Wifi), ("беспроводные мосты", SystemKind.Scs), ("телефони", SystemKind.Telephony), ("пожаротуш", SystemKind.Fire),
            ("пожарные ", SystemKind.Fire), ("извещатели дым", SystemKind.Fire), ("извещатели тепл", SystemKind.Fire), ("извещатели плам", SystemKind.Fire), ("противодым", SystemKind.Fire),
            ("оповещател", SystemKind.Paging), ("оповещения", SystemKind.Paging), ("оповещение", SystemKind.Paging), ("беспроводн", SystemKind.Security), ("охраны периметра", SystemKind.Security),
            ("извещатели", SystemKind.Security), ("охранно-пожарн", SystemKind.Security), ("контрол", SystemKind.Access), ("бесперебойн", SystemKind.Ups), ("аккумулятор", SystemKind.Ups), ("резервн", SystemKind.Ups),
            ("телекоммуник", SystemKind.Scs), ("lan кабел", SystemKind.Scs),
        ];
        return keys.FirstOrDefault(k => all.Contains(k.Key)) is { Key: not null } found ? found.Kind : null;
    }

    /// <summary>Кабель, трасса и крепёж считаются материалом, остальное — оборудованием.</summary>
    public static Section Estimate(IReadOnlyList<string> path, Goods g) => g.Unit == "м" || path.Any(p => p.StartsWith("Кабель", StringComparison.Ordinal) || p.Contains("Трубная", StringComparison.Ordinal) || p.Contains("Метизы", StringComparison.Ordinal)) ? Section.Material : Section.Equipment;
}

/// <summary>Каталог поставщика в работе: разделы с числом товаров, поиск, модели для плана и цены с учётом скидки.</summary>
public sealed class GoodsBook
{
    public static readonly GoodsBook Empty = new(GoodsCatalog.Empty, 0);

    private readonly Dictionary<int, IReadOnlyList<string>> _paths;
    /// <summary>Раздел и все, в которые он вложен.</summary>
    private readonly Dictionary<int, HashSet<int>> _within = [];
    private readonly IReadOnlyDictionary<int, int> _counts;
    private readonly IReadOnlyDictionary<string, EquipmentModel> _models;
    private readonly Dictionary<Guid, Goods> _goods;
    /// <summary>Тексты для поиска: название с разделами и коды.</summary>
    private readonly Lazy<Dictionary<string, (string Text, string Codes)>> _texts;

    public GoodsCatalog Catalog { get; }
    /// <summary>Скидка поставщика от цены прайса, %.</summary>
    public decimal Discount { get; }
    public IReadOnlyList<EquipmentModel> Models { get; }
    public IReadOnlyList<SupplierItem> Offers { get; }

    public GoodsBook(GoodsCatalog catalog, decimal discount)
    {
        (Catalog, Discount) = (catalog, discount);
        _models = catalog.Models(discount);
        Models = [.. _models.Values];
        Offers = catalog.Offers(_models, discount);
        _paths = catalog.Sections.ToDictionary(s => s.Id, s => catalog.Path(s.Id));
        // Раздел стоит в списке после того, в который вложен.
        foreach (var s in catalog.Sections) _within[s.Id] = [s.Id, .. s.Parent is { } p ? _within.GetValueOrDefault(p, []) : []];
        _counts = Counts(catalog.Items);
        _goods = catalog.Items.ToDictionary(g => GoodsCatalog.Id(catalog.Supplier, g.Article));
        _texts = new(() => catalog.Items.ToDictionary(g => g.Article, g => (Search.Index($"{g.Name} {string.Join(' ', Path(g))}"), Search.Index($"{g.Article} {g.Agsk}"))));
    }

    /// <summary>Модель для плана; null — на план этот товар не ставится.</summary>
    public EquipmentModel? Model(Goods g) => _models.GetValueOrDefault(g.Article);
    public Goods? Of(Guid model) => _goods.GetValueOrDefault(model);
    public decimal? Cost(Goods g) => GoodsCatalog.Cost(g, Discount);
    public IReadOnlyList<string> Path(Goods g) => _paths.GetValueOrDefault(g.Section, []);
    public IEnumerable<GoodsSection> Children(int? section) => Catalog.Sections.Where(s => s.Parent == section);
    /// <summary>Сколько товаров в разделе и во вложенных.</summary>
    public int Count(int section) => _counts.GetValueOrDefault(section);
    /// <summary>Сколько из этих товаров приходится на каждый раздел вместе с вложенными.</summary>
    public IReadOnlyDictionary<int, int> Counts(IEnumerable<Goods> goods)
    {
        var counts = new Dictionary<int, int>();
        foreach (var g in goods) foreach (int s in _within.GetValueOrDefault(g.Section, [])) counts[s] = counts.GetValueOrDefault(s) + 1;
        return counts;
    }
    /// <summary>Лежит ли товар в разделе или во вложенных в него.</summary>
    public bool Inside(Goods g, int section) => _within.GetValueOrDefault(g.Section, []).Contains(section);

    /// <summary>Товары раздела и вложенных, в которых есть все слова: в названии, разделе, артикуле или коде АГСК. Без раздела — по всему каталогу.</summary>
    public IEnumerable<Goods> Find(int? section, string text)
    {
        var fits = string.IsNullOrWhiteSpace(text) ? null : Search.Query(text);
        return Catalog.Items.Where(g => (section is not { } id || Inside(g, id)) && (fits is null || _texts.Value[g.Article] is var t && fits(t.Text, t.Codes)));
    }

    /// <summary>Строка сметы. Поставщик и его артикул — служебные сведения: в документы заказчика они не попадают.</summary>
    public ManualRow Row(Goods g, decimal quantity) => new(Guid.NewGuid(), GoodsCatalog.Estimate(Path(g), g), GoodsCatalog.SystemOf(Path(g)) is { } k ? Systems.Name(k) : Materials.Shared, g.Name, g.Unit, quantity, Cost(g), null, null,
        $"{Catalog.Supplier}, арт. {g.Article}, прайс от {Catalog.Date:dd.MM.yyyy}") { Supplier = new(Catalog.Supplier, g.Article) };
}
