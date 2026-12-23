using System.Globalization;

namespace Visit.Core;

/// <summary>Ввод чисел. На любом языке программы дробная часть отделяется запятой или точкой, разряды — пробелом.</summary>
public static class Numbers
{
    internal static string Plain(string? text) => (text ?? "").Trim().Replace(" ", "").Replace("\u00A0", "").Replace("\u202F", "").Replace(',', '.');

    public static bool TryParse(string? text, out double value) => double.TryParse(Plain(text), NumberStyles.Float, CultureInfo.InvariantCulture, out value) && double.IsFinite(value);

    /// <summary>Длина в метрах с необязательной единицей мм, см или м.</summary>
    public static bool TryParseLength(string? text, out double meters)
    {
        string s = (text ?? "").Trim().ToLowerInvariant();
        double k = 1;
        foreach (var (unit, factor) in new[] { ("мм", 0.001), ("mm", 0.001), ("см", 0.01), ("cm", 0.01), ("м", 1.0), ("m", 1.0) })
            if (s.EndsWith(unit, StringComparison.Ordinal)) { s = s[..^unit.Length]; k = factor; break; }
        bool ok = TryParse(s, out meters);
        meters *= k;
        return ok;
    }
}
