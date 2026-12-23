using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml.Linq;
using MigraDoc.DocumentObjectModel;
using MigraDoc.DocumentObjectModel.Tables;
using MigraDoc.Rendering;
using PdfSharp.Fonts;
using Visit.Application;

namespace Visit.Infrastructure;

public enum ReportFormat { Xlsx, Docx, Pdf }

/// <summary>Записывает документ в XLSX, DOCX или PDF. Файлы содержат только текст документа: без формул, свойств автора, примечаний и внешних ссылок.</summary>
public static class ReportFiles
{
    public static byte[] Write(Report r, ReportFormat format)
    {
        r = r with { Blocks = [.. r.Blocks.Select(Clean)] };
        return format switch { ReportFormat.Xlsx => Xlsx(r), ReportFormat.Docx => Docx(r), _ => Pdf(r) };
    }

    // Управляющие символы недопустимы в XML и не печатаются.
    private static string Clean(string t) => new([.. t.Where(c => c is '\t' or '\n' || !char.IsControl(c) && !char.IsSurrogate(c))]);
    private static ReportBlock Clean(ReportBlock b) => b switch
    {
        ReportHeading h => new ReportHeading(Clean(h.Text)), ReportText t => t with { Text = Clean(t.Text) }, ReportTable t => t with { Rows = [.. t.Rows.Select(r => r with { Cells = [.. r.Cells.Select(c => c is string s ? Clean(s) : c)] })] }, _ => b,
    };

    internal static bool IsPng(byte[] data) => data.AsSpan().StartsWith((byte[])[0x89, 0x50, 0x4E, 0x47]);

    /// <summary>Размер картинки PNG или JPEG в пикселях; null — другой формат.</summary>
    public static (int Width, int Height)? ImageSize(byte[] d)
    {
        if (IsPng(d) && d.Length > 24) return (d[16] << 24 | d[17] << 16 | d[18] << 8 | d[19], d[20] << 24 | d[21] << 16 | d[22] << 8 | d[23]);
        if (d.Length < 4 || d[0] != 0xFF || d[1] != 0xD8) return null;
        for (int i = 2; i + 9 < d.Length && d[i] == 0xFF;)
        {
            int marker = d[i + 1], length = d[i + 2] << 8 | d[i + 3];
            if (marker is >= 0xC0 and <= 0xCF and not (0xC4 or 0xC8 or 0xCC)) return (d[i + 7] << 8 | d[i + 8], d[i + 5] << 8 | d[i + 6]);
            i += 2 + length;
        }
        return null;
    }

    /// <summary>Логотип вписывается в 50 × 18 мм.</summary>
    private static (double W, double H)? LogoSize(byte[]? logo)
    {
        if (logo is null || ImageSize(logo) is not { Width: > 0, Height: > 0 } s) return null;
        double k = Math.Min(50.0 / s.Width, 18.0 / s.Height);
        return (s.Width * k, s.Height * k);
    }

    private static byte[] Zip(Action<Action<string, string>, Action<string, byte[]>> fill)
    {
        using var memory = new MemoryStream();
        using (var zip = new ZipArchive(memory, ZipArchiveMode.Create, true))
        {
            void Raw(string name, byte[] data) { using var s = zip.CreateEntry(name).Open(); s.Write(data); }
            fill((name, xml) => Raw(name, Encoding.UTF8.GetBytes("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" + xml)), Raw);
        }
        return memory.ToArray();
    }

    private const string RelType = "http://schemas.openxmlformats.org/officeDocument/2006/relationships/";
    private static string Rels(params (string Id, string Type, string Target)[] items) =>
        "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" + string.Concat(items.Select(i => $"<Relationship Id=\"{i.Id}\" Type=\"{RelType}{i.Type}\" Target=\"{i.Target}\"/>")) + "</Relationships>";
    private static string Types(bool? png, params (string Part, string Type)[] items) =>
        "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\"><Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/><Default Extension=\"xml\" ContentType=\"application/xml\"/>"
        + (png is { } p ? p ? "<Default Extension=\"png\" ContentType=\"image/png\"/>" : "<Default Extension=\"jpg\" ContentType=\"image/jpeg\"/>" : "")
        + string.Concat(items.Select(i => $"<Override PartName=\"{i.Part}\" ContentType=\"application/vnd.openxmlformats-officedocument.{i.Type}+xml\"/>")) + "</Types>";
    private static string Xml(XElement e) => e.ToString(SaveOptions.DisableFormatting);

