using System.Collections.Immutable;
using System.Globalization;
using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Data.Sqlite;
using Visit.Core;

namespace Visit.Infrastructure;

/// <param name="Changes">Сколько записей добавлено, изменено и удалено.</param>
public sealed record CrmJournalRow(DateTimeOffset At, string Title, int Changes);

/// <summary>
/// Локальная база CRM: crm.db и папка files с фото и документами. Проект от неё не зависит:
/// если база не открывается, проектирование продолжается без неё.
/// </summary>
public sealed class CrmStore(string directory)
{
    public const int SchemaVersion = 2;
    private const long MaxFile = 200_000_000;
    private const int KeepBackups = 10;

    // Элемент i переводит базу с версии i на i + 1. Изданные шаги не редактируются.
    private static readonly string[] Migrations =
    [
        "CREATE TABLE entity(kind TEXT NOT NULL, id TEXT NOT NULL, json TEXT NOT NULL, PRIMARY KEY(kind, id)); CREATE TABLE meta(key TEXT PRIMARY KEY, value TEXT NOT NULL);",
        // Версия 2: журнал изменений.
        "CREATE TABLE journal(id INTEGER PRIMARY KEY AUTOINCREMENT, at TEXT NOT NULL, title TEXT NOT NULL, changes INTEGER NOT NULL);",
    ];

