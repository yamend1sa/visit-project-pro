using System.Text.RegularExpressions;

namespace Visit.Lang;

/// <summary>
/// Файл правил rules.tsv. Поля разделены табуляцией, вместо файла и текста можно написать *, текст в виде /…/ — регулярное выражение:
///   русское  файл  текст  часть строки кода  причина   — литерал остаётся русским, перевод не нужен;
///   данные   файл  текст  часть строки кода  причина   — литерал хранится по-русски, а при показе переводится;
///   вызов    файл  метод                               — то же для первого аргумента вызова;
///   ядро     файл  выражение                           — готовый текст ядра, переводится при показе;
///   сырое    файл  выражение  часть строки кода  причина — это же выражение здесь переводить нельзя;
///   словарь  файл  текст                               — перевод нужен, хотя другое правило оставляет текст русским;
///   привязка путь                                      — привязка XAML к тексту ядра.
/// </summary>
internal sealed class Rules
{
    private sealed record Rule(string Kind, string File, string What, string Near);

    private readonly List<Rule> _rules = [];
    public HashSet<string> Bindings { get; } = [];
    public List<string> Broken { get; } = [];

    public Rules(string path)
    {
        foreach (var line in File.ReadLines(path).Where(l => l.Trim().Length > 0 && l[0] != '#'))
        {
            var p = line.Split('\t');
            if (p is ["привязка", _]) Bindings.Add(p[1]);
            else if (p is ["русское" or "данные" or "сырое", _, _, _, _] or ["вызов" or "ядро" or "словарь", _, _]) _rules.Add(new(p[0], p[1], p[0] is "ядро" or "сырое" ? Tight(p[2]) : p[2].Replace("\\n", "\n"), p.Length > 3 ? p[3] : ""));
            else Broken.Add(line);
        }
    }

    public bool Russian(string file, string text, string code) => Any("русское", file, text, code) && !Any("словарь", file, text, code);
    public bool Stored(string file, string text, string code) => Any("данные", file, text, code);
    public bool StoredBy(string file, string method) => Any("вызов", file, method, "");
    public bool Core(string file, string expression, string code) => Any("ядро", file, Tight(expression), code) && !Any("сырое", file, Tight(expression), code);

    private bool Any(string kind, string file, string what, string code) =>
        _rules.Any(r => r.Kind == kind && (r.File == "*" || file.EndsWith("/" + r.File, StringComparison.Ordinal)) && Fits(r.What, what) && (r.Near.Length == 0 || code.Contains(r.Near, StringComparison.Ordinal)));

    private static bool Fits(string rule, string text) => rule == "*" || rule == text || rule.Length > 2 && rule[0] == '/' && rule[^1] == '/' && Regex.IsMatch(text, rule[1..^1]);

    private static string Tight(string code) => Regex.Replace(code, @"[\s!]|Visit\.Core\.|(?<![\w.])Core\.", "");
}
