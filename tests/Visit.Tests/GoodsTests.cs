using System.Collections.Immutable;
using System.IO.Compression;
using System.Security;
using System.Text;
using Visit.Application;
using Visit.Core;
using Visit.Infrastructure;
using Visit.Tool;

namespace Visit.Tests;

/// <summary>Каталог поставщика: чтение прайс-листа, разделы, характеристики, поиск, цены и закупка. Прайс-лист вымышлен и повторяет только устройство настоящего.</summary>
public sealed class GoodsTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("visit-goods-").FullName;
    public void Dispose() => Directory.Delete(_dir, true);

    private static readonly byte[] Png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNkYPhfDwAChwGA60e6kgAAAABJRU5ErkJggg==");
    private static readonly DateOnly Day = new(2026, 12, 22);
    private static byte[] Pdf => RouteTests.Pdf;

    /// <summary>Строка прайса: без артикула это раздел, а уровень задаёт группировка строк Excel.</summary>
    private sealed record Row(int Level, string Name, string Article = "", string Unit = "шт", object? Price = null, string Text = "", string Agsk = "", byte[]? Photo = null);
    private sealed record Sheet(string Name, params Row[] Rows);

    /// <summary>Книга Excel того же устройства, что прайс INTANT: шапка, заголовок в две строки, разделы уровнями, фотографии рисунками листа.</summary>
    private static byte[] Book(string date, string currency, params Sheet[] sheets)
    {
        const string main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main", rel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships", pack = "http://schemas.openxmlformats.org/package/2006/relationships";
        var shared = new List<string>();
        var m = new MemoryStream();
        using (var zip = new ZipArchive(m, ZipArchiveMode.Create, true))
        {
            void Part(string name, string text) { using var w = new StreamWriter(zip.CreateEntry(name).Open(), new UTF8Encoding(false)); w.Write(text); }
            string Links(IEnumerable<string> targets) => $"<Relationships xmlns=\"{pack}\">{string.Concat(targets.Select((t, i) => $"<Relationship Id=\"rId{i + 1}\" Type=\"{rel}/x\" Target=\"{t}\"/>"))}</Relationships>";
            int photos = 0;
            for (int n = 1; n <= sheets.Length; n++)
            {
                var xml = new StringBuilder($"<worksheet xmlns=\"{main}\" xmlns:r=\"{rel}\"><sheetData>");
                int row = 1;
                void Line(int level, params (string Column, object? Value)[] cells)
                {
                    xml.Append($"<row r=\"{row}\"{(level > 0 ? $" outlineLevel=\"{level}\"" : "")}>");
                    foreach (var (c, v) in cells)
                    {
                        if (v is string text) { if (text.Length == 0) continue; shared.Add(text); xml.Append($"<c r=\"{c}{row}\" t=\"s\"><v>{shared.Count - 1}</v></c>"); }
                        else if (v is not null) xml.Append(System.Globalization.CultureInfo.InvariantCulture, $"<c r=\"{c}{row}\"><v>{v}</v></c>");
                    }
                    xml.Append("</row>");
                    row++;
                }
                Line(0, ("A", "Прайс-лист"));
                Line(0, ("A", "Дата:"), ("D", date));
                Line(0, ("A", "Валюта:"), ("D", currency));
                Line(0, ("A", "Товар"), ("M", "Ед."), ("O", "Код АГСК"), ("S", "Артикул"), ("W", "Изображение"), ("AC", "Описание"), ("AT", "Интернет - Магазин"));
                Line(0, ("AT", "Цена"));
                Line(0, ("A", "Товары"));
                var pictures = new List<(int Row, string Part)>();
                foreach (var r in sheets[n - 1].Rows)
                {
                    if (r.Photo is { } photo)
                    {
                        string part = $"image{++photos}.png";
                        using (var w = zip.CreateEntry("xl/media/" + part).Open()) w.Write(photo);
                        pictures.Add((row, part));
                    }
                    if (r.Article.Length == 0) Line(r.Level, ("A", r.Name)); else Line(r.Level, ("A", r.Name), ("M", r.Unit), ("O", r.Agsk), ("S", r.Article), ("AC", r.Text), ("AT", r.Price ?? "По запросу"));
                }
                xml.Append("</sheetData><drawing r:id=\"rId1\"/></worksheet>");
                Part($"xl/worksheets/sheet{n}.xml", xml.ToString());
                Part($"xl/worksheets/_rels/sheet{n}.xml.rels", Links([$"../drawings/drawing{n}.xml"]));
                Part($"xl/drawings/drawing{n}.xml", $"<d:wsDr xmlns:d=\"d\" xmlns:a=\"a\" xmlns:r=\"{rel}\">{string.Concat(pictures.Select((p, i) => $"<d:oneCellAnchor><d:from><d:col>22</d:col><d:row>{p.Row - 1}</d:row></d:from><d:pic><d:blipFill><a:blip r:embed=\"rId{i + 1}\"/></d:blipFill></d:pic></d:oneCellAnchor>"))}</d:wsDr>");
                Part($"xl/drawings/_rels/drawing{n}.xml.rels", Links(pictures.Select(p => "../media/" + p.Part)));
            }
            Part("xl/workbook.xml", $"<workbook xmlns=\"{main}\" xmlns:r=\"{rel}\"><sheets>{string.Concat(sheets.Select((s, i) => $"<sheet name=\"{s.Name}\" sheetId=\"{i + 1}\" r:id=\"rId{i + 1}\"/>"))}</sheets></workbook>");
            Part("xl/_rels/workbook.xml.rels", Links(sheets.Select((_, i) => $"worksheets/sheet{i + 1}.xml")));
            Part("xl/sharedStrings.xml", $"<sst xmlns=\"{main}\">{string.Concat(shared.Select(t => $"<si><t xml:space=\"preserve\">{SecurityElement.Escape(t)}</t></si>"))}</sst>");
        }
        return m.ToArray();
    }

    private const string CameraText = "Камера\nМаксимальное разрешение: 2688 × 1520\nОбъектив: фиксированный 2,8 мм\nУгол обзора: 2,8 мм, по горизонтали: 103°, по вертикали: 55°\nДальность ИК-подсветки: до 30 м\nПитание: 12 В пост. тока, PoE (802.3af), макс. 6,5 Вт\nСетевой интерфейс: 1 RJ45 10M/100M\nЗащита: IP67, IK10";

    /// <summary>Два обычных листа и распродажа впереди них, как в настоящем прайсе.</summary>
    private static Sheet[] Sample(object? price = null) =>
    [
        new("01. Распродажа",
            new(1, "Системы видеонаблюдения"), new(2, "Видеокамеры"), new(3, "IP купольные видеокамеры"),
            new(4, "Hikvision DS-TEST2D (2,8 мм) IP видеокамера", "T-0002", Price: 30000, Text: CameraText)),
        new("02. Системы видеонаблюдения",
            new(1, "Системы видеонаблюдения"),
            new(2, "Комплекты видеонаблюдения"), new(3, "Комплект тестовый 4 камеры", "T-0009", "компл", 200000),
            new(2, "Видеокамеры"),
            new(3, "IP цилиндрические видеокамеры"), new(4, "Hikvision DS-TEST4B  (2,8 мм) IP видеокамера уличная", "T-0001", Price: price ?? 45000, Text: CameraText, Agsk: "245-101-0001", Photo: Png),
            new(3, "IP купольные видеокамеры"), new(4, "Hikvision DS-TEST2D (2,8 мм) IP видеокамера", "T-0002", Price: 38000, Text: CameraText, Photo: Png),
            new(4, "Hikvision DS-TEST9 (4 мм) IP видеокамера", "T-0003")),
        new("07. Телекоммуникационное оборуд",
            new(1, "Телекоммуникационное оборудование"), new(2, "Коммутаторы"), new(3, "Управляемые"),
            new(4, "Hikvision DS-TEST16P Коммутатор PoE 16 портов", "T-0101", Price: 90000, Text: "Порты: 16 портов PoE 10/100/1000M RJ45, 2 порта SFP 1000M\nСтандарт: IEEE 802.3af/at\nОбщий бюджет PoE: 230 Вт\nВысота 1U"),
            new(2, "Кабели"), new(3, "Кабель UTP"), new(4, "Паритет Кабель UTP тестовый 4х2х0,5", "T-0201", "м", 120.5m)),
    ];

    private string Save(byte[] book, string name = "прайс.xlsx") { string path = Path.Combine(_dir, name); File.WriteAllBytes(path, book); return path; }
    private static GoodsCatalog Read(byte[] book) { using var zip = new ZipArchive(new MemoryStream(book)); return GoodsPriceList.Read(zip); }
    private static GoodsCatalog Catalog(params Sheet[] sheets) => Read(Book("22 декабря 2026 г.", "Казахстанский теңге", sheets.Length > 0 ? sheets : Sample()));
    private static Goods Of(GoodsCatalog c, string article) => c.Items.Single(g => g.Article == article);

    // ---------- Прайс-лист ----------

    [Fact]
    public void Price_list_becomes_sections_goods_and_photos()
    {
        var c = Catalog();
        Assert.Equal(("INTANT", Day, 6), (c.Supplier, c.Date, c.Items.Count));
        // Порядок полок задаёт лист, который разделу посвящён, а не распродажа.
        Assert.Equal(["Системы видеонаблюдения", "Телекоммуникационное оборудование"], c.Sections.Where(s => s.Parent is null).Select(s => s.Name));
        int cctv = c.Sections[0].Id;
        Assert.Equal(["Комплекты видеонаблюдения", "Видеокамеры"], c.Sections.Where(s => s.Parent == cctv).Select(s => s.Name));
        Assert.Equal(["Системы видеонаблюдения", "Видеокамеры", "IP цилиндрические видеокамеры"], c.Path(Of(c, "T-0001").Section));
        Assert.Equal(["T-0009", "T-0001", "T-0002", "T-0003", "T-0101", "T-0201"], c.Items.Select(g => g.Article));

        var camera = Of(c, "T-0001");
        Assert.Equal(("Hikvision DS-TEST4B (2,8 мм) IP видеокамера уличная", "шт", 45000m, "245-101-0001", false), (camera.Name, camera.Unit, camera.Price, camera.Agsk, camera.Sale));
        Assert.NotNull(camera.Photo);
        // Товар с распродажи остаётся один: в своём разделе, со своей фотографией и ценой распродажи.
        var sale = Of(c, "T-0002");
        Assert.Equal((30000m, true, "IP купольные видеокамеры"), (sale.Price, sale.Sale, c.Path(sale.Section)[^1]));
        Assert.NotNull(sale.Photo);
        Assert.Null(Of(c, "T-0003").Price);
        Assert.Equal(("м", 120.5m), (Of(c, "T-0201").Unit, Of(c, "T-0201").Price));
    }

    [Fact]
    public void Other_files_are_refused_and_nothing_changes()
    {
        using var store = new GoodsStore(Path.Combine(_dir, "нет.visitgoods"), Path.Combine(_dir, "свой"));
        Assert.Null(store.Load());
        void Refused(byte[] data, string reason) => Assert.Contains(reason, Assert.Throws<VisitFileException>(() => store.Import(Save(data))).Message);
        Refused(Encoding.UTF8.GetBytes("не книга"), ".xlsx");
        Refused([0xD0, 0xCF, 0x11, 0xE0, 1, 2, 3], ".xls");
        Refused(Xlsx.Write("Лист1", ["Название", "Цена"], [["Камера", 1]]), "не прайс-лист INTANT");
        Refused(Book("22.12.2026", "Доллар США", Sample()), "не в тенге");
        Assert.Throws<VisitFileException>(() => store.Import(Path.Combine(_dir, "нет такого.xlsx")));
        Assert.Empty(store.Catalog.Items);
        Assert.Empty(Directory.GetFiles(Path.Combine(_dir, "свой")));
    }

    // ---------- Модели ----------

    [Fact]
    public void Goods_become_models_with_data_from_the_description()
    {
        var c = Catalog();
        var models = c.Models();
        // Комплект и кабель на план не ставятся.
        Assert.Equal(["T-0001", "T-0002", "T-0003", "T-0101"], models.Keys.Order());
        var camera = models["T-0001"];
        Assert.Equal((DeviceType.Camera, "Hikvision", "DS-TEST4B (2,8 мм)"), (camera.Type, camera.Brand, camera.Name));
        Assert.Equal((2688d, 1520d, 2.8, 2.8, 103d, 55d), (camera[Param.ResolutionX], camera[Param.ResolutionY], camera[Param.FocalMin], camera[Param.FocalMax], camera[Param.HfovWide], camera[Param.VfovWide]));
        Assert.Equal((30d, 6.5, 100d, 45000d), (camera[Param.IrRange], camera[Param.PoeInputW], camera[Param.PortMbps], camera[Param.PurchasePrice]));
        Assert.Equal("прайс-лист INTANT от 22.12.2026", camera.SourceOf(Param.HfovWide));
        Assert.Equal(new SupplierRef("INTANT", "T-0001"), camera.Supplier);
        // Чего в описании нет, то остаётся неизвестным: программа не выдумывает характеристики.
        var bare = models["T-0003"];
        Assert.Equal((4d, null, null, null), (bare[Param.FocalMin], bare[Param.HfovWide], bare[Param.ResolutionX], bare[Param.PurchasePrice]));

        var sw = models["T-0101"];
        Assert.Equal((DeviceType.Switch, 16d, 16d, 2d, 230d, 30d, 1000d), (sw.Type, sw[Param.Ports], sw[Param.PoePorts], sw[Param.SfpPorts], sw[Param.PoeBudgetW], sw[Param.PoePerPortW], sw[Param.PortMbps]));
        // Записаны только характеристики, которые есть у такой карточки, а на любом компьютере товар получает один идентификатор.
        Assert.All(models.Values, m => Assert.All(m.Specs, x => Assert.Contains(m.Type, Params.All.Single(i => i.Key == x.Key).Types)));
        Assert.Equal(GoodsCatalog.Id("INTANT", "T-0001"), camera.Id);
        Assert.Equal(models.Values.Select(m => m.Id), Catalog().Models().Values.Select(m => m.Id));
    }

    [Fact]
    public void Shortened_name_keeps_the_difference_between_goods()
    {
        var c = Catalog(new Sheet("02. Системы видеонаблюдения", new(1, "Системы видеонаблюдения"), new(2, "IP цилиндрические видеокамеры"),
            new(3, "Hikvision DS-TEST5 (2,8 мм) IP видеокамера белая", "A"), new(3, "Hikvision DS-TEST5 (2,8 мм) IP видеокамера чёрная", "B"), new(3, "Hikvision DS-TEST5 (4 мм) IP видеокамера", "C")));
        var names = c.Models().Values.Select(m => m.Name).ToList();
        Assert.Equal(["DS-TEST5 (2,8 мм) IP видеокамера белая", "DS-TEST5 (2,8 мм) IP видеокамера чёрная", "DS-TEST5 (4 мм)"], names);
    }

    // ---------- Полки, поиск и цены ----------

    [Fact]
    public void Shelves_count_goods_and_search_understands_words()
    {
        var book = new GoodsBook(Catalog(), 10);
        var shelves = book.Children(null).ToList();
        Assert.Equal([4, 2], shelves.Select(s => book.Count(s.Id)));
        var cameras = book.Children(shelves[0].Id).Single(s => s.Name == "Видеокамеры");
        Assert.Equal((3, 0), (book.Count(cameras.Id), book.Count(999)));
        // Число товаров полки равно сумме вложенных.
        Assert.Equal(book.Count(cameras.Id), book.Children(cameras.Id).Sum(s => book.Count(s.Id)));

        IEnumerable<string> Found(string text, int? at = null) => book.Find(at, text).Select(g => g.Article);
        Assert.Equal(["T-0101"], Found("коммутатор 16"));
        Assert.Equal(["T-0001"], Found("ЦИЛИНДР 2,8"));
        Assert.Equal(["T-0001"], Found("245-101"));
        Assert.Equal(["T-0002"], Found("T-0002"));
        Assert.Empty(Found("T-0002", shelves[1].Id));
        Assert.Equal(6, Found("").Count());
        Assert.Equal(new Dictionary<int, int> { [shelves[1].Id] = 1 }, book.Counts(book.Find(null, "коммутатор 16")).Where(x => x.Key == shelves[1].Id).ToDictionary());

        // Скидка меняет закупку, а не прайс.
        var camera = book.Find(null, "T-0001").Single();
        Assert.Equal((45000m, 40500m, 40500d), (camera.Price, book.Cost(camera), book.Model(camera)![Param.PurchasePrice]));
        Assert.Contains("скидка 10 %", book.Model(camera)!.SourceOf(Param.PurchasePrice));
        Assert.Equal(camera, book.Of(book.Model(camera)!.Id));
        // Подбор цен берёт ту же цену, что карточка и строка сметы, какой бы столбец цен ни выбрали.
        Assert.Equal((null, 40500m, "шт"), book.Offers.Where(o => o.Article == "DS-TEST4B (2,8 мм)").Select(o => (o.Wholesale, o.Dealer, o.Unit)).Single());
        Assert.Equal(5, book.Offers.Count);
    }

    [Theory]
    [InlineData("Starlight Аккумулятор 12v-7ah", "аккумуляторы 12в 7 ач")]
    [InlineData("Starlight Аккумулятор 12v-7ah", "АКБ аккумулятор", false)]
    [InlineData("КСЕР Кабель U/UTP 4х2 Cat. 5e", "kcep кабеля cat5e")]
    [InlineData("KCEP Кабель U/UTP 4x2 Cat.5E", "ксер utp 4х2 cat 5е")]
    [InlineData("Hikvision DS-2CD2043G2-LI2U(2.8mm)", "ds2cd2043g2 2,8 мм")]
    [InlineData("Hikvision DS-2CD2043G2-LI2U(2,8 мм)", "2043g2-li2u 2.8mm")]
    [InlineData("Объектив 28 мм", "2,8 мм", false)]
    [InlineData("Объектив 2,8 мм", "8 мм", false)]
    [InlineData("Аккумулятор 12v-17ah", "7ач", false)]
    [InlineData("Аккумулятор 12v-17ah", "17")]
    [InlineData("Гибридная видеокамера", "ибп", false)]
    [InlineData("Монитор DS-D5027F3-2P2 (27\")", "монитор 32", false)]
    [InlineData("Блок питания 120-48", "блок питания 12 в", false)]
    [InlineData("Жесткий диск 6TB, 5400", "диск 4 тб", false)]
    [InlineData("Жесткий диск WD40PURX, 4TB", "диск 4 тб")]
    [InlineData("Точка доступа Wi-Fi 6", "wifi")]
    [InlineData("Камера WiFi 4MP", "wi-fi 4 мп")]
    [InlineData("ИБП 650VA 390W", "ибп 650 ва 390 вт")]
    [InlineData("ИБП 1 кВА", "1kva")]
    [InlineData("Блок питания 12 В, 60 Вт", "60w 12v")]
    [InlineData("Точка доступа DS-3WF02-5AC", "ds-3w")]
    [InlineData("Шкаф настенный 12U", "шкафы 12 u")]
    [InlineData("Патч-корд RJ-45 3 м", "rj45 3м")]
    [InlineData("Монитор 32”", "32\"")]
    [InlineData("Коммутатор", "")]
    [InlineData("Коммутатор", "коммутатор шкаф", false)]
    public void Search_understands_other_spelling(string name, string query, bool found = true) => Assert.Equal(found, Search.Has(name, query));

    [Fact]
    public void Estimate_row_knows_its_section_system_and_supplier()
    {
        var book = new GoodsBook(Catalog(), 0);
        ManualRow Row(string article) => book.Row(book.Find(null, article).Single(), 2);
        var camera = Row("T-0001");
        Assert.Equal((Section.Equipment, "Видеонаблюдение", "шт", 2m, 45000m, null), (camera.Section, camera.System, camera.Unit, camera.Quantity, camera.Cost, camera.Price));
        Assert.Equal((new SupplierRef("INTANT", "T-0001"), "INTANT, арт. T-0001, прайс от 22.12.2026"), (camera.Supplier, camera.Note));
        Assert.Equal((Section.Material, "м"), (Row("T-0201").Section, Row("T-0201").Unit));
        Assert.Null(Row("T-0003").Cost);
    }

    // ---------- Хранилище ----------

    [Fact]
    public void Store_uses_the_later_list_and_keeps_the_discount()
    {
        string shipped = Path.Combine(_dir, "INTANT.visitgoods"), own = Path.Combine(_dir, "свой");
        GoodsStore.Convert(Save(Book("01.12.2026", "Казахстанский теңге", Sample(41000))), shipped);
        using (var store = new GoodsStore(shipped, own))
        {
            Assert.Null(store.Load());
            Assert.Equal((new DateOnly(2026, 12, 1), 41000m), (store.Catalog.Date, Of(store.Catalog, "T-0001").Price));
            Assert.Equal(Png, store.Photo(Of(store.Catalog, "T-0001").Photo));
            Assert.Null(store.Photo("нет.png"));
            store.Import(Save(Book("22.12.2026", "Казахстанский теңге", Sample(45000))));
            store.SaveDiscount(12.5m);
            Assert.Equal((Day, 45000m), (store.Catalog.Date, Of(store.Catalog, "T-0001").Price));
            Assert.Equal(Png, store.Photo(Of(store.Catalog, "T-0001").Photo));
            // Более старый прайс не заменяет действующий.
            Assert.Contains("более поздний", Assert.Throws<VisitFileException>(() => store.Import(Save(Book("05.12.2026", "Казахстанский теңге", Sample(1))))).Message);
            Assert.Equal(45000m, Of(store.Catalog, "T-0001").Price);
        }
        using (var store = new GoodsStore(shipped, own))
        {
            Assert.Null(store.Load());
            Assert.Equal((Day, 12.5m), (store.Catalog.Date, store.Discount));
        }
        // С новой версией программы пришёл более поздний прайс: действует он.
        GoodsStore.Convert(Save(Book("15.01.2027", "Казахстанский теңге", Sample(47000))), shipped);
        using (var store = new GoodsStore(shipped, own))
        {
            Assert.Null(store.Load());
            Assert.Equal(47000m, Of(store.Catalog, "T-0001").Price);
        }
        // Повреждённый файл не мешает работать: открывается поставляемый, а человек об этом узнаёт.
        File.WriteAllBytes(Path.Combine(own, GoodsStore.FileName), [1, 2, 3]);
        File.WriteAllText(Path.Combine(own, "terms.json"), "{");
        using (var store = new GoodsStore(shipped, own))
        {
            Assert.NotNull(store.Load());
            Assert.Equal((47000m, 0m), (Of(store.Catalog, "T-0001").Price, store.Discount));
        }
        File.Delete(Path.Combine(own, "terms.json"));
        using (var store = new GoodsStore(shipped, own)) Assert.Contains("не прочитан", store.Load());
    }

    // ---------- Проект, закупка и документы ----------

    /// <summary>Две одинаковые камеры из каталога на плане и три строки, добавленные из него в смету.</summary>
    private static (ProjectState State, Guid Variant) Project(GoodsBook book, string extra = "T-0201")
    {
        var s = ProjectState.CreateNew("Каталог") with { Norms = ImmutableDictionary<Guid, MaterialNorm>.Empty };
        var floor = s.Floors.Keys.Single();
        var camera = book.Model(book.Find(null, "T-0001").Single())!;
        for (int i = 0; i < 2; i++)
        {
            (s, var id) = ProjectCommands.AddDevice(s, DeviceType.Camera, floor, new(i * 3, 0), 3);
            s = EquipmentEditor.SetModel(s, id, camera);
        }
        (s, var variant) = EstimateEditor.Create(s, "Стандарт", EstimateDefaults.Template());
        s = s.Update(variant, v => v with { Manual = [book.Row(book.Find(null, extra).Single(), 100), book.Row(book.Find(null, "T-0101").Single(), 1),
            new(Guid.NewGuid(), Section.Work, Materials.Shared, "Пусконаладка", "усл.", 1, 1000, 5000, null, "")] });
        return (s, variant);
    }

    [Fact]
    public void Estimate_without_markup_is_noticed()
    {
        var (s, id) = Project(new GoodsBook(Catalog(), 0));
        IReadOnlyList<string> Bare(ProjectState x) => [.. EstimateCheck.AtCost(Estimator.Calculate(x, x.Estimates[id])).Select(r => r.Name)];
        Issue[] Noticed(ProjectState x) => [.. EstimateCheck.Run(x, x.Estimates[id], Estimator.Calculate(x, x.Estimates[id])).Where(i => i.Object.EndsWith(": наценка", StringComparison.Ordinal))];

        // Камера, кабель и коммутатор идут по закупке. Работа ни при чём: у неё закупки нет.
        Assert.Equal(3, Bare(s).Count);
        var issue = Assert.Single(Noticed(s));
        Assert.Equal((Severity.Advice, "позиций: 3"), (issue.Severity, issue.Fact));
        // Выпуск рекомендация не останавливает и решения не требует.
        Assert.False(ReleasePolicy.Blocks(issue) || ReleasePolicy.NeedsDecision(issue));

        ProjectState With(decimal equipment, decimal material, decimal discount = 0) => s.Update(id, v => v with { Settings = v.Settings with { EquipmentMarkup = equipment, MaterialMarkup = material, Discount = discount } });
        Assert.Single(Bare(With(20, 0)));
        Assert.Empty(Bare(With(20, 20)));
        Assert.Empty(Noticed(With(20, 20)));
        // Скидка заказчику съела наценку.
        Assert.Equal(3, Bare(With(10, 10, 10)).Count);
    }

    [Fact]
    public void Purchase_list_names_the_supplier_and_the_article()
    {
        var (s, id) = Project(new GoodsBook(Catalog(), 10));
        var r = Estimator.Calculate(s, s.Estimates[id]);
        var camera = r.Purchases.Single(p => p.Name.Contains("DS-TEST4B"));
        Assert.Equal((2m, 81000m, "INTANT", "арт. T-0001"), (camera.Quantity, camera.Cost, camera.Supplier, camera.Note));
        // Добавленное из каталога строкой тоже покупается, а работа — нет.
        Assert.Equal((100m, "м", "INTANT", "арт. T-0201"), r.Purchases.Where(p => p.Name.Contains("UTP")).Select(p => (p.Quantity, p.Unit, p.Supplier, p.Note)).Single());
        Assert.Equal((1m, 81000m, "арт. T-0101"), r.Purchases.Where(p => p.Name.Contains("DS-TEST16P")).Select(p => (p.Quantity, p.Cost!.Value, p.Note)).Single());
        Assert.DoesNotContain(r.Purchases, p => p.Name == "Пусконаладка");

        // Цена другого поставщика: артикул прежнего к заказу не относится.
        var model = s.Models.Values.Single(m => m.Name.Contains("DS-TEST4B")).Id;
        var changed = EstimateEditor.SetPrice(s, id, new($"model:{model}", 39000, null, "Другой", "KZT", 39000, 1, Day, null, "", null, "счёт"));
        Assert.Equal((78000m, "Другой", ""), Estimator.Calculate(changed, changed.Estimates[id]).Purchases.Where(p => p.Name.Contains("DS-TEST4B")).Select(p => (p.Cost!.Value, p.Supplier, p.Note)).Single());

        // Снимок в проекте не зависит от каталога и переживает сохранение.
        string path = Path.Combine(_dir, "каталог.visit");
        VisitFile.Save(path, s);
        var opened = VisitFile.Load(path).State;
        Assert.Equal(VisitFile.Canonical(s), VisitFile.Canonical(opened));
        Assert.Equal(new SupplierRef("INTANT", "T-0001"), opened.Models[model].Supplier);
        Assert.Equal(r.Purchase, Estimator.Calculate(opened, opened.Estimates[id]).Purchase);
    }

    [Theory]
    [InlineData("T-0201")] // обычный товар
    [InlineData("T-0301")] // товар, в названии которого стоит имя поставщика
    public void Client_documents_do_not_reveal_the_supplier(string extra)
    {
        var goods = Sample();
        goods[2] = goods[2] with { Rows = [.. goods[2].Rows, new(2, "Аккумуляторы"), new(3, "Intant 12V-TEST Аккумулятор 12 В 7 Ач", "T-0301", Price: 9000)] };
        var (s, id) = Project(new GoodsBook(Catalog(goods), 10), extra);
        // Без наценки цена клиента и должна равняться закупочной.
        s = s.Update(id, v => v with { Settings = v.Settings with { EquipmentMarkup = 25, MaterialMarkup = 25 } });
        var r = Estimator.Calculate(s, s.Estimates[id]);
        var secrets = InternalSecrets.From(r, Proposal.Empty, s.Estimates[id], s);
        Assert.Contains("арт. T-0001", secrets.Texts);
        Assert.Equal(extra == "T-0201", secrets.Texts.Contains("INTANT"));

        var formats = Enum.GetValues<ReportFormat>();
        var files = Releases.Build(ClientOffer.Create(r, Proposal.Empty, null, Day, "Рабочая редакция", true).ToReport(), "КП", formats, secrets);
        Assert.All(files, f => Assert.True(f.Verdict!.Clean, f.Verdict.Text));
        // Содержание выпуска сверено независимо: ни артикула, ни прайса, ни закупочной цены.
        using (var zip = new ZipArchive(new MemoryStream(files.Single(f => f.Name.EndsWith("xlsx")).Data)))
        {
            string all = string.Concat(zip.Entries.Select(e => { using var x = new StreamReader(e.Open()); return x.ReadToEnd(); }));
            foreach (string mark in new[] { "T-0001", "прайс", "40500", "81000" }) Assert.DoesNotContain(mark, all);
            Assert.Equal(extra == "T-0301", all.Contains("intant", StringComparison.OrdinalIgnoreCase));
            Assert.Contains("DS-TEST4B", all);
        }

        // Документ со служебной пометкой не выпускается ни в одном формате.
        var leak = ClientOffer.Create(r, Proposal.Empty with { Terms = "INTANT, арт. T-0101, прайс от 22.12.2026" }, null, Day, "Рабочая редакция", true).ToReport();
        Assert.All(formats, f => Assert.Throws<VisitFileException>(() => Releases.Build(leak, "КП", [f], secrets)));
    }

    [Fact]
    public void Placement_tries_one_camera_of_each_view()
    {
        static EquipmentModel Camera(string name, double angle, double? price, double x = 2688) => new EquipmentModel(Guid.NewGuid(), DeviceType.Camera, "", name, ImmutableSortedDictionary<Param, Spec>.Empty)
            .With(Param.ResolutionX, x, "").With(Param.HfovWide, angle, "").With(Param.PurchasePrice, price, "");
        EquipmentModel[] all = [Camera("дорогая", 103, 90000), Camera("дешёвая", 103.5, 45000), Camera("без цены", 102.6, null), Camera("узкая", 80, 60000), Camera("другой кадр", 103, 70000, 3840), Camera("нет угла", 0, 10) with { Specs = ImmutableSortedDictionary<Param, Spec>.Empty }];
        Assert.Equal(["дешёвая", "другой кадр", "узкая"], CameraPlanner.Cheapest(all).Select(m => m.Name).Order());
    }
}