    private static readonly JsonSerializerOptions Json = new() { Converters = { new JsonStringEnumConverter() }, IgnoreReadOnlyProperties = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public string Directory { get; } = directory;
    private string DbPath => Path.Combine(Directory, "crm.db");
    private string FilesPath => Path.Combine(Directory, "files");
    public string BackupsPath => Path.Combine(Directory, "backups");
    public string FilePath(Guid id) => Path.Combine(FilesPath, id.ToString("N"));

    public CrmState State { get; private set; } = CrmState.Empty;
    private long _revision;

    /// <summary>Открывает базу, при необходимости создаёт её или обновляет, предварительно сохранив копию.</summary>
    /// <returns>Замечания, например о пропавших вложениях.</returns>
    /// <exception cref="VisitFileException">База повреждена, занята или создана более новой программой. Файл не изменяется.</exception>
    public IReadOnlyList<string> Open() => Guard(() =>
    {
        System.IO.Directory.CreateDirectory(FilesPath);
        using var db = Connect(DbPath, true);
        long version = (long)Scalar(db, "PRAGMA user_version")!;
        if (version > SchemaVersion) throw new VisitFileException($"База CRM создана более новой версией программы (версия {version}, поддерживается до {SchemaVersion}). Она оставлена без изменений: обновите программу.");
        if (version is > 0 and < SchemaVersion)
        {
            System.IO.Directory.CreateDirectory(BackupsPath);
            CopyDatabase(db, Path.Combine(BackupsPath, $"crm до обновления с версии {version}, {DateTime.Now:yyyy-MM-dd HHmmss}.db"));
        }
        Migrate(db, version);
        (State, _revision) = Read(db);
        var problems = new List<string>(CrmEditor.Check(State));
        problems.AddRange(State.Files.Values.Where(f => !File.Exists(FilePath(f.Id))).Select(f => $"Не найден файл «{f.FileName}» объекта «{State.SiteTitle(f.SiteId)}»."));
        return (IReadOnlyList<string>)problems;
    });

    /// <summary>Выполняет правку одной записью в базу. Пока база изменена другим окном, правка отклоняется, а данные перечитываются.</summary>
    /// <exception cref="DomainException">Правка недопустима.</exception>
    public void Apply(string title, Func<CrmState, CrmState> change)
    {
        var before = State;
        var after = change(before);
        if (ReferenceEquals(before, after)) return;
        if (CrmEditor.Check(after) is { Count: > 0 } broken) throw new DomainException($"Изменение нарушает связи данных: {broken[0]}.");
        var old = before.All().ToDictionary(e => e.Id);
        var now = after.All().ToDictionary(e => e.Id);
        var put = now.Values.Where(e => !old.TryGetValue(e.Id, out var o) || !Serialize(o).Equals(Serialize(e), StringComparison.Ordinal)).ToList();
        var gone = old.Values.Where(e => !now.ContainsKey(e.Id)).ToList();
        if (put.Count + gone.Count == 0) { State = after; return; }
        Guard(() =>
        {
            using var db = Connect(DbPath, false);
            using var tx = db.BeginTransaction();
            long current = Revision(db, tx);
            if (current != _revision)
            {
                tx.Rollback();
                (State, _revision) = Read(db);
                throw new VisitFileException("База CRM изменена в другом окне программы. Данные обновлены: проверьте их и повторите действие.");
            }
            foreach (var e in put) Exec(db, tx, "INSERT INTO entity VALUES($0,$1,$2) ON CONFLICT(kind,id) DO UPDATE SET json=excluded.json", e.GetType().Name, e.Id.ToString("D"), Serialize(e));
            foreach (var e in gone) Exec(db, tx, "DELETE FROM entity WHERE kind=$0 AND id=$1", e.GetType().Name, e.Id.ToString("D"));
            Exec(db, tx, "INSERT INTO journal(at,title,changes) VALUES($0,$1,$2)", DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture), title, put.Count + gone.Count);
            Exec(db, tx, "UPDATE meta SET value=$0 WHERE key='revision'", (current + 1).ToString(CultureInfo.InvariantCulture));
            tx.Commit();
            _revision = current + 1;
            State = after;
            return 0;
        });
        // Содержимое удалённых вложений убирается только после записи базы.
        foreach (var f in gone.OfType<SiteFile>()) try { File.Delete(FilePath(f.Id)); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    public IReadOnlyList<CrmJournalRow> Journal(int last) => Guard(() =>
    {
        using var db = Connect(DbPath, false);
        return Rows(db, $"SELECT at,title,changes FROM journal ORDER BY id DESC LIMIT {last}", r => new CrmJournalRow(DateTimeOffset.Parse(r.GetString(0), CultureInfo.InvariantCulture), r.GetString(1), r.GetInt32(2)));
    });

    // ---------- Вложения ----------

    public SiteFile AddFile(Guid site, string name, byte[] data, string note, DateOnly day)
    {
        if (data.LongLength > MaxFile) throw new DomainException("Файл больше 200 МБ. Уменьшите его.");
        var f = new SiteFile(Guid.NewGuid(), site, name, VisitFile.Hash(data), data.LongLength, day, note);
        Guard(() => { File.WriteAllBytes(FilePath(f.Id), data); return 0; });
        try { Apply($"Добавлен файл «{name}»", s => CrmEditor.Put(s, f)); }
        catch { File.Delete(FilePath(f.Id)); throw; }
        return f;
    }

    public byte[] ReadFile(SiteFile f) => Guard(() =>
    {
        byte[] data = File.ReadAllBytes(FilePath(f.Id));
        return VisitFile.Hash(data) == f.Sha256 ? data : throw new VisitFileException($"Файл «{f.FileName}» повреждён. Восстановите его из резервной копии.");
    });

    // ---------- Резервная копия ----------

    private const string BackupFormat = "VISIT CRM backup";
    public sealed record StoredFile(Guid Id, string Name, string Sha256, long Size);
    /// <param name="Counts">Число записей каждого вида.</param>
    /// <param name="Totals">Суммы договоров, движений, сдач и затрат на момент копии.</param>
    /// <param name="Missing">Вложения, которых не было на диске уже при копировании.</param>
    public sealed record Manifest(string Format, int FormatVersion, int Schema, DateTimeOffset CreatedAt, string DatabaseSha256, SortedDictionary<string, int> Counts, SortedDictionary<string, decimal> Totals, List<StoredFile> Files, List<string> Missing);

    /// <summary>Согласованная копия базы вместе с вложениями в одном файле.</summary>
    public Manifest Backup(string path) => Guard(() =>
    {
        string temp = path + ".tmp", copy = path + ".db.tmp";
        try
        {
            using (var db = Connect(DbPath, false)) CopyDatabase(db, copy);
            // Состав берётся из самой копии: то, что изменится во время записи вложений, в неё уже не попадёт.
            CrmState s;
            using (var db = Connect(copy, false)) s = Read(db).State;
            byte[] database = File.ReadAllBytes(copy);
            var files = new List<StoredFile>();
            var missing = new List<string>();
            var manifest = new Manifest(BackupFormat, 1, SchemaVersion, DateTimeOffset.Now, VisitFile.Hash(database), Counts(s), Totals(s), files, missing);
            using (var zip = ZipFile.Open(temp, ZipArchiveMode.Create))
            {
                void Add(string name, byte[] data) { using var to = zip.CreateEntry(name, CompressionLevel.Fastest).Open(); to.Write(data); }
                Add("crm.db", database);
                foreach (var f in s.Files.Values.OrderBy(f => f.Id))
                {
                    if (!File.Exists(FilePath(f.Id))) { missing.Add($"{f.FileName} ({s.SiteTitle(f.SiteId)})"); continue; }
                    byte[] data = File.ReadAllBytes(FilePath(f.Id));
                    if (VisitFile.Hash(data) != f.Sha256) { missing.Add($"{f.FileName} ({s.SiteTitle(f.SiteId)}): повреждён"); continue; }
                    Add($"files/{f.Id:N}", data);
                    files.Add(new(f.Id, f.FileName, f.Sha256, f.Size));
                }
                Add("manifest.json", JsonSerializer.SerializeToUtf8Bytes(manifest, new JsonSerializerOptions(Json) { WriteIndented = true }));
            }
            File.Move(temp, path, true);
            return manifest;
        }
        finally { File.Delete(temp); File.Delete(copy); }
    });

    /// <summary>Ежедневная копия при первом запуске за день. Хранятся последние десять.</summary>
    /// <returns>Путь новой копии; null — копия за сегодня уже есть или база пуста.</returns>
    public string? DailyBackup(DateOnly day)
    {
        if (State.All().Take(1).Count() == 0) return null;
        string path = Path.Combine(BackupsPath, $"CRM {day:yyyy-MM-dd}.visitcrm");
        if (File.Exists(path)) return null;
        System.IO.Directory.CreateDirectory(BackupsPath);
        Backup(path);
        foreach (var old in System.IO.Directory.GetFiles(BackupsPath, "CRM ????-??-??.visitcrm").OrderDescending(StringComparer.Ordinal).Skip(KeepBackups)) File.Delete(old);
        return path;
    }

    public static Manifest ReadManifest(string path) => Guard(() => { using var zip = ZipFile.OpenRead(path); return ReadManifest(zip); });

    private static Manifest ReadManifest(ZipArchive zip)
    {
        Manifest? m;
        try { m = zip.GetEntry("manifest.json") is { } e ? JsonSerializer.Deserialize<Manifest>(Bytes(e, 50_000_000), Json) : null; }
        catch (JsonException) { m = null; }
        if (m is null || m.Format != BackupFormat) throw new VisitFileException("Это не резервная копия CRM.");
        if (m.FormatVersion > 1 || m.Schema > SchemaVersion) throw new VisitFileException("Резервная копия создана более новой версией программы. Обновите программу.");
        return m;
    }

    /// <summary>
    /// Разворачивает копию в отдельную пустую папку и сверяет хеши, число записей, связи и суммы.
    /// Рабочая база не затрагивается; при любом расхождении созданная папка удаляется.
    /// </summary>
    public static CrmStore Restore(string backup, string target) => Guard(() =>
    {
        if (System.IO.Directory.Exists(target) && System.IO.Directory.EnumerateFileSystemEntries(target).Any()) throw new VisitFileException("Папка для восстановления не пуста. Выберите новую папку.");
        bool created = !System.IO.Directory.Exists(target);
        var store = new CrmStore(target);
        try
        {
            using var zip = ZipFile.OpenRead(backup);
            var m = ReadManifest(zip);
            System.IO.Directory.CreateDirectory(store.FilesPath);
            byte[] Part(string name, long limit) => zip.GetEntry(name) is { } e ? Bytes(e, limit) : throw new VisitFileException($"В копии нет части {name}.");
            byte[] database = Part("crm.db", 2_000_000_000);
            if (VisitFile.Hash(database) != m.DatabaseSha256) throw new VisitFileException("База в резервной копии повреждена.");
            File.WriteAllBytes(store.DbPath, database);
            foreach (var f in m.Files)
            {
                byte[] data = Part($"files/{f.Id:N}", MaxFile);
                if (VisitFile.Hash(data) != f.Sha256) throw new VisitFileException($"Файл «{f.Name}» в резервной копии повреждён.");
                File.WriteAllBytes(store.FilePath(f.Id), data);
            }
            var problems = store.Open().Where(p => !p.StartsWith("Не найден файл", StringComparison.Ordinal)).ToList();
            var (counts, totals) = (Counts(store.State), Totals(store.State));
            problems.AddRange(m.Counts.Where(x => counts.GetValueOrDefault(x.Key) != x.Value).Select(x => $"{x.Key}: записей {counts.GetValueOrDefault(x.Key)} вместо {x.Value}"));
            problems.AddRange(m.Totals.Where(x => totals.GetValueOrDefault(x.Key) != x.Value).Select(x => $"{x.Key}: {totals.GetValueOrDefault(x.Key)} вместо {x.Value}"));
            if (problems.Count > 0) throw new VisitFileException($"Восстановленная база не совпала с копией: {string.Join("; ", problems.Take(5))}.");
            return store;
        }
        catch
        {
            try { if (created) System.IO.Directory.Delete(target, true); else { File.Delete(store.DbPath); if (System.IO.Directory.Exists(store.FilesPath)) System.IO.Directory.Delete(store.FilesPath, true); } }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            throw;
        }
    });

    /// <summary>Ставит проверенную восстановленную базу на место рабочей. Прежняя папка сохраняется рядом.</summary>
    /// <returns>Папка с прежней базой.</returns>
    public static string Replace(string current, string restored) => Guard(() =>
    {
        string kept = $"{current} до восстановления {DateTime.Now:yyyy-MM-dd HHmmss}";
        System.IO.Directory.Move(current, kept);
        try { System.IO.Directory.Move(restored, current); }
        catch { System.IO.Directory.Move(kept, current); throw; }
        // Прежние копии остаются доступны из программы.
        if (System.IO.Directory.Exists(Path.Combine(kept, "backups")) && !System.IO.Directory.Exists(Path.Combine(current, "backups"))) System.IO.Directory.Move(Path.Combine(kept, "backups"), Path.Combine(current, "backups"));
        return kept;
    });

    public static SortedDictionary<string, int> Counts(CrmState s) => new(s.All().GroupBy(e => e.GetType().Name).ToDictionary(g => g.Key, g => g.Count()), StringComparer.Ordinal);
    public static SortedDictionary<string, decimal> Totals(CrmState s) => new(StringComparer.Ordinal)
    {
        ["Договоры"] = s.Contracts.Values.Sum(c => c.Total), ["Поступления за вычетом возвратов"] = s.Movements.Values.Sum(m => m.Signed),
        ["Сдачи"] = s.Acceptances.Values.Sum(a => a.Amount), ["Затраты"] = s.Costs.Values.Sum(c => c.Amount),
    };

    // ---------- SQLite ----------

    private static string Serialize(IEntity e) => JsonSerializer.Serialize(e, e.GetType(), Json);

    private static byte[] Bytes(ZipArchiveEntry e, long limit)
    {
        if (e.Length > limit) throw new VisitFileException($"Часть {e.FullName} резервной копии слишком велика.");
        byte[] data = new byte[e.Length];
        using var s = e.Open();
        s.ReadExactly(data);
        return data;
    }

    private static SqliteConnection Connect(string path, bool create)
    {
        var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Mode = create ? SqliteOpenMode.ReadWriteCreate : SqliteOpenMode.ReadWrite, Pooling = false, DefaultTimeout = 5 }.ToString());
        db.Open();
        return db;
    }

