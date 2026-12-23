using System.Runtime.InteropServices;
using System.Windows.Threading;
using Visit.Application.Assist;

namespace Visit.Desktop;

/// <summary>Запись с микрофона в память: 16 кГц, моно, 16 бит. На диск звук не попадает.</summary>
public sealed partial class Microphone : IDisposable
{
    public const int Rate = 16000;
    private const int Buffers = 8, Samples = Rate / 5;
    private static readonly TimeSpan Limit = TimeSpan.FromMinutes(1);

    [StructLayout(LayoutKind.Sequential)]
    private struct Format { public ushort Tag, Channels; public uint Rate, BytesPerSecond; public ushort Align, Bits, Extra; }

    [StructLayout(LayoutKind.Sequential)]
    private struct Header { public nint Data; public uint Length, Recorded; public nint User; public uint Flags, Loops; public nint Next, Reserved; }

    [LibraryImport("winmm.dll")] private static partial uint waveInGetNumDevs();
    [LibraryImport("winmm.dll")] private static partial int waveInOpen(out nint handle, uint device, in Format format, nint callback, nint instance, uint flags);
    [LibraryImport("winmm.dll")] private static partial int waveInPrepareHeader(nint handle, nint header, int size);
    [LibraryImport("winmm.dll")] private static partial int waveInUnprepareHeader(nint handle, nint header, int size);
    [LibraryImport("winmm.dll")] private static partial int waveInAddBuffer(nint handle, nint header, int size);
    [LibraryImport("winmm.dll")] private static partial int waveInStart(nint handle);
    [LibraryImport("winmm.dll")] private static partial int waveInReset(nint handle);
    [LibraryImport("winmm.dll")] private static partial int waveInClose(nint handle);

    private const uint AnyDevice = 0xFFFFFFFF, Done = 1;
    private readonly List<short> _sound = [];
    private readonly nint[] _headers = new nint[Buffers];
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private nint _handle;
    private int _next;

    /// <summary>Громкость последнего фрагмента от 0 до 1: инженер видит, что микрофон слышит его.</summary>
    public event Action<double, TimeSpan>? Level;
    /// <summary>Запись дошла до предела длительности.</summary>
    public event Action? Full;

    public void Start()
    {
        if (waveInGetNumDevs() == 0) throw new ModelException(Tr.T("Микрофон не найден. Подключите его или введите команду текстом."));
        var format = new Format { Tag = 1, Channels = 1, Rate = Rate, BytesPerSecond = Rate * 2, Align = 2, Bits = 16 };
        int code = waveInOpen(out _handle, AnyDevice, format, 0, 0, 0);
        if (code != 0) { _handle = 0; throw new ModelException(Tr.F($"Микрофон не открылся (код {code}). Проверьте доступ: Параметры Windows → Конфиденциальность → Микрофон → классические приложения.")); }
        int size = Marshal.SizeOf<Header>();
        for (int i = 0; i < Buffers; i++)
        {
            _headers[i] = Marshal.AllocHGlobal(size + Samples * 2);
            Marshal.StructureToPtr(new Header { Data = _headers[i] + size, Length = Samples * 2 }, _headers[i], false);
            code = waveInPrepareHeader(_handle, _headers[i], size);
            if (code == 0) code = waveInAddBuffer(_handle, _headers[i], size);
        }
        if (code == 0) code = waveInStart(_handle);
        if (code != 0) { Dispose(); throw new ModelException(Tr.F($"Запись не началась (код {code}).")); }
        _timer.Tick += (_, _) => Collect(true);
        _timer.Start();
    }

    private void Collect(bool again)
    {
        int size = Marshal.SizeOf<Header>();
        // Буферы заполняются по кругу, поэтому порядок звука сохраняется.
        for (int n = 0; n < Buffers && _handle != 0; n++)
        {
            var h = Marshal.PtrToStructure<Header>(_headers[_next]);
            if ((h.Flags & Done) == 0) break;
            var part = new short[h.Recorded / 2];
            if (part.Length > 0) Marshal.Copy(h.Data, part, 0, part.Length);
            _sound.AddRange(part);
            if (part.Length > 0) Level?.Invoke(part.Max(x => Math.Abs((int)x)) / 32768.0, TimeSpan.FromSeconds((double)_sound.Count / Rate));
            if (again) { h.Flags &= ~Done; h.Recorded = 0; Marshal.StructureToPtr(h, _headers[_next], false); waveInAddBuffer(_handle, _headers[_next], size); }
            else { h.Flags &= ~Done; Marshal.StructureToPtr(h, _headers[_next], false); }
            _next = (_next + 1) % Buffers;
        }
        if (again && _sound.Count >= Rate * Limit.TotalSeconds) { _timer.Stop(); Full?.Invoke(); }
    }

    public short[] Stop()
    {
        _timer.Stop();
        if (_handle != 0) { waveInReset(_handle); Collect(false); }
        Dispose();
        return [.. _sound];
    }

    public void Dispose()
    {
        _timer.Stop();
        if (_handle == 0) return;
        waveInReset(_handle);
        foreach (var h in _headers.Where(h => h != 0)) { waveInUnprepareHeader(_handle, h, Marshal.SizeOf<Header>()); Marshal.FreeHGlobal(h); }
        waveInClose(_handle);
        _handle = 0;
    }
}
