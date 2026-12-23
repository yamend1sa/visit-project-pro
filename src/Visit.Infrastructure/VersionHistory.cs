using System.Globalization;
using System.Text.Json;
using Visit.Core;

namespace Visit.Infrastructure;

/// <summary>Сохранённая прежняя версия проекта.</summary>
/// <param name="Format">Версия формата, если копия сделана перед его обновлением.</param>
public sealed record ProjectVersion(string Path, DateTime SavedAt, long Size, int? Format)
{
    public string FileName => System.IO.Path.GetFileName(Path);
}

/// <summary>Показатель двух версий проекта.</summary>
public sealed record VersionFigure(string Name, double Then, double Now)
{
    public double Change => Now - Then;
}

/// <summary>Отличия текущего состояния от прежней версии.</summary>
/// <param name="Changed">Устройства, у которых изменилось место, модель, имя или другие данные.</param>
public sealed record VersionDifference(IReadOnlyList<VersionFigure> Figures, IReadOnlyList<string> Added, IReadOnlyList<string> Removed, IReadOnlyList<string> Changed);

/// <summary>История версий проекта: автоматические копии, которые программа делает перед каждой записью файла.</summary>
public static class VersionHistory
{
    private const string Stamp = "yyyy-MM-dd HH-mm-ss-fff";

    /// <summary>Копии проекта, новые первыми. Чужие файлы в папке тоже видны: дата берётся у файла.</summary>
    public static IReadOnlyList<ProjectVersion> List(string backups, Guid project)
    {
        string own = Path.Combine(backups, project.ToString("D")), upgrade = Path.Combine(own, "BeforeUpgrade");
        var found = new List<ProjectVersion>();
        foreach (var dir in new[] { own, upgrade })
        {
            if (!Directory.Exists(dir)) continue;
            foreach (var f in new DirectoryInfo(dir).EnumerateFiles("*.visit"))
            {
                var at = f.Name.Length > Stamp.Length && DateTime.TryParseExact(f.Name[..Stamp.Length], Stamp, CultureInfo.InvariantCulture, DateTimeStyles.None, out var t) ? t : f.LastWriteTime;
                int? format = dir == upgrade && f.Name[Stamp.Length..].Split(' ', 3) is ["", ['v', .. var v], _] && int.TryParse(v, out int n) ? n : null;
                found.Add(new(f.FullName, at, f.Length, format));
            }
        }
        return [.. found.OrderByDescending(v => v.SavedAt)];
    }

    /// <summary>Данные версии без содержимого планов.</summary>
    /// <exception cref="VisitFileException">Копия не прочитана.</exception>
    public static ProjectState Read(string path)
    {
        try
        {
            using var files = new AttachmentReader(path);
            return VisitFile.Load(path, files).State;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw new VisitFileException($"Не удалось открыть проект: {e.Message}", e); }
        catch (InvalidDataException e) { throw VisitFile.Broken(e.Message, e); }
    }

    public static VersionDifference Compare(ProjectState then, ProjectState now)
    {
        var (a, b) = (SavedTotals.Of(then), SavedTotals.Of(now));
        static int Cameras(ProjectState s) => s.Devices.Values.Count(d => d.Type == DeviceType.Camera);
        List<VersionFigure> figures =
        [
            new("Этажи", then.Floors.Count, now.Floors.Count),
            new("Устройства", then.Devices.Count, now.Devices.Count),
            new("Камеры", Cameras(then), Cameras(now)),
            new("Линии", then.Lines.Count, now.Lines.Count),
        ];
        // Проект, который нельзя рассчитать, сравнивается только по составу.
        if (a is not null && b is not null)
        {
            figures.AddRange([new("Кабель без запаса, м", a.Net, b.Net), new("Кабель с запасом, м", a.Total, b.Total), new("Лотки, м", a.Trays, b.Trays)]);
            foreach (var id in a.Estimates.Concat(b.Estimates).Select(e => e.Id).Distinct())
            {
                var (was, become) = (a.Estimates.FirstOrDefault(e => e.Id == id), b.Estimates.FirstOrDefault(e => e.Id == id));
                figures.Add(new($"Смета «{(become ?? was)!.Name}», ₸", (double)(was?.Total ?? 0), (double)(become?.Total ?? 0)));
            }
        }
        // Списки внутри записей сравниваются по содержанию, а не по ссылке.
        static string Json(Device d) => JsonSerializer.Serialize(d);
        static IReadOnlyList<string> Names(IEnumerable<Device> d) => [.. d.OrderBy(x => x.Type).ThenBy(x => x.Number).Select(x => x.Name)];
        return new(figures,
            Names(now.Devices.Values.Where(d => !then.Devices.ContainsKey(d.Id))),
            Names(then.Devices.Values.Where(d => !now.Devices.ContainsKey(d.Id))),
            Names(now.Devices.Values.Where(d => then.Devices.TryGetValue(d.Id, out var old) && Json(old) != Json(d))));
    }
}
