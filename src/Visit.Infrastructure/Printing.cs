using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Visit.Infrastructure;

/// <summary>Бумага принтера. Размер — миллиметры в том положении, в котором его сообщает драйвер.</summary>
/// <param name="Id">Код бумаги драйвера; 0 — драйвер принимает произвольный размер.</param>
public sealed record Paper(short Id, string Name, double Width, double Height);

/// <summary>Страница PDF, выбранная для печати.</summary>
public sealed record PrintPage(byte[] Pdf, int Index, string Name, double Width, double Height);

/// <summary>Что сообщает устройство о выбранной бумаге: точки на дюйм, весь лист и непечатаемый отступ в точках.</summary>
public readonly record struct PrintDevice(int DpiX, int DpiY, int PaperWidth, int PaperHeight, int OffsetX, int OffsetY, int AreaWidth, int AreaHeight);

/// <summary>Размещение листа на бумаге. Не зависит от принтера и Windows.</summary>
public static class PrintLayout
{
    // Драйверы округляют размеры: А4 бывает 210 × 297 и 209,9 × 296,9 мм.
    private const double Tolerance = 2;

    /// <summary>Бумага под лист в любом положении; null — такой бумаги у принтера нет.</summary>
    public static Paper? Find(IEnumerable<Paper> papers, double width, double height)
    {
        double Off(Paper p) => Math.Min(Math.Max(Math.Abs(p.Width - width), Math.Abs(p.Height - height)), Math.Max(Math.Abs(p.Width - height), Math.Abs(p.Height - width)));
        return papers.Where(p => Off(p) <= Tolerance).OrderBy(Off).FirstOrDefault();
    }

    /// <summary>Нужно ли повернуть бумагу, чтобы её положение совпало с листом.</summary>
    public static bool Landscape(Paper p, double width, double height) => p.Width > p.Height != width > height;

    /// <summary>Подтвердило ли устройство бумагу нужного размера.</summary>
    public static bool Matches(PrintDevice d, double width, double height) =>
        Math.Abs(d.PaperWidth * 25.4 / d.DpiX - width) <= Tolerance + 1 && Math.Abs(d.PaperHeight * 25.4 / d.DpiY - height) <= Tolerance + 1;

    /// <summary>Место листа в точках устройства; начало координат — угол печатаемой области.</summary>
    /// <param name="shrink">Уменьшить до печатаемой области. Без него лист печатается в фактическом размере.</param>
    public static (int X, int Y, int Width, int Height) Place(PrintDevice d, double width, double height, bool shrink)
    {
        double w = width / 25.4 * d.DpiX, h = height / 25.4 * d.DpiY;
        if (!shrink) return (-d.OffsetX, -d.OffsetY, (int)Math.Round(w), (int)Math.Round(h));
        double k = Math.Min(1, Math.Min(d.AreaWidth / w, d.AreaHeight / h));
        return ((int)Math.Round((d.AreaWidth - w * k) / 2), (int)Math.Round((d.AreaHeight - h * k) / 2), (int)Math.Round(w * k), (int)Math.Round(h * k));
    }
}

/// <summary>Печать средствами Windows. Страницы готового PDF выводит PDFium, поэтому бумага совпадает с выпущенным файлом.</summary>
[SupportedOSPlatform("windows")]
public static unsafe class Printers
{
    private const int Copy = 2, Prompt = 4, Modify = 8;
    // Поля DEVMODEW, байты от начала записи.
    private const int FieldsAt = 72, OrientationAt = 76, PaperAt = 78, LengthAt = 80, WidthAt = 82, CopiesAt = 86;
    private const uint HasOrientation = 1, HasPaper = 2, HasLength = 4, HasWidth = 8, HasCopies = 0x100;
    private const short UserPaper = 256;
    private const int CancelledByUser = 1223;

    /// <summary>Имена принтеров; принтер по умолчанию первый.</summary>
    /// <exception cref="VisitFileException">Служба печати не ответила.</exception>
    public static IReadOnlyList<string> List()
    {
        const uint local = 2, connections = 4;
        EnumPrintersW(local | connections, null, 4, null, 0, out uint size, out _);
        if (size == 0) return [];
        var buffer = new byte[size];
        var names = new List<string>();
        fixed (byte* p = buffer)
        {
            if (!EnumPrintersW(local | connections, null, 4, p, size, out _, out uint count)) throw Failed("Список принтеров не получен");
            for (int i = 0; i < count; i++) if (Marshal.PtrToStringUni(((PrinterInfo*)p)[i].Name) is { } name) names.Add(name);
        }
        int n = 0;
        GetDefaultPrinterW(null, ref n);
        var first = new char[Math.Max(n, 1)];
        string main = n > 0 && GetDefaultPrinterW(first, ref n) ? new string(first).TrimEnd('\0') : "";
        return [.. names.OrderBy(x => x != main).ThenBy(x => x, StringComparer.CurrentCultureIgnoreCase)];
    }

