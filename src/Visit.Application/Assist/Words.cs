using System.Globalization;
using System.Text;
using Visit.Core;

namespace Visit.Application.Assist;

/// <summary>Приведение русского текста, набранного или распознанного с голоса, к словам и числам.</summary>
public static class Words
{
    private static readonly Dictionary<string, double> Units = Map(
        "ноль=0 нуль=0 один=1 одна=1 одну=1 одно=1 одного=1 одной=1 первый=1 первая=1 первую=1 первое=1 первого=1 первой=1 первом=1 два=2 две=2 двух=2 двумя=2 второй=2 вторая=2 вторую=2 второе=2 второго=2 втором=2 " +
        "три=3 трех=3 тремя=3 третий=3 третья=3 третью=3 третье=3 третьего=3 третьей=3 третьем=3 четыре=4 четырех=4 четвертый=4 четвертая=4 четвертую=4 четвертое=4 четвертого=4 четвертой=4 четвертом=4 " +
        "пять=5 пяти=5 пятый=5 пятая=5 пятую=5 пятое=5 пятого=5 пятой=5 пятом=5 шесть=6 шести=6 шестой=6 шестая=6 шестую=6 шестое=6 шестого=6 шестом=6 " +
        "семь=7 семи=7 седьмой=7 седьмая=7 седьмую=7 седьмое=7 седьмого=7 седьмом=7 восемь=8 восьми=8 восьмой=8 восьмая=8 восьмую=8 восьмое=8 восьмого=8 восьмом=8 " +
        "девять=9 девяти=9 девятый=9 девятая=9 девятую=9 девятое=9 девятого=9 девятой=9 девятом=9 десять=10 десяти=10 десятый=10 десятая=10 десятую=10 десятое=10 десятого=10 десятой=10 десятом=10 " +
        "одиннадцать=11 одиннадцати=11 двенадцать=12 двенадцати=12 тринадцать=13 тринадцати=13 четырнадцать=14 четырнадцати=14 пятнадцать=15 пятнадцати=15 шестнадцать=16 шестнадцати=16 " +
        "семнадцать=17 семнадцати=17 восемнадцать=18 восемнадцати=18 девятнадцать=19 девятнадцати=19");
    private static readonly Dictionary<string, double> Tens = Map(
        "двадцать=20 двадцати=20 тридцать=30 тридцати=30 сорок=40 сорока=40 пятьдесят=50 пятидесяти=50 шестьдесят=60 шестидесяти=60 семьдесят=70 семидесяти=70 восемьдесят=80 восьмидесяти=80 девяносто=90 девяноста=90");
    private static readonly Dictionary<string, double> Hundreds = Map(
        "сто=100 ста=100 двести=200 двухсот=200 триста=300 трехсот=300 четыреста=400 четырехсот=400 пятьсот=500 пятисот=500 шестьсот=600 семьсот=700 восемьсот=800 девятьсот=900");

    private static Dictionary<string, double> Map(string text) =>
        text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(p => p.Split('=')).ToDictionary(p => p[0], p => double.Parse(p[1], CultureInfo.InvariantCulture));

    /// <summary>Строчные слова без знаков препинания; числительные записаны цифрами, дробная часть — через точку.</summary>
    public static IReadOnlyList<string> Split(string text)
    {
        var raw = new List<string>();
        var word = new StringBuilder();
        text = text.ToLowerInvariant().Replace('ё', 'е');
        void End() { if (word.Length > 0) { raw.Add(word.ToString().TrimEnd('.', '-').TrimStart('.')); word.Clear(); } }
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            bool digitBefore = i > 0 && char.IsDigit(text[i - 1]), digitAfter = i + 1 < text.Length && char.IsDigit(text[i + 1]);
            if (c is '.' or ',' && digitBefore && digitAfter) word.Append('.');
            else if (c == '-' && word.Length == 0 && digitAfter) word.Append("минус-");
            else if (c == '-' && word.Length > 0 && i + 1 < text.Length && char.IsLetterOrDigit(text[i + 1])) word.Append('-');
            else if (char.IsLetterOrDigit(c))
            {
                // «10м» и «4-ю»: число и единица — отдельные слова, но «cat6» и «rj45» остаются целыми.
                if (word.Length > 0 && char.IsLetter(c) && char.IsDigit(text[i - 1]) && word.ToString().All(x => char.IsDigit(x) || x == '.')) End();
                word.Append(c);
            }
            // Тире отделяет место от состава: «холл — 2 камеры».
            else if (c is '—' or '–' || c == '-' && word.Length == 0 && i + 1 < text.Length && text[i + 1] == ' ') { End(); raw.Add("—"); }
            else if (c is '%' or '°') { End(); raw.Add(c.ToString()); }
            else End();
        }
        End();

