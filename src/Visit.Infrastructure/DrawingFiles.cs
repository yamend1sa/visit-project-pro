using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.Header;
using ACadSharp.IO;
using ACadSharp.Objects;
using ACadSharp.Tables;
using ACadSharp.Types.Units;
using CSMath;
using PdfSharp.Drawing;
using Visit.Application;
using Visit.Core;

namespace Visit.Infrastructure;

public enum DrawingFormat { Pdf, Png, Dwg, Dxf }

/// <summary>
/// Записывает листы чертежей. PDF и PNG — в миллиметрах бумаги; DWG и DXF — в пространстве модели, единица — миллиметр объекта,
/// поэтому размеры на плане равны действительным, а лист печатается в масштабе, указанном в штампе.
/// </summary>
public static class DrawingFiles
{
    /// <summary>Доля высоты прописной буквы в кегле DejaVu Sans Condensed.</summary>
    private const double CapHeight = 0.729;

    /// <param name="imageName">Имя файла растровой подложки рядом с DWG или DXF.</param>
    public static byte[] Write(Sheet s, DrawingFormat f, string imageName = "") => f switch { DrawingFormat.Pdf => Pdf(s.Name, [s]), DrawingFormat.Png => Png(s), _ => Cad(s, f, imageName) };

    // ---------- PDF ----------

    /// <summary>Альбом: каждый лист — страница своего размера.</summary>
    public static byte[] Pdf(string title, IReadOnlyList<Sheet> sheets)
    {
        lock (ReportFiles.PdfGate)
        {
            ReportFiles.UseFonts();
            using var pdf = new PdfSharp.Pdf.PdfDocument();
            (pdf.Info.Title, pdf.Info.Creator) = (title, "VISIT Project Pro");
            foreach (var s in sheets)
            {
                var page = pdf.AddPage();
                (page.Width, page.Height) = (XUnit.FromMillimeter(s.Width), XUnit.FromMillimeter(s.Height));
                using var g = XGraphics.FromPdfPage(page, XGraphicsUnit.Millimeter);
                foreach (var i in s.Items) Draw(g, i);
            }
            using var memory = new MemoryStream();
            pdf.Save(memory, false);
            return memory.ToArray();
        }
    }

    private static XColor Color(string hex, double alpha = 1) { var (r, g, b) = Rgb(hex); return XColor.FromArgb((int)Math.Round(alpha * 255), r, g, b); }
    private static (byte R, byte G, byte B) Rgb(string hex) { int v = int.Parse(hex.AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture); return ((byte)(v >> 16), (byte)(v >> 8), (byte)v); }

    private static void Draw(XGraphics g, SheetItem item)
    {
        XPen? Pen(string color, double width) => width > 0 ? new XPen(Color(color), width) { LineJoin = XLineJoin.Round, LineCap = XLineCap.Round } : null;
        XBrush? Brush(string? color) => color is null ? null : new XSolidBrush(Color(color));
        switch (item)
        {
            case SheetPath p when p.Points.Count > 1:
                XPoint[] points = [.. p.Points.Select(x => new XPoint(x.X, x.Y))];
                if (p.Closed) g.DrawPolygon(Pen(p.Color, p.Width), Brush(p.Fill), points, XFillMode.Winding);
                else if (Pen(p.Color, p.Width) is { } pen) g.DrawLines(pen, points);
                break;
            case SheetCircle c:
                g.DrawEllipse(Pen(c.Color, c.Width), Brush(c.Fill), c.At.X - c.Radius, c.At.Y - c.Radius, 2 * c.Radius, 2 * c.Radius);
                break;
            case SheetText { Text.Length: > 0 } t:
                var font = Font(t);
                double width = g.MeasureString(t.Text, font).Width, squeeze = t.Max > 0 && width > t.Max ? t.Max / width : 1, x = t.Side switch { TextSide.Left => 0, TextSide.Center => -width / 2, _ => -width };
                var state = g.Save();
                g.TranslateTransform(t.At.X, t.At.Y);
                if (t.Rotation != 0) g.RotateTransform(t.Rotation);
                if (squeeze < 1) g.ScaleTransform(squeeze, 1);
                if (t.Halo) g.DrawRectangle(new XSolidBrush(Color("#FFFFFF", 0.8)), x - 0.2, -t.Height * 1.1, width + 0.4, t.Height * 1.4);
                g.DrawString(t.Text, font, new XSolidBrush(Color(t.Color)), x, 0);
                g.Restore(state);
                break;
            case SheetImage i:
                using (var image = XImage.FromStream(new MemoryStream(Bare(i.Data))))
                {
                    var saved = g.Save();
                    g.TranslateTransform(i.At.X, i.At.Y);
                    if (i.Rotation != 0) g.RotateTransform(i.Rotation);
                    g.DrawImage(image, 0, 0, i.Width, i.Height);
                    if (i.Fade > 0) g.DrawRectangle(new XSolidBrush(Color("#FFFFFF", i.Fade)), 0, 0, i.Width, i.Height);
                    g.Restore(saved);
                }
                break;
        }
    }