    /// <summary>Виды бумаги принтера.</summary>
    public static IReadOnlyList<Paper> Papers(string printer)
    {
        const ushort ids = 2, sizes = 3, names = 16, largest = 5;
        const int nameLength = 64;
        int n = DeviceCapabilitiesW(printer, null, ids, null, 0);
        if (n <= 0) return [];
        var id = new short[n];
        var size = new int[2 * n];
        var name = new char[nameLength * n];
        fixed (short* p = id) if (DeviceCapabilitiesW(printer, null, ids, p, 0) != n) return [];
        fixed (int* p = size) if (DeviceCapabilitiesW(printer, null, sizes, p, 0) != n) return [];
        fixed (char* p = name) DeviceCapabilitiesW(printer, null, names, p, 0);
        var list = Enumerable.Range(0, n).Select(i => new Paper(id[i], new string(name, nameLength * i, nameLength).Split('\0')[0], size[2 * i] / 10.0, size[2 * i + 1] / 10.0)).ToList();
        // Плоттер принимает размер, которого нет в списке, если он не больше допустимого.
        if (id.Contains(UserPaper) && DeviceCapabilitiesW(printer, null, largest, null, 0) is var max && max != -1)
            foreach (var (title, w, h) in new[] { ("A2", 420, 594), ("A1", 594, 841), ("A0", 841, 1189) })
                if (w * 10 <= (short)max && h * 10 <= (short)(max >> 16) && PrintLayout.Find(list, w, h) is null) list.Add(new(0, title, w, h));
        return list;
    }

    /// <summary>Настройки принтера.</summary>
    /// <param name="owner">Окно, над которым показать настройки драйвера; 0 — взять текущие без вопроса.</param>
    /// <returns>null — пользователь отменил изменение.</returns>
    public static byte[]? Settings(string printer, nint owner = 0, byte[]? current = null)
    {
        if (!OpenPrinterW(printer, out nint handle, 0)) throw Failed($"Принтер «{printer}» недоступен");
        try
        {
            int size = DocumentPropertiesW(0, handle, printer, null, null, 0);
            if (size <= 0) throw Failed($"Принтер «{printer}» не сообщил настройки");
            var next = new byte[size];
            fixed (byte* to = next, from = current)
            {
                int answer = DocumentPropertiesW(owner, handle, printer, to, from, Copy | (owner != 0 ? Prompt : 0) | (current is not null ? Modify : 0));
                if (answer < 0) throw Failed($"Принтер «{printer}» не сообщил настройки");
                return answer == 1 ? next : null;
            }
        }
        finally { ClosePrinter(handle); }
    }

    /// <summary>Печатает страницы по порядку. Для каждой выбирается бумага её размера.</summary>
    /// <param name="shrink">Уменьшать до бумаги, выбранной в настройках принтера. Без него печать в фактическом размере, а отсутствие бумаги — ошибка.</param>
    /// <param name="output">Файл вместо порта принтера; null — как настроен принтер.</param>
    /// <returns>false — пользователь отменил печать в окне драйвера.</returns>
    /// <exception cref="VisitFileException">Печать не выполнена.</exception>
    public static bool Print(string printer, byte[] settings, string title, IReadOnlyList<PrintPage> pages, int copies, bool shrink, string? output = null)
    {
        var papers = Papers(printer);
        var jobs = pages.Select(p => (Page: p, Paper: PrintLayout.Find(papers, p.Width, p.Height))).ToList();
        if (!shrink && jobs.Where(j => j.Paper is null).Select(j => $"{j.Page.Name} ({j.Page.Width:0} × {j.Page.Height:0} мм)").ToList() is { Count: > 0 } none)
            throw new VisitFileException($"У принтера «{printer}» нет бумаги для листов:\n{string.Join("\n", none.Take(8))}{(none.Count > 8 ? $"\n…и ещё {none.Count - 8}" : "")}\n\nВыберите другой принтер, другой формат листа или уменьшение до бумаги.");
        var mode = (byte[])settings.Clone();
        // Копии печатаются повтором комплекта: драйвер может их не поддерживать.
        Set(mode, CopiesAt, 1, HasCopies);
        nint dc;
        fixed (byte* m = mode) dc = CreateDCW(null, printer, null, m);
        if (dc == 0) throw Failed($"Принтер «{printer}» недоступен");
        bool started = false;
        try
        {
            fixed (char* name = title, file = output)
            {
                var info = new DocInfo { Size = sizeof(DocInfo), Name = name, Output = file };
                if (StartDocW(dc, &info) <= 0) return Marshal.GetLastPInvokeError() == CancelledByUser ? false : throw Failed("Печать не началась");
            }
            started = true;
            for (int copy = 0; copy < copies; copy++)
                foreach (var file in jobs.Select((j, i) => (Job: j, At: i)).GroupBy(j => j.Job.Page.Pdf))
                {
                    using var pdf = new PdfDocument(file.Key);
                    foreach (var ((page, paper), _) in file)
                    {
                        var own = (byte[])mode.Clone();
                        if (paper is not null) Choose(own, paper, PrintLayout.Landscape(paper, page.Width, page.Height));
                        fixed (byte* m = own) if (ResetDCW(dc, m) == 0) throw Failed($"Принтер не принял бумагу для листа «{page.Name}»");
                        var device = new PrintDevice(GetDeviceCaps(dc, 88), GetDeviceCaps(dc, 90), GetDeviceCaps(dc, 110), GetDeviceCaps(dc, 111), GetDeviceCaps(dc, 112), GetDeviceCaps(dc, 113), GetDeviceCaps(dc, 8), GetDeviceCaps(dc, 10));
                        if (!shrink && !PrintLayout.Matches(device, page.Width, page.Height))
                            throw new VisitFileException($"Принтер подставил другую бумагу для листа «{page.Name}»: {device.PaperWidth * 25.4 / device.DpiX:0} × {device.PaperHeight * 25.4 / device.DpiY:0} мм вместо {page.Width:0} × {page.Height:0} мм.");
                        var (x, y, w, h) = PrintLayout.Place(device, page.Width, page.Height, shrink);
                        if (StartPage(dc) <= 0) throw Failed("Страница не напечатана");
                        pdf.Print(dc, page.Index, x, y, w, h);
                        if (EndPage(dc) <= 0) throw Failed("Страница не напечатана");
                    }
                }
            if (EndDoc(dc) <= 0) throw Failed("Печать не завершена");
            started = false;
            return true;
        }
        finally
        {
            if (started) AbortDoc(dc);
            DeleteDC(dc);
        }
    }