    // ---------- Excel ----------

    /// <summary>Имя листа для Excel: до 31 знака, без : \ / ? * [ ] и апострофов по краям, без повторов. Иначе Excel считает файл повреждённым.</summary>
    public static string SheetName(string name, IEnumerable<string> used)
    {
        const int max = 31;
        string s = new string([.. name.Select(c => c is ':' or '\\' or '/' or '?' or '*' or '[' or ']' || char.IsControl(c) ? ' ' : c)]).Trim(' ', '\'');
        if (s.Length > max) s = s.LastIndexOf(' ', max) is > 10 and var cut ? s[..cut].TrimEnd() : s[..max];
        if (s.Length == 0) s = "Лист";
        var taken = used.ToHashSet(StringComparer.OrdinalIgnoreCase);
        string result = s;
        for (int n = 2; taken.Contains(result); n++) { string tail = $" {n}"; result = s[..Math.Min(s.Length, max - tail.Length)] + tail; }
        return result;
    }

    /// <summary>Имена листов книги в том виде, в каком они записаны в файл.</summary>
    internal static List<string> SheetNames(Report r) =>
        r.Blocks.OfType<ReportPage>().Select(p => p.Name).Prepend(r.Sheet).Aggregate(new List<string>(), (list, name) => { list.Add(SheetName(name, list)); return list; });

