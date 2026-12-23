using System.Text.RegularExpressions;

namespace Visit.Core;

/// <summary>
/// Поиск по словам, не зависящий от раскладки, записи единиц, дефисов в обозначении и окончаний. В прайсах «KCEP» набрано латиницей, «12V» и «12 В»,
/// «2.8mm» и «2,8 мм» — одно и то же, а обозначение модели вводят и без дефисов.
/// </summary>
public static partial class Search
{
    /// <summary>Буквы и знаки, одинаковые по виду.</summary>
    private const string From = "авекмнорстухё×,″”", To = "abekmhopctyxex.\"\"";

    /// <summary>Единицы после числа: как их пишут и как они хранятся в подготовленном тексте.</summary>
    private static readonly Dictionary<string, string> Units = new()
    {
        ["v"] = "b", ["vdc"] = "bdc", ["vac"] = "bac", ["w"] = "bt", ["kw"] = "kbt", ["va"] = "ba", ["kva"] = "kba", ["mп"] = "mp", ["гб"] = "gb", ["tб"] = "tb", ["mб"] = "mb", ["kг"] = "kg", ["aч"] = "ah", ["maч"] = "mah",
        ["b"] = "b", ["bt"] = "bt", ["kbt"] = "kbt", ["ba"] = "ba", ["kba"] = "kba", ["mp"] = "mp", ["gb"] = "gb", ["tb"] = "tb", ["mb"] = "mb", ["kg"] = "kg", ["ah"] = "ah", ["mah"] = "mah",
        ["mm"] = "mm", ["m"] = "m", ["km"] = "km", ["u"] = "u", ["a"] = "a",
    };

    [GeneratedRegex(@"(?<=\d) ?(\p{L}{1,3})(?![\p{L}\d])|(?<=\bcat)[ .-]+(?=\d)")] private static partial Regex Unit();
    /// <summary>Знаки внутри обозначения. Десятичная точка к ним не относится: «2.8» и «28» — разные числа.</summary>
    [GeneratedRegex(@"(?!(?<=\d)\.(?=\d))[^\p{L}\d ]")] private static partial Regex Mark();
    /// <summary>Число, возможно с единицей.</summary>
    [GeneratedRegex(@"^\d+(\.\d+)?\p{L}{0,3}$")] private static partial Regex Number();

    private static string Plain(string text) => string.Create(text.Length, text, (to, from) =>
    {
        for (int i = 0; i < to.Length; i++)
        {
            char c = char.ToLowerInvariant(from[i]);
            to[i] = From.IndexOf(c) is >= 0 and int at ? To[at] : char.IsWhiteSpace(c) ? ' ' : c;
        }
    });

    /// <param name="same">Единица остаётся как записана, убирается только пробел перед ней.</param>
    private static string Glue(string plain, bool same = false) =>
        Unit().Replace(plain, m => !m.Groups[1].Success ? "" : Units.TryGetValue(m.Groups[1].Value, out string? unit) ? same ? m.Groups[1].Value : unit : m.Value);

    /// <summary>Текст, подготовленный для поиска: как записан, с единицами в одном виде и без знаков в обозначениях.</summary>
    public static string Index(string text) { string p = Plain(text), u = Glue(p); return $"{p}\n{u}\n{Mark().Replace(u, "")}"; }

    /// <summary>Проверка подготовленных текстов: есть ли в них все слова запроса.</summary>
    public static Func<string, string, bool> Query(string query)
    {
        var words = Glue(Plain(query), true).Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(Word.Of).ToArray();
        return (text, codes) => words.All(w => w.In(text) || w.InCode(codes));
    }

    /// <summary>Есть ли в тексте все слова запроса.</summary>
    public static bool Has(string text, string query) => Query(query)(Index(text), "");

    /// <param name="Forms">Слово как введено и с единицей в общем виде.</param>
    /// <param name="Solid">Слово без знаков внутри; пусто — их не было.</param>
    private sealed record Word(string[] Forms, string Solid, bool IsNumber)
    {
        public static Word Of(string text)
        {
            // Без окончания: «розетка» находит «Розетки», «кабеля» — «Кабель».
            if (text.Length > 4 && text.All(char.IsLetter) && text.TrimEnd('a', 'e', 'o', 'y', 'и', 'ы', 'ь', 'ю', 'я', 'й') is { Length: > 3 } stem) text = stem;
            string solid = Mark().Replace(text, "");
            return new([.. new[] { text, Glue(text) }.Distinct()], solid.Length > 3 && solid.Length < text.Length ? solid : "", Number().IsMatch(text));
        }

        /// <remarks>Число ищется целиком с начала: «7 Ач» — не «17 Ач», «8 мм» — не «2,8 мм».</remarks>
        public bool In(string text) => IsNumber ? Forms.Any(w => Starts(text, w)) : Contains(text);

        /// <remarks>Короткие слова в кодах не ищутся: «16» есть в каждом десятом.</remarks>
        public bool InCode(string text) => Forms[0].Length > 3 && Contains(text);

        private bool Contains(string text) => Forms.Any(w => text.Contains(w, StringComparison.Ordinal)) || Solid.Length > 0 && text.Contains(Solid, StringComparison.Ordinal);

        private static bool Starts(string text, string number)
        {
            // В строке без знаков соседние числа слились бы: «F3-2P2» — не «32».
            int end = text.LastIndexOf('\n');
            for (int i = text.IndexOf(number, 0, end, StringComparison.Ordinal); i >= 0; i = text.IndexOf(number, i + 1, end - i - 1, StringComparison.Ordinal))
                if (i == 0 || !char.IsAsciiDigit(text[i - 1]) && !(text[i - 1] == '.' && i > 1 && char.IsAsciiDigit(text[i - 2]))) return true;
            return false;
        }
    }
}
