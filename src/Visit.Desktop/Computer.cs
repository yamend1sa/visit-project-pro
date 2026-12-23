using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Media;
using Microsoft.Win32;

namespace Visit.Desktop;

/// <summary>Сведения о компьютере для проверки ресурсов и протокола замеров. Никуда не отправляются.</summary>
public sealed record Computer(string System, string Processor, int Threads, double MemoryGb, string Video, string Driver, double? VideoGb, string Disk, double FreeGb, int RenderTier)
{
    private static readonly string Unknown = Tr.T("не определено");

    /// <summary>Компьютер, на который рассчитан проект по техническому заданию.</summary>
    public bool IsTarget => Processor.Contains("i3-12100F", StringComparison.OrdinalIgnoreCase) && Video.Contains("2060 SUPER", StringComparison.OrdinalIgnoreCase);

    public static Computer Read()
    {
        static object? Value(string key, string name) { try { return Registry.GetValue($@"HKEY_LOCAL_MACHINE\{key}", name, null); } catch (Exception e) when (e is IOException or UnauthorizedAccessException or global::System.Security.SecurityException) { return null; } }
        var (video, driver, memory) = (Unknown, Unknown, (double?)null);
        // В списке бывают и виртуальные адаптеры, поэтому берётся видеокарта с наибольшей памятью.
        for (int i = 0; i < 10; i++)
        {
            string key = $@"SYSTEM\CurrentControlSet\Control\Class\{{4d36e968-e325-11ce-bfc1-08002be10318}}\{i:0000}";
            if (Value(key, "DriverDesc") is not string name) continue;
            double? size = Value(key, "HardwareInformation.qwMemorySize") is long b ? b / 1073741824.0 : null;
            if (video == Unknown || size > (memory ?? 0)) (video, driver, memory) = (name, Value(key, "DriverVersion") as string ?? Unknown, size);
        }
        string root = Path.GetPathRoot(App.DataDir) ?? @"C:\";
        double free = 0;
        try { free = new DriveInfo(root).AvailableFreeSpace / 1073741824.0; } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        string disk = Value(@"SYSTEM\CurrentControlSet\Services\disk\Enum", "0") is string d ? d.Split('\\').ElementAtOrDefault(1)?.Replace("Disk&", "").Replace('_', ' ') ?? Unknown : Unknown;
        return new($"{Value(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion", "ProductName") ?? "Windows"} {Environment.OSVersion.Version}{(Wine() ? Tr.T(" — НЕ настоящая Windows, а совместимая среда Wine на Linux") : "")}",
            (Value(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0", "ProcessorNameString") as string)?.Trim() ?? Unknown, Environment.ProcessorCount,
            GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / 1073741824.0, video, driver, memory, disk, free, RenderCapability.Tier >> 16);
    }

    // Протокол, снятый на испытательном стенде, не должен выглядеть как замер в Windows.
    private static bool Wine()
    {
        try { using var k = Registry.CurrentUser.OpenSubKey(@"Software\Wine"); return k is not null; }
        catch (Exception e) when (e is IOException or global::System.Security.SecurityException) { return false; }
    }

    /// <summary>Причины предложить облегчённый режим. Пороги выбраны программой и в техническом задании не заданы.</summary>
    public IReadOnlyList<string> Weak(int cameras)
    {
        var why = new List<string>();
        if (RenderTier < 2) why.Add(Tr.T("полное аппаратное ускорение графики недоступно"));
        if (MemoryGb < 7.5) why.Add(Tr.F($"оперативной памяти {MemoryGb:0.#} ГБ"));
        if (VideoGb < 1.9) why.Add(Tr.F($"видеопамяти {VideoGb:0.#} ГБ"));
        if (FreeGb < 2) why.Add(Tr.F($"на диске свободно {FreeGb:0.#} ГБ"));
        if (cameras > 1000) why.Add(Tr.F($"в проекте {cameras} камер"));
        return why;
    }
}

/// <summary>Выделенная видеопамять этой программы по счётчикам Windows. Где счётчика нет, <see cref="PeakMb"/> остаётся null.</summary>
public sealed class VideoMemory : IDisposable
{
    private const uint AsDouble = 0x200, MoreData = 0x800007D2;
    private readonly nint _query, _counter;
    private readonly string _own = $"pid_{Environment.ProcessId}_";

    public double? PeakMb { get; private set; }

    public VideoMemory()
    {
        if (PdhOpenQueryW(null, 0, out _query) != 0) _query = 0;
        else if (PdhAddEnglishCounterW(_query, @"\GPU Process Memory(*)\Dedicated Usage", 0, out _counter) != 0) _counter = 0;
    }

    public void Sample()
    {
        if (_counter == 0 || PdhCollectQueryData(_query) != 0) return;
        uint size = 0;
        if (PdhGetFormattedCounterArrayW(_counter, AsDouble, ref size, out _, 0) != MoreData) return;
        nint buffer = Marshal.AllocHGlobal((int)size);
        try
        {
            if (PdhGetFormattedCounterArrayW(_counter, AsDouble, ref size, out uint count, buffer) != 0) return;
            double? sum = null;
            for (int i = 0; i < count; i++)
            {
                var item = Marshal.PtrToStructure<Item>(buffer + i * Marshal.SizeOf<Item>());
                // Одна программа видна по разу на каждую видеокарту.
                if (item.Status <= 1 && Marshal.PtrToStringUni(item.Name)?.StartsWith(_own, StringComparison.Ordinal) == true) sum = (sum ?? 0) + item.Value / 1048576;
            }
            if (sum is { } now) PeakMb = Math.Max(PeakMb ?? 0, now);
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    public void Dispose() { if (_query != 0) PdhCloseQuery(_query); }

    [StructLayout(LayoutKind.Sequential)]
    private struct Item { public nint Name; public uint Status; public double Value; }

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] private static extern uint PdhOpenQueryW(string? source, nint data, out nint query);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] private static extern uint PdhAddEnglishCounterW(nint query, string path, nint data, out nint counter);
    [DllImport("pdh.dll")] private static extern uint PdhCollectQueryData(nint query);
    [DllImport("pdh.dll")] private static extern uint PdhGetFormattedCounterArrayW(nint counter, uint format, ref uint size, out uint count, nint buffer);
    [DllImport("pdh.dll")] private static extern uint PdhCloseQuery(nint query);
}
