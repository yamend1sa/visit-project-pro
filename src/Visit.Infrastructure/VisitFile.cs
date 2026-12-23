using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Visit.Core;

namespace Visit.Infrastructure;

/// <summary>Ошибка чтения или записи проекта с пояснением для пользователя.</summary>
public sealed class VisitFileException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>Файл на диске изменён другой программой после открытия.</summary>
public sealed class VisitFileConflictException(string message) : Exception(message);

public sealed record LoadedProject(ProjectState State, IReadOnlyList<string> Warnings);

/// <summary>
/// Файл .visit — ZIP: manifest.json (версия формата и контрольные суммы), project.db (снимок SQLite), attachments/ (исходные планы).
/// </summary>
public static class VisitFile
{
    public const int FormatVersion = 6;
    private const string DbEntry = "project.db", ManifestEntry = "manifest.json", AttachmentFolder = "attachments/";

    // Итоги необязательны: их нет в файлах версий 0.2–0.9, а прежние версии программы незнакомое поле пропускают.
    private sealed record Manifest(string Format, int FormatVersion, string DatabaseSha256, SavedTotals? Totals = null);

    public static string Hash(byte[] data) => Convert.ToHexStringLower(SHA256.HashData(data));

    /// <summary>
    /// Пишет временный файл рядом с целевым, открывает его заново, сверяет содержимое и лишь затем заменяет прежнюю версию.
    /// Прежняя версия копируется в backupDir, если он задан. Сбой копирования не мешает сохранить проект.
    /// </summary>
    /// <param name="expectedStamp">Отпечаток файла при открытии; если файл с тех пор изменился, он не заменяется.</param>
    /// <returns>Предупреждение о резервной копии либо null.</returns>
    public static string? Save(string path, ProjectState state, string? backupDir = null, string? expectedStamp = null)
    {
        path = Path.GetFullPath(path);
        int existing = ExistingFormat(path);
        if (existing > FormatVersion)
            throw new VisitFileException($"«{Path.GetFileName(path)}» создан в более новой версии VISIT Project Pro и не будет перезаписан. Выберите другое имя.");
        string temp = Path.Combine(Path.GetDirectoryName(path)!, $".{Path.GetFileName(path)}.{Guid.NewGuid():N}.tmp");
        try
        {
            WriteContainer(temp, state);
            if (Canonical(Load(temp).State) != Canonical(state)) throw new VisitFileException("Записанный файл не совпал с проектом. Прежняя версия сохранена.");
            // Проверка непосредственно перед заменой, после долгой записи временного файла.
            if (expectedStamp is not null && File.Exists(path) && Stamp(path) != expectedStamp)
                throw new VisitFileConflictException($"Файл «{Path.GetFileName(path)}» изменён в другом окне или на другом компьютере после открытия. Он не перезаписан.");
            // Р03: копия перед обновлением формата хранится отдельно и не вытесняется обычными. Без неё файл не обновляется.
            if (backupDir is not null && existing is > 0 and < FormatVersion) CopyBeforeMigration(path, state.Id, backupDir, existing);
            string? warning = null;
            if (backupDir is not null && File.Exists(path))
            {
                try { Backup(path, state.Id, backupDir); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { warning = $"Резервная копия прежней версии не создана: {e.Message}"; }
            }
            File.Move(temp, path, overwrite: true);
            DeleteAbandonedTemps(path);
            return warning;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new VisitFileException($"Не удалось сохранить проект: {e.Message}", e);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }

    public static LoadedProject Load(string path) => Load(path, null);

    /// <param name="later">Если задан, вложения не читаются сразу: их читает и проверяет он.</param>
    internal static LoadedProject Load(string path, AttachmentReader? later)
    {
        string dbFile = Path.Combine(Path.GetTempPath(), $"visit-{Guid.NewGuid():N}.db");
        try
        {
            using var own = later is null ? ZipFile.OpenRead(path) : null;
            var zip = later?.Zip ?? own!;
            var manifest = JsonSerializer.Deserialize<Manifest>(Bytes(zip, ManifestEntry) ?? throw Broken("нет описания файла"));
            if (manifest is not { Format: "VISIT Project" }) throw Broken("неизвестный формат");
            if (manifest.FormatVersion > FormatVersion) throw new VisitFileException("Проект создан в более новой версии VISIT Project Pro. Обновите программу.");
            var db = Bytes(zip, DbEntry) ?? throw Broken("нет базы проекта");
            if (Hash(db) != manifest.DatabaseSha256) throw Broken("контрольная сумма базы не совпала");
            File.WriteAllBytes(dbFile, db);
            var state = ProjectDatabase.Read(dbFile);
            if (RouteEditor.CheckIntegrity(state) is { Count: > 0 } errors) throw Broken(errors[0]);

            var warnings = new List<string>();
            foreach (var a in state.Attachments.Values)
            {
                var file = later?.Later(a) ?? a with { Data = Read(zip, a) };
                if (later is not null || file.Data is not null) state = state with { Attachments = state.Attachments.SetItem(a.Id, file) };
                else warnings.Add(BrokenPlan(a));
            }
            if (SavedTotals.Changes(manifest.Totals, state) is { } changes) warnings.Add(changes);
            return new(state, warnings);
        }
        catch (Exception e) when (e is InvalidDataException or JsonException or Microsoft.Data.Sqlite.SqliteException or FormatException or ArgumentException or InvalidOperationException)
        {
            throw Broken(e.Message, e);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new VisitFileException($"Не удалось открыть проект: {e.Message}", e);
        }
        finally
        {
            if (File.Exists(dbFile)) File.Delete(dbFile);
        }
    }

    /// <summary>Содержимое вложения; null, если оно повреждено или отсутствует.</summary>
    internal static byte[]? Read(ZipArchive zip, Attachment a)
    {
        try { return Bytes(zip, AttachmentFolder + a.Id.ToString("D")) is { } data && data.LongLength == a.Size && Hash(data) == a.Sha256 ? data : null; }
        catch (InvalidDataException) { return null; }
    }

    internal static string BrokenPlan(Attachment a) => $"План «{a.FileName}» повреждён или отсутствует. Трассы и расчёты доступны, подложку нужно загрузить заново.";

    /// <summary>Отпечаток содержимого файла для обнаружения чужой записи.</summary>
    public static string Stamp(string path)
    {
        using var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return Convert.ToHexStringLower(SHA256.HashData(f));
    }

    /// <summary>Версия формата файла на диске; 0, если файла нет или это не проект.</summary>
    private static int ExistingFormat(string path)
    {
        if (!File.Exists(path)) return 0;
        Manifest? m = null;
        try
        {
            using var zip = ZipFile.OpenRead(path);
            if (Bytes(zip, ManifestEntry) is { } data) m = JsonSerializer.Deserialize<Manifest>(data);
        }
        // Нечитаемый файл — не проект новой версии; замену подтвердил пользователь, копия уйдёт в резерв.
        catch (Exception e) when (e is InvalidDataException or JsonException or IOException or UnauthorizedAccessException) { }
        return m is { Format: "VISIT Project" } ? m.FormatVersion : 0;
    }

    /// <summary>Однозначное текстовое представление состояния для сравнения двух версий.</summary>
    public static string Canonical(ProjectState s) => JsonSerializer.Serialize((object[])
    [
        s.Id, s.Name, s.Slack,
        s.Buildings.OrderBy(p => p.Key), s.Floors.OrderBy(p => p.Key), s.Attachments.OrderBy(p => p.Key), s.Plans.OrderBy(p => p.Key),
        s.Devices.OrderBy(p => p.Key), s.Nodes.OrderBy(p => p.Key), s.Segments.OrderBy(p => p.Key), s.CableTypes.OrderBy(p => p.Key),
        s.Lines.OrderBy(p => p.Key), s.PlanObjects.OrderBy(p => p.Key), s.TrayTypes.OrderBy(p => p.Key), s.Norms.OrderBy(p => p.Key),
        s.Adjustments.OrderBy(p => p.Key), s.Stock.OrderBy(p => p.Key), s.Costs,
        s.Models.OrderBy(p => p.Key), s.Links.OrderBy(p => p.Key), s.Networks.OrderBy(p => p.Key), s.Streams.OrderBy(p => p.Key), s.Storages.OrderBy(p => p.Key), s.Rules.OrderBy(p => p.Key), s.Profile,
        s.Estimates.OrderBy(p => p.Key), s.Revisions.OrderBy(p => p.Key), s.Marks.OrderBy(p => p.Key), s.Supplies.OrderBy(p => p.Key), s.Decisions.OrderBy(p => p.Key), s.Releases.OrderBy(p => p.Key), (object?)s.Proposal ?? "",
        // Раздел добавляется только при наличии записей: отпечатки редакций прежних версий остаются действительными.
        .. s.Facts.IsEmpty ? [] : new object[] { s.Facts.OrderBy(p => p.Key) },
    ], CanonicalOptions);

    /// <summary>Отпечаток исходных данных проекта для утверждённых редакций и выпусков. Сами редакции, выпуски, решения и факты монтажа в него не входят.</summary>
    public static string Fingerprint(ProjectState s) => Hash(System.Text.Encoding.UTF8.GetBytes(Canonical(s with
    {
        Revisions = s.Revisions.Clear(), Releases = s.Releases.Clear(), Decisions = s.Decisions.Clear(), Facts = s.Facts.Clear(),
    })));

    private static readonly JsonSerializerOptions CanonicalOptions = new() { Converters = { new ZeroSignConverter() } };

    /// <summary>SQLite хранит −0 как 0, поэтому знак нуля при сравнении не учитывается.</summary>
    private sealed class ZeroSignConverter : JsonConverter<double>
    {
        public override double Read(ref Utf8JsonReader r, Type t, JsonSerializerOptions o) => r.GetDouble();
        public override void Write(Utf8JsonWriter w, double v, JsonSerializerOptions o) => w.WriteNumberValue(v == 0 ? 0 : v);
    }

    private static void WriteContainer(string path, ProjectState state)
    {
        string dbFile = Path.Combine(Path.GetTempPath(), $"visit-{Guid.NewGuid():N}.db");
        try
        {
            ProjectDatabase.Write(dbFile, state);
            var db = File.ReadAllBytes(dbFile);
            using var file = new FileStream(path, FileMode.CreateNew);
            using (var zip = new ZipArchive(file, ZipArchiveMode.Create, leaveOpen: true))
            {
                Add(zip, ManifestEntry, JsonSerializer.SerializeToUtf8Bytes(new Manifest("VISIT Project", FormatVersion, Hash(db), SavedTotals.Of(state))), CompressionLevel.Optimal);
                Add(zip, DbEntry, db, CompressionLevel.Optimal);
                foreach (var a in state.Attachments.Values)
                    if (a.Data is { } data) Add(zip, AttachmentFolder + a.Id.ToString("D"), data, CompressionLevel.Fastest);
            }
            file.Flush(flushToDisk: true);
        }
        finally
        {
            if (File.Exists(dbFile)) File.Delete(dbFile);
        }
    }

    // Р03: 10 последних автоматических копий на проект.
    private const int BackupsPerProject = 10;

    /// <summary>Убирает временные файлы этого проекта, оставшиеся после обрыва записи. Свежие могут принадлежать другому окну.</summary>
    private static void DeleteAbandonedTemps(string path)
    {
        try
        {
            string prefix = $".{Path.GetFileName(path)}.";
            foreach (var f in new DirectoryInfo(Path.GetDirectoryName(path)!).EnumerateFiles("*.tmp"))
                if (f.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && Guid.TryParseExact(f.Name[prefix.Length..^4], "N", out _)
                    && f.LastWriteTimeUtc < DateTime.UtcNow.AddHours(-1)) f.Delete();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // Проект уже сохранён, уборка повторится в следующий раз.
    }

    private static void CopyBeforeMigration(string path, Guid projectId, string backupDir, int format)
    {
        string dir = Path.Combine(backupDir, projectId.ToString("D"), "BeforeUpgrade");
        Directory.CreateDirectory(dir);
        string copy = Path.Combine(dir, $"{DateTime.Now.ToString("yyyy-MM-dd HH-mm-ss-fff", CultureInfo.InvariantCulture)} v{format} {Path.GetFileName(path)}");
        File.Copy(path, copy);
        if (Stamp(copy) != Stamp(path)) throw new IOException("копия перед обновлением формата не совпала с исходным файлом.");
    }

    private static void Backup(string path, Guid projectId, string backupDir)
    {
        string dir = Path.Combine(backupDir, projectId.ToString("D"));
        Directory.CreateDirectory(dir);
        string stamp = DateTime.Now.ToString("yyyy-MM-dd HH-mm-ss-fff", CultureInfo.InvariantCulture);
        File.Copy(path, Path.Combine(dir, $"{stamp} {Path.GetFileName(path)}"), overwrite: true);
        foreach (var old in Directory.GetFiles(dir, "*.visit").OrderDescending().Skip(BackupsPerProject)) File.Delete(old);
    }

    private static void Add(ZipArchive zip, string name, byte[] data, CompressionLevel level)
    {
        using var s = zip.CreateEntry(name, level).Open();
        s.Write(data);
    }

    private static byte[]? Bytes(ZipArchive zip, string name)
    {
        if (zip.GetEntry(name) is not { } entry) return null;
        using var s = entry.Open();
        using var m = new MemoryStream();
        s.CopyTo(m);
        return m.ToArray();
    }

    internal static VisitFileException Broken(string reason, Exception? inner = null) =>
        new($"Файл проекта повреждён: {reason}. Откройте резервную копию.", inner);
}
