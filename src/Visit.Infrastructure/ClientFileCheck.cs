using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using Visit.Application;
using Visit.Core;

namespace Visit.Infrastructure;

/// <param name="Problems">Сведения или части, которых в клиентском файле быть не должно.</param>
/// <param name="Unread">Части, которые программа не смогла прочитать: они не проверены.</param>
public sealed record FileVerdict(IReadOnlyList<string> Problems, IReadOnlyList<string> Unread)
{
    public bool Clean => Problems.Count == 0 && Unread.Count == 0;
    public string Text => Clean ? "проверены все части файла, внутренних сведений нет" : string.Join("; ", Problems.Concat(Unread.Select(u => $"не проверено: {u}")));
}

/// <summary>
/// Проверка готового клиентского файла. Разрешён только текст самого документа и логотип:
/// любая другая строка, число, формула, примечание, свойство, скрытый лист или вложение — нарушение.
/// </summary>
public static class ClientFileCheck
{
    public static FileVerdict Check(byte[] file, ReportFormat format, Report expected, InternalSecrets secrets)
    {
        var problems = new List<string>();
        var unread = new List<string>();
        Secrets(expected.Texts(), secrets, problems);
        try
        {
            if (format == ReportFormat.Pdf) Pdf(file, expected.Title, expected.Texts(), true, problems, unread);
            else Package(file, format, expected, problems, unread);
        }
        catch (Exception e) when (e is InvalidDataException or VisitFileException or IOException) { unread.Add($"файл: {e.Message}"); }
        return new([.. problems.Distinct()], [.. unread.Distinct()]);
    }

    /// <summary>Проверка готового чертежа: в файле нет ничего, кроме надписей и слоёв листа.</summary>
    /// <param name="image">Имя файла подложки, на который может ссылаться чертёж.</param>
    public static FileVerdict Check(byte[] file, DrawingFormat format, string title, IReadOnlyList<Sheet> expected, string image, InternalSecrets secrets)
    {
        var problems = new List<string>();
        var unread = new List<string>();
        var texts = expected.SelectMany(s => s.Texts()).ToList();
        Secrets(texts, secrets, problems);
        try
        {
            if (format == DrawingFormat.Pdf) Pdf(file, title, texts, false, problems, unread);
            else if (format == DrawingFormat.Png)
            {
                // Изображение получено из проверенного листа, остаётся убедиться в отсутствии посторонних частей.
                if (DrawingFiles.Chunks(file).Where(c => c is not ("IHDR" or "pHYs" or "IDAT" or "IEND")).ToList() is { Count: > 0 } extra) problems.Add($"посторонние части PNG: {string.Join(", ", extra)}");
            }
            else DrawingFiles.Inspect(file, format, [.. texts], image, problems);
        }
        catch (Exception e) when (e is InvalidDataException or VisitFileException or IOException) { unread.Add($"файл: {e.Message}"); }
        return new([.. problems.Distinct()], [.. unread.Distinct()]);
    }

    // Внутренняя заметка могла попасть в разрешённое поле вручную, например в условия предложения.
    private static void Secrets(IEnumerable<string> texts, InternalSecrets secrets, List<string> problems)
    {
        foreach (var text in texts)
            if (secrets.Texts.FirstOrDefault(s => text.Contains(s, StringComparison.OrdinalIgnoreCase)) is { } leak) problems.Add($"внутренний текст «{Short(leak)}» в строке «{Short(text)}»");
    }

    private static string Short(string t) => t.Length > 60 ? t[..60] + "…" : t;
    private static string Squeeze(string t) => new([.. t.Where(c => !char.IsWhiteSpace(c) && !char.IsControl(c) && c is not ('\u00AD' or '-' or '\u2010' or '\u2011' or '\uFFFE'))]);

