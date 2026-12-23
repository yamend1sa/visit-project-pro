using System.Globalization;
using System.IO.Compression;
using Visit.Core;

namespace Visit.Infrastructure;

/// <summary>Прайс-лист INTANT: книга Excel, где разделы — уровни группировки строк, а фотографии стоят в строках товаров.</summary>
public static class GoodsPriceList
{
    public const string Supplier = "INTANT";
    private const long MaxPhoto = 2 << 20;

    private sealed record Line(int Sheet, IReadOnlyList<string> Path, Goods Goods);

    /// <summary>Читает книгу. Фотографии остаются частями архива, их имена стоят в товарах.</summary>
    /// <exception cref="VisitFileException">Файл не похож на прайс-лист INTANT.</exception>
    public static GoodsCatalog Read(ZipArchive book)
    {
        var sheets = Xlsx.ReadBook(book);
        var lines = new List<Line>();
        DateOnly date = default;
        for (int i = 0; i < sheets.Count; i++)
        {
            var rows = sheets[i].Rows;
            int head = rows.TakeWhile(r => !(Column(r, "Товар") >= 0 && Column(r, "Артикул") >= 0)).Count();
            if (head == rows.Count) continue;
            // «Цена» стоит под названием магазина, на строку ниже остальных заголовков.
            int price = rows.Skip(head).Take(3).Select(r => Column(r, "Цена")).FirstOrDefault(c => c >= 0, -1);
            if (price < 0) continue;
            int name = Column(rows[head], "Товар"), unit = Column(rows[head], "Ед."), agsk = Column(rows[head], "Код АГСК"), article = Column(rows[head], "Артикул"), text = Column(rows[head], "Описание");
            foreach (var r in rows.Take(head))
            {
                if (r.Cells.Any(c => c.StartsWith("Дата", StringComparison.OrdinalIgnoreCase)) && Date(r.Cells) is { } d) date = d;
                if (r.Cells.Any(c => c.StartsWith("Валюта", StringComparison.OrdinalIgnoreCase)) && !r.Cells.Any(c => c.Contains("тенге", StringComparison.OrdinalIgnoreCase) || c.Contains("теңге", StringComparison.OrdinalIgnoreCase) || c is "KZT" or "₸"))
                    throw new VisitFileException("Цены прайс-листа не в тенге. Каталог поставщика ведётся в тенге.");
            }
            var path = new SortedDictionary<int, string>();
            foreach (var r in rows.Skip(head + 1))
            {
                string Cell(int c) => c >= 0 && c < r.Cells.Count ? r.Cells[c].Trim() : "";
                if (Cell(name).Length == 0) continue;
                if (Cell(article).Length == 0)
                {
                    if (r.Cells.Count(c => c.Trim().Length > 0) > 1) continue;
                    foreach (int deeper in path.Keys.Where(k => k >= r.Level).ToList()) path.Remove(deeper);
                    // Нулевой уровень — общий заголовок «Товары».
                    if (r.Level > 0) path[r.Level] = Title(Cell(name));
                    continue;
                }
                decimal? cost = decimal.TryParse(Cell(price).Replace(" ", "").Replace(',', '.'), NumberStyles.Number, CultureInfo.InvariantCulture, out var p) && p > 0 ? p : null;
                lines.Add(new(i, [.. path.Values], new(Cell(article), Title(Cell(name)), Cell(unit), cost, Cell(text), Cell(agsk), 0, sheets[i].Name.Contains("Распродажа", StringComparison.OrdinalIgnoreCase), Photo(book, r.Picture))));
            }
        }
        if (lines.Count == 0) throw new VisitFileException("Это не прайс-лист INTANT: в книге нет таблицы со столбцами «Товар», «Артикул» и «Цена».");

        // Один и тот же раздел встречается на разных листах. Порядок задаёт лист, который этому разделу посвящён.
        bool Own(Line l) => l.Path.Count > 0 && Bare(sheets[l.Sheet].Name) is { Length: > 3 } t && l.Path[0].StartsWith(t, StringComparison.OrdinalIgnoreCase);
        var sections = new List<GoodsSection>();
        var known = new Dictionary<(int?, string), int>();
        int Section(IReadOnlyList<string> path)
        {
            int? parent = null;
            foreach (string s in path.DefaultIfEmpty("Прочее"))
            {
                if (!known.TryGetValue((parent, s.ToLowerInvariant()), out int id)) { known[(parent, s.ToLowerInvariant())] = id = sections.Count + 1; sections.Add(new(id, parent, s)); }
                parent = id;
            }
            return parent!.Value;
        }
        foreach (var l in lines.Where(Own)) Section(l.Path);
        // Товар распродажи, который есть и в своём разделе, остаётся один: в разделе, но с ценой распродажи.
        var items = lines.GroupBy(l => l.Goods.Article).Select(g =>
        {
            var main = g.FirstOrDefault(l => !l.Goods.Sale) ?? g.First();
            var sale = g.FirstOrDefault(l => l.Goods.Sale)?.Goods;
            return main.Goods with { Section = Section(main.Path), Sale = sale is not null, Price = sale?.Price ?? main.Goods.Price };
        }).ToList();
        // Товары идут в том же порядке, что и разделы дерева.
        var order = new Dictionary<int, int>();
        void Walk(int? parent) { foreach (var s in sections.Where(s => s.Parent == parent)) { order[s.Id] = order.Count; Walk(s.Id); } }
        Walk(null);
        return new(Supplier, date == default ? DateOnly.FromDateTime(DateTime.Today) : date, sections, [.. items.OrderBy(g => order[g.Section])]);
    }

    private static int Column(Xlsx.SheetRow r, string title) => r.Cells.TakeWhile(c => !string.Equals(c.Trim(), title, StringComparison.OrdinalIgnoreCase)).Count() is var n && n < r.Cells.Count ? n : -1;
    private static string Title(string s) => string.Join(' ', s.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    // «02. Системы видеонаблюдения» → «Системы видеонаблюдения».
    private static string Bare(string sheet) => sheet.TrimStart(' ', '.', '0', '1', '2', '3', '4', '5', '6', '7', '8', '9').Trim();

    private static DateOnly? Date(IReadOnlyList<string> cells)
    {
        foreach (string c in cells)
            if (DateOnly.TryParseExact(c.Replace("г.", "").Trim(), ["d MMMM yyyy", "dd.MM.yyyy", "d.M.yyyy", "yyyy-MM-dd"], CultureInfo.GetCultureInfo("ru-RU"), DateTimeStyles.AllowWhiteSpaces, out var d)) return d;
        return null;
    }

    private static string? Photo(ZipArchive book, string? part) => part is not null && Path.GetExtension(part).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg" && book.GetEntry(part) is { Length: > 0 and <= MaxPhoto } ? part : null;
}
