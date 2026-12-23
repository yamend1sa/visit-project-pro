using System.Diagnostics;
using System.IO.Compression;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Visit.Application;
using Visit.Core;
using Visit.Infrastructure;

namespace Visit.Tests;

/// <summary>
/// Д42: файлы, записанные программами 0.2.0–0.9.0. Образец и итоги рядом с ним созданы кодом самой версии
/// из архива её выпуска, а не нынешним кодом.
/// </summary>
public sealed class Stage8VersionsTests : IDisposable
{
    private static readonly string Data = Path.Combine(AppContext.BaseDirectory, "data", "versions");
    private readonly string _dir = Directory.CreateTempSubdirectory("visit-s8-").FullName;
    public void Dispose() => Directory.Delete(_dir, true);

    public static TheoryData<string> Versions => ["0.2.0", "0.3.0", "0.4.0", "0.5.0", "0.5.1", "0.6.0", "0.7.0", "0.8.0", "0.9.0"];

    private string Copy(string version)
    {
        string path = Path.Combine(_dir, $"{version}.visit");
        File.Copy(Path.Combine(Data, $"{version}.visit"), path);
        return path;
    }

    private static JsonObject Expected(string version) => JsonNode.Parse(File.ReadAllText(Path.Combine(Data, $"{version}.json")))!.AsObject();

    /// <summary>Те же строки, что записала программа прежней версии, но посчитанные сейчас.</summary>
    private static JsonObject Describe(ProjectState s)
    {
        var r = Calculator.Calculate(s);
        object Row(object id, FormattableString text) => new { Id = id, Text = FormattableString.Invariant(text) };
        var all = new
        {
            s.Id, s.Name, Net = Math.Round(r.Net, 6), Total = Math.Round(r.Total, 6), Trays = Math.Round(r.TrayLength, 6),
            Devices = s.Devices.Values.OrderBy(d => d.Id).Select(d => Row(d.Id, $"{d.Type}|{d.Number}|{d.Name}|{d.FloorId}|{d.X:0.####}|{d.Y:0.####}|{d.Z:0.####}|{d.RotationDeg:0.##}|{d.CabinetId}")),
            Lines = r.Lines.OrderBy(l => l.Line.Id).Select(l => Row(l.Line.Id, $"{l.Line.Name}|{l.Line.CableTypeId}|{l.Line.Mode}|{l.Line.Percent}|{l.Line.EndA}|{l.Line.EndB}|{l.Net:0.####}|{l.Total:0.####}|{string.Join(',', l.Line.Path.Select(p => $"{p.SegmentId:N}{p.Forward}"))}")),
            Segments = s.Segments.Values.OrderBy(x => x.Id).Select(x => Row(x.Id, $"{x.Kind}|{x.NodeA}|{x.NodeB}|{x.Pinned}")),
            Plans = s.Plans.Values.OrderBy(p => p.Id).Select(p => Row(p.Id, $"{p.FloorId}|{p.Kind}|{p.PageIndex}|{p.MetersPerUnit:0.########}|{p.RotationDeg:0.##}|{p.OffsetX:0.####}|{p.OffsetY:0.####}|{p.Calibration?.LengthMeters}|{s.Attachments[p.AttachmentId].Sha256}")),
            Materials = Materials.Calculate(s, r).Select(m => Row(m.Key, $"{m.Name}|{m.Calculated:0.####}|{m.Adjustment:0.####}|{m.Total:0.####}")),
            Cuts = Cutting.Plan(s, r).Select(c => Row(c.Cable.Id, $"{c.Plan.Bought:0.##}|{c.Plan.Used:0.##}|{c.Plan.Remainder:0.##}|{c.Plan.Unplaced.Count}")),
            PlanObjects = s.PlanObjects.Values.OrderBy(o => o.Id).Select(o => Row(o.Id, $"{o.Kind}|{o.Name}|{o.Area:0.####}|{o.Height:0.##}")),
            Equipment = s.Devices.Values.OrderBy(d => d.Id).Select(d => Row(d.Id, $"{s.ModelOf(d)?.Title}|{d.Info.Supply}|{d.Info.Condition}|{d.Info.Work}|{d.Info.ExternalId}|{d.Info.Ip}|{d.Info.RackU}")),
            Ports = s.Lines.Values.OrderBy(l => l.Id).Select(l => Row(l.Id, $"{l.FromPort?.DeviceId}|{l.FromPort?.Number}|{l.ToPort?.DeviceId}|{l.ToPort?.Number}")),
            Archives = Archive.Recorders(s).Select(d => Row(d.Id, $"{Archive.Calculate(s, d).Need:0}")),
            Rules = s.Rules.Values.OrderBy(x => x.Id).Select(x => Row(x.Id, $"{x.Key}|{x.Value}|{x.Source}")),
            Estimates = s.Estimates.Values.OrderBy(v => v.Id).Select(v => (v, e: Estimator.Calculate(s, v))).Select(x => Row(x.v.Id, $"{x.v.Name}|{x.e.Finance.Total}|{x.e.Finance.Cost}|{x.e.Finance.Profit}|{x.e.Rows.Length}|{x.e.Purchase}")),
            Revisions = s.Revisions.Values.OrderBy(x => x.Number).Select(x => Row(x.Id, $"{x.Number}|{x.Final}|{x.Result.Finance.Total}|{x.Result.Finance.Cost}|{x.Result.Rows.Length}|{x.Fingerprint}|{x.ApprovedAt:O}")),
            Decisions = s.Decisions.Values.OrderBy(x => x.Id).Select(x => Row(x.Id, $"{x.Key}|{x.Text}")),
            Facts = s.Facts.Values.OrderBy(f => f.Id).Select(f => Row(f.Id, $"{f.ElementId}|{f.Length}|{f.Serial}|{f.Date:yyyy-MM-dd}")),
        };
        return JsonSerializer.SerializeToNode(all)!.AsObject();
    }