    private static void Choose(byte[] mode, Paper paper, bool landscape)
    {
        Set(mode, OrientationAt, landscape ? (short)2 : (short)1, HasOrientation);
        if (paper.Id != 0) { Set(mode, PaperAt, paper.Id, HasPaper); BitConverter.TryWriteBytes(mode.AsSpan(FieldsAt), BitConverter.ToUInt32(mode, FieldsAt) & ~(HasLength | HasWidth)); return; }
        Set(mode, PaperAt, UserPaper, HasPaper);
        Set(mode, WidthAt, (short)(paper.Width * 10), HasWidth);
        Set(mode, LengthAt, (short)(paper.Height * 10), HasLength);
    }

    private static void Set(byte[] mode, int at, short value, uint field)
    {
        BitConverter.TryWriteBytes(mode.AsSpan(at), value);
        BitConverter.TryWriteBytes(mode.AsSpan(FieldsAt), BitConverter.ToUInt32(mode, FieldsAt) | field);
    }

    private static VisitFileException Failed(string what)
    {
        int code = Marshal.GetLastPInvokeError();
        return new($"{what}.{(code == 0 ? "" : $" {new Win32Exception(code).Message.TrimEnd('.', ' ')} (код {code}).")} Проверьте принтер в параметрах Windows.");
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PrinterInfo { public nint Name, Server; public uint Attributes; }

    [StructLayout(LayoutKind.Sequential)]
    private struct DocInfo { public int Size; public char* Name, Output, Type; public uint Kind; }

    [DllImport("winspool.drv", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool EnumPrintersW(uint flags, string? name, uint level, byte* info, uint size, out uint needed, out uint count);
    [DllImport("winspool.drv", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool GetDefaultPrinterW([Out] char[]? name, ref int length);
    [DllImport("winspool.drv", CharSet = CharSet.Unicode, SetLastError = true)] private static extern int DeviceCapabilitiesW(string printer, string? port, ushort what, void* output, nint mode);
    [DllImport("winspool.drv", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool OpenPrinterW(string printer, out nint handle, nint defaults);
    [DllImport("winspool.drv", SetLastError = true)] private static extern bool ClosePrinter(nint handle);
    [DllImport("winspool.drv", CharSet = CharSet.Unicode, SetLastError = true)] private static extern int DocumentPropertiesW(nint owner, nint printer, string name, byte* output, byte* input, int mode);
    [DllImport("gdi32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern nint CreateDCW(string? driver, string device, string? port, byte* mode);
    [DllImport("gdi32.dll", SetLastError = true)] private static extern nint ResetDCW(nint dc, byte* mode);
    [DllImport("gdi32.dll", SetLastError = true)] private static extern int StartDocW(nint dc, DocInfo* info);
    [DllImport("gdi32.dll", SetLastError = true)] private static extern int StartPage(nint dc);
    [DllImport("gdi32.dll", SetLastError = true)] private static extern int EndPage(nint dc);
    [DllImport("gdi32.dll", SetLastError = true)] private static extern int EndDoc(nint dc);
    [DllImport("gdi32.dll")] private static extern int AbortDoc(nint dc);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(nint dc);
    [DllImport("gdi32.dll")] private static extern int GetDeviceCaps(nint dc, int index);
}
