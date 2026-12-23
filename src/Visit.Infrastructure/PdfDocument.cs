using System.Runtime.InteropServices;

namespace Visit.Infrastructure;

public sealed record PageImage(int Width, int Height, byte[] Bgra);

/// <summary>Чтение PDF локальной библиотекой PDFium. PDFium не потокобезопасен, поэтому вызовы идут под общей блокировкой.</summary>
public sealed unsafe class PdfDocument : IDisposable
{
    private static readonly Lock Gate = new();
    private static bool _ready;
    private readonly GCHandle _data;
    private nint _doc;

    public int PageCount { get; }

    public PdfDocument(byte[] data)
    {
        lock (Gate)
        {
            if (!_ready) { FPDF_InitLibrary(); _ready = true; }
            _data = GCHandle.Alloc(data, GCHandleType.Pinned);
            _doc = FPDF_LoadMemDocument64((byte*)_data.AddrOfPinnedObject(), (nuint)data.Length, 0);
            if (_doc == 0)
            {
                uint code = FPDF_GetLastError();
                _data.Free();
                throw new VisitFileException(code == 4 ? "PDF защищён паролем. Сохраните копию без пароля." : "Файл не удалось прочитать как PDF.");
            }
            PageCount = FPDF_GetPageCount(_doc);
        }
    }

    /// <summary>Размер страницы в пунктах с учётом поворота, заданного в PDF.</summary>
    public (double Width, double Height) PageSize(int index) => WithPage(index, p => (FPDF_GetPageWidthF(p), FPDF_GetPageHeightF(p)));

    /// <param name="maxSide">Ограничение длинной стороны, пикселей.</param>
    public PageImage Render(int index, double pixelsPerPoint, int maxSide) => WithPage(index, page =>
    {
        double w = FPDF_GetPageWidthF(page), h = FPDF_GetPageHeightF(page);
        double k = Math.Min(pixelsPerPoint, maxSide / Math.Max(w, h));
        int pw = Math.Max(1, (int)Math.Round(w * k)), ph = Math.Max(1, (int)Math.Round(h * k));
        var pixels = new byte[pw * ph * 4];
        fixed (byte* p = pixels)
        {
            const int bgrx = 3, annotations = 0x01;
            nint bmp = FPDFBitmap_CreateEx(pw, ph, bgrx, p, pw * 4);
            if (bmp == 0) throw new VisitFileException("Не хватило памяти для показа страницы PDF.");
            FPDFBitmap_FillRect(bmp, 0, 0, pw, ph, 0xFFFFFFFF);
            FPDF_RenderPageBitmap(bmp, page, 0, 0, pw, ph, 0, annotations);
            FPDFBitmap_Destroy(bmp);
        }
        return new PageImage(pw, ph, pixels);
    });