    private static XFont Font(SheetText t) => new(ReportFiles.FontName, t.Height / CapHeight, t.Bold ? XFontStyleEx.Bold : XFontStyleEx.Regular);

    /// <summary>Убирает из картинки сведения, не относящиеся к изображению: место съёмки, автора, примечания.</summary>
    public static byte[] Bare(byte[] d)
    {
        using var to = new MemoryStream();
        if (ReportFiles.IsPng(d))
        {
            to.Write(d, 0, 8);
            for (int i = 8; i + 12 <= d.Length;)
            {
                int length = BinaryPrimitives.ReadInt32BigEndian(d.AsSpan(i)) + 12;
                if (length < 12 || i + length > d.Length) return d;
                if (Encoding.ASCII.GetString(d, i + 4, 4) is "IHDR" or "PLTE" or "IDAT" or "IEND" or "tRNS" or "gAMA" or "sRGB") to.Write(d, i, length);
                i += length;
            }
            return to.ToArray();
        }
        if (d.Length < 4 || d[0] != 0xFF || d[1] != 0xD8) return d;
        to.Write(d, 0, 2);
        for (int i = 2; i + 4 <= d.Length && d[i] == 0xFF;)
        {
            int marker = d[i + 1], length = (d[i + 2] << 8 | d[i + 3]) + 2;
            // SOS: дальше сами данные изображения.
            if (marker == 0xDA) { to.Write(d, i, d.Length - i); return to.ToArray(); }
            if (marker is not (0xFE or >= 0xE1 and <= 0xEF) || marker == 0xEE) to.Write(d, i, Math.Min(length, d.Length - i));
            i += length;
        }
        return d;
    }

    // ---------- PNG ----------

    /// <summary>PNG получается из PDF, поэтому совпадает с ним; размер на бумаге записан в файле.</summary>
    private static byte[] Png(Sheet s)
    {
        int dpi = s.Format is SheetFormat.A0 or SheetFormat.A1 ? 150 : 200;
        using var pdf = new PdfDocument(Pdf(s.Name, [s]));
        return Png(pdf.Render(0, dpi / 72.0, int.MaxValue), dpi);
    }

    public static byte[] Png(PageImage p, double dpi)
    {
        using var raw = new MemoryStream();
        using (var z = new ZLibStream(raw, CompressionLevel.Optimal, true))
        {
            byte[] line = new byte[1 + p.Width * 3], last = new byte[p.Width * 3];
            line[0] = 2;
            for (int y = 0; y < p.Height; y++)
            {
                for (int x = 0, from = y * p.Width * 4; x < last.Length; x += 3, from += 4)
                    for (int c = 0; c < 3; c++) { byte v = p.Bgra[from + 2 - c]; line[1 + x + c] = (byte)(v - last[x + c]); last[x + c] = v; }
                z.Write(line);
            }
        }
        using var to = new MemoryStream();
        to.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        byte[] head = new byte[13], size = new byte[9];
        BinaryPrimitives.WriteInt32BigEndian(head, p.Width); BinaryPrimitives.WriteInt32BigEndian(head.AsSpan(4), p.Height);
        (head[8], head[9]) = (8, 2);
        int perMetre = (int)Math.Round(dpi / 0.0254);
        BinaryPrimitives.WriteInt32BigEndian(size, perMetre); BinaryPrimitives.WriteInt32BigEndian(size.AsSpan(4), perMetre);
        size[8] = 1;
        Chunk("IHDR", head); Chunk("pHYs", size); Chunk("IDAT", raw.ToArray()); Chunk("IEND", []);
        return to.ToArray();

        void Chunk(string type, byte[] data)
        {
            Span<byte> n = stackalloc byte[4];
            BinaryPrimitives.WriteInt32BigEndian(n, data.Length);
            to.Write(n);
            byte[] body = [.. Encoding.ASCII.GetBytes(type), .. data];
            to.Write(body);
            uint crc = uint.MaxValue;
            foreach (byte b in body) crc = CrcTable[(crc ^ b) & 0xFF] ^ crc >> 8;
            BinaryPrimitives.WriteUInt32BigEndian(n, ~crc);
            to.Write(n);
        }
    }

    private static readonly uint[] CrcTable = [.. Enumerable.Range(0, 256).Select(n => { uint c = (uint)n; for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ c >> 1 : c >> 1; return c; })];

