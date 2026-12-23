namespace Visit.Application;

/// <summary>Перевод чертежа с белого листа на тёмное поле.</summary>
public static class DrawingTone
{
    /// <summary>Темнее этого бумага уже не белая: шум скана ниже порога линией не считается.</summary>
    private const int Paper = 14;

    /// <summary>Больше половины точек — белая бумага: это чертёж или его скан, а не фотография.</summary>
    public static bool IsDrawing(ReadOnlySpan<uint> pixels)
    {
        int white = 0;
        foreach (uint v in pixels) if (Math.Min(v >> 16 & 255, Math.Min(v >> 8 & 255, v & 255)) >= 225) white++;
        return pixels.Length > 0 && white * 2 > pixels.Length;
    }

    /// <summary>
    /// Точки 0xAARRGGBB без прозрачности становятся точками с умноженной прозрачностью.
    /// Чем темнее линия на белом листе, тем плотнее она на тёмном поле; светлота обращается, оттенок остаётся.
    /// </summary>
    public static void Darken(Span<uint> pixels)
    {
        for (int i = 0; i < pixels.Length; i++)
        {
            uint v = pixels[i];
            int r = (int)(v >> 16 & 255), g = (int)(v >> 8 & 255), b = (int)(v & 255);
            int max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b)), alpha = 255 - min;
            if (alpha <= Paper) { pixels[i] = 0; continue; }
            // Цвет линии без примеси белой бумаги, уже умноженный на плотность: c·a = p − (255 − a).
            int white = 255 - alpha, top = max - white;
            // Светлота (наибольшая плюс наименьшая составляющая) обращается: чёрная линия становится белой, чистый красный не меняется.
            int shift = alpha - top;
            pixels[i] = (uint)alpha << 24 | (uint)(r - white + shift) << 16 | (uint)(g - white + shift) << 8 | (uint)(b - white + shift);
        }
    }
}
