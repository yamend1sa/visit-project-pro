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
        // Фоны. Тёмные — серо-синие, как в САПР: рамка темнее панелей, поля ввода и таблицы утоплены, цвет остаётся чертежу и предупреждениям.
        new("Panel", "#DDE2E7", "#1B2129"), new("Surface", "#F3F5F7", "#2A313B"), new("Field", "#FFFFFF", "#1F252D"), new("Canvas", "#FFFFFF", "#212830"), new("Desk", "#C9CFD6", "#14181D"),
        new("Hover", "#E0E7EE", "#3A4452"), new("Selection", "#C9E0F5", "#1A4365"), new("TotalRow", "#E5E9ED", "#343D49"), new("EditedRow", "#FFF6DD", "#3A3423"),
        new("InfoBox", "#E2EDF8", "#22364A"), new("WarnBox", "#FBE7B5", "#463A1A"), new("Weekend", "#ECEFF2", "#242A32"), new("Event", "#B5D6E8", "#1F4E68"), new("EventDone", "#C9D2DA", "#37414B"),
        // Кнопка окна и её край
        new("Button", "#FFFFFF", "#38424F"), new("ButtonHover", "#E6EFF8", "#465262"), new("ButtonEdge", "#A9B3BD", "#515E6E"),
        // Текст
        new("Ink", "#1A2129", "#E3E7EB"), new("Muted", "#4E5964", "#AEB7C1"), new("Error", "#AE2012", "#FF9389"), new("Warning", "#7A4D00", "#E5B64E"), new("Advice", "#1553A8", "#8DBDF7"),
        new("Selected", "#0063B8", "#55B4FF"), new("Link", "#0A599E", "#6FBBF2"), new("CableInk", "#1B6E45", "#5BC48F"),
        // Заливка и текст на ней
        new("Accent", "#0B62A8", "#1569AD"), new("OnAccent", "#FFFFFF", "#FFFFFF"), new("Danger", "#C42B1C", "#C42B1C"),
        // Линии и значки: текстом не служат
        new("Border", "#C2CAD2", "#3D4754"), new("FieldBorder", "#7F8A95", "#7D8997"), new("GridLine", "#E1E6EA", "#333D49"), new("Thumb", "#AEB7C0", "#515D6C"), new("ThumbHover", "#87919B", "#6C7988"),
        new("TrayInk", "#6E7A85", "#93A0AB"), new("EventEdge", "#7FA9C1", "#3F7FA3"), new("WarningMark", "#E0A800", "#E8B93F"),
        // Сетка поля чертежа
        new("GridFine", "#F1F4F6", "#262E37"), new("GridBold", "#DFE5EA", "#303A45"),
        // Фотографии поставщика сняты на белом
        new("Photo", "#FFFFFF", "#FFFFFF"),
    ];

    /// <summary>Какой текст на каком фоне бывает.</summary>
    public static readonly IReadOnlyList<(string Text, string Back)> TextPairs =
    [
        .. from back in new[] { "Surface", "Panel", "Field", "Canvas", "Desk", "Hover", "Selection", "TotalRow", "EditedRow", "InfoBox", "WarnBox", "Weekend", "Event", "EventDone", "Button", "ButtonHover" } select ("Ink", back),
        .. from back in new[] { "Surface", "Panel", "Field", "Canvas", "Hover", "TotalRow", "InfoBox", "Weekend", "Selection" } select ("Muted", back),
        .. from text in new[] { "Error", "Warning", "Advice", "Link" } from back in new[] { "Surface", "Panel", "Field", "Canvas", "TotalRow", "EditedRow", "Selection" } select (text, back),
        ("Selected", "Surface"), ("Selected", "Canvas"), ("CableInk", "Surface"), ("CableInk", "Field"), ("CableInk", "Canvas"), ("OnAccent", "Accent"), ("OnAccent", "Danger"),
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
