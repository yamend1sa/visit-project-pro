using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace Visit.Infrastructure;

/// <summary>Чтение листов и запись простой таблицы Excel (.xlsx) без сторонних библиотек.</summary>
public static class Xlsx
{
    private const long MaxPart = 64L << 20;
    private const int MaxRows = 20000, MaxColumns = 300;
    private static readonly XNamespace Main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main", Rel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";

    /// <exception cref="VisitFileException">Файл повреждён, защищён паролем или имеет другой формат.</exception>
    public static IReadOnlyList<IReadOnlyList<string>> Read(byte[] data)
    {
        if (data.AsSpan().StartsWith((byte[])[0xD0, 0xCF, 0x11, 0xE0])) throw new VisitFileException("Файл сохранён в старом формате .xls или защищён паролем. Сохраните его в Excel как .xlsx без пароля.");
        try
        {
            using var zip = new ZipArchive(new MemoryStream(data));
            var rows = new List<IReadOnlyList<string>>();
            foreach (var row in Rows(zip, Sheets(zip).First().Part, Shared(zip)))
            {
                if (row.Number > MaxRows) throw new VisitFileException($"На листе больше {MaxRows} строк. Разделите файл.");
                while (rows.Count < row.Number - 1) rows.Add([]);
                rows.Add(row.Cells);
            }
            return rows;
        }
        catch (Exception e) when (Broken(e)) { throw new VisitFileException("Файл не распознан как книга Excel (.xlsx).", e); }
    }

    private static bool Broken(Exception e) => e is InvalidDataException or XmlException or InvalidOperationException or NullReferenceException or IOException;

    /// <summary>Строка листа: уровень группировки, ячейки и картинка, стоящая в этой строке (часть книги).</summary>
    public sealed record SheetRow(int Number, int Level, IReadOnlyList<string> Cells, string? Picture);

    /// <summary>Все листы книги с группировкой строк и картинками.</summary>
    /// <exception cref="VisitFileException">Файл повреждён, защищён паролем или имеет другой формат.</exception>
    public static IReadOnlyList<(string Name, IReadOnlyList<SheetRow> Rows)> ReadBook(ZipArchive zip)
    {
        try
        {
            string[] shared = Shared(zip);
            return [.. Sheets(zip).Select(s => (s.Name, (IReadOnlyList<SheetRow>)[.. Rows(zip, s.Part, shared, Pictures(zip, s.Part))]))];
        }
        catch (Exception e) when (Broken(e)) { throw new VisitFileException("Файл не распознан как книга Excel (.xlsx).", e); }
    }

    private static string[] Shared(ZipArchive zip) => zip.GetEntry("xl/sharedStrings.xml") is { } ss ? [.. Load(ss).Root!.Elements().Where(e => e.Name.LocalName == "si").Select(Text)] : [];

    private static IEnumerable<(string Name, string Part)> Sheets(ZipArchive zip)
    {
        var book = Load(zip.GetEntry("xl/workbook.xml") ?? throw new InvalidDataException());
        var links = Links(zip, "xl/workbook.xml");
        return book.Descendants().Where(e => e.Name.LocalName == "sheet").Select(e => (e.Attribute("name")?.Value ?? "", links[e.Attributes().First(a => a.Name.LocalName == "id").Value]));
    }

    /// <summary>Связи части книги: идентификатор и полный путь другой части.</summary>
    private static Dictionary<string, string> Links(ZipArchive zip, string part)
    {
        int slash = part.LastIndexOf('/');
        string folder = part[..slash];
        if (zip.GetEntry($"{folder}/_rels/{part[(slash + 1)..]}.rels") is not { } rels) return [];
        string Full(string target)
        {
            var steps = new List<string>(target.StartsWith('/') ? [] : folder.Split('/'));
            foreach (string s in target.Split('/', StringSplitOptions.RemoveEmptyEntries)) if (s == "..") steps.RemoveAt(steps.Count - 1); else steps.Add(s);
            return string.Join('/', steps);
        }
        return Load(rels).Root!.Elements().Where(e => e.Attribute("TargetMode")?.Value != "External").ToDictionary(e => e.Attribute("Id")!.Value, e => Full(e.Attribute("Target")!.Value));
    }

    private static Dictionary<int, string> Pictures(ZipArchive zip, string sheet)
    {
        var found = new Dictionary<int, string>();
        foreach (string drawing in Links(zip, sheet).Values.Where(p => p.Contains("/drawings/drawing", StringComparison.Ordinal)))
        {
            var links = Links(zip, drawing);
            foreach (var anchor in Load(zip.GetEntry(drawing) ?? throw new InvalidDataException()).Root!.Elements())
            {
                string? row = anchor.Elements().FirstOrDefault(e => e.Name.LocalName == "from")?.Elements().FirstOrDefault(e => e.Name.LocalName == "row")?.Value;
                string? id = anchor.Descendants().FirstOrDefault(e => e.Name.LocalName == "blip")?.Attributes().FirstOrDefault(a => a.Name.LocalName == "embed")?.Value;
                if (int.TryParse(row, out int r) && id is not null && links.TryGetValue(id, out var part)) found.TryAdd(r + 1, part);
            }
        }
        return found;
    }

