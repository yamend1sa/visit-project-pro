using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Visit.Core;
using Visit.Infrastructure;

namespace Visit.Tool;

/// <summary>Д44: состав выпуска. Каждая найденная строка — причина не отдавать выпуск.</summary>
public static partial class ReleaseCheck
{
    /// <summary>Пакет публикации → название в THIRD_PARTY_NOTICES.txt. Пакета нет в списке — лицензия не проверена.</summary>
    private static readonly (string Package, string Notice)[] Licenses =
    [
        ("runtimepack.Microsoft.NETCore.App", ".NET 10 Runtime"), ("runtimepack.Microsoft.WindowsDesktop.App", ".NET 10 Runtime"),
        ("Microsoft.Data.Sqlite", "Microsoft.Data.Sqlite"), ("CommunityToolkit.Mvvm", "CommunityToolkit.Mvvm"),
        ("SQLitePCLRaw", "SQLitePCLRaw"), ("SQLite/", "SQLite "), ("SourceGear.sqlite3", "SQLite "),
        ("bblanchon.PDFium", "bblanchon.PDFium"), ("ACadSharp", "ACadSharp"), ("PDFsharp", "PDFsharp"), ("Whisper.net", "Whisper.net"), ("Microsoft.Extensions.", "Microsoft.Extensions."),
    ];

    /// <summary>Файлы публикации и список лицензий: у каждого файла есть пакет, у каждого пакета — строка лицензии, лишних строк нет.</summary>
    public static IReadOnlyList<string> Licensed(string publish, string noticesFile)
    {
        var problems = new List<string>();
        string notices = File.ReadAllText(noticesFile);
        string list = notices[..notices.IndexOf("Модель и движок помощника", StringComparison.Ordinal)];
        var deps = JsonNode.Parse(File.ReadAllText(Path.Combine(publish, "VisitProjectPro.deps.json")))!;
        var types = deps["libraries"]!.AsObject().ToDictionary(l => l.Key, l => (string)l.Value!["type"]!);
        var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var used = new HashSet<string>();
        foreach (var (library, node) in deps["targets"]!.AsObject().Single(t => t.Key.Contains('/')).Value!.AsObject())
        {
            // Платформонезависимые пакеты указывают путь внутри пакета, в публикации остаётся имя файла.
            var files = new[] { "runtime", "native", "resources" }.SelectMany(k => node![k]?.AsObject().Select(f => Path.GetFileName(f.Key)) ?? []).ToList();
            known.UnionWith(files);
            if (types[library] == "project" || files.Count == 0) continue;
            if (Licenses.FirstOrDefault(l => library.StartsWith(l.Package, StringComparison.OrdinalIgnoreCase)).Notice is not { } notice) problems.Add($"нет сведений о лицензии пакета {library}");
            else { used.Add(notice); if (!list.Contains(notice, StringComparison.Ordinal)) problems.Add($"в списке лицензий нет «{notice.Trim()}» (пакет {library})"); }
        }
        foreach (var extra in Licenses.Select(l => l.Notice).Distinct().Where(n => !used.Contains(n) && list.Contains(n, StringComparison.Ordinal))) problems.Add($"в списке лицензий есть «{extra.Trim()}», а в публикации его нет");
        foreach (var path in Directory.GetFiles(publish, "*", SearchOption.AllDirectories))
        {
            string name = Path.GetFileName(path), relative = Path.GetRelativePath(publish, path).Replace('\\', '/');
            bool own = name.StartsWith("Visit", StringComparison.Ordinal) || name == "createdump.exe" && known.Contains("coreclr.dll");
            // Переводы библиотек среды .NET лежат в папке языка рядом с самими библиотеками.
            bool translation = name.EndsWith(".resources.dll", StringComparison.Ordinal) && known.Contains(name.Replace(".resources.dll", ".dll"));
            // Пакет Whisper.net.Runtime копирует свои файлы мимо deps.json.
            bool speech = relative.StartsWith("runtimes/win-x64/", StringComparison.Ordinal) && (name.Contains("whisper", StringComparison.Ordinal) || name.StartsWith("ggml", StringComparison.Ordinal));
            if (speech && !list.Contains("whisper.cpp и ggml", StringComparison.Ordinal)) problems.Add("в списке лицензий нет «whisper.cpp и ggml»");
            if (!own && !known.Contains(name) && !translation && !speech) problems.Add($"файл {relative} не относится ни к одному пакету");
        }
        return problems;
    }

    [GeneratedRegex(@"-----BEGIN [A-Z ]*PRIVATE KEY|\bAKIA[0-9A-Z]{16}\b|\bgh[pousr]_[A-Za-z0-9]{30,}|\bsk-[A-Za-z0-9_-]{24,}|\bxox[abp]-[A-Za-z0-9-]{20,}|\bhf_[A-Za-z0-9]{30,}|eyJ[A-Za-z0-9_-]{20,}\.eyJ")]
    private static partial Regex Secret();
    [GeneratedRegex(@"[A-Za-z0-9._%+-]{2,}@[A-Za-z0-9-]+(\.[A-Za-z0-9-]+)*\.(?:com|ru|kz|net|org|io|dev|me|biz|info)\b")]
    private static partial Regex Mail();
    [GeneratedRegex(@"[A-Za-z]:\\Users\\(?!Public|<|%|\.\.\.|…)[^\\\s""]+|/(?:home|Users)/[a-z][\w.-]*/|/tmp/[\w.-]+/|/[r]oot/")]
    private static partial Regex Folder();