    private static void CopyDatabase(SqliteConnection from, string path)
    {
        File.Delete(path);
        using var to = Connect(path, true);
        from.BackupDatabase(to);
    }

    private static void Migrate(SqliteConnection db, long version)
    {
        if (version == SchemaVersion) return;
        using var tx = db.BeginTransaction();
        // Два окна могли открыть базу одновременно: версия читается ещё раз под блокировкой.
        version = (long)Scalar(db, "PRAGMA user_version", tx)!;
        for (long v = version; v < SchemaVersion; v++) Exec(db, tx, Migrations[v]);
        if (version == 0) Exec(db, tx, "INSERT INTO meta VALUES('revision','0')");
        Exec(db, tx, $"PRAGMA user_version={SchemaVersion}");
        tx.Commit();
    }

    private static long Revision(SqliteConnection db, SqliteTransaction? tx) => long.Parse((string)Scalar(db, "SELECT value FROM meta WHERE key='revision'", tx)!, CultureInfo.InvariantCulture);

    private static (CrmState State, long Revision) Read(SqliteConnection db)
    {
        using var tx = db.BeginTransaction(true);
        var rows = Rows(db, "SELECT kind,json FROM entity", r => (Kind: r.GetString(0), Json: r.GetString(1)), tx).ToLookup(r => r.Kind, r => r.Json);
        ImmutableDictionary<Guid, T> All<T>() where T : IEntity => rows[typeof(T).Name].Select(j => JsonSerializer.Deserialize<T>(j, Json) ?? throw new JsonException()).ToImmutableDictionary(e => e.Id);
        var s = new CrmState
        {
            Clients = All<Client>(), Contacts = All<Contact>(), Talks = All<Talk>(), Sites = All<Site>(), Files = All<SiteFile>(), Projects = All<ProjectLink>(), Contracts = All<Contract>(), Movements = All<Movement>(),
            Acceptances = All<Acceptance>(), Costs = All<CostEntry>(), Workers = All<Worker>(), Assignments = All<Assignment>(), Reminders = All<Reminder>(), Units = All<InstalledUnit>(), Plans = All<ServicePlan>(), Visits = All<ServiceVisit>(),
        };
        int read = s.All().Count(), stored = rows.Sum(g => g.Count());
        if (read != stored) throw new VisitFileException($"В базе CRM есть записи неизвестного вида: {stored - read}. Обновите программу.");
        return (s, Revision(db, tx));
    }