    private static byte[] Xlsx(Report r)
    {
        XNamespace m = "http://schemas.openxmlformats.org/spreadsheetml/2006/main", rel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships", xdr = "http://schemas.openxmlformats.org/drawingml/2006/spreadsheetDrawing", a = "http://schemas.openxmlformats.org/drawingml/2006/main";
        // Стили: 0 текст, 1 жирный, 2 заголовок, 3 шапка, 4 ячейка, 5 жирная ячейка, 6 число, 7 жирное число, 8 целое, 9 жирное целое, 10 пометка, 11 точная цена.
        const string border = "<border/><border><left style=\"thin\"><color rgb=\"FFBFC7CE\"/></left><right style=\"thin\"><color rgb=\"FFBFC7CE\"/></right><top style=\"thin\"><color rgb=\"FFBFC7CE\"/></top><bottom style=\"thin\"><color rgb=\"FFBFC7CE\"/></bottom></border>";
        static string F(int font, int fill, int line, int format, string align) => $"<xf numFmtId=\"{format}\" fontId=\"{font}\" fillId=\"{fill}\" borderId=\"{line}\" xfId=\"0\" applyFont=\"1\" applyFill=\"1\" applyBorder=\"1\" applyNumberFormat=\"1\" applyAlignment=\"1\"><alignment vertical=\"top\" wrapText=\"1\"{align}/></xf>";
        string styles = $"<styleSheet xmlns=\"{m}\"><numFmts count=\"1\"><numFmt numFmtId=\"164\" formatCode=\"#,##0.00##\"/></numFmts><fonts count=\"4\"><font><sz val=\"10\"/><name val=\"Calibri\"/></font><font><b/><sz val=\"10\"/><name val=\"Calibri\"/></font><font><b/><sz val=\"13\"/><name val=\"Calibri\"/></font><font><b/><sz val=\"14\"/><color rgb=\"FFC62828\"/><name val=\"Calibri\"/></font></fonts>"
            + $"<fills count=\"3\"><fill><patternFill patternType=\"none\"/></fill><fill><patternFill patternType=\"gray125\"/></fill><fill><patternFill patternType=\"solid\"><fgColor rgb=\"FFE4EDF3\"/></patternFill></fill></fills><borders count=\"2\">{border}</borders><cellStyleXfs count=\"1\"><xf/></cellStyleXfs><cellXfs count=\"12\">"
            + F(0, 0, 0, 0, "") + F(1, 0, 0, 0, "") + F(2, 0, 0, 0, "") + F(1, 2, 1, 0, " horizontal=\"center\"") + F(0, 0, 1, 0, "") + F(1, 0, 1, 0, "") + F(0, 0, 1, 4, "") + F(1, 0, 1, 4, "") + F(0, 0, 1, 3, "") + F(1, 0, 1, 3, "") + F(3, 0, 0, 0, "") + F(0, 0, 1, 164, "")
            + "</cellXfs><cellStyles count=\"1\"><cellStyle name=\"Normal\" xfId=\"0\" builtinId=\"0\"/></cellStyles></styleSheet>";

        var sheets = new List<(string Name, List<ReportBlock> Blocks)> { (r.Sheet, []) };
        foreach (var b in r.Blocks) if (b is ReportPage p) sheets.Add((p.Name, [])); else sheets[^1].Blocks.Add(b);
        sheets = [.. sheets.Zip(SheetNames(r), (s, name) => (name, s.Blocks))];
        var logo = LogoSize(r.Logo);
        bool png = r.Logo is not null && IsPng(r.Logo);
        string image = png ? "logo.png" : "logo.jpg";

        return Zip((part, raw) =>
        {
            var overrides = new List<(string, string)> { ("/xl/workbook.xml", "spreadsheetml.sheet.main"), ("/xl/styles.xml", "spreadsheetml.styles") };
            for (int n = 1; n <= sheets.Count; n++) overrides.Add(($"/xl/worksheets/sheet{n}.xml", "spreadsheetml.worksheet"));
            if (logo is not null) overrides.Add(("/xl/drawings/drawing1.xml", "drawing"));
            part("[Content_Types].xml", Types(logo is null ? null : png, [.. overrides]));
            part("_rels/.rels", Rels(("rId1", "officeDocument", "xl/workbook.xml")));
            part("xl/workbook.xml", Xml(new XElement(m + "workbook", new XAttribute(XNamespace.Xmlns + "r", rel), new XElement(m + "sheets", sheets.Select((s, i) => new XElement(m + "sheet", new XAttribute("name", s.Name), new XAttribute("sheetId", i + 1), new XAttribute(rel + "id", $"rId{i + 1}")))))));
            part("xl/_rels/workbook.xml.rels", Rels([.. sheets.Select((_, i) => ($"rId{i + 1}", "worksheet", $"worksheets/sheet{i + 1}.xml")), ($"rId{sheets.Count + 1}", "styles", "styles.xml")]));
            part("xl/styles.xml", styles);
            for (int n = 0; n < sheets.Count; n++) part($"xl/worksheets/sheet{n + 1}.xml", Xml(Sheet(sheets[n].Blocks, n == 0 && logo is not null)));
            if (logo is not { } size) return;
            part("xl/worksheets/_rels/sheet1.xml.rels", Rels(("rId1", "drawing", "../drawings/drawing1.xml")));
            part("xl/drawings/_rels/drawing1.xml.rels", Rels(("rId1", "image", $"../media/{image}")));
            part("xl/drawings/drawing1.xml", Xml(new XElement(xdr + "wsDr", new XAttribute(XNamespace.Xmlns + "a", a), new XAttribute(XNamespace.Xmlns + "r", rel), new XElement(xdr + "oneCellAnchor",
                new XElement(xdr + "from", new XElement(xdr + "col", 0), new XElement(xdr + "colOff", 0), new XElement(xdr + "row", 0), new XElement(xdr + "rowOff", 0)), new XElement(xdr + "ext", new XAttribute("cx", Emu(size.W)), new XAttribute("cy", Emu(size.H))),
                new XElement(xdr + "pic", new XElement(xdr + "nvPicPr", new XElement(xdr + "cNvPr", new XAttribute("id", 1), new XAttribute("name", "Logo")), new XElement(xdr + "cNvPicPr")),
                    new XElement(xdr + "blipFill", new XElement(a + "blip", new XAttribute(rel + "embed", "rId1")), new XElement(a + "stretch", new XElement(a + "fillRect"))), Shape(xdr, a, size)), new XElement(xdr + "clientData")))));
            raw($"xl/media/{image}", r.Logo!);
        });

        XElement Sheet(List<ReportBlock> blocks, bool withLogo)
        {
            var tables = blocks.OfType<ReportTable>().ToList();
            int width = Math.Max(1, tables.Select(t => t.Columns.Count).DefaultIfEmpty(6).Max());
            double[] mm = [.. Enumerable.Range(0, width).Select(i => tables.Select(t => i < t.Columns.Count ? t.Columns[i].Width : 0).DefaultIfEmpty(28).Max())];
            var rows = new List<XElement>();
            var merges = new List<string>();
            string last = Letter(width - 1);
            void Line(string text, int style, double height)
            {
                rows.Add(new(m + "row", new XAttribute("r", rows.Count + 1), new XAttribute("ht", height.ToString(CultureInfo.InvariantCulture)), new XAttribute("customHeight", 1), Cell(text, style, 0)));
                if (width > 1) merges.Add($"A{rows.Count}:{last}{rows.Count}");
            }
            XElement Cell(object? v, int style, int column)
            {
                var c = new XElement(m + "c", new XAttribute("r", $"{Letter(column)}{rows.Count + 1}"), new XAttribute("s", style));
                if (v is decimal or int) c.Add(new XElement(m + "v", Convert.ToString(v, CultureInfo.InvariantCulture)));
                else if (v is not null) { c.Add(new XAttribute("t", "inlineStr")); c.Add(new XElement(m + "is", new XElement(m + "t", new XAttribute(XNamespace.Xml + "space", "preserve"), v.ToString()))); }
                return c;
            }
            double page = mm.Sum();
            double Height(string text, double w) => 14 * text.Split('\n').Sum(l => Math.Max(1, Math.Ceiling(l.Length * 1.95 / w)));
            if (withLogo) Line("", 0, 54);
            if (r.Mark.Length > 0) Line(r.Mark, 10, 20);
            foreach (var b in blocks)
                switch (b)
                {
                    case ReportHeading h: Line(h.Text, 2, 22); break;
                    case ReportText t: Line(t.Text, t.Bold ? 1 : 0, Height(t.Text, page)); break;
                    case ReportTable t:
                        rows.Add(new(m + "row", new XAttribute("r", rows.Count + 1), t.Columns.Select((c, i) => Cell(c.Header, 3, i))));
                        foreach (var row in t.Rows)
                            rows.Add(new(m + "row", new XAttribute("r", rows.Count + 1), new XAttribute("ht", row.Cells.Select((c, i) => c is string s ? Height(s, mm[i]) : 14).DefaultIfEmpty(14).Max().ToString(CultureInfo.InvariantCulture)), new XAttribute("customHeight", 1),
                                row.Cells.Select((c, i) => Cell(c, c switch { int => row.Bold ? 9 : 8, decimal d => row.Bold ? 7 : decimal.Round(d, 2) == d ? 6 : 11, _ => row.Bold ? 5 : 4 }, i))));
                        Line("", 0, 8);
                        break;
                }
            return new(m + "worksheet", new XAttribute(XNamespace.Xmlns + "r", rel), new XElement(m + "sheetPr", new XElement(m + "pageSetUpPr", new XAttribute("fitToPage", 1))),
                new XElement(m + "cols", mm.Select((w, i) => new XElement(m + "col", new XAttribute("min", i + 1), new XAttribute("max", i + 1), new XAttribute("width", (w / 1.7).ToString("0.##", CultureInfo.InvariantCulture)), new XAttribute("customWidth", 1)))),
                new XElement(m + "sheetData", rows), merges.Count == 0 ? null : new XElement(m + "mergeCells", new XAttribute("count", merges.Count), merges.Select(x => new XElement(m + "mergeCell", new XAttribute("ref", x)))),
                new XElement(m + "pageMargins", new XAttribute("left", 0.6), new XAttribute("right", 0.4), new XAttribute("top", 0.5), new XAttribute("bottom", 0.5), new XAttribute("header", 0.3), new XAttribute("footer", 0.3)),
                new XElement(m + "pageSetup", new XAttribute("paperSize", 9), new XAttribute("orientation", r.Landscape ? "landscape" : "portrait"), new XAttribute("fitToWidth", 1), new XAttribute("fitToHeight", 0)),
                withLogo ? new XElement(m + "drawing", new XAttribute(rel + "id", "rId1")) : null);
        }
    }

