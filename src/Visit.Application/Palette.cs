using System.Globalization;

namespace Visit.Application;

/// <summary>Цвет окна в светлой и тёмной теме. Печать, чертежи и выгрузка от темы не зависят.</summary>
public sealed record Tone(string Key, string Light, string Dark)
{
    public string Of(bool dark) => dark ? Dark : Light;
}

/// <summary>Палитра окон. Проверяется расчётом контраста, поэтому живёт отдельно от интерфейса.</summary>
public static class Palette
{
    public static readonly IReadOnlyList<Tone> Tones =
    [
        // Фоны
        new("Surface", "#FFFFFF", "#1E2327"), new("Panel", "#F5F7F9", "#16191C"), new("Field", "#FFFFFF", "#14181B"), new("Canvas", "#FFFFFF", "#1A1F23"), new("Desk", "#E9EDF0", "#101315"),
        new("Hover", "#E1EBF2", "#2C3A45"), new("Selection", "#DCEAF3", "#26404F"), new("TotalRow", "#F0F4F7", "#2A3238"), new("EditedRow", "#FFF8E5", "#3A3220"),
        new("InfoBox", "#E4EDF3", "#22343F"), new("WarnBox", "#FFE8B8", "#4A3A12"), new("Weekend", "#F3F5F7", "#191D20"), new("Event", "#B9D8EA", "#23506B"), new("EventDone", "#C8D3DB", "#39444C"),
        // Текст
        new("Ink", "#1D2830", "#E4E9EC"), new("Muted", "#5A6873", "#A3B0BA"), new("Error", "#B42318", "#FF8F85"), new("Warning", "#8A5A00", "#E8B84A"), new("Advice", "#1F5FBF", "#86B8FF"),
        new("Selected", "#C4400C", "#FF9A66"), new("Link", "#0F5C8C", "#6DB8E3"), new("CableInk", "#1F7A4D", "#5FCB95"),
        // Заливка кнопки и текст на ней
        new("Accent", "#0F5C8C", "#1F6E9E"), new("OnAccent", "#FFFFFF", "#FFFFFF"),
        // Линии и значки: текстом не служат
        new("Border", "#CFD6DC", "#3A444C"), new("FieldBorder", "#7F8D98", "#74838F"), new("GridLine", "#E6EAED", "#2E363C"), new("Thumb", "#A9B4BC", "#56636D"), new("ThumbHover", "#7F8D98", "#7A8994"),
        new("TrayInk", "#7A8691", "#93A0AB"), new("EventEdge", "#7FA9C1", "#4D86A6"), new("WarningMark", "#E0A800", "#F0C24B"),
    ];

    /// <summary>Какой текст на каком фоне бывает.</summary>
    public static readonly IReadOnlyList<(string Text, string Back)> TextPairs =
    [
        .. from back in new[] { "Surface", "Panel", "Field", "Canvas", "Desk", "Hover", "Selection", "TotalRow", "EditedRow", "InfoBox", "WarnBox", "Weekend", "Event", "EventDone" } select ("Ink", back),
        .. from back in new[] { "Surface", "Panel", "Field", "Canvas", "Hover", "TotalRow", "InfoBox", "Weekend", "Selection" } select ("Muted", back),
        .. from text in new[] { "Error", "Warning", "Advice", "Link" } from back in new[] { "Surface", "Panel", "Field", "Canvas", "TotalRow", "EditedRow", "Selection" } select (text, back),
        ("Selected", "Surface"), ("Selected", "Canvas"), ("CableInk", "Surface"), ("CableInk", "Canvas"), ("OnAccent", "Accent"),
    ];

    public static string Get(string key, bool dark) => (Tones.FirstOrDefault(t => t.Key == key) ?? throw new ArgumentException($"Нет цвета «{key}».", nameof(key))).Of(dark);

    /// <summary>Контраст двух цветов по WCAG 2: от 1 до 21.</summary>
    public static double Contrast(string a, string b)
    {
        double x = Luminance(Rgb(a)), y = Luminance(Rgb(b));
        return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
    }

    /// <summary>Тот же оттенок, читаемый на этом фоне. Уже читаемый цвет не меняется.</summary>
    public static string Readable(string color, string back, double least = 4.5)
    {
        if (Contrast(color, back) >= least) return color;
        var from = Rgb(color);
        double to = Luminance(Rgb(back)) < 0.18 ? 255 : 0;
        for (int k = 1; k <= 20; k++)
        {
            var c = from.Select(v => (int)Math.Round(v + (to - v) * k / 20)).ToArray();
            string hex = $"#{c[0]:X2}{c[1]:X2}{c[2]:X2}";
            if (Contrast(hex, back) >= least) return hex;
        }
        return to > 0 ? "#FFFFFF" : "#000000";
    }

    /// <summary>Заливка под белый текст.</summary>
    public static string Fill(string color) => Readable(color, "#FFFFFF");

    private static double[] Rgb(string color)
    {
        uint v = uint.Parse(color.AsSpan(color.Length - 6), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        return [v >> 16 & 255, v >> 8 & 255, v & 255];
    }

    private static double Luminance(double[] c)
    {
        double L(double v) => (v /= 255) <= 0.04045 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);
        return 0.2126 * L(c[0]) + 0.7152 * L(c[1]) + 0.0722 * L(c[2]);
    }
}