    private static object? Scalar(SqliteConnection db, string sql, SqliteTransaction? tx = null) { using var c = db.CreateCommand(); (c.CommandText, c.Transaction) = (sql, tx); return c.ExecuteScalar(); }
    private static void Exec(SqliteConnection db, SqliteTransaction tx, string sql, params object[] values)
    {
        using var c = db.CreateCommand();
        (c.CommandText, c.Transaction) = (sql, tx);
        for (int i = 0; i < values.Length; i++) c.Parameters.AddWithValue("$" + i, values[i]);
        c.ExecuteNonQuery();
    }

    private static List<T> Rows<T>(SqliteConnection db, string sql, Func<SqliteDataReader, T> map, SqliteTransaction? tx = null)
    {
        using var c = db.CreateCommand();
        (c.CommandText, c.Transaction) = (sql, tx);
        using var r = c.ExecuteReader();
        var list = new List<T>();
        while (r.Read()) list.Add(map(r));
        return list;
    }

    /// <summary>Отказ вызван повреждением самой базы, а не её версией, занятостью или правами: помогает восстановление из копии.</summary>
    public static bool IsDamaged(VisitFileException e) => e.InnerException is SqliteException { SqliteErrorCode: 11 or 26 } or InvalidDataException or JsonException or KeyNotFoundException or ArgumentException;

    private static T Guard<T>(Func<T> action)
    {
        try { return action(); }
        catch (SqliteException e) when (e.SqliteErrorCode is 5 or 6) { throw new VisitFileException("База CRM занята другим окном. Повторите через несколько секунд.", e); }
        catch (SqliteException e) when (e.SqliteErrorCode is 11 or 26) { throw new VisitFileException("База CRM повреждена. Файл не изменён; восстановите данные из резервной копии.", e); }
        catch (Exception e) when (e is SqliteException or IOException or UnauthorizedAccessException or InvalidDataException or JsonException or KeyNotFoundException or ArgumentException) { throw new VisitFileException($"База CRM: {e.Message}", e); }
    }
}