    private static void AssertSame(string version, ProjectState s)
    {
        var now = Describe(s);
        var json = new JsonSerializerOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
        foreach (var (name, was) in Expected(version))
            if (name is not ("Version" or "Format"))
                Assert.Equal($"{name}: {was!.ToJsonString(json)}", $"{name}: {now[name]!.ToJsonString(json)}");
    }

    [Theory, MemberData(nameof(Versions))]
    public void D42_file_of_each_release_keeps_ids_manual_decisions_and_totals(string version)
    {
        string path = Copy(version), copies = Path.Combine(_dir, "копии");
        var before = File.ReadAllBytes(path);
        var (s, warnings) = VisitFile.Load(path);
        Assert.Empty(warnings);
        AssertSame(version, s);
        // Ручные решения названы прямо, чтобы сравнение не оказалось пустым.
        Assert.Contains(s.Segments.Values, x => x.Pinned);
        Assert.Contains(s.Devices.Values, d => d.Name == "Камера у входа" && d.RotationDeg == 35);
        Assert.Contains(s.Lines.Values, l => l.Mode == SlackMode.Combined && l.Percent == 15 && l.EndA == 2.5);
        Assert.Equal(4, s.Slack.Cabinet);
        Assert.Contains(s.Plans.Values, p => p.RotationDeg == 90 && p.Calibration is not null && s.Attachments[p.AttachmentId].Data is { Length: > 0 });
        Assert.Equal(before, File.ReadAllBytes(path)); // открытие файл не меняет

        VisitFile.Save(path, s, copies);
        var again = VisitFile.Load(path);
        Assert.Empty(again.Warnings);
        AssertSame(version, again.State);
        Assert.Equal(VisitFile.Canonical(s), VisitFile.Canonical(again.State));

        // Копия перед обновлением открывается в другой папке и даёт те же данные.
        string upgrade = Path.Combine(copies, s.Id.ToString("D"), "BeforeUpgrade");
        int format = (int)Expected(version)["Format"]!;
        if (format == VisitFile.FormatVersion) { Assert.False(Directory.Exists(upgrade)); return; }
        string copy = Assert.Single(Directory.GetFiles(upgrade)), elsewhere = Path.Combine(_dir, "восстановлено.visit");
        Assert.Contains($" v{format} ", copy);
        Assert.Equal(before, File.ReadAllBytes(copy));
        File.Copy(copy, elsewhere);
        AssertSame(version, VisitFile.Load(elsewhere).State);
    }

