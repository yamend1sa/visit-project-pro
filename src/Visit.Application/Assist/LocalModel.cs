using System.Buffers.Binary;
using System.IO.Compression;

namespace Visit.Application.Assist;

/// <summary>Реплика беседы с моделью.</summary>
public sealed record ModelTurn(bool User, string Text);

/// <summary>Запрос к локальной модели.</summary>
/// <param name="Schema">Схема JSON ответа; null — свободный текст.</param>
public sealed record ModelRequest(string System, string User)
{
    public byte[]? Png { get; init; }
    public string? Schema { get; init; }
    public int MaxTokens { get; init; } = 400;
    public IReadOnlyList<ModelTurn> History { get; init; } = [];
}

/// <summary>Модель на этом компьютере. Приложение работает и без неё.</summary>
public interface ILocalModel
{
    string Name { get; }
    /// <exception cref="ModelException">Модель не ответила; данные проекта не затронуты.</exception>
    Task<string> Ask(ModelRequest request, CancellationToken stop);
}

/// <summary>Сбой локальной модели с понятной инженеру причиной.</summary>
public sealed class ModelException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>Фрагменты плана для чтения надписей.</summary>
public static class Crops
{
    /// <summary>Вырезает область, при необходимости поворачивает вертикальную надпись и увеличивает до читаемого размера.</summary>
    public static GrayImage Cut(GrayImage g, int x, int y, int w, int h, bool vertical = false, int least = 96)
    {
        int x0 = Math.Clamp(x, 0, g.Width - 1), y0 = Math.Clamp(y, 0, g.Height - 1), x1 = Math.Clamp(x + w, x0 + 1, g.Width), y1 = Math.Clamp(y + h, y0 + 1, g.Height);
        (w, h) = (x1 - x0, y1 - y0);
        int ow = vertical ? h : w, oh = vertical ? w : h;
        double k = Math.Clamp((double)least / oh, Math.Min(1, 1400.0 / ow), Math.Max(1, Math.Min(6, 1400.0 / ow)));
        int tw = Math.Max(1, (int)(ow * k)), th = Math.Max(1, (int)(oh * k));
        var p = new byte[tw * th];
        for (int j = 0; j < th; j++)
            for (int i = 0; i < tw; i++)
            {
                double u = (i + 0.5) / k - 0.5, v = (j + 0.5) / k - 0.5;
                // Вертикальная надпись читается снизу вверх: поворот по часовой стрелке делает её горизонтальной.
                var (sx, sy) = vertical ? (v, h - 1 - u) : (u, v);
                p[j * tw + i] = Sample(g, x0 + Math.Clamp(sx, 0, w - 1), y0 + Math.Clamp(sy, 0, h - 1));
            }
        return new(tw, th, p);
    }

    /// <summary>Уменьшает изображение усреднением, чтобы большая сторона не превышала предел.</summary>
    public static GrayImage Shrink(GrayImage g, int side)
    {
        double k = (double)side / Math.Max(g.Width, g.Height);
        if (k >= 1) return g;
        int w = Math.Max(1, (int)(g.Width * k)), h = Math.Max(1, (int)(g.Height * k));
        var p = new byte[w * h];
        Parallel.For(0, h, y =>
        {
            int y0 = (int)(y / k), y1 = Math.Clamp((int)((y + 1) / k), y0 + 1, g.Height);
            for (int x = 0; x < w; x++)
            {
                int x0 = (int)(x / k), x1 = Math.Clamp((int)((x + 1) / k), x0 + 1, g.Width), sum = 0;
                for (int j = y0; j < y1; j++) for (int i = x0; i < x1; i++) sum += g.Pixels[j * g.Width + i];
                p[y * w + x] = (byte)(sum / ((y1 - y0) * (x1 - x0)));
            }
        });
        return new(w, h, p);
    }

    private static byte Sample(GrayImage g, double x, double y)
    {
        int x0 = (int)x, y0 = (int)y, x1 = Math.Min(x0 + 1, g.Width - 1), y1 = Math.Min(y0 + 1, g.Height - 1);
        double u = x - x0, v = y - y0;
        double top = g.Pixels[y0 * g.Width + x0] * (1 - u) + g.Pixels[y0 * g.Width + x1] * u, low = g.Pixels[y1 * g.Width + x0] * (1 - u) + g.Pixels[y1 * g.Width + x1] * u;
        return (byte)Math.Round(top * (1 - v) + low * v);
    }

    /// <summary>PNG в оттенках серого.</summary>
    public static byte[] Png(GrayImage g)
    {
        using var file = new MemoryStream();
        file.Write([0x89, (byte)'P', (byte)'N', (byte)'G', 13, 10, 26, 10]);
        var head = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(head, g.Width);
        BinaryPrimitives.WriteInt32BigEndian(head.AsSpan(4), g.Height);
        head[8] = 8;
        Chunk("IHDR", head);
        using (var data = new MemoryStream())
        {
            using (var z = new ZLibStream(data, CompressionLevel.Fastest, true))
                for (int y = 0; y < g.Height; y++) { z.WriteByte(0); z.Write(g.Pixels, y * g.Width, g.Width); }
            Chunk("IDAT", data.ToArray());
        }
        Chunk("IEND", []);
        return file.ToArray();

        void Chunk(string type, byte[] body)
        {
            var b = new byte[body.Length + 12];
            BinaryPrimitives.WriteInt32BigEndian(b, body.Length);
            for (int i = 0; i < 4; i++) b[4 + i] = (byte)type[i];
            body.CopyTo(b, 8);
            uint crc = 0xFFFFFFFF;
            for (int i = 4; i < b.Length - 4; i++) { crc ^= b[i]; for (int k = 0; k < 8; k++) crc = (crc & 1) != 0 ? 0xEDB88320 ^ (crc >> 1) : crc >> 1; }
            BinaryPrimitives.WriteUInt32BigEndian(b.AsSpan(b.Length - 4), ~crc);
            file.Write(b);
        }
    }
}
