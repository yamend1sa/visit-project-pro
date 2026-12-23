using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using Visit.Application;
using Visit.Core;
using Visit.Infrastructure;
using Visit.Tool;

namespace Visit.Tests;

/// <summary>Д44: название продукта, реквизиты компании и состав выпуска.</summary>
public sealed class Stage8ReleaseTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("visit-s8r-").FullName;
    public void Dispose() => Directory.Delete(_dir, true);

    private static readonly string Root = FindRoot();
    private static string FindRoot()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !File.Exists(Path.Combine(d.FullName, "VisitProjectPro.slnx"))) d = d.Parent;
        return d!.FullName;
    }

    private static IEnumerable<string> Files(string folder, params string[] extensions) =>
        Directory.EnumerateFiles(Path.Combine(Root, folder), "*", SearchOption.AllDirectories)
            .Where(f => extensions.Contains(Path.GetExtension(f)) && !Regex.IsMatch(f, @"[\\/](bin|obj)[\\/]"));

    [Fact]
    public void D44_product_name_is_written_one_way_everywhere()
    {
        foreach (var file in Files("src", ".cs", ".xaml", ".csproj", ".resx", ".json").Concat(Files("installer", ".iss", ".isl")).Concat(Files("scripts", ".ps1", ".cmd"))
            .Concat([Path.Combine(Root, "docs", "USER_GUIDE.md"), Path.Combine(Root, "docs", "THIRD_PARTY_NOTICES.txt"), Path.Combine(Root, "README.md"), Path.Combine(Root, "Directory.Build.props")]))
        {
            string text = File.ReadAllText(file);
            // Признак формата в файле .visit — не название программы, менять его нельзя.
            if (Path.GetFileName(file) == "VisitFile.cs") text = text.Replace("\"VISIT Project\"", "");
            Assert.True(ReleaseCheck.Names(text).Count == 0, $"{Path.GetRelativePath(Root, file)}: {string.Join(", ", ReleaseCheck.Names(text))}");
        }
        Assert.Equal(["Visit Project Pro", "VISIT-Project Pro", "VISIT Project"], ReleaseCheck.Names("Visit Project Pro, VISIT-Project Pro, VISIT Project Pro, VISIT Project, VisitProjectPro.exe"));

        // Места, где название видит пользователь.
        string Read(params string[] path) => File.ReadAllText(Path.Combine([Root, .. path]));
        Assert.Contains($"<Product>{ReleaseCheck.Product}</Product>", Read("Directory.Build.props"));
        string setup = Read("installer", "VisitProjectPro.iss");
        Assert.Contains($"#define AppName \"{ReleaseCheck.Product}\"", setup);
        foreach (var use in new[] { "AppName={#AppName}", "UninstallDisplayName={#AppName}", "Name: \"{autodesktop}\\{#AppName}\"", "Name: \"{group}\\{#AppName}\"" }) Assert.Contains(use, setup);
        Assert.Contains($"ProductName = \"{ReleaseCheck.Product}\"", Read("src", "Visit.Desktop", "App.xaml.cs"));
        Assert.StartsWith(ReleaseCheck.Product, Read("docs", "USER_GUIDE.md").TrimStart('\ufeff'));
    }

    [Fact]
    public void D44_company_name_from_requisites_replaces_the_former_one_in_all_formats()
    {
        const string company = "NORD LINE LLP";
        var s = CrmSamples.Stage5(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "plan.pdf")));
        string before = s.Proposal!.Company;
        var v = s.Estimates.Values.MinBy(x => x.Order)!;
        var r = Estimator.Calculate(s, v);
        IReadOnlyList<Releases.Output> Release(Proposal p)
        {
            var info = new SetInfo(new(2026, 12, 22), "Редакция 1", "", true, null);
            var set = ProjectSet.Create(s with { Proposal = p }, v, r, p, Audience.Customer, [SetDocument.Title, SetDocument.Plans, SetDocument.Offer, SetDocument.Act], info, DrawingFiles.Underlay, null, out _);
            return [.. Releases.Build(set, [ReportFormat.Pdf, ReportFormat.Docx], [ReportFormat.Xlsx], [DrawingFormat.Pdf, DrawingFormat.Dxf], InternalSecrets.From(r, p, v)),
                .. Releases.Build(ClientOffer.Create(r, p, null, new(2026, 12, 22), "Редакция 1", true).ToReport(), "КП", [ReportFormat.Xlsx], InternalSecrets.From(r, p, v))];
        }
        var old = Release(s.Proposal);
        var now = Release(s.Proposal with { Company = company });
        Assert.Equal(["docx", "dxf", "pdf", "xlsx"], now.Select(f => f.Name.Split('.')[^1]).Where(e => e is not ("jpg" or "png")).Distinct().Order());
        Assert.Contains(old, f => Text(f).Contains(before));
        foreach (var f in now)
        {
            string text = Text(f);
            Assert.DoesNotContain(before, text);
            if (Text(old.Single(o => o.Name == f.Name)).Contains(before)) Assert.Contains(company, text);
        }
        // Новое имя действительно видно в каждом из четырёх видов файлов.
        foreach (var e in new[] { "pdf", "docx", "xlsx", "dxf" }) Assert.Contains(now, f => f.Name.EndsWith(e) && Text(f).Contains(company));
    }

    private static string Text(Releases.Output f)
    {
        if (f.Name.EndsWith(".pdf"))
        {
            using var pdf = new PdfDocument(f.Data);
            return string.Join(" ", Enumerable.Range(0, pdf.PageCount).Select(pdf.PageText)).ReplaceLineEndings(" ");
        }
        if (f.Name.EndsWith(".dxf")) return Encoding.UTF8.GetString(f.Data);
        if (!f.Name.EndsWith(".docx") && !f.Name.EndsWith(".xlsx")) return "";
        using var zip = new ZipArchive(new MemoryStream(f.Data));
        return string.Join(" ", zip.Entries.Select(e => { using var r = new StreamReader(e.Open()); return r.ReadToEnd(); }));
    }

    [Fact]
    public void D44_installed_samples_are_neutral_and_check_finds_finances()
    {
        string folder = Path.Combine(Root, "samples", "installer");
        Assert.Empty(ReleaseCheck.Samples(folder));
        foreach (var f in Directory.GetFiles(folder)) Assert.Empty(VisitFile.Load(f).Warnings);
        Assert.Contains("samples\\installer\\*.visit", File.ReadAllText(Path.Combine(Root, "installer", "VisitProjectPro.iss")));
        File.Copy(Path.Combine(Root, "samples", "Пример этапа 5.visit"), Path.Combine(_dir, "a.visit"));
        Assert.Equal(["a.visit: содержит сметы", "a.visit: содержит реквизиты предложения", "a.visit: содержит цены"], ReleaseCheck.Samples(_dir));
    }

    [Fact]
    public void D44_check_finds_keys_mail_folders_and_working_bases()
    {
        void Put(string name, string text, Encoding? e = null) => File.WriteAllBytes(Path.Combine(_dir, name), (e ?? Encoding.UTF8).GetBytes(text));
        Put("чисто.txt", @"Папка C:\Users\<имя>\Documents и %LocalAppData%, 5 м/с");
        Assert.Empty(ReleaseCheck.Leaks(_dir, "/work/build", []));
        Put("a.md", "ключ gh" + "p_" + new string('A', 36));
        Put("b.txt", "Пишите ivan.petrov@example.kz");
        Put("Visit.Core.dll", "x/work/build/src/A.cs", Encoding.Unicode);
        Put("чужая.dll", "author@vendor.com C:\\Users\\builder\\x");
        Put("crm.db", "");
        using (var zip = ZipFile.Open(Path.Combine(_dir, "c.visit"), ZipArchiveMode.Create)) { using var w = new StreamWriter(zip.CreateEntry("manifest.json").Open()); w.Write(@"C:\Users\petrov\x"); }
        var found = ReleaseCheck.Leaks(_dir, "/work/build", []);
        Assert.Equal(["a.md: похоже на ключ: ghp_AAAA…", "b.txt: почта: ivan.petrov@example.kz", @"c.visit → manifest.json: папка пользователя: C:\Users\petrov", "crm.db: рабочий или служебный файл", "Visit.Core.dll: папка сборки /work/build"],
            found.OrderBy(x => x, StringComparer.OrdinalIgnoreCase));
        Assert.DoesNotContain(ReleaseCheck.Leaks(_dir, "/work/build", ["example.kz"]), x => x.StartsWith("b.txt"));
        string list = ReleaseCheck.Listing(_dir, "crm.db");
        Assert.Contains("b.txt", list);
        Assert.DoesNotContain("crm.db", list);
    }

    /// <summary>Windows строже Wine: сжатая картинка значка обязана быть 32-битной с прозрачностью, иначе её нельзя прочитать.</summary>
    [Fact]
    public void Program_icon_is_valid_for_windows()
    {
        byte[] b = File.ReadAllBytes(Path.Combine(Root, "src", "Visit.Desktop", "app.ico"));
        Assert.Equal((0, 1), (BitConverter.ToUInt16(b, 0), BitConverter.ToUInt16(b, 2)));
        var sizes = new HashSet<int>();
        for (int i = 0; i < BitConverter.ToUInt16(b, 4); i++)
        {
            var e = b.AsSpan(6 + 16 * i, 16);
            int size = e[0] == 0 ? 256 : e[0], length = BitConverter.ToInt32(e[8..]);
            Assert.Equal((e[0], 1, 32), (e[1], BitConverter.ToUInt16(e[4..]), BitConverter.ToUInt16(e[6..])));
            var d = b.AsSpan(BitConverter.ToInt32(e[12..]), length);
            if (d[0] == 0x89) // PNG: только самый большой размер, 8 бит на канал, цвет с прозрачностью
                Assert.Equal((256, 256, 256, 8, 6), (size, BinaryPrimitives.ReadInt32BigEndian(d[16..]), BinaryPrimitives.ReadInt32BigEndian(d[20..]), d[24], d[25]));
            else // Обычная картинка; удвоенная высота — рисунок и его маска
                Assert.Equal((40, size, 2 * size, 32, 0, 40 + size * size * 4 + (size + 31) / 32 * 4 * size),
                    (BitConverter.ToInt32(d), BitConverter.ToInt32(d[4..]), BitConverter.ToInt32(d[8..]), BitConverter.ToUInt16(d[14..]), BitConverter.ToInt32(d[16..]), length));
            sizes.Add(size);
        }
        Assert.Superset(new HashSet<int> { 16, 32, 48, 256 }, sizes);
    }

    /// <summary>Нечитаемая картинка в разметке не дала бы окну открыться, поэтому картинок в ней нет.</summary>
    [Fact]
    public void Window_markup_loads_no_pictures()
    {
        var picture = new Regex(@"=\s*""[^""{]*\.(ico|png|jpe?g|bmp|gif|tiff?|cur|ani)""", RegexOptions.IgnoreCase);
        var files = Directory.EnumerateFiles(Path.Combine(Root, "src", "Visit.Desktop"), "*.xaml", SearchOption.AllDirectories).Where(f => !f.Replace('\\', '/').Contains("/obj/") && !f.Replace('\\', '/').Contains("/bin/")).ToList();
        Assert.NotEmpty(files);
        Assert.Empty(files.Where(f => picture.IsMatch(File.ReadAllText(f))).Select(Path.GetFileName));
    }

    /// <summary>Программа не обращается к сети.</summary>
    [Fact]
    public void D44_program_has_no_outside_connections()
    {
        var net = new System.Text.RegularExpressions.Regex(@"\b(HttpClient|WebClient|HttpWebRequest|WebRequest|TcpClient|UdpClient|SocketsHttpHandler|ClientWebSocket|SmtpClient|TelemetryClient)\b|using System\.Net\.(Http|Sockets)");
        var found = Directory.EnumerateFiles(Path.Combine(Root, "src"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Replace('\\', '/').Contains("/obj/") && net.IsMatch(File.ReadAllText(f))).Select(Path.GetFileName);
        Assert.Empty(found);
    }

    /// <summary>Решение заказчика от 23.12.2026: искусственного интеллекта в программе нет, в том числе среди её библиотек.</summary>
    [Fact]
    public void No_ai_in_the_program()
    {
        var ai = new System.Text.RegularExpressions.Regex(@"Whisper|Onnx|LLama|Ollama|Qwen|OpenAI|Anthropic|Extensions\.AI|SemanticKernel|TorchSharp|ML\.NET", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        var files = Directory.EnumerateFiles(Path.Combine(Root, "src"), "*", SearchOption.AllDirectories).Where(f => !f.Replace('\\', '/').Contains("/obj/") && !f.Replace('\\', '/').Contains("/bin/") && Path.GetExtension(f) is ".cs" or ".xaml" or ".csproj" or ".json" or ".tsv")
            .Append(Path.Combine(Root, "Directory.Packages.props"));
        Assert.Empty(files.Where(f => ai.IsMatch(File.ReadAllText(f))).Select(Path.GetFileName));
    }
}
