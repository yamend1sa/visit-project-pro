using System.Buffers.Binary;
using System.Text;
using Visit.Application.Assist;
using Visit.Core;
using Whisper.net;

namespace Visit.Infrastructure.Ai;

/// <summary>Распознавание русской речи моделью Whisper внутри приложения. Запись не сохраняется и никуда не передаётся.</summary>
public sealed class WhisperSpeech(AiManifest manifest, string folder) : ISpeech
{
    // Слова предметной области подсказывают модели правильное написание.
    private const string Hint = "Команды проектировщику: камера, шкаф, коммутатор, розетка, точка доступа, регистратор, этаж, помещение, холл, коридор, серверная, PoE, архив, смета, запас кабеля.";
    private readonly SemaphoreSlim _gate = new(1, 1);
    private WhisperFactory? _factory;

    public string Name => $"{manifest.Title}, Whisper {manifest.EngineVersion}";
    public bool Loaded => _factory is not null;

    public async Task<string> Recognize(ReadOnlyMemory<short> samples, CancellationToken stop)
    {
        if (samples.Length < 16000 / 5) return "";
        await _gate.WaitAsync(stop);
        try
        {
            return await Task.Run(async () =>
            {
                var file = Path.Combine(folder, manifest.Model.Replace('/', Path.DirectorySeparatorChar));
                if (!File.Exists(file)) throw new ModelException("Файл модели речи не найден. Установите набор заново.");
                _factory ??= WhisperFactory.FromPath(file);
                // Секунда тишины в конце: короткие фразы иначе обрезаются.
                var wave = new float[samples.Length + 16000];
                for (int i = 0; i < samples.Length; i++) wave[i] = samples.Span[i] / 32768f;
                await using var p = _factory.CreateBuilder().WithLanguage("ru").WithPrompt(Hint).WithTemperature(0).WithThreads(Math.Clamp(Environment.ProcessorCount / 2, 1, 8)).Build();
                var text = new StringBuilder();
                await foreach (var s in p.ProcessAsync(wave, stop)) text.Append(s.Text);
                return text.ToString().Trim();
            }, stop);
        }
        catch (Exception e) when (e is not (OperationCanceledException or ModelException or OutOfMemoryException))
        {
            _factory?.Dispose();
            _factory = null;
            // Библиотеки Whisper требуют распространяемый пакет Visual C++, который в Windows ставится отдельно.
            for (Exception? x = e; x is not null; x = x.InnerException)
                if (x is DllNotFoundException or BadImageFormatException or FileNotFoundException) throw new ModelException("Для голоса установите Microsoft Visual C++ Redistributable 2015–2022 (x64) и перезапустите программу. Остальные функции работают без него.", e);
            throw new ModelException($"Речь не распознана: {e.Message}", e);
        }
        finally { _gate.Release(); }
    }

    /// <summary>Освобождает память модели речи.</summary>
    public void Unload() { _gate.Wait(); try { _factory?.Dispose(); _factory = null; } finally { _gate.Release(); } }
    public void Dispose() => Unload();
}

/// <summary>Чтение записей WAV.</summary>
public static class Wav
{
    /// <summary>Возвращает звук 16 кГц, моно, 16 бит.</summary>
    public static short[] Read(byte[] d)
    {
        if (d.Length < 44 || !d.AsSpan(0, 4).SequenceEqual("RIFF"u8) || !d.AsSpan(8, 4).SequenceEqual("WAVE"u8)) throw new DomainException("Файл не похож на запись WAV.");
        int channels = 0, rate = 0, bits = 0;
        for (int i = 12; i + 8 <= d.Length;)
        {
            int size = BinaryPrimitives.ReadInt32LittleEndian(d.AsSpan(i + 4));
            if (d.AsSpan(i, 4).SequenceEqual("fmt "u8) && i + 24 <= d.Length)
            {
                int format = BinaryPrimitives.ReadInt16LittleEndian(d.AsSpan(i + 8));
                (channels, rate, bits) = (BinaryPrimitives.ReadInt16LittleEndian(d.AsSpan(i + 10)), BinaryPrimitives.ReadInt32LittleEndian(d.AsSpan(i + 12)), BinaryPrimitives.ReadInt16LittleEndian(d.AsSpan(i + 22)));
                if (format is not (1 or -2) || bits != 16 || channels is < 1 or > 8 || rate is < 8000 or > 192000) throw new DomainException("Поддерживается WAV с 16-битным звуком без сжатия.");
            }
            else if (d.AsSpan(i, 4).SequenceEqual("data"u8))
            {
                if (channels == 0) break;
                if (size < 0 || i + 8 + size > d.Length) size = d.Length - i - 8;
                int n = size / 2 / channels;
                var mono = new double[n];
                for (int k = 0; k < n; k++) for (int c = 0; c < channels; c++) mono[k] += BinaryPrimitives.ReadInt16LittleEndian(d.AsSpan(i + 8 + (k * channels + c) * 2)) / (double)channels;
                if (rate == 16000) return [.. mono.Select(v => (short)v)];
                // Усреднение по окну шага убирает частоты выше допустимых для 16 кГц.
                double step = rate / 16000.0;
                var to = new short[(int)(n / step)];
                for (int k = 0; k < to.Length; k++)
                {
                    double at = k * step, half = Math.Max(1, step) / 2, sum = 0, weight = 0;
                    for (int j = Math.Max(0, (int)Math.Ceiling(at - 2 * half)); j <= Math.Min(n - 1, (int)(at + 2 * half)); j++) { double w = 1 - Math.Abs(j - at) / (2 * half + 1e-9); sum += mono[j] * w; weight += w; }
                    to[k] = (short)Math.Clamp(weight > 0 ? sum / weight : 0, short.MinValue, short.MaxValue);
                }
                return to;
            }
            if (size < 0) break;
            i += 8 + size + (size & 1);
        }
        throw new DomainException("В файле WAV нет звука.");
    }
}
