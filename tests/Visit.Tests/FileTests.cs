using System.IO.Compression;
using Visit.Core;
using Visit.Infrastructure;
using Visit.Tool;

namespace Visit.Tests;

public sealed class FileTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("visit-test-").FullName;
    private string Path1 => Path.Combine(_dir, "Проект.visit");
    public void Dispose() => Directory.Delete(_dir, true);

    [Fact]
    public void Round_trip_keeps_everything_even_after_moving_the_file()
    {
        var s = Samples.Scenario15(RouteTests.Pdf);
        s = PlanGeometry.Rotate(s, s.Plans.Keys.Single(), 90);
        VisitFile.Save(Path1, s);
        var moved = Path.Combine(Directory.CreateDirectory(Path.Combine(_dir, "другой")).FullName, "x.visit");
        File.Move(Path1, moved);
        var (r, warnings) = VisitFile.Load(moved);
        Assert.Empty(warnings);
        Assert.Equal(VisitFile.Canonical(s), VisitFile.Canonical(r));
        Assert.Equal(RouteTests.Pdf, r.Attachments.Values.Single().Data);
        Assert.Equal(85, Calculator.Calculate(r).Total, 6);
        Assert.Single(Directory.GetFiles(_dir, "*", SearchOption.AllDirectories));
    }

    [Fact]
    public void Interrupted_write_leaves_previous_version_intact()
    {
        VisitFile.Save(Path1, Samples.Scenario15(RouteTests.Pdf));
        // Остаток записи, прерванной отключением питания.
        File.WriteAllBytes(Path.Combine(_dir, ".Проект.visit.abc.tmp"), File.ReadAllBytes(Path1)[..500]);
        Assert.Equal(85, Calculator.Calculate(VisitFile.Load(Path1).State).Total, 6);
        // Состояние, которое нельзя записать: линия ссылается на отсутствующий тип кабеля.
        var good = File.ReadAllBytes(Path1);
        var bad = Samples.Scenario2(RouteTests.Pdf) with { CableTypes = System.Collections.Immutable.ImmutableDictionary<Guid, CableType>.Empty };
        Assert.ThrowsAny<Exception>(() => VisitFile.Save(Path1, bad));
        Assert.Equal(good, File.ReadAllBytes(Path1));
    }

    [Fact]
    public void Backups_are_restorable()
    {
        var backups = Path.Combine(_dir, "backup");
        var s = Samples.Scenario15(RouteTests.Pdf);
        VisitFile.Save(Path1, s, backups);
        VisitFile.Save(Path1, s with { Name = "Новое имя" }, backups);
        var copy = Assert.Single(Directory.GetFiles(backups, "*.visit", SearchOption.AllDirectories));
        Assert.Equal("Проверка 15", VisitFile.Load(copy).State.Name);
    }

    [Fact]
    public void Failed_backup_does_not_block_saving()
    {
        var s = Samples.Scenario15(RouteTests.Pdf);
        VisitFile.Save(Path1, s);
        var notFolder = Path.Combine(_dir, "file");
        File.WriteAllText(notFolder, "");
        Assert.Contains("Резервная копия", VisitFile.Save(Path1, s with { Name = "Новое имя" }, notFolder));
        Assert.Equal("Новое имя", VisitFile.Load(Path1).State.Name);
    }

    [Fact]
    public void Damaged_attachment_is_reported_but_project_opens()
    {
        VisitFile.Save(Path1, Samples.Scenario15(RouteTests.Pdf));
        using (var zip = ZipFile.Open(Path1, ZipArchiveMode.Update))
        {
            var name = zip.Entries.Single(e => e.FullName.StartsWith("attachments/")).FullName;
            zip.GetEntry(name)!.Delete();
            using var w = zip.CreateEntry(name).Open();
            w.Write([1, 2, 3]);
        }
        var (s, warnings) = VisitFile.Load(Path1);
        Assert.Contains("plan.pdf", Assert.Single(warnings));
        Assert.Equal(85, Calculator.Calculate(s).Total, 6);
    }

    [Fact]
    public void Broken_and_newer_files_are_refused_with_explanation()
    {
        File.WriteAllText(Path1, "не архив");
        Assert.Contains("повреждён", Assert.Throws<VisitFileException>(() => VisitFile.Load(Path1)).Message);
        File.Delete(Path1);
        using (var zip = ZipFile.Open(Path1, ZipArchiveMode.Create))
        using (var w = new StreamWriter(zip.CreateEntry("manifest.json").Open()))
            w.Write("""{"Format":"VISIT Project","FormatVersion":99,"DatabaseSha256":""}""");
        Assert.Contains("более новой", Assert.Throws<VisitFileException>(() => VisitFile.Load(Path1)).Message);
    }

    [Fact]
    public void Recovery_finds_copy_of_dead_process_and_clears_it()
    {
        var dir = Path.Combine(_dir, "autosave");
        new RecoveryStore(dir).Write(Samples.Scenario15(RouteTests.Pdf), @"C:\Объекты\a.visit");
        var next = new RecoveryStore(dir);
        var found = Assert.Single(next.FindAbandoned());
        Assert.Equal(@"C:\Объекты\a.visit", found.OriginalPath);
        Assert.Equal(85, Calculator.Calculate(VisitFile.Load(found.AutosavePath).State).Total, 6);
        next.Discard(found.AutosavePath);
        Assert.Empty(Directory.GetFiles(dir));
    }

    [Fact]
    public void Pdf_pages_render()
    {
        using var pdf = new PdfDocument(RouteTests.Pdf);
        Assert.Equal(2, pdf.PageCount);
        var (w, _) = pdf.PageSize(1);
        Assert.Equal(420 / 25.4 * 72, w, 0.01);
        var img = pdf.Render(1, 1, 600);
        Assert.Equal(600, img.Width);
        Assert.Contains(img.Bgra, b => b < 128);
        Assert.Equal(255, img.Bgra[0]);
        Assert.Throws<VisitFileException>(() => new PdfDocument([1, 2, 3]));
    }
}