        var words = new List<string>();
        for (int i = 0; i < raw.Count; i++)
        {
            var w = raw[i];
            if (w.Length == 0) continue;
            if (w.StartsWith("минус-")) { words.Add("-" + w[6..]); continue; }
            if (w == "полтора" || w == "полторы") { words.Add("1.5"); continue; }
            double value = 0;
            int used = 0, level = 4;
            // «двадцать пять» — одно число, «четыре два» — два числа.
            while (i + used < raw.Count)
            {
                var x = raw[i + used];
                if (Hundreds.TryGetValue(x, out var h) && level > 3) (value, level) = (value + h, 3);
                else if (Tens.TryGetValue(x, out var t) && level > 2) (value, level) = (value + t, 2);
                else if (Units.TryGetValue(x, out var u) && (level > 2 || level == 2 && u is > 0 and < 10)) (value, level) = (value + u, 1);
                else break;
                used++;
                if (level == 1) break;
            }
            if (used == 0) { words.Add(w); continue; }
            i += used - 1;
            // «два с половиной»; «три целых пять десятых».
            if (i + 2 < raw.Count && raw[i + 1] == "с" && raw[i + 2] == "половиной") { value += 0.5; i += 2; }
            else if (i + 3 < raw.Count && raw[i + 1].StartsWith("цел") && Units.TryGetValue(raw[i + 2], out var tenth) && raw[i + 3].StartsWith("десят")) { value += tenth / 10; i += 3; }
            words.Add(value.ToString("0.###", CultureInfo.InvariantCulture));
        }
        return words;
    }

    public static double? Number(string word) => double.TryParse(word, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && double.IsFinite(v) ? v : null;

    private static readonly (string Stem, DeviceType Type)[] Kinds =
    [
        ("камер", DeviceType.Camera), ("видеокамер", DeviceType.Camera), ("коммутатор", DeviceType.Switch), ("свитч", DeviceType.Switch), ("свич", DeviceType.Switch), ("шкаф", DeviceType.Cabinet), ("стойк", DeviceType.Cabinet),
        ("розет", DeviceType.Socket), ("регистратор", DeviceType.Recorder), ("видеорегистратор", DeviceType.Recorder), ("видеосервер", DeviceType.Server), ("сервер", DeviceType.Server), ("считывател", DeviceType.Reader),
        ("домофон", DeviceType.DoorPhone), ("бесперебойник", DeviceType.Ups), ("ибп", DeviceType.Ups), ("оповещател", DeviceType.Speaker), ("громкоговорител", DeviceType.Speaker), ("телефон", DeviceType.Phone),
        ("радиомост", DeviceType.RadioBridge),
    ];

    /// <summary>Вид устройства, названный начиная с этого слова, и число занятых слов.</summary>
    public static (DeviceType Type, int Used)? Device(IReadOnlyList<string> w, int i)
    {
        string Next(int k) => i + k < w.Count ? w[i + k] : "";
        if (w[i].StartsWith("точ") && Next(1).StartsWith("доступ")) return (DeviceType.AccessPoint, 2);
        if (w[i].StartsWith("точ") && (Next(1).StartsWith("wi") || Next(1).StartsWith("вай"))) return (DeviceType.AccessPoint, Next(2) is "фай" or "fi" ? 3 : 2);
        if (w[i].StartsWith("вызывн") && Next(1).StartsWith("панел")) return (DeviceType.DoorPhone, 2);
        if (w[i].StartsWith("патч") && Next(1).StartsWith("панел")) return (DeviceType.PatchPanel, 2);
        if (w[i].StartsWith("патч-панел")) return (DeviceType.PatchPanel, 1);
        if (w[i].StartsWith("пожарн") && (Next(1).StartsWith("извещ") || Next(1).StartsWith("датч"))) return (DeviceType.FireDetector, 2);
        if (w[i].StartsWith("дымов") && (Next(1).StartsWith("извещ") || Next(1).StartsWith("датч"))) return (DeviceType.FireDetector, 2);
        if ((w[i].StartsWith("датчик") || w[i].StartsWith("извещател")) && Next(1).StartsWith("движ")) return (DeviceType.MotionDetector, 2);
        if ((w[i].StartsWith("датчик") || w[i].StartsWith("извещател")) && (Next(1).StartsWith("дым") || Next(1).StartsWith("пожар"))) return (DeviceType.FireDetector, 2);
        if (w[i].StartsWith("охранн") && (Next(1).StartsWith("извещ") || Next(1).StartsWith("датч"))) return (DeviceType.MotionDetector, 2);
        // «Серверная» — помещение, а не сервер.
        if (w[i].StartsWith("серверн")) return null;
        foreach (var (stem, type) in Kinds) if (w[i].StartsWith(stem)) return (type, 1);
        return null;
    }

    /// <summary>Модель иногда пишет русское слово похожими латинскими буквами: «Kacca». Сокращения вроде «PC» не меняются.</summary>
    public static string Cyrillic(string text)
    {
        const string latin = "ABCEHKMOPTXaceopxy", russian = "АВСЕНКМОРТХасеорху";
        return string.Join(' ', text.Split(' ').Select(w => w.Length > 2 && w.Any(char.IsLower) && w.Any(c => latin.Contains(c)) && w.All(c => !char.IsAsciiLetter(c) || latin.Contains(c)) ? string.Concat(w.Select(c => latin.IndexOf(c) is >= 0 and var i ? russian[i] : c)) : w));
    }

    /// <summary>Основа слова для сравнения названий: «коридоре» и «Коридор» совпадают.</summary>
    public static string Stem(string word) => word.Length <= 3 || char.IsDigit(word[^1]) ? word : word.Length <= 5 ? word[..^1] : word[..^2];

    /// <summary>Все слова названия встречаются в тексте. Порядок и окончания не важны.</summary>
    public static bool Mentions(IReadOnlyList<string> text, string name)
    {
        var parts = Split(name);
        return parts.Count > 0 && parts.All(p => text.Any(w => w == p || p.Length == 3 && !char.IsDigit(p[^1]) && w.StartsWith(p) && w.Length <= 5 || p.Length > 3 && !char.IsDigit(p[^1]) && w.StartsWith(Stem(p)) && Math.Abs(w.Length - p.Length) <= 3));
    }
}
