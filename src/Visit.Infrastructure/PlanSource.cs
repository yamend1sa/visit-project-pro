using PdfSharp.Drawing;
using Visit.Application;
using Visit.Application.Assist;
using Visit.Core;

namespace Visit.Infrastructure;

/// <summary>Готовит план к распознаванию: изображение и надписи, которые уже есть в файле. Не зависит от окна программы.</summary>
public static class PlanSource
{
    private const int MaxSide = 3600;

    /// <returns>Изображение и надписи в его пикселях. У скана и фотографии надписей в файле нет.</returns>
    public static (GrayImage Image, IReadOnlyList<TextMark> Texts) Load(byte[] data, PlanKind kind, int page)
    {
        switch (kind)
        {
            case PlanKind.Pdf:
                using (var pdf = new PdfDocument(data))
                {
                    var p = pdf.Render(page, 200 / 72.0, MaxSide);
                    return (Gray(p), [.. pdf.TextBoxes(page, p.Width, p.Height).Select(t => new TextMark(t.Text, t.X, t.Y, t.W, t.H))]);
                }
            case PlanKind.Cad:
                var d = CadImport.Read(data);
                double k = 1000 / Math.Max(d.Width, d.Height);
                var lines = d.Paths.Where(x => x.Points.Length > 1).Select(x => (SheetItem)new SheetPath("0", [.. x.Points.Select(q => new Point2(q.X * k, q.Y * k))], false, "#000000", 0.35)).ToList();
                using (var pdf = new PdfDocument(DrawingFiles.Pdf("План", [new Sheet("План", SheetFormat.A3, d.Width * k, d.Height * k, null, lines)])))
                {
                    var p = pdf.Render(0, 200 / 72.0, MaxSide);
                    double q = p.Width / d.Width;
                    return (Gray(p), [.. d.Texts.Select(t => Mark(t, q))]);
                }
            default:
                return (Gray(Picture(data)), []);
        }
    }

    // Ширина надписи чертежа оценивается по числу знаков: точной рамки в файле нет.
    private static TextMark Mark(CadText t, double q)
    {
        double h = t.Height * q, w = t.Value.Length * h * 0.75, a = t.RotationDeg * Math.PI / 180;
        double cx = t.At.X * q + (Math.Cos(a) * w + Math.Sin(a) * h) / 2, cy = t.At.Y * q + (Math.Sin(a) * w - Math.Cos(a) * h) / 2;
        bool turned = Math.Abs(Math.Sin(a)) > 0.7;
        return new(t.Value, cx - (turned ? h : w) / 2, cy - (turned ? w : h) / 2, turned ? h : w, turned ? w : h);
    }

    private static GrayImage Gray(PageImage p) => GrayImage.FromBgra(p.Width, p.Height, p.Bgra);

    /// <summary>PNG или JPEG через страницу PDF: отдельный декодер не нужен.</summary>
    private static PageImage Picture(byte[] data)
    {
        byte[] file;
        double scale;
        lock (ReportFiles.PdfGate)
        {
            using var pdf = new PdfSharp.Pdf.PdfDocument();
            using var image = XImage.FromStream(new MemoryStream(data));
            var page = pdf.AddPage();
            scale = Math.Min(1, (double)MaxSide / Math.Max(image.PixelWidth, image.PixelHeight));
            (page.Width, page.Height) = (XUnit.FromPoint(image.PixelWidth * scale), XUnit.FromPoint(image.PixelHeight * scale));
            using (var g = XGraphics.FromPdfPage(page)) g.DrawImage(image, 0, 0, page.Width.Point, page.Height.Point);
            using var memory = new MemoryStream();
            pdf.Save(memory, false);
            file = memory.ToArray();
        }
        using var read = new PdfDocument(file);
        return read.Render(0, 1, MaxSide);
    }
}