    [Theory, InlineData("0.6.0"), InlineData("0.7.0"), InlineData("0.8.0"), InlineData("0.9.0")]
    public void D42_approved_edition_survives_later_changes(string version)
    {
        var s = VisitFile.Load(Copy(version)).State;
        var r = Assert.Single(s.Revisions.Values);
        // После утверждения образец правили: рабочая смета ушла вперёд, редакция осталась.
        var working = Estimator.Calculate(s, s.Estimates[r.VariantId]).Finance.Total;
        Assert.NotEqual(r.Result.Finance.Total, working);
        Assert.NotEqual(r.Fingerprint, VisitFile.Fingerprint(s));
        s = EstimateEditor.SetEdit(s, r.VariantId, r.Result.Rows[0].Key, e => e with { Price = 1 });
        string path = Path.Combine(_dir, "правка.visit");
        VisitFile.Save(path, s);
        var saved = Assert.Single(VisitFile.Load(path).State.Revisions.Values);
        Assert.Equal(JsonSerializer.Serialize(r), JsonSerializer.Serialize(saved));
    }

    /// <summary>Меняет описание файла, не трогая базу.</summary>
    private static void EditManifest(string path, Action<JsonObject> edit)
    {
        using var zip = ZipFile.Open(path, ZipArchiveMode.Update);
        var entry = zip.GetEntry("manifest.json")!;
        JsonObject m;
        using (var r = entry.Open()) m = JsonNode.Parse(r)!.AsObject();
        edit(m);
        entry.Delete();
        using var w = new StreamWriter(zip.CreateEntry("manifest.json").Open());
        w.Write(m.ToJsonString());
    }

    [Fact]
    public void D42_changed_rules_of_calculation_are_reported_before_and_after()
    {
        string path = Copy("0.9.0");
        VisitFile.Save(path, VisitFile.Load(path).State);
        Assert.Empty(VisitFile.Load(path).Warnings);

        // Файл как будто посчитан по другим правилам, но с теми же итогами: сообщать не о чем.
        EditManifest(path, m => m["Totals"]!["Calculation"] = 0);
        Assert.Empty(VisitFile.Load(path).Warnings);

        EditManifest(path, m => { m["Totals"]!["Total"] = 200.5; m["Totals"]!["Estimates"]![0]!["Total"] = 1000000; });
        var bytes = File.ReadAllBytes(path);
        var (s, warnings) = VisitFile.Load(path);
        string text = Assert.Single(warnings).Replace('\u00a0', ' ').Replace('\u202f', ' ');
        Assert.Contains("Кабель с запасом: было 200,50 м → стало 237,19 м", text);
        var first = s.Estimates.Values.MinBy(v => v.Order)!;
        Assert.Contains($"Смета «{first.Name}»: было 1 000 000,00 ₸ → стало ", text);
        Assert.DoesNotContain("Лотки", text);
        Assert.Equal(bytes, File.ReadAllBytes(path));

        // Сохранение принимает новые итоги, и больше сообщение не появляется.
        VisitFile.Save(path, s);
        Assert.Empty(VisitFile.Load(path).Warnings);
    }

    [Fact]
    public void D42_project_that_cannot_be_calculated_is_still_saved()
    {
        var s = VisitFile.Load(Copy("0.9.0")).State;
        s = s with { CableTypes = s.CableTypes.Clear() };
        Assert.Null(SavedTotals.Of(s));
    }

