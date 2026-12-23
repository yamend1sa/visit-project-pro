using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace Visit.Infrastructure;

/// <summary>Чтение первого листа и запись простой таблицы Excel (.xlsx) без сторонних библиотек.</summary>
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
            string[] shared = zip.GetEntry("xl/sharedStrings.xml") is { } ss ? [.. Load(ss).Root!.Elements().Where(e => e.Name.LocalName == "si").Select(Text)] : [];
            var book = Load(zip.GetEntry("xl/workbook.xml") ?? throw new InvalidDataException());
            var first = book.Descendants().First(e => e.Name.LocalName == "sheet");
            string id = first.Attributes().First(a => a.Name.LocalName == "id").Value;
            string target = Load(zip.GetEntry("xl/_rels/workbook.xml.rels")!).Root!.Elements().First(e => e.Attribute("Id")?.Value == id).Attribute("Target")!.Value;
            var sheet = Load(zip.GetEntry(target.StartsWith('/') ? target[1..] : "xl/" + target) ?? throw new InvalidDataException());

            var rows = new List<IReadOnlyList<string>>();
            foreach (var row in sheet.Descendants().Where(e => e.Name.LocalName == "row"))
            {
                int number = int.TryParse(row.Attribute("r")?.Value, out int r) ? r : rows.Count + 1;
                if (number > MaxRows) throw new VisitFileException($"На листе больше {MaxRows} строк. Разделите файл.");
                while (rows.Count < number - 1) rows.Add([]);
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
                rows.Add(cells);
            }
            return rows;
        }
        catch (Exception e) when (e is InvalidDataException or XmlException or InvalidOperationException or NullReferenceException or IOException)
        {
            throw new VisitFileException("Файл не распознан как книга Excel (.xlsx).", e);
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