    private static IEnumerable<SheetRow> Rows(ZipArchive zip, string part, string[] shared, Dictionary<int, string>? pictures = null)
    {
        int last = 0;
        foreach (var row in Load(zip.GetEntry(part) ?? throw new InvalidDataException()).Descendants().Where(e => e.Name.LocalName == "row"))
        {
            int number = last = int.TryParse(row.Attribute("r")?.Value, out int r) ? r : last + 1;
            var cells = new List<string>();
            foreach (var c in row.Elements().Where(e => e.Name.LocalName == "c"))
            {
                int column = c.Attribute("r")?.Value is { } a ? Column(a) : cells.Count;
                if (column >= MaxColumns) continue;
                while (cells.Count <= column) cells.Add("");
                string value = c.Elements().FirstOrDefault(e => e.Name.LocalName == "v")?.Value ?? "";
                cells[column] = c.Attribute("t")?.Value switch
                {
                    "s" => int.TryParse(value, out int n) && n >= 0 && n < shared.Length ? shared[n] : "",
                    "inlineStr" => c.Elements().FirstOrDefault(e => e.Name.LocalName == "is") is { } inline ? Text(inline) : "",
                    "b" => value == "1" ? "да" : "нет", "e" => "",
                    "str" => value,
                    _ => double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double d) ? d.ToString("0.############", CultureInfo.InvariantCulture) : value,
                };
            }
            yield return new(number, int.TryParse(row.Attribute("outlineLevel")?.Value, out int level) ? level : 0, cells, pictures?.GetValueOrDefault(number));
        }
    }

    private static XDocument Load(ZipArchiveEntry entry)
    {
        if (entry.Length > MaxPart) throw new VisitFileException("Лист Excel слишком большой.");
        using var stream = entry.Open();
        using var reader = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = MaxPart });
        return XDocument.Load(reader);
    }

    // Фонетические подсказки (rPh) не входят в текст ячейки.
    private static string Text(XElement e) => string.Concat(e.Descendants().Where(t => t.Name.LocalName == "t" && t.Parent!.Name.LocalName != "rPh").Select(t => t.Value));

    private static int Column(string address)
    {
        int n = 0;
        foreach (char c in address.TakeWhile(char.IsAsciiLetter)) n = n * 26 + (char.ToUpperInvariant(c) - 'A' + 1);
        return Math.Max(0, n - 1);
    }

    /// <summary>Книга с одним листом: строки как текст, числа как числа.</summary>
    public static byte[] Write(string sheetName, IReadOnlyList<string> headers, IEnumerable<IReadOnlyList<object?>> rows)
    {
        XElement Cell(object? v) => v switch
        {
            null => new(Main + "c"),
            double or int => new(Main + "c", new XElement(Main + "v", Convert.ToString(v, CultureInfo.InvariantCulture))),
            _ => new(Main + "c", new XAttribute("t", "inlineStr"), new XElement(Main + "is", new XElement(Main + "t", new XAttribute(XNamespace.Xml + "space", "preserve"), v.ToString()))),
        };
        using var memory = new MemoryStream();
        using (var zip = new ZipArchive(memory, ZipArchiveMode.Create, true))
        {
            void Part(string name, string text) { using var w = new StreamWriter(zip.CreateEntry(name).Open(), new UTF8Encoding(false)); w.Write("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" + text); }
            Part("[Content_Types].xml", "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\"><Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/><Default Extension=\"xml\" ContentType=\"application/xml\"/><Override PartName=\"/xl/workbook.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml\"/><Override PartName=\"/xl/worksheets/sheet1.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml\"/></Types>");
            Part("_rels/.rels", "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"xl/workbook.xml\"/></Relationships>");
            Part("xl/_rels/workbook.xml.rels", "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet\" Target=\"worksheets/sheet1.xml\"/></Relationships>");
            Part("xl/workbook.xml", new XElement(Main + "workbook", new XAttribute(XNamespace.Xmlns + "r", Rel), new XElement(Main + "sheets", new XElement(Main + "sheet", new XAttribute("name", sheetName), new XAttribute("sheetId", 1), new XAttribute(Rel + "id", "rId1")))).ToString(SaveOptions.DisableFormatting));
            Part("xl/worksheets/sheet1.xml", new XElement(Main + "worksheet", new XElement(Main + "cols", headers.Select((h, i) => new XElement(Main + "col", new XAttribute("min", i + 1), new XAttribute("max", i + 1), new XAttribute("width", Math.Max(14, h.Length + 3)), new XAttribute("customWidth", 1)))),
                new XElement(Main + "sheetData", rows.Prepend([.. headers]).Select(r => new XElement(Main + "row", r.Select(Cell))))).ToString(SaveOptions.DisableFormatting));
        }
        return memory.ToArray();
    }
}