    private static void Package(byte[] file, ReportFormat format, Report expected, List<string> problems, List<string> unread)
    {
        var texts = expected.Texts().SelectMany(t => t.Split('\n').Append(t)).Select(t => t.Trim()).ToHashSet();
        if (format == ReportFormat.Xlsx) texts.UnionWith(ReportFiles.SheetNames(expected));
        var numbers = expected.Numbers().Select(n => Convert.ToDecimal(n, CultureInfo.InvariantCulture)).ToHashSet();
        string logoHash = expected.Logo is null ? "" : VisitFile.Hash(expected.Logo);
        string[] parts = format == ReportFormat.Xlsx
            ? ["[Content_Types].xml", "_rels/.rels", "xl/workbook.xml", "xl/_rels/workbook.xml.rels", "xl/styles.xml", "xl/worksheets/sheet1.xml", "xl/worksheets/_rels/sheet1.xml.rels", "xl/drawings/drawing1.xml", "xl/drawings/_rels/drawing1.xml.rels"]
            : ["[Content_Types].xml", "_rels/.rels", "word/document.xml", "word/styles.xml", "word/header1.xml", "word/_rels/document.xml.rels"];
        // Элементы, в которых прячут формулы, примечания, скрытый текст, правки и внешние ссылки.
        string[] forbidden = ["f", "definedName", "comment", "comments", "commentReference", "vanish", "webHidden", "del", "ins", "moveFrom", "instrText", "fldSimple", "externalReference", "hyperlink", "dataValidation", "extLst", "oleObject", "object", "customXml", "sdt", "headerFooter", "legacyDrawing"];
        using var zip = new ZipArchive(new MemoryStream(file));
        if (zip.Comment.Length > 0) problems.Add("примечание архива");
        foreach (var entry in zip.Entries)
        {
            using var stream = entry.Open();
            using var memory = new MemoryStream();
            stream.CopyTo(memory);
            byte[] data = memory.ToArray();
            if (entry.Comment.Length > 0) problems.Add($"примечание к части {entry.FullName}");
            if (entry.FullName is "xl/media/logo.png" or "xl/media/logo.jpg" or "word/media/logo.png" or "word/media/logo.jpg")
            {
                if (VisitFile.Hash(data) != logoHash) problems.Add($"картинка {entry.FullName} — не логотип");
                continue;
            }
            if (!parts.Contains(entry.FullName)) { unread.Add($"часть {entry.FullName}"); continue; }
            XElement root;
            try { root = XDocument.Load(new MemoryStream(data), LoadOptions.PreserveWhitespace).Root!; }
            catch (XmlException) { unread.Add($"часть {entry.FullName}"); continue; }
            if (root.DescendantNodesAndSelf().Any(n => n is XComment or XProcessingInstruction)) problems.Add($"комментарий XML в {entry.FullName}");
            foreach (var e in root.DescendantsAndSelf())
            {
                string name = e.Name.LocalName;
                if (forbidden.Contains(name)) problems.Add($"элемент {name} в {entry.FullName}");
                foreach (var a in e.Attributes())
                {
                    if (a.Name.LocalName is "hidden" or "state" or "descr" or "TargetMode" or "author") problems.Add($"скрытое свойство {a.Name.LocalName}={a.Value} в {entry.FullName}");
                    // Подписи и длинные значения бывают только у имён листов; прочие атрибуты — размеры, цвета и служебные типы.
                    bool own = a.Value.Any(c => c is >= 'А' and <= 'я' or 'ё' or 'Ё');
                    if (own && !texts.Contains(a.Value.Trim())) problems.Add($"текст «{Short(a.Value)}» в свойстве {a.Name.LocalName}, {entry.FullName}");
                }
                if (name == "v")
                {
                    if (!decimal.TryParse(e.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) || !numbers.Contains(n)) problems.Add($"число {Short(e.Value)} в {entry.FullName}, которого нет в документе");
                }
                else if (name is ("col" or "colOff" or "row" or "rowOff") && e.Value == "0" && entry.FullName == "xl/drawings/drawing1.xml") { }
                else if (!e.HasElements && e.Value.Trim() is { Length: > 0 } text && !texts.Contains(text)) problems.Add($"текст «{Short(text)}» в {entry.FullName}, которого нет в документе");
                else if (e.HasElements && e.Nodes().OfType<XText>().Any(t => !string.IsNullOrWhiteSpace(t.Value))) problems.Add($"текст вне ячеек и абзацев в {entry.FullName}");
            }
        }
    }

    private static void Pdf(byte[] file, string title, IEnumerable<string> expected, bool numbered, List<string> problems, List<string> unread)
    {
        using var pdf = new PdfDocument(file);
        var (attachments, scripts, properties) = pdf.Inspect();
        if (attachments != 0) problems.Add($"вложения PDF: {attachments}");
        if (scripts != 0) problems.Add($"сценарии PDF: {scripts}");
        foreach (var (name, value) in properties)
            if (!(name == "Title" && value == title || name == "Creator" && value == "VISIT Project Pro" || name == "Producer" && value.StartsWith("PDFsharp", StringComparison.Ordinal))) problems.Add($"свойство PDF {name} = «{Short(value)}»");
        var allowed = expected.SelectMany(t => t.Split('\n')).Select(Squeeze).Where(t => t.Length > 0).Distinct().OrderByDescending(t => t.Length).ToList();
        for (int i = 0; i < pdf.PageCount; i++)
        {
            if (pdf.Annotations(i) != 0) problems.Add($"примечания PDF на странице {i + 1}");
            string text = Squeeze(pdf.PageText(i));
            if (text.Length == 0) unread.Add($"страница {i + 1} без текста");
            foreach (var t in allowed.Concat(numbered ? [$"Страница{i + 1}из{pdf.PageCount}"] : []).OrderByDescending(t => t.Length)) text = text.Replace(t, "\u0001");
            text = text.Replace("\u0001", "");
            if (text.Length > 0) problems.Add($"страница {i + 1}: текст «{Short(text)}», которого нет в документе");
        }
    }
}

