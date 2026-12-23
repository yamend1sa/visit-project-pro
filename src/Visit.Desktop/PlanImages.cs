using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Visit.Application;
using Visit.Core;
using Visit.Infrastructure;

namespace Visit.Desktop;

/// <summary>Растровые изображения подложек для экрана. Исходный файл остаётся во вложении проекта.</summary>
public static class PlanImages
{
    private const double PixelsPerPoint = 150 / 72.0;
    private const int MaxSide = 6000;
    private static (Guid Attachment, int Page, BitmapSource? Image)? _last;

    public static BitmapSource? Get(ProjectState s, Plan plan)
    {
        if (_last is { } l && l.Attachment == plan.AttachmentId && l.Page == plan.PageIndex) return l.Image;
        BitmapSource? image = null;
        if (s.Attachments[plan.AttachmentId].Data is { } data)
        {
            try
            {
                if (plan.Kind == PlanKind.Pdf)
                {
                    using var pdf = new PdfDocument(data);
                    image = ToBitmap(pdf.Render(plan.PageIndex, PixelsPerPoint, MaxSide));
                }
                else image = plan.Kind == PlanKind.Cad ? Draw(CadImport.Read(data)) : Decode(data, MaxSide);
            }
            catch (Exception e) when (e is VisitFileException or NotSupportedException or IOException or OutOfMemoryException) { }
        }
        _last = (plan.AttachmentId, plan.PageIndex, image);
        return image;
    }

    private static (BitmapSource From, BitmapSource Image)? _dark;
    private static (Guid Attachment, bool Value)? _scan;

    /// <summary>Чертёж, а не фотография: PDF, DWG, DXF или снимок, где больше половины листа — чистая бумага.</summary>
    public static bool IsDrawing(ProjectState s, Plan plan)
    {
        if (plan.Kind != PlanKind.Image) return true;
        if (_scan is { } k && k.Attachment == plan.AttachmentId) return k.Value;
        bool value = false;
        if (Get(s, plan) is { } image)
        {
            const int side = 200;
            var small = new FormatConvertedBitmap(new TransformedBitmap(image, new ScaleTransform(Math.Min(1, (double)side / image.PixelWidth), Math.Min(1, (double)side / image.PixelHeight))), PixelFormats.Bgr32, null, 0);
            var pixels = new uint[small.PixelWidth * small.PixelHeight];
            small.CopyPixels(pixels, small.PixelWidth * 4, 0);
            value = DrawingTone.IsDrawing(pixels);
        }
        _scan = (plan.AttachmentId, value);
        return value;
    }

    /// <summary>Чертёж для тёмного поля: белая бумага прозрачна, чёрные линии светлые, оттенок цветных линий сохранён.</summary>
    public static BitmapSource? Dark(ProjectState s, Plan plan)
    {
        if (Get(s, plan) is not { } from) return null;
        if (_dark is { } d && ReferenceEquals(d.From, from)) return d.Image;
        var source = from.Format == PixelFormats.Bgr32 || from.Format == PixelFormats.Pbgra32 ? from : new FormatConvertedBitmap(from, PixelFormats.Bgr32, null, 0);
        int w = source.PixelWidth, h = source.PixelHeight;
        var pixels = new uint[w * h];
        source.CopyPixels(pixels, w * 4, 0);
        System.Threading.Tasks.Parallel.For(0, h, y => DrawingTone.Darken(pixels.AsSpan(y * w, w)));
        var image = BitmapSource.Create(w, h, 96, 96, PixelFormats.Pbgra32, null, pixels, w * 4);
        image.Freeze();
        _dark = (from, image);
        return image;
    }