    internal static IEnumerable<string> Chunks(byte[] png)
    {
        for (int i = 8; i + 12 <= png.Length; i += BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(i)) + 12) yield return Encoding.ASCII.GetString(png, i + 4, 4);
    }

    // ---------- DWG и DXF ----------

    /// <summary>Перечисляет в готовом чертеже всё, чего нет на листе: надписи, слои, блоки, ссылки, свойства и расширенные данные.</summary>
    internal static void Inspect(byte[] file, DrawingFormat format, HashSet<string> texts, string image, List<string> problems)
    {
        CadDocument doc;
        try { using var stream = new MemoryStream(file); doc = format == DrawingFormat.Dwg ? DwgReader.Read(stream) : DxfReader.Read(stream); }
        catch (Exception e) when (e is not OutOfMemoryException) { throw new VisitFileException($"чертёж не читается: {e.Message}"); }
        foreach (var block in doc.BlockRecords)
        {
            if (!block.Name.StartsWith('*')) problems.Add($"посторонний блок «{block.Name}»");
            foreach (var e in block.Entities)
                switch (e)
                {
                    case TextEntity t when !texts.Contains(t.Value): problems.Add($"текст «{t.Value}», которого нет на листе"); break;
                    case RasterImage i when i.Definition?.FileName != image: problems.Add($"ссылка на файл «{i.Definition?.FileName}»"); break;
                    case TextEntity or RasterImage or Line or LwPolyline or Circle or Viewport: break;
                    default: problems.Add($"посторонний объект {e.ObjectName}"); break;
                }
            foreach (var e in block.Entities) if (e.IsInvisible) problems.Add("скрытый объект"); else if (e.ExtendedData.Any()) problems.Add("расширенные данные объекта");
        }
        foreach (var l in doc.Layers) if (l.Name is not ("0" or "Defpoints") && !Layers.All.Contains(l.Name) || !l.IsOn) problems.Add($"посторонний или выключенный слой «{l.Name}»");
        if (doc.SummaryInfo is { } info)
            foreach (var value in (string[])[info.Author, info.Comments, info.Keywords, info.Subject, info.Title, info.LastSavedBy, info.HyperlinkBase, .. info.Properties.Values]) if (!string.IsNullOrWhiteSpace(value)) problems.Add($"свойство чертежа «{value}»");
    }

    private static byte[] Cad(Sheet s, DrawingFormat f, string imageName)
    {
        double k = s.Scale ?? 1;
        XYZ At(Point2 p) => new(p.X * k, (s.Height - p.Y) * k, 0);
        var doc = new CadDocument(ACadVersion.AC1032);
        doc.Header.InsUnits = UnitsType.Millimeters;
        doc.Header.MeasurementUnits = MeasurementUnits.Metric;
        (doc.Header.ModelSpaceExtMin, doc.Header.ModelSpaceExtMax) = (new(0, 0, 0), new(s.Width * k, s.Height * k, 0));
        var style = new TextStyle("VISIT") { Filename = "arial.ttf" };
        doc.TextStyles.Add(style);
        var layers = new Dictionary<string, Layer>();
        Layer On(string name)
        {
            if (!layers.TryGetValue(name, out var l)) { layers[name] = l = new Layer(name); doc.Layers.Add(l); }
            return l;
        }
        void Add(Entity e, string layer, string color, double width)
        {
            (e.Layer, e.Color, e.LineWeight) = (On(layer), CadColor(color), Weight(width));
            doc.Entities.Add(e);
        }
        foreach (var item in s.Items)
            switch (item)
            {
                case SheetPath p when p.Points.Count > 1 && (p.Width > 0 || p.Fill is not null):
                    if (p.Points.Count == 2) Add(new Line(At(p.Points[0]), At(p.Points[1])), p.Layer, p.Color, p.Width);
                    else Add(new LwPolyline(p.Points.Select(x => (IVector)new XY(At(x).X, At(x).Y))) { IsClosed = p.Closed }, p.Layer, p.Color, p.Width);
                    break;
                case SheetCircle c: Add(new Circle(At(c.At), c.Radius * k), c.Layer, c.Color, c.Width); break;
                case SheetText { Text.Length: > 0 } t:
                    var at = At(t.At);
                    double width = Width(t);
                    Add(new TextEntity(t.Text)
                    {
                        InsertPoint = at, AlignmentPoint = at, Height = t.Height * k, Rotation = -t.Rotation * Math.PI / 180, Style = style, WidthFactor = t.Max > 0 && width > t.Max ? Math.Round(t.Max / width, 3) : 1,
                        HorizontalAlignment = t.Side switch { TextSide.Left => TextHorizontalAlignment.Left, TextSide.Center => TextHorizontalAlignment.Center, _ => TextHorizontalAlignment.Right },
                    }, t.Layer, t.Color, 0.13);
                    break;
                // Растр в DWG и DXF — ссылка на файл рядом с чертежом; логотип остаётся только в PDF и PNG.
                case SheetImage i when i.Layer == Layers.Underlay && imageName.Length > 0 && ReportFiles.ImageSize(i.Data) is { } px:
                    var definition = new ImageDefinition(imageName) { FileName = imageName, Size = new XY(px.Width, px.Height), DefaultSize = new XY(1, 1), Units = ACadSharp.Objects.ResolutionUnit.None, IsLoaded = true };
                    var (sin, cos) = Math.SinCos(i.Rotation * Math.PI / 180);
                    // Точка вставки — левый нижний угол, у листа задан левый верхний.
                    var corner = At(new(i.At.X - i.Height * sin, i.At.Y + i.Height * cos));
                    double u = i.Width * k / px.Width, v = i.Height * k / px.Height;
                    Add(new RasterImage(definition)
                    {
                        InsertPoint = corner, UVector = new XYZ(cos * u, -sin * u, 0), VVector = new XYZ(sin * v, cos * v, 0), Size = new XY(px.Width, px.Height), Fade = (byte)Math.Round(i.Fade * 100),
                        Flags = ImageDisplayFlags.ShowImage | ImageDisplayFlags.ShowNotAlignedImage, ShowImage = true,
                        ClipBoundaryVertices = [new XY(-0.5, -0.5), new XY(px.Width - 0.5, px.Height - 0.5)],
                    }, i.Layer, SheetText.Ink, 0);
                    break;
            }
        // Имя пользователя компьютера в файл не попадает.
        doc.Header.LastSavedBy = "";
        doc.SummaryInfo = new CadSummaryInfo { Author = "", LastSavedBy = "", Title = "", Subject = "", Keywords = "", Comments = "", RevisionNumber = "", HyperlinkBase = "" };
        doc.UpdateDxfClasses(false);
        using var memory = new MemoryStream();
        if (f == DrawingFormat.Dwg) { using var w = new DwgWriter(memory, doc); w.Configuration.CloseStream = false; w.Write(); }
        else { using var w = new DxfWriter(memory, doc, false); w.Configuration.CloseStream = false; w.Write(); }
        return memory.ToArray();
    }

    // Тёмные линии получают цвет 7: он чёрный на белом листе и белый на тёмном экране.
    private static ACadSharp.Color CadColor(string hex) => Rgb(hex) is var (r, g, b) && r < 0x50 && g < 0x50 && b < 0x50 ? new(7) : new(r, g, b);

    private static LineWeightType Weight(double mm) => new[] { 13, 18, 25, 30, 35, 40, 50, 60, 70, 80, 100, 120, 140, 158, 200 }.MinBy(w => Math.Abs(w - mm * 100)) is var x ? (LineWeightType)x : LineWeightType.Default;

    /// <summary>Ширина строки, мм. Arial немного уже встроенного шрифта, поэтому сжатия по ней достаточно.</summary>
    private static double Width(SheetText t)
    {
        lock (ReportFiles.PdfGate)
        {
            ReportFiles.UseFonts();
            using var g = XGraphics.CreateMeasureContext(new XSize(1000, 1000), XGraphicsUnit.Millimeter, XPageDirection.Downwards);
            return g.MeasureString(t.Text, Font(t)).Width * 1.03;
        }
    }

    // ---------- Подложка ----------

    /// <summary>Подложка этажа для чертежа. PDF выводится растром 200 точек на дюйм, DWG и DXF — линиями.</summary>
    public static Underlay? Underlay(ProjectState s, Guid floorId)
    {
        if (s.PlanOf(floorId) is not { } plan || !s.Attachments.TryGetValue(plan.AttachmentId, out var file) || file.Data is not { } data) return null;
        switch (plan.Kind)
        {
            case PlanKind.Pdf:
                using (var pdf = new PdfDocument(data)) return new(Png(pdf.Render(plan.PageIndex, 200 / 72.0, 8000), 200), [], []);
            case PlanKind.Cad:
                // Единица такого плана — единица файла; координаты чертежа уже переведены в метры от левого верхнего угла.
                var cad = CadImport.Read(data);
                double k = plan.Width / cad.Width;
                Point2 P(Point2 p) => new(p.X * k, p.Y * k);
                return new(null, [.. cad.Paths.Select(p => (IReadOnlyList<Point2>)[.. p.Points.Select(P)])], [.. cad.Texts.Select(t => (P(t.At), t.Height * k, t.RotationDeg, t.Value))]);
            default: return new(Bare(data), [], []);
        }
    }
}