/// <summary>Готовит и записывает документы. Клиентский файл с нарушением или непроверенной частью не выпускается.</summary>
public static class Releases
{
    public sealed record Output(string Name, byte[] Data, FileVerdict? Verdict);

    /// <param name="secrets">Для клиентского файла — сведения, которых в нём быть не должно; null — внутренний документ.</param>
    public static IReadOnlyList<Output> Build(Report report, string name, IEnumerable<ReportFormat> formats, InternalSecrets? secrets)
    {
        var list = new List<Output>();
        foreach (var f in formats)
        {
            byte[] data = ReportFiles.Write(report, f);
            var verdict = secrets is null ? null : ClientFileCheck.Check(data, f, report, secrets);
            if (verdict is { Clean: false }) throw new VisitFileException($"Файл для заказчика не выпущен ({f.ToString().ToUpperInvariant()}): {verdict.Text}.");
            list.Add(new($"{name}.{f.ToString().ToLowerInvariant()}", data, verdict));
        }
        return list;
    }

    /// <summary>Собирает файлы комплекта. Чертежи одного документа — общий PDF и отдельные файлы остальных форматов.</summary>
    /// <param name="secrets">Сведения, которых не должно быть в комплекте; null — комплект инженера.</param>
    public static IReadOnlyList<Output> Build(IReadOnlyList<SetPart> parts, IReadOnlyCollection<ReportFormat> documents, IReadOnlyCollection<ReportFormat> tables, IReadOnlyCollection<DrawingFormat> drawings, InternalSecrets? secrets)
    {
        var list = new List<Output>();
        for (int n = 0; n < parts.Count; n++)
        {
            var part = parts[n];
            string name = SafeName($"{n + 1:00} {part.Name}");
            if (part.Report is { } report) { list.AddRange(Build(report, name, ProjectSet.IsTable(part.Document) ? tables : documents, secrets)); continue; }
            void Add(string file, byte[] data, DrawingFormat f, IReadOnlyList<Sheet> sheets, string image)
            {
                var verdict = secrets is null ? null : ClientFileCheck.Check(data, f, part.Name, sheets, image, secrets);
                if (verdict is { Clean: false }) throw new VisitFileException($"Чертёж не выпущен ({file}): {verdict.Text}.");
                list.Add(new(file, data, verdict));
            }
            if (drawings.Contains(DrawingFormat.Pdf)) Add($"{name}.pdf", DrawingFiles.Pdf(part.Name, part.Sheets), DrawingFormat.Pdf, part.Sheets, "");
            for (int i = 0; i < part.Sheets.Count; i++)
            {
                var sheet = part.Sheets[i];
                var underlay = sheet.Items.OfType<SheetImage>().FirstOrDefault(x => x.Layer == Layers.Underlay);
                string file = part.Sheets.Count == 1 ? name : $"{name}, лист {i + 1}", image = $"{file}, подложка.{(underlay is null || ReportFiles.IsPng(underlay.Data) ? "png" : "jpg")}";
                foreach (var f in drawings.Where(f => f != DrawingFormat.Pdf).Order()) Add($"{file}.{f.ToString().ToLowerInvariant()}", DrawingFiles.Write(sheet with { Name = part.Name }, f, image), f, [sheet], image);
                if ((drawings.Contains(DrawingFormat.Dwg) || drawings.Contains(DrawingFormat.Dxf)) && underlay is not null)
                    list.Add(new(image, underlay.Data, secrets is null ? null : new([], [])));
            }
        }
        return list;
    }

    /// <exception cref="VisitFileException">Файл не записан.</exception>
    public static void Save(string directory, IReadOnlyList<Output> files)
    {
        try
        {
            foreach (var f in files) File.WriteAllBytes(Path.Combine(directory, f.Name + ".tmp"), f.Data);
            foreach (var f in files) File.Move(Path.Combine(directory, f.Name + ".tmp"), Path.Combine(directory, f.Name), true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            foreach (var f in files) try { File.Delete(Path.Combine(directory, f.Name + ".tmp")); } catch (Exception x) when (x is IOException or UnauthorizedAccessException) { }
            throw new VisitFileException($"Документ не записан: {e.Message} Закройте файл в другой программе и повторите.", e);
        }
    }

    public static string SafeName(string name) => new([.. name.Select(c => Path.GetInvalidFileNameChars().Contains(c) || "<>:\"/\\|?*«»".Contains(c) ? '_' : c)]);
}
