using System.Net;
using System.Text.RegularExpressions;

namespace Visit.Lang;

/// <summary>Русские тексты в разметке XAML: обёртка в {l:T '…'} и показ текстов ядра через преобразователь привязки.</summary>
internal static partial class Markup
{
    public static string Wrap(string file, string source, Rules rules, List<Phrase> manual)
    {
        source = Each(source, a =>
        {
            string text = WebUtility.HtmlDecode(a.Groups["value"].Value);
            if (Binding().Match(a.Groups["value"].Value) is { Success: true } b && rules.Bindings.Contains(b.Groups["path"].Value) && !a.Value.Contains("Converter=") && !a.Value.Contains("StringFormat") && Shown().IsMatch(a.Groups["name"].Value))
                return a.Value.Insert(a.Value.LastIndexOf('}'), ", Converter={x:Static l:CoreText.Converter}");
            if (!Code.Cyrillic(text) || rules.Russian(file, text, a.Value)) return a.Value;
            if (!text.StartsWith('{')) return $"{a.Groups["name"].Value}=\"{{l:T '{a.Groups["value"].Value.Replace("\\", @"\\").Replace("'", @"\'")}'}}\"";
            if (!Translated().IsMatch(text)) manual.Add(new(file, Row(source, a.Index), text, ""));
            return a.Value;
        });
        foreach (Match m in Content().Matches(Comment().Replace(source, c => new string(' ', c.Length))))
            if (Code.Cyrillic(m.Value)) manual.Add(new(file, Row(source, m.Index), m.Groups[1].Value.Trim(), "текст между тегами"));
        return source;
    }

    public static IEnumerable<Phrase> Find(string file, string source)
    {
        var found = new List<Phrase>();
        Each(source, a =>
        {
            if (Translated().Match(WebUtility.HtmlDecode(a.Groups["value"].Value)) is { Success: true } t) found.Add(new(file, Row(source, a.Index), Regex.Replace(t.Groups[1].Value, @"\\(.)", "$1"), ""));
            return a.Value;
        });
        return found;
    }

    private static string Each(string source, MatchEvaluator change) => Tag().Replace(source, t => t.Value.StartsWith("<!--", StringComparison.Ordinal) ? t.Value : Attribute().Replace(t.Value, change));

    private static int Row(string source, int index) => source.AsSpan(0, Math.Min(index, source.Length)).Count('\n') + 1;

    [GeneratedRegex(@"<!--.*?-->|<[^!/][^<>]*(?:""[^""]*""[^<>]*)*>", RegexOptions.Singleline)] private static partial Regex Tag();
    [GeneratedRegex(@"(?<name>[\w.:]+)=""(?<value>[^""]*)""")] private static partial Regex Attribute();
    [GeneratedRegex(@"^\{Binding\s+(?:Path=)?(?<path>[\w.]+)")] private static partial Regex Binding();
    [GeneratedRegex(@"^(Text|Content|Header|ToolTip|Binding)$")] private static partial Regex Shown();
    [GeneratedRegex(@"^\{l:T '((?:[^'\\]|\\.)*)'\}$", RegexOptions.Singleline)] private static partial Regex Translated();
    [GeneratedRegex(@">([^<>]+)<")] private static partial Regex Content();
    [GeneratedRegex(@"<!--.*?-->", RegexOptions.Singleline)] private static partial Regex Comment();
}