    private static string Letter(int i) => i < 26 ? $"{(char)('A' + i)}" : $"{Letter(i / 26 - 1)}{(char)('A' + i % 26)}";
    private static long Emu(double mm) => (long)(mm * 36000);
    private static XElement Shape(XNamespace p, XNamespace a, (double W, double H) size) => new(p + "spPr",
        new XElement(a + "xfrm", new XElement(a + "off", new XAttribute("x", 0), new XAttribute("y", 0)), new XElement(a + "ext", new XAttribute("cx", Emu(size.W)), new XAttribute("cy", Emu(size.H)))), new XElement(a + "prstGeom", new XAttribute("prst", "rect"), new XElement(a + "avLst")));

    // ---------- Word ----------

    private static byte[] Docx(Report r)
    {
        XNamespace w = "http://schemas.openxmlformats.org/wordprocessingml/2006/main", rel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships", wp = "http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing", a = "http://schemas.openxmlformats.org/drawingml/2006/main", pic = "http://schemas.openxmlformats.org/drawingml/2006/picture";
        XAttribute V(object value) => new(w + "val", value);
        static int Twips(double mm) => (int)Math.Round(mm * 1440 / 25.4);
        XElement Para(string text, int half = 20, bool bold = false, string? align = null, string? color = null, int after = 60, bool keep = false) => new(w + "p",
            new XElement(w + "pPr", keep ? new XElement(w + "keepNext") : null, new XElement(w + "spacing", new XAttribute(w + "before", 0), new XAttribute(w + "after", after)), align is null ? null : new XElement(w + "jc", V(align))),
            new XElement(w + "r", new XElement(w + "rPr", bold ? new XElement(w + "b") : null, color is null ? null : new XElement(w + "color", V(color)), new XElement(w + "sz", V(half)), new XElement(w + "szCs", V(half))), new XElement(w + "t", new XAttribute(XNamespace.Xml + "space", "preserve"), text)));

        double page = r.Landscape ? 267 : 180;
        var logo = LogoSize(r.Logo);
        bool png = r.Logo is not null && IsPng(r.Logo);
        string image = png ? "logo.png" : "logo.jpg";
        var body = new XElement(w + "body");
        if (logo is { } size)
            body.Add(new XElement(w + "p", new XElement(w + "r", new XElement(w + "drawing", new XElement(wp + "inline", new XElement(wp + "extent", new XAttribute("cx", Emu(size.W)), new XAttribute("cy", Emu(size.H))), new XElement(wp + "docPr", new XAttribute("id", 1), new XAttribute("name", "Logo")),
                new XElement(a + "graphic", new XElement(a + "graphicData", new XAttribute("uri", pic.NamespaceName), new XElement(pic + "pic", new XElement(pic + "nvPicPr", new XElement(pic + "cNvPr", new XAttribute("id", 1), new XAttribute("name", "Logo")), new XElement(pic + "cNvPicPr")),
                    new XElement(pic + "blipFill", new XElement(a + "blip", new XAttribute(rel + "embed", "rId2")), new XElement(a + "stretch", new XElement(a + "fillRect"))), Shape(pic, a, size)))))))));
        foreach (var b in r.Blocks)
            switch (b)
            {
                case ReportHeading h: body.Add(Para(h.Text, 26, true, after: 100, keep: true)); break;
                case ReportText t: foreach (var line in t.Text.Split('\n')) body.Add(Para(line, 20, t.Bold)); break;
                case ReportPage: body.Add(new XElement(w + "p", new XElement(w + "r", new XElement(w + "br", new XAttribute(w + "type", "page"))))); break;
                case ReportTable t:
                    double k = Math.Min(1, page / t.Columns.Sum(c => c.Width));
                    int font = t.Columns.Count > 8 ? 13 : 18;
                    XElement Cell(string text, int i, bool bold, string? align, string? fill) => new(w + "tc", new XElement(w + "tcPr", new XElement(w + "tcW", new XAttribute(w + "w", Twips(t.Columns[i].Width * k)), new XAttribute(w + "type", "dxa")), fill is null ? null : new XElement(w + "shd", V("clear"), new XAttribute(w + "color", "auto"), new XAttribute(w + "fill", fill))), Para(text, font, bold, align, after: 20));
                    body.Add(new XElement(w + "tbl",
                        new XElement(w + "tblPr", new XElement(w + "tblW", new XAttribute(w + "w", Twips(t.Columns.Sum(c => c.Width) * k)), new XAttribute(w + "type", "dxa")), new XElement(w + "tblBorders", new[] { "top", "left", "bottom", "right", "insideH", "insideV" }.Select(e => new XElement(w + e, V("single"), new XAttribute(w + "sz", 4), new XAttribute(w + "space", 0), new XAttribute(w + "color", "BFC7CE")))), new XElement(w + "tblLayout", new XAttribute(w + "type", "fixed"))),
                        new XElement(w + "tblGrid", t.Columns.Select(c => new XElement(w + "gridCol", new XAttribute(w + "w", Twips(c.Width * k))))),
                        new XElement(w + "tr", new XElement(w + "trPr", new XElement(w + "cantSplit"), new XElement(w + "tblHeader")), t.Columns.Select((c, i) => Cell(c.Header, i, true, "center", "E4EDF3"))),
                        t.Rows.Select(row => new XElement(w + "tr", new XElement(w + "trPr", new XElement(w + "cantSplit")), row.Cells.Select((c, i) => Cell(Report.Show(c), i, row.Bold, t.Columns[i].Number || c is decimal or int ? "right" : null, null))))));
                    body.Add(Para("", 12));
                    break;
            }
        body.Add(new XElement(w + "sectPr", r.Mark.Length > 0 ? new XElement(w + "headerReference", new XAttribute(w + "type", "default"), new XAttribute(rel + "id", "rId1")) : null,
            new XElement(w + "pgSz", new XAttribute(w + "w", Twips(r.Landscape ? 297 : 210)), new XAttribute(w + "h", Twips(r.Landscape ? 210 : 297)), r.Landscape ? new XAttribute(w + "orient", "landscape") : null),
            new XElement(w + "pgMar", new[] { ("top", 15.0), ("right", 10), ("bottom", 15), ("left", 20), ("header", 7), ("footer", 7), ("gutter", 0) }.Select(x => new XAttribute(w + x.Item1, Twips(x.Item2))))));

        return Zip((part, raw) =>
        {
            var overrides = new List<(string, string)> { ("/word/document.xml", "wordprocessingml.document.main"), ("/word/styles.xml", "wordprocessingml.styles") };
            if (r.Mark.Length > 0) overrides.Add(("/word/header1.xml", "wordprocessingml.header"));
            part("[Content_Types].xml", Types(logo is null ? null : png, [.. overrides]));
            part("_rels/.rels", Rels(("rId1", "officeDocument", "word/document.xml")));
            part("word/document.xml", Xml(new XElement(w + "document", new XAttribute(XNamespace.Xmlns + "w", w), new XAttribute(XNamespace.Xmlns + "r", rel), new XAttribute(XNamespace.Xmlns + "wp", wp), new XAttribute(XNamespace.Xmlns + "a", a), new XAttribute(XNamespace.Xmlns + "pic", pic), body)));
            part("word/styles.xml", Xml(new XElement(w + "styles", new XElement(w + "docDefaults", new XElement(w + "rPrDefault", new XElement(w + "rPr", new XElement(w + "rFonts", new XAttribute(w + "ascii", "Calibri"), new XAttribute(w + "hAnsi", "Calibri"), new XAttribute(w + "cs", "Calibri")), new XElement(w + "lang", V("ru-RU"))))))));
            var links = new List<(string, string, string)> { ("rId3", "styles", "styles.xml") };
            if (r.Mark.Length > 0) { links.Add(("rId1", "header", "header1.xml")); part("word/header1.xml", Xml(new XElement(w + "hdr", Para(r.Mark, 28, true, "right", "C62828")))); }
            if (logo is not null) { links.Add(("rId2", "image", $"media/{image}")); raw($"word/media/{image}", r.Logo!); }
            part("word/_rels/document.xml.rels", Rels([.. links]));
        });
    }