    /// <summary>Секреты, почта, папки сборочной машины и рабочие базы — во всех файлах папки и внутри архивов .visit, .visitcrm, .xlsx, .docx.</summary>
    /// <param name="buildRoot">Папка сборки: её не должно быть нигде, в том числе в библиотеках.</param>
    /// <param name="allowed">Известные безобидные вхождения, например адрес автора чужой лицензии.</param>
    public static IReadOnlyList<string> Leaks(string folder, string buildRoot, IReadOnlyCollection<string> allowed)
    {
        var problems = new List<string>();
        foreach (var path in Directory.GetFiles(folder, "*", SearchOption.AllDirectories))
        {
            string relative = Path.GetRelativePath(folder, path).Replace('\\', '/');
            if (Path.GetExtension(path).ToLowerInvariant() is ".db" or ".sqlite" or ".lock" or ".tmp" or ".log" or ".env" or ".pfx" or ".pem" or ".key") problems.Add($"{relative}: рабочий или служебный файл");
            // Сжатый установщик собирается из этой же публикации, искать текст в нём бесполезно.
            if (relative.EndsWith("_Setup_x64.exe", StringComparison.Ordinal)) continue;
            Scan(relative, File.ReadAllBytes(path));
        }
        return [.. problems.Distinct()];

        void Scan(string name, byte[] data)
        {
            if (data.Length > 4 && data[0] == 'P' && data[1] == 'K' && data[2] == 3)
            {
                using var zip = new ZipArchive(new MemoryStream(data));
                foreach (var e in zip.Entries)
                {
                    using var s = e.Open();
                    using var m = new MemoryStream();
                    s.CopyTo(m);
                    Scan($"{name} → {e.FullName}", m.ToArray());
                }
                return;
            }
            bool foreign = Path.GetExtension(name).ToLowerInvariant() is ".dll" or ".exe" && !Path.GetFileName(name).StartsWith("Visit", StringComparison.Ordinal);
            // Строки библиотек хранятся и по байту, и по два: читаются оба вида.
            foreach (var text in new[] { Encoding.UTF8.GetString(data), Encoding.Unicode.GetString(data), Encoding.Unicode.GetString(data, 1 % (data.Length + 1), Math.Max(0, data.Length - 1)) })
            {
                foreach (var root in new[] { buildRoot, buildRoot.Replace('/', '\\'), buildRoot.Replace('\\', '/') }.Distinct())
                    if (text.Contains(root, StringComparison.OrdinalIgnoreCase)) problems.Add($"{name}: папка сборки {root}");
                if (foreign) continue;
                foreach (var (what, rule) in new[] { ("похоже на ключ", Secret()), ("почта", Mail()), ("папка пользователя", Folder()) })
                    foreach (Match m in rule.Matches(text))
                        if (!allowed.Any(a => m.Value.Contains(a, StringComparison.OrdinalIgnoreCase))) problems.Add($"{name}: {what}: {(what == "похоже на ключ" ? m.Value[..8] + "…" : m.Value)}");
            }
        }
    }

    /// <summary>Образцы установщика: в них нет цен, смет, реквизитов и клиентов.</summary>
    public static IReadOnlyList<string> Samples(string folder)
    {
        var problems = new List<string>();
        var files = Directory.GetFiles(folder, "*", SearchOption.AllDirectories);
        if (files.Length is 0 or > 2) problems.Add($"образцов установщика {files.Length}, ожидаются один или два");
        foreach (var file in files)
        {
            string name = Path.GetFileName(file);
            if (Path.GetExtension(file) != ".visit") { problems.Add($"{name}: не проект"); continue; }
            var s = VisitFile.Load(file).State;
            if (!s.Estimates.IsEmpty || !s.Revisions.IsEmpty || !s.Releases.IsEmpty) problems.Add($"{name}: содержит сметы");
            if (s.Proposal is not null) problems.Add($"{name}: содержит реквизиты предложения");
            if (s.Models.Values.Any(m => m[Param.PurchasePrice] is not null || m[Param.SalePrice] is not null) || s.CableTypes.Values.Any(c => c.Price is not null) || s.TrayTypes.Values.Any(t => t.Price is not null)) problems.Add($"{name}: содержит цены");
        }
        return problems;
    }

    [GeneratedRegex(@"\bvisit[ \u00a0_-]*project(?:[ \u00a0_-]*pro(?![a-z]))?", RegexOptions.IgnoreCase)]
    private static partial Regex Named();

    /// <summary>Написания, отличные от «VISIT Project Pro», в текстах, которые видит пользователь.</summary>
    public static IReadOnlyList<string> Names(string text) =>
        [.. Named().Matches(text).Select(m => m.Value).Where(v => v is not (Product or "VisitProjectPro" or "VISIT_Project_Pro")).Distinct()];

    public const string Product = "VISIT Project Pro";

    /// <summary>Перечень файлов папки: размер, SHA-256, путь.</summary>
    public static string Listing(string folder, params string[] except)
    {
        var text = new StringBuilder();
        long total = 0;
        var files = Directory.GetFiles(folder, "*", SearchOption.AllDirectories).Select(f => (Path: f, Name: Path.GetRelativePath(folder, f).Replace('\\', '/'))).Where(f => !except.Contains(f.Name)).OrderBy(f => f.Name, StringComparer.Ordinal).ToList();
        foreach (var (path, name) in files)
        {
            using var s = File.OpenRead(path);
            total += s.Length;
            text.Append($"{Convert.ToHexStringLower(SHA256.HashData(s))}  {s.Length,12}  {name}\r\n");
        }
        return $"Файлов: {files.Count}, всего байт: {total}\r\nSHA-256, размер в байтах, путь\r\n\r\n{text}";
    }
}