    [Theory, InlineData("0.2.0"), InlineData("0.6.0")]
    public void D42_interrupted_upgrade_leaves_the_old_file(string version)
    {
        string path = Copy(version), copies = Path.Combine(_dir, "копии");
        var before = File.ReadAllBytes(path);
        var s = VisitFile.Load(path).State;

        // Отказ до замены: файл изменён другим окном.
        Assert.Throws<VisitFileConflictException>(() => VisitFile.Save(path, s, copies, new string('0', 64)));
        Assert.Equal(before, File.ReadAllBytes(path));
        // Копию перед обновлением создать нельзя.
        string busy = Path.Combine(_dir, "занято");
        File.WriteAllText(busy, "");
        Assert.Throws<VisitFileException>(() => VisitFile.Save(path, s, busy));
        Assert.Equal(before, File.ReadAllBytes(path));
        // Рядом с файлом нельзя создать временный: имя вместе с добавкой длиннее допустимого.
        string tight = Path.Combine(_dir, new string('a', 240) + ".visit");
        File.Copy(path, tight);
        Assert.Throws<VisitFileException>(() => VisitFile.Save(tight, s, copies));
        Assert.Equal(before, File.ReadAllBytes(tight));

        // Обрыв посреди записи: рядом остался неполный временный файл.
        string torn = Path.Combine(_dir, $".{Path.GetFileName(path)}.{Guid.NewGuid():N}.tmp");
        File.WriteAllBytes(torn, before[..(before.Length / 2)]);
        File.SetLastWriteTimeUtc(torn, DateTime.UtcNow.AddHours(-2));
        AssertSame(version, VisitFile.Load(path).State);
        VisitFile.Save(path, s, copies);
        Assert.False(File.Exists(torn));
        AssertSame(version, VisitFile.Load(path).State);
    }

    [Fact]
    public async Task D42_killed_process_leaves_either_old_or_new_whole_file()
    {
        string tool = Path.Combine(AppContext.BaseDirectory, "visit-tool.dll");
        Assert.True(File.Exists(tool));
        string source = Path.Combine(Data, "0.6.0.visit");
        var before = File.ReadAllBytes(source);
        int killed = 0;
        for (int i = 0; i < 8; i++)
        {
            string dir = Directory.CreateDirectory(Path.Combine(_dir, $"обрыв {i}")).FullName, path = Path.Combine(dir, "проект.visit");
            File.Copy(source, path);
            using var p = Process.Start(new ProcessStartInfo("dotnet") { ArgumentList = { tool, "resave", path, Path.Combine(dir, "копии") }, RedirectStandardError = true })!;
            // Обрыв приходится на разные места: от запуска до замены файла.
            if (await Task.WhenAny(p.WaitForExitAsync(), Task.Delay(150 + 100 * i)) is var first && !p.HasExited) { p.Kill(); killed++; }
            await p.WaitForExitAsync();
            var after = File.ReadAllBytes(path);
            if (!after.SequenceEqual(before))
                Assert.Equal(before, File.ReadAllBytes(Assert.Single(Directory.GetFiles(Path.Combine(dir, "копии"), "* v5 *", SearchOption.AllDirectories))));
            AssertSame("0.6.0", VisitFile.Load(path).State);
        }
        Assert.True(killed > 0);
    }

    [Fact]
    public void D42_newer_file_is_refused_and_not_overwritten()
    {
        string path = Copy("0.9.0");
        var s = VisitFile.Load(path).State;
        EditManifest(path, m => m["FormatVersion"] = VisitFile.FormatVersion + 1);
        var bytes = File.ReadAllBytes(path);
        Assert.Contains("более новой версии", Assert.Throws<VisitFileException>(() => VisitFile.Load(path)).Message);
        Assert.Contains("более новой версии", Assert.Throws<VisitFileException>(() => VisitFile.Save(path, s)).Message);
        Assert.Equal(bytes, File.ReadAllBytes(path));
    }

    [Fact]
    public void D42_client_base_copy_of_0_7_0_is_restored()
    {
        // Формат .visitcrm с версии 0.7.0 не менялся: файл в выпусках 0.7.0–0.9.0 один и тот же.
        var store = CrmStore.Restore(Path.Combine(Data, "0.7.0.visitcrm"), Path.Combine(_dir, "база"));
        var s = store.State;
        var day = new DateOnly(2026, 12, 22);
        var seven = s.Contracts.Values.Single(c => c.Number == "7");
        Assert.Equal(300_000m, CrmFinance.Balance(s, seven, day).Remainder);
        Assert.Equal((600_000m, 400_000m), (s.Contracts.Values.Single(c => c.Number == "8-А").Total, s.Contracts.Values.Single(c => c.Number == "8-Б").Total));
        Assert.Equal(2, s.Sites.Values.Count(x => x.Name is "Объект А" or "Объект Б"));
    }
}
