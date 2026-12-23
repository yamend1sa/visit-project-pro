using Microsoft.CodeAnalysis.CSharp;
using Visit.Application.Language;
using Visit.Lang;

// Запуск из корня проекта:
//   dotnet run --project tools/Visit.Lang -- wrap    обернуть русские тексты окна (повторный запуск ничего не меняет)
//   dotnet run --project tools/Visit.Lang -- check   найти тексты без перевода, лишние и повреждённые записи словарей
//   dotnet run --project tools/Visit.Lang -- list    вывести тексты без перевода: место, русский текст, подстановки
if (args is not ["wrap" or "check" or "list"] || !Directory.Exists("src/Visit.Desktop"))
{
    Console.Error.WriteLine("Запустите из корня проекта с командой wrap, check или list.");
    return 2;
}
var rules = new Rules("tools/Visit.Lang/rules.tsv");
foreach (var line in rules.Broken) Console.WriteLine($"Правило не разобрано: {line}");
var manual = new List<Phrase>();
var pending = new List<string>();
foreach (var file in Files("src/Visit.Desktop", "*.cs").Concat(Files("src/Visit.Desktop", "*.xaml")))
{
    string source = File.ReadAllText(file), next;
    if (file.EndsWith(".xaml", StringComparison.Ordinal)) next = Markup.Wrap(file, source, rules, manual);
    else
    {
        var code = new Code(file, rules);
        next = code.Visit(CSharpSyntaxTree.ParseText(source).GetRoot())!.ToFullString();
        manual.AddRange(code.Manual);
    }
    if (next == source) continue;
    pending.Add(file);
    if (args[0] == "wrap") File.WriteAllBytes(file, [.. File.ReadAllBytes(file).AsSpan().StartsWith("\uFEFF"u8) ? "\uFEFF"u8 : [], .. System.Text.Encoding.UTF8.GetBytes(next)]);
}
if (args[0] == "wrap")
{
    foreach (var file in pending) Console.WriteLine($"Обёрнуто: {file}");
    Report("Обернуть вручную или внести в правила", manual);
    return rules.Broken.Count + manual.Count > 0 ? 1 : 0;
}

var phrases = Files("src/Visit.Desktop", "*.cs").SelectMany(f => Code.Find(f, File.ReadAllText(f), rules, true))
    .Concat(Files("src/Visit.Desktop", "*.xaml").SelectMany(f => Markup.Find(f, File.ReadAllText(f))))
    .Concat(new[] { "Core", "Application", "Infrastructure" }.SelectMany(p => Files($"src/Visit.{p}", "*.cs")).SelectMany(f => Code.Find(f, File.ReadAllText(f), rules, false)))
    .GroupBy(p => p.Key.Trim()).Select(g => g.First() with { Key = g.Key, Arguments = string.Join(" ; ", g.Select(p => p.Arguments).Where(a => a.Length > 0).Distinct()) }).ToList();
int faults = rules.Broken.Count + manual.Count;
if (args[0] == "check")
{
    foreach (var file in pending) Console.WriteLine($"Есть необёрнутые тексты, запустите wrap: {file}");
    faults += pending.Count;
    Report("Обернуть вручную или внести в правила", manual);
}
foreach (var (code, _) in Phrases.Languages.Where(l => l.Code != Phrases.Russian))
{
    string path = $"src/Visit.Application/Language/{code}.tsv";
    var texts = File.Exists(path) ? Phrases.Read(File.ReadAllText(path)).ToList() : [];
    var known = texts.Select(t => t.Key).ToHashSet();
    var missing = phrases.Where(p => !known.Contains(p.Key)).ToList();
    faults += missing.Count;
    if (args[0] == "list")
    {
        foreach (var p in missing) Console.WriteLine($"{code}\t{p.File[4..]}:{p.Line}\t{Phrases.Escape(p.Key)}\t{Phrases.Escape(p.Arguments)}");
        continue;
    }
    Report($"{code}: нет перевода", missing);
    var used = phrases.Select(p => p.Key).ToHashSet();
    foreach (var (key, text) in texts)
        if (Phrases.Fault(key, text) is { Length: > 0 } fault) { Console.WriteLine($"{code}: {fault}: {Phrases.Escape(key)}"); faults++; }
        else if (!used.Contains(key)) { Console.WriteLine($"{code}: лишняя запись: {Phrases.Escape(key)}"); faults++; }
    foreach (var twice in texts.GroupBy(t => t.Key).Where(g => g.Count() > 1)) { Console.WriteLine($"{code}: запись повторяется: {Phrases.Escape(twice.Key)}"); faults++; }
    Console.WriteLine($"{code}: текстов {phrases.Count}, переведено {phrases.Count - missing.Count}");
}
if (args[0] == "check") Console.WriteLine(faults == 0 ? "Словари полны и согласованы." : $"Замечаний: {faults}");
return faults == 0 ? 0 : 1;

static IEnumerable<string> Files(string folder, string mask) =>
    Directory.EnumerateFiles(folder, mask, SearchOption.AllDirectories).Select(f => f.Replace('\\', '/')).Where(f => !f.Contains("/obj/") && !f.Contains("/bin/")).Order(StringComparer.Ordinal);

static void Report(string title, IEnumerable<Phrase> list)
{
    foreach (var p in list) Console.WriteLine($"{title}: {p.File}:{p.Line}: {Phrases.Escape(p.Key)}");
}