    /// <summary>Выводит страницу на устройство Windows: принтер получает линии и шрифты, а не снимок.</summary>
    /// <param name="width">Размер всей страницы в точках устройства.</param>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public void Print(nint dc, int index, int x, int y, int width, int height) => WithPage(index, page =>
    {
        const int annotations = 0x01, printing = 0x800;
        FPDF_RenderPage(dc, page, x, y, width, height, 0, annotations | printing);
        return 0;
    });

    private T WithPage<T>(int index, Func<nint, T> use)
    {
        lock (Gate)
        {
            ObjectDisposedException.ThrowIf(_doc == 0, this);
            nint page = FPDF_LoadPage(_doc, index);
            if (page == 0) throw new VisitFileException($"Не удалось прочитать страницу {index + 1}.");
            try { return use(page); }
            finally { FPDF_ClosePage(page); }
        }
    }

    /// <summary>Весь текст страницы, включая невидимый.</summary>
    public string PageText(int index) => WithPage(index, page =>
    {
        nint text = FPDFText_LoadPage(page);
        if (text == 0) throw new VisitFileException($"Текст страницы {index + 1} не прочитан.");
        try
        {
            int n = FPDFText_CountChars(text);
            if (n <= 0) return "";
            var buffer = new char[n + 1];
            fixed (char* p = buffer) n = FPDFText_GetText(text, 0, n, p);
            return new string(buffer, 0, Math.Max(0, n - 1));
        }
        finally { FPDFText_ClosePage(text); }
    });

    /// <summary>Строки текстового слоя с рамками в пикселях изображения, полученного <see cref="Render"/> того же размера.</summary>
    public IReadOnlyList<(string Text, double X, double Y, double W, double H)> TextBoxes(int index, int width, int height) => WithPage(index, page =>
    {
        nint text = FPDFText_LoadPage(page);
        if (text == 0) throw new VisitFileException($"Текст страницы {index + 1} не прочитан.");
        try
        {
            var list = new List<(string, double, double, double, double)>();
            int n = Math.Min(FPDFText_CountRects(text, 0, -1), 5000);
            for (int i = 0; i < n; i++)
            {
                if (FPDFText_GetRect(text, i, out double l, out double t, out double r, out double b) == 0) continue;
                int size = FPDFText_GetBoundedText(text, l, t, r, b, null, 0);
                if (size <= 0) continue;
                var buffer = new char[size + 1];
                fixed (char* p = buffer) size = FPDFText_GetBoundedText(text, l, t, r, b, p, size);
                var value = new string(buffer, 0, Math.Max(0, size)).Trim('\0', ' ', '\r', '\n');
                if (value.Length == 0 || FPDF_PageToDevice(page, 0, 0, width, height, 0, l, t, out int x0, out int y0) == 0 || FPDF_PageToDevice(page, 0, 0, width, height, 0, r, b, out int x1, out int y1) == 0) continue;
                list.Add((value, Math.Min(x0, x1), Math.Min(y0, y1), Math.Abs(x1 - x0), Math.Abs(y1 - y0)));
            }
            return list;
        }
        finally { FPDFText_ClosePage(text); }
    });

    public int Annotations(int index) => WithPage(index, FPDFPage_GetAnnotCount);

    /// <summary>Вложения, сценарии и свойства документа.</summary>
    public (int Attachments, int Scripts, IReadOnlyDictionary<string, string> Properties) Inspect()
    {
        lock (Gate)
        {
            var found = new Dictionary<string, string>();
            foreach (string tag in (string[])["Title", "Author", "Subject", "Keywords", "Creator", "Producer"])
            {
                uint bytes = FPDF_GetMetaText(_doc, tag, null, 0);
                if (bytes <= 2) continue;
                var buffer = new char[bytes / 2];
                fixed (char* p = buffer) _ = FPDF_GetMetaText(_doc, tag, p, bytes);
                found[tag] = new string(buffer).TrimEnd('\0');
            }
            return (FPDFDoc_GetAttachmentCount(_doc), FPDFDoc_GetJavaScriptActionCount(_doc), found);
        }
    }

    public void Dispose()
    {
        lock (Gate)
        {
            if (_doc == 0) return;
            FPDF_CloseDocument(_doc);
            _doc = 0;
            _data.Free();
        }
    }

    private const string Lib = "pdfium";
    [DllImport(Lib)] private static extern void FPDF_InitLibrary();
    [DllImport(Lib)] private static extern nint FPDFText_LoadPage(nint page);
    [DllImport(Lib)] private static extern void FPDFText_ClosePage(nint text);
    [DllImport(Lib)] private static extern int FPDFText_CountChars(nint text);
    [DllImport(Lib)] private static extern int FPDFText_GetText(nint text, int start, int count, char* buffer);
    [DllImport(Lib)] private static extern int FPDFText_CountRects(nint text, int start, int count);
    [DllImport(Lib)] private static extern int FPDFText_GetRect(nint text, int index, out double left, out double top, out double right, out double bottom);
    [DllImport(Lib)] private static extern int FPDFText_GetBoundedText(nint text, double left, double top, double right, double bottom, char* buffer, int length);
    [DllImport(Lib)] private static extern int FPDF_PageToDevice(nint page, int startX, int startY, int sizeX, int sizeY, int rotate, double x, double y, out int deviceX, out int deviceY);
    [DllImport(Lib)] private static extern int FPDFPage_GetAnnotCount(nint page);
    [DllImport(Lib)] private static extern int FPDFDoc_GetAttachmentCount(nint doc);
    [DllImport(Lib)] private static extern int FPDFDoc_GetJavaScriptActionCount(nint doc);
    [DllImport(Lib)] private static extern uint FPDF_GetMetaText(nint doc, [MarshalAs(UnmanagedType.LPStr)] string tag, char* buffer, uint length);
    [DllImport(Lib)] private static extern nint FPDF_LoadMemDocument64(byte* data, nuint size, nint password);
    [DllImport(Lib)] private static extern uint FPDF_GetLastError();
    [DllImport(Lib)] private static extern void FPDF_CloseDocument(nint doc);
    [DllImport(Lib)] private static extern int FPDF_GetPageCount(nint doc);
    [DllImport(Lib)] private static extern nint FPDF_LoadPage(nint doc, int index);
    [DllImport(Lib)] private static extern void FPDF_ClosePage(nint page);
    [DllImport(Lib)] private static extern float FPDF_GetPageWidthF(nint page);
    [DllImport(Lib)] private static extern float FPDF_GetPageHeightF(nint page);
    [DllImport(Lib)] private static extern nint FPDFBitmap_CreateEx(int w, int h, int format, void* scan0, int stride);
    // Цвет объявлен как C unsigned long: 4 байта в Windows; на Linux старшие биты игнорируются.
    [DllImport(Lib)] private static extern int FPDFBitmap_FillRect(nint bmp, int x, int y, int w, int h, uint color);
    [DllImport(Lib)] private static extern void FPDFBitmap_Destroy(nint bmp);
    // Есть только в сборке PDFium для Windows.
    [DllImport(Lib)] private static extern void FPDF_RenderPage(nint dc, nint page, int x, int y, int w, int h, int rotate, int flags);
    [DllImport(Lib)] private static extern void FPDF_RenderPageBitmap(nint bmp, nint page, int x, int y, int w, int h, int rotate, int flags);
}
