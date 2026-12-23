using System.Collections.Concurrent;
using System.Collections.Frozen;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Visit.Application.Language;

/// <summary>
/// Словарь одного языка. Ключ — русский текст программы, подстановки записаны как {0}, {1}.
/// В переводе {0!} означает: сама подстановка — тоже текст программы, её нужно перевести.
/// </summary>
public sealed partial class Phrases
{
    public const string Russian = "ru";

    /// <summary>Языки интерфейса. Каждый подписан на самом себе.</summary>
    public static readonly IReadOnlyList<(string Code, string Name)> Languages = [(Russian, "Русский"), ("kk", "Қазақша"), ("en", "English")];

    private sealed record Template(string Key, string Text, string Anchor, int Weight, Lazy<Regex> Pattern);

    private const int CacheLimit = 20_000;
    private readonly FrozenDictionary<string, string> _texts;
    private readonly Template[] _templates;
    private readonly ConcurrentDictionary<string, string> _formats = new(), _found = new();

    public string Code { get; }

    public Phrases(string code, IEnumerable<KeyValuePair<string, string>> texts)
    {
        Code = code;
        _texts = texts.ToFrozenDictionary(StringComparer.Ordinal);
        _templates = [.. _texts.Where(t => Hole().IsMatch(t.Key)).Select(Prepare).OrderByDescending(t => t.Weight).ThenByDescending(t => t.Key.Length).ThenBy(t => t.Key, StringComparer.Ordinal)];
    }

    /// <summary>Неизвестный код — русский язык: программа открывается и с испорченными настройками.</summary>
    public static Phrases Load(string? code)
    {
        if (code == Russian || Languages.All(l => l.Code != code)) return new(Russian, []);
        using var stream = typeof(Phrases).Assembly.GetManifestResourceStream($"{code}.tsv")!;
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return new(code!, Read(reader.ReadToEnd()));
    }