    /// <summary>Чертёж рисуется тонкими линиями. Реальный размер задаёт план, поэтому исправленные единицы не теряются.</summary>
    private static RenderTargetBitmap Draw(CadDrawing d)
    {
        double k = (MaxSide - 8) / Math.Max(d.Width, d.Height);
        Point At(Point2 p) => new(p.X * k, p.Y * k);
        var lines = new StreamGeometry();
        using (var g = lines.Open())
            foreach (var p in d.Paths)
            {
                g.BeginFigure(At(p.Points[0]), false, false);
                g.PolyLineTo([.. p.Points.Skip(1).Select(At)], true, false);
            }
        lines.Freeze();
        var visual = new DrawingVisual();
        int w = Math.Max(1, (int)Math.Ceiling(d.Width * k)), h = Math.Max(1, (int)Math.Ceiling(d.Height * k));
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, w, h));
            dc.DrawGeometry(null, new Pen(Brushes.DimGray, 7) { LineJoin = PenLineJoin.Bevel }, lines);
            foreach (var t in d.Texts)
            {
                if (t.Height * k < 4) continue;
                var text = new FormattedText(t.Value, System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), t.Height * k * 1.35, Brushes.Black, 1);
                var at = At(t.At);
                dc.PushTransform(new RotateTransform(t.RotationDeg, at.X, at.Y));
                dc.DrawText(text, new(at.X, at.Y - text.Baseline));
                dc.Pop();
            }
        }
        var image = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        image.Render(visual);
        image.Freeze();
        return image;
    }

    /// <summary>Выпрямляет прямоугольник фото по четырём углам и возвращает JPEG.</summary>
    public static (byte[] Data, int Width, int Height) Rectify(byte[] data, IReadOnlyList<Point2> corners, double width, double height)
    {
        var frame = BitmapDecoder.Create(new MemoryStream(data), BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
        var source = new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0);
        int w = source.PixelWidth, h = source.PixelHeight;
        var pixels = new byte[w * h * 4];
        source.CopyPixels(pixels, w * 4, 0);
        double top = Math.Max(corners[0].DistanceTo(corners[1]), corners[3].DistanceTo(corners[2])), side = Math.Max(corners[1].DistanceTo(corners[2]), corners[0].DistanceTo(corners[3]));
        double k = Math.Min(Math.Max(top / width, side / height), MaxSide / Math.Max(width, height));
        int ow = Math.Max(1, (int)Math.Round(width * k)), oh = Math.Max(1, (int)Math.Round(height * k));
        var flat = Shapes.Rectify(pixels, w, h, Shapes.Homography(ow, oh, corners), ow, oh);
        var encoder = new JpegBitmapEncoder { QualityLevel = 92 };
        encoder.Frames.Add(BitmapFrame.Create(ToBitmap(new(ow, oh, flat))));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return (stream.ToArray(), ow, oh);
    }

    /// <summary>Точки снимка для поиска стен, 0xAARRGGBB.</summary>
    public static (uint[] Pixels, int Width, int Height) Pixels(byte[] data)
    {
        var source = new FormatConvertedBitmap(Decode(data, 9000), PixelFormats.Bgra32, null, 0);
        var pixels = new uint[source.PixelWidth * source.PixelHeight];
        source.CopyPixels(pixels, source.PixelWidth * 4, 0);
        return (pixels, source.PixelWidth, source.PixelHeight);
    }

    public static BitmapSource ToBitmap(PageImage p)
    {
        var b = BitmapSource.Create(p.Width, p.Height, 96, 96, PixelFormats.Bgr32, null, p.Bgra, p.Width * 4);
        b.Freeze();
        return b;
    }

    /// <summary>Размер изображения в пикселях без полного декодирования.</summary>
    public static (int Width, int Height) Measure(byte[] data)
    {
        var frame = BitmapDecoder.Create(new MemoryStream(data), BitmapCreateOptions.DelayCreation, BitmapCacheOption.None).Frames[0];
        return (frame.PixelWidth, frame.PixelHeight);
    }

    private static BitmapImage Decode(byte[] data, int maxSide)
    {
        var (w, h) = Measure(data);
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.StreamSource = new MemoryStream(data);
        if (w >= h && w > maxSide) image.DecodePixelWidth = maxSide;
        else if (h > maxSide) image.DecodePixelHeight = maxSide;
        image.EndInit();
        image.Freeze();
        return image;
    }
}