    // ---------- PDF ----------

    internal const string FontName = "DejaVu Sans Condensed";

    private sealed class Fonts : IFontResolver
    {
        public byte[]? GetFont(string faceName)
        {
            using var s = typeof(ReportFiles).Assembly.GetManifestResourceStream(faceName)!;
            using var m = new MemoryStream();
            s.CopyTo(m);
            return m.ToArray();
        }
        public FontResolverInfo? ResolveTypeface(string family, bool bold, bool italic) => new(bold ? "DejaVuSansCondensed-Bold.ttf" : "DejaVuSansCondensed.ttf");
    }

    internal static readonly Lock PdfGate = new();
    internal static void UseFonts() => GlobalFontSettings.FontResolver ??= new Fonts();

    private static byte[] Pdf(Report r)
    {
        lock (PdfGate)
        {
            UseFonts();
            var d = new Document { Info = { Title = r.Title } };
            var normal = d.Styles[StyleNames.Normal]!;
            (normal.Font.Name, normal.Font.Size, normal.ParagraphFormat.SpaceAfter) = (FontName, 9, Unit.FromMillimeter(1.2));
            var section = d.AddSection();
            section.PageSetup = d.DefaultPageSetup.Clone();
            (section.PageSetup.PageWidth, section.PageSetup.PageHeight) = r.Landscape ? (Unit.FromMillimeter(297), Unit.FromMillimeter(210)) : (Unit.FromMillimeter(210), Unit.FromMillimeter(297));
            (section.PageSetup.LeftMargin, section.PageSetup.RightMargin, section.PageSetup.TopMargin, section.PageSetup.BottomMargin) = (Unit.FromMillimeter(20), Unit.FromMillimeter(10), Unit.FromMillimeter(r.Mark.Length > 0 ? 19 : 14), Unit.FromMillimeter(16));
            double page = r.Landscape ? 267 : 180;
            if (r.Mark.Length > 0)
            {
                var mark = section.Headers.Primary.AddParagraph(r.Mark);
                (mark.Format.Alignment, mark.Format.Font.Size, mark.Format.Font.Bold, mark.Format.Font.Color) = (ParagraphAlignment.Right, 13, true, new Color(198, 40, 40));
            }
            var foot = section.Footers.Primary.AddParagraph();
            (foot.Format.Alignment, foot.Format.Font.Size) = (ParagraphAlignment.Right, 8);
            foot.AddText("Страница "); foot.AddPageField(); foot.AddText(" из "); foot.AddNumPagesField();
            if (LogoSize(r.Logo) is { } size)
            {
                var image = section.AddParagraph().AddImage("base64:" + Convert.ToBase64String(r.Logo!));
                (image.Width, image.Height, image.LockAspectRatio) = (Unit.FromMillimeter(size.W), Unit.FromMillimeter(size.H), false);
            }
            foreach (var b in r.Blocks)
                switch (b)
                {
                    case ReportHeading h:
                        var title = section.AddParagraph(h.Text);
                        (title.Format.Font.Size, title.Format.Font.Bold, title.Format.SpaceBefore, title.Format.KeepWithNext) = (12, true, Unit.FromMillimeter(2.5), true);
                        break;
                    case ReportText t: foreach (var line in t.Text.Split('\n')) section.AddParagraph(line).Format.Font.Bold = t.Bold; break;
                    case ReportPage: section.AddPageBreak(); break;
                    case ReportTable t: Table(t); section.AddParagraph().Format.Font.Size = 4; break;
                }
            var render = new PdfDocumentRenderer { Document = d };
            render.RenderDocument();
            render.PdfDocument.Info.Creator = "VISIT Project Pro";
            using var memory = new MemoryStream();
            render.PdfDocument.Save(memory, false);
            return memory.ToArray();

            void Table(ReportTable t)
            {
                var table = section.AddTable();
                double k = Math.Min(1, page / t.Columns.Sum(c => c.Width));
                (table.Borders.Width, table.Borders.Color) = (0.4, new Color(191, 199, 206));
                table.Format.Font.Size = t.Columns.Count > 8 ? 6.5 : 8.5;
                table.Format.SpaceAfter = 0;
                (table.LeftPadding, table.RightPadding, table.TopPadding, table.BottomPadding) = (Unit.FromMillimeter(1), Unit.FromMillimeter(1), Unit.FromMillimeter(0.6), Unit.FromMillimeter(0.6));
                foreach (var c in t.Columns) table.AddColumn(Unit.FromMillimeter(c.Width * k));
                var head = table.AddRow();
                (head.HeadingFormat, head.Shading.Color, head.Format.Font.Bold, head.Format.Alignment) = (true, new Color(228, 237, 243), true, ParagraphAlignment.Center);
                for (int i = 0; i < t.Columns.Count; i++) head.Cells[i].AddParagraph(Fit(t.Columns[i].Header));
                foreach (var row in t.Rows)
                {
                    var line = table.AddRow();
                    line.Format.Font.Bold = row.Bold;
                    for (int i = 0; i < row.Cells.Count; i++)
                    {
                        var p = line.Cells[i].AddParagraph(Fit(Report.Show(row.Cells[i])));
                        if (t.Columns[i].Number || row.Cells[i] is decimal or int) p.Format.Alignment = ParagraphAlignment.Right;
                    }
                }
            }
            // Слишком длинное слово переносится по мягкому переносу, иначе оно вышло бы за ячейку.
            static string Fit(string text) => string.Join(' ', text.Split(' ').Select(w => w.Length <= 18 ? w : string.Join('\u00AD', w.Chunk(9).Select(c => new string(c)))));
        }
    }
}