    /// <summary>Строка файла: русский текст, табуляция, перевод. Перенос строки записан как \n, строки с # — пояснения.</summary>
    public static IEnumerable<KeyValuePair<string, string>> Read(string file)
    {
        foreach (var line in file.Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.Length > 0 && l[0] != '#'))
        {
            var parts = line.Split('\t');
            if (parts.Length != 2) throw new FormatException($"Строка словаря должна состоять из двух частей: {line}");
            yield return new(Unescape(parts[0]), Unescape(parts[1]));
        }
    }

    public static string Escape(string text) => text.Replace("\\", @"\\").Replace("\n", @"\n").Replace("\r", "").Replace("\t", @"\t");

    private static string Unescape(string text) => text.Contains('\\') ? Escaped().Replace(text, m => m.Value[1] switch { 'n' => "\n", 't' => "\t", _ => "\\" }) : text;

    public bool Has(string key) => Find(key) is not null;

    /// <summary>Перевод текста из кода программы.</summary>
    public string T(string text) => _texts.Count == 0 ? text : Find(text) ?? text;

    /// <summary>Перевод текста с подстановками. Числа и даты выводятся одинаково на всех языках.</summary>
    public string F(FormattableString text)
    {
        if (_texts.Count == 0) return text.ToString();
        var format = _formats.GetOrAdd(text.Format, f =>
        {
            if (Find(Hole().Replace(f, "{$1}")) is not { } found) return f;
            var holes = new Dictionary<string, string>();
            foreach (Match m in Hole().Matches(f)) holes[m.Groups[1].Value] = m.Value;
            return Hole().Replace(found, m => holes.GetValueOrDefault(m.Groups[1].Value, m.Value));
        });
        return string.Format(CultureInfo.CurrentCulture, format, text.GetArguments());
    }

    /// <summary>
    /// Перевод готового текста расчётного ядра: замечания, причины, ошибки. Они хранятся по-русски, потому что попадают в проект и документы.
    /// Незнакомый текст возвращается без изменений. Данные пользователя сюда передавать нельзя.
    /// </summary>
    [return: NotNullIfNotNull(nameof(text))]
    public string? Text(string? text)
    {
        if (_texts.Count == 0 || string.IsNullOrEmpty(text)) return text;
        if (_found.TryGetValue(text, out var known)) return known;
        if (_found.Count > CacheLimit) _found.Clear();
        return _found[text] = Whole(text) ?? (text.Contains('\n') ? string.Join('\n', text.Split('\n').Select(l => l.Length == 0 ? l : Text(l))) : text);
    }

    /// <summary>То же со строчной буквы внутри предложения. Сокращения остаются прописными.</summary>
    public string Low(string text)
    {
        if (_texts.Count == 0) return text.ToLowerInvariant();
        return string.Join(' ', Text(text).Split(' ').Select(w => w.Length == 0 ? w : Small(w)));
    }

    /// <inheritdoc cref="Tr.Block"/>
    public string Block(string text)
    {
        foreach (var severity in new[] { "Критическая ошибка", "Проверка не выполнена" })
            if (text.StartsWith(severity.ToLowerInvariant() + ": ", StringComparison.Ordinal) && text.IndexOf(" — ", StringComparison.Ordinal) is > 0 and var at)
                return $"{Low(severity)}: {Text(text[(severity.Length + 2)..at])} — {Text(text[(at + 3)..])}";
        return Text(text);
    }

    private static string Small(string text) => text.Split(' ')[0].Skip(1).Any(char.IsUpper) ? text : char.ToLowerInvariant(text[0]) + text[1..];

    private string? Find(string key)
    {
        if (_texts.TryGetValue(key, out var exact)) return exact;
        var core = key.Trim();
        if (core.Length == 0) return null;
        if (_texts.TryGetValue(core, out var inner)) return key.Replace(core, inner);
        // Название со строчной буквы внутри предложения: «комплект для заказчика».
        return char.IsLower(core[0]) && _texts.TryGetValue(char.ToUpperInvariant(core[0]) + core[1..], out var title) ? key.Replace(core, Small(title)) : null;
    }

    private string? Whole(string text) => Recognize(text) ?? Named(text) ?? Sentences(text) ?? Recognize(text, true);

    /// <param name="rough">Принять и такое совпадение, когда в подстановку попало следующее предложение.</param>
    private string? Recognize(string text, bool rough = false)
    {
        if (Find(text) is { } exact) return exact;
        // Пояснения вида « + резерв 5 Вт» стоят внутри других текстов с пробелом по краям, в словаре его нет.
        if (text.Trim() is { Length: > 0 } core && core.Length < text.Length) return Recognize(core, rough) is { } inner ? text.Replace(core, inner) : null;
        foreach (var t in _templates)
        {
            if (!text.Contains(t.Anchor, StringComparison.Ordinal)) continue;
            var m = t.Pattern.Value.Match(text);
            if (!m.Success) continue;
            if (m.Groups.Values.Skip(1).Any(g => !t.Text.Contains($"{{{g.Name[1..]}!}}") && (Next().IsMatch(g.Value) || t.Weight < 9 && g.Value.Contains(": "))) && !rough) continue;
            return Runs().Replace(t.Text, r => Fill(r.Value, m));
        }
        return null;
    }

    // Подряд стоящие подстановки узнаются вместе: где кончается одна и начинается другая, видно только по словарю.
    private string Fill(string run, Match m)
    {
        var holes = Hole().Matches(run);
        string value = string.Concat(holes.Select(h => m.Groups["a" + h.Groups[1].Value].Value));
        int own = holes.Count(h => h.Value.Contains('!'));
        if (own == holes.Count) return Parts(value);
        if (own == 0) return value;
        bool first = holes[0].Value.Contains('!');
        for (int at = first ? value.Length : 0; first ? at > 0 : at < value.Length; at += first ? -1 : 1)
            if (Recognize(first ? value[..at] : value[at..]) is { } said) return first ? said + value[at..] : value[..at] + said;
        return value;
    }

    // Подстановка бывает перечислением: «модель, ёмкость диска». Переводится целиком, а если не вышло — по частям.
    private string Parts(string text)
    {
        if (Whole(text) is { } whole) return whole;
        // «в шкафу нет коммутатора (Л1, Л2)»: в скобках названия из проекта.
        if (text.EndsWith(')') && text.LastIndexOf(" (", StringComparison.Ordinal) is > 0 and var open && Whole(text[..open]) is { } said) return said + text[open..];
        foreach (var separator in new[] { "; ", ", " })
            if (text.Contains(separator)) return string.Join(separator, text.Split(separator).Select(Parts));
        return text;
    }

    // «Камера 1 — модель камеры», «Холл: слепая часть зоны 2 м²»: слева название из проекта, справа текст программы.
    // Перед числом стоит вид, а не название: «Камера: 6».
    private string? Named(string text)
    {
        foreach (var separator in new[] { ": ", " — " })
            if (text.IndexOf(separator, StringComparison.Ordinal) is > 0 and var at && !Next().IsMatch(text[..at]) && text[(at + separator.Length)..] is { Length: > 0 } tail)
            {
                if (separator == ": " && char.IsDigit(tail[0]) && _texts.TryGetValue(text[..at], out var kind)) return kind + separator + Parts(tail);
                if ((Recognize(tail) ?? Sentences(tail) ?? Recognize(tail, true)) is { } said) return text[..(at + separator.Length)] + said;
            }
        return null;
    }

    // «Модель не выбрана. Факт: нет модели», «230 Вт, остаток 179 Вт»: тексты из разных мест кода стоят подряд, знак между ними относится к любому из них.
    private string? Sentences(string text)
    {
        foreach (var m in Joint().Matches(text).Where(m => m.Index > 0))
            foreach (var (to, from) in new[] { (m.Index, m.Index), (m.Index + 1, m.Index + 1), (m.Index + 1, m.Index) })
                if ((text[..to].Any(char.IsLetter) ? Recognize(text[..to]) : text[..to]) is { } head && (Recognize(text[from..]) ?? Sentences(text[from..])) is { } tail) return head + tail[(to - from)..];
        return null;
    }

    private static Template Prepare(KeyValuePair<string, string> entry)
    {
        var literals = Hole().Split(entry.Key).Where((_, i) => i % 2 == 0).ToArray();
        int letters = literals.Sum(l => l.Count(char.IsLetter)), signs = literals.Sum(l => l.Count(c => !char.IsWhiteSpace(c)));
        // «{0} м» узнаёт только числа, иначе такой короткий шаблон подошёл бы к чему угодно.
        string any = letters > 3 || letters > 0 && signs > 3 ? "." : @"[\d\s.,:×/+−\-–]";
        return new(entry.Key, entry.Value, literals.MaxBy(l => l.Length)!, letters, new(() =>
        {
            var pattern = new StringBuilder("^");
            int from = 0;
            foreach (Match m in Hole().Matches(entry.Key))
            {
                // Соседние подстановки «{0}{1}» делятся на границе слова или числа, первая по возможности не пуста.
                bool next = entry.Key.AsSpan(m.Index + m.Length).StartsWith("{");
                pattern.Append(Regex.Escape(entry.Key[from..m.Index])).Append($"(?<a{m.Groups[1].Value}>{any}{(next ? "+?|" : "*?")})").Append(next ? @"(?!(?<=\w)\w|(?<=\d)[.,]\d)" : "");
                from = m.Index + m.Length;
            }
            return new(pattern.Append(Regex.Escape(entry.Key[from..])).Append('$').ToString(), RegexOptions.Singleline | RegexOptions.CultureInvariant);
        }));
    }

    /// <summary>Ошибки в записи словаря: пустой перевод, потерянные или лишние подстановки. Пустая строка — ошибок нет.</summary>
    public static string Fault(string key, string text)
    {
        if (text.Trim().Length == 0) return "нет перевода";
        static string Holes(string t) => string.Join(' ', Hole().Matches(t).Select(m => m.Groups[1].Value).Distinct().Order());
        if (Holes(key) != Holes(text)) return $"подстановки не совпадают: в русском «{Holes(key)}», в переводе «{Holes(text)}»";
        if (Hole().Replace(text, "").IndexOfAny(['{', '}']) >= 0) return "лишняя фигурная скобка";
        if (key.Contains("VISIT Project Pro") && !text.Contains("VISIT Project Pro")) return "изменено название программы";
        return key.Count(c => c == '\n') == text.Count(c => c == '\n') ? "" : "другое число строк";
    }

    [GeneratedRegex(@"\{(\d+)!?(?:,[^:{}]*)?(?::[^{}]*)?\}")] private static partial Regex Hole();
    [GeneratedRegex(@"(?:\{\d+!?\})+")] private static partial Regex Runs();
    [GeneratedRegex(@"[.,] ")] private static partial Regex Joint();
    [GeneratedRegex(@"\. [А-ЯЁ]")] private static partial Regex Next();
    [GeneratedRegex(@"\\.")] private static partial Regex Escaped();
}

/// <summary>Язык окна. Устанавливается один раз при запуске, до создания окон.</summary>
public static class Tr
{
    private static Phrases _phrases = Phrases.Load(null);

    public static string Language => _phrases.Code;
    public static bool IsRussian => _phrases.Code == Phrases.Russian;
    public static void Use(string? code) => _phrases = Phrases.Load(code);

    public static string T(string text) => _phrases.T(text);
    public static string F(FormattableString text) => _phrases.F(text);
    [return: NotNullIfNotNull(nameof(text))]
    public static string? Text(string? text) => _phrases.Text(text);
    public static IEnumerable<string> Text(IEnumerable<string> texts) => texts.Select(t => _phrases.Text(t));
    /// <summary>Хранимое русское значение по показанному в списке. Свой текст пользователя остаётся как есть.</summary>
    public static string Stored(string shown, IEnumerable<string> values) => values.FirstOrDefault(v => Text(v) == shown) ?? shown;
    public static string Low(string text) => _phrases.Low(text);
    /// <summary>Причина черновика из утверждённой редакции: «критическая ошибка: Шкаф 1 — не хватает портов».</summary>
    public static string Block(string text) => _phrases.Block(text);
}
