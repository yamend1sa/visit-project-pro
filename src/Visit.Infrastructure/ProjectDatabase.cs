using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Data.Sqlite;
using Visit.Core;

namespace Visit.Infrastructure;

/// <summary>Чтение и запись состояния проекта в SQLite. Версия схемы хранится в PRAGMA user_version.</summary>
internal static class ProjectDatabase
{
    public const int SchemaVersion = 6;

    // Элемент i переводит схему с версии i на i + 1. Изданные шаги не редактируются, новые добавляются в конец.
    private static readonly string[] Migrations =
    [
        """
        CREATE TABLE project(id TEXT PRIMARY KEY, name TEXT NOT NULL,
          slack_mode TEXT NOT NULL, slack_percent REAL NOT NULL, slack_camera REAL NOT NULL, slack_switch REAL NOT NULL,
          slack_cabinet REAL NOT NULL, slack_socket REAL NOT NULL, slack_access_point REAL NOT NULL);
        CREATE TABLE building(id TEXT PRIMARY KEY, name TEXT NOT NULL, ord INTEGER NOT NULL);
        CREATE TABLE floor(id TEXT PRIMARY KEY, building_id TEXT NOT NULL REFERENCES building(id), name TEXT NOT NULL,
          ord INTEGER NOT NULL, elevation REAL NOT NULL);
        CREATE TABLE attachment(id TEXT PRIMARY KEY, file_name TEXT NOT NULL, sha256 TEXT NOT NULL, size INTEGER NOT NULL);
        CREATE TABLE plan(id TEXT PRIMARY KEY, floor_id TEXT NOT NULL UNIQUE REFERENCES floor(id),
          attachment_id TEXT NOT NULL REFERENCES attachment(id), kind TEXT NOT NULL, page INTEGER NOT NULL,
          width REAL NOT NULL, height REAL NOT NULL, meters_per_unit REAL NOT NULL, rotation REAL NOT NULL,
          offset_x REAL NOT NULL, offset_y REAL NOT NULL,
          cal_ax REAL, cal_ay REAL, cal_bx REAL, cal_by REAL, cal_length REAL);
        CREATE TABLE device(id TEXT PRIMARY KEY, type TEXT NOT NULL, number INTEGER NOT NULL, name TEXT NOT NULL,
          floor_id TEXT NOT NULL REFERENCES floor(id), x REAL NOT NULL, y REAL NOT NULL, z REAL NOT NULL, rotation REAL NOT NULL,
          cabinet_id TEXT REFERENCES device(id) DEFERRABLE INITIALLY DEFERRED, switch_rule TEXT NOT NULL);
        CREATE TABLE route_node(id TEXT PRIMARY KEY, floor_id TEXT NOT NULL REFERENCES floor(id),
          x REAL NOT NULL, y REAL NOT NULL, z REAL NOT NULL, device_id TEXT UNIQUE REFERENCES device(id));
        CREATE TABLE route_segment(id TEXT PRIMARY KEY, node_a TEXT NOT NULL REFERENCES route_node(id),
          node_b TEXT NOT NULL REFERENCES route_node(id), kind TEXT NOT NULL, pinned INTEGER NOT NULL);
        CREATE TABLE cable_type(id TEXT PRIMARY KEY, name TEXT NOT NULL, max_length REAL, limit_source TEXT, percent REAL, ord INTEGER NOT NULL);
        CREATE TABLE line(id TEXT PRIMARY KEY, number INTEGER NOT NULL, name TEXT NOT NULL,
          from_device TEXT NOT NULL REFERENCES device(id), to_device TEXT NOT NULL REFERENCES device(id),
          cable_type_id TEXT NOT NULL REFERENCES cable_type(id),
          mode TEXT, percent REAL, end_a REAL, end_b REAL, individual_slack REAL NOT NULL);
        CREATE TABLE line_segment(line_id TEXT NOT NULL REFERENCES line(id), position INTEGER NOT NULL,
          segment_id TEXT NOT NULL REFERENCES route_segment(id), direction INTEGER NOT NULL CHECK(direction IN (1, -1)),
          PRIMARY KEY(line_id, position));
        """,
        // Версия 2 (программа 0.3): контрольные размеры плана.
        """
        CREATE TABLE scale_check(id TEXT PRIMARY KEY, plan_id TEXT NOT NULL REFERENCES plan(id), position INTEGER NOT NULL,
          ax REAL NOT NULL, ay REAL NOT NULL, bx REAL NOT NULL, by REAL NOT NULL, length REAL NOT NULL);
        """,
        // Версия 3 (программа 0.4): системы, материалы, геометрия здания, переходы. Справочники и объекты плана — записи entity.
        """
        ALTER TABLE project ADD COLUMN slack_other REAL NOT NULL DEFAULT 1;
        ALTER TABLE project ADD COLUMN cost_wall REAL NOT NULL DEFAULT 0;
        ALTER TABLE project ADD COLUMN cost_slab REAL NOT NULL DEFAULT 0;
        ALTER TABLE device ADD COLUMN system TEXT;
        ALTER TABLE route_segment ADD COLUMN tray_type_id TEXT;
        ALTER TABLE route_segment ADD COLUMN fixed_length REAL;
        ALTER TABLE cable_type ADD COLUMN area REAL;
        ALTER TABLE cable_type ADD COLUMN price REAL;
        ALTER TABLE cable_type ADD COLUMN twisted INTEGER NOT NULL DEFAULT 0;
        ALTER TABLE line ADD COLUMN system TEXT;
        -- Раньше процент линии в индивидуальном режиме не действовал: убираем скрытые значения, чтобы метраж не изменился.
        UPDATE line SET percent = NULL WHERE mode = 'Individual' OR (mode IS NULL AND (SELECT slack_mode FROM project) = 'Individual');
        CREATE TABLE entity(kind TEXT NOT NULL, id TEXT NOT NULL, json TEXT NOT NULL, PRIMARY KEY(kind, id));
        """,
        // Версия 4 (программа 0.5): модели, порты, сети, архив, шкафы и модернизация. Новые справочники — записи entity.
        """
        ALTER TABLE project ADD COLUMN profile_name TEXT NOT NULL DEFAULT 'Предварительный';
        ALTER TABLE project ADD COLUMN profile_version INTEGER NOT NULL DEFAULT 1;
        ALTER TABLE project ADD COLUMN profile_approved INTEGER NOT NULL DEFAULT 0;
        ALTER TABLE device ADD COLUMN info TEXT;
        ALTER TABLE cable_type ADD COLUMN medium TEXT NOT NULL DEFAULT 'Other';
        UPDATE cable_type SET medium = CASE WHEN twisted = 1 THEN 'Twisted' WHEN name LIKE 'Оптическ%' THEN 'Fiber' WHEN name LIKE 'Коаксиальн%' THEN 'Coax' ELSE 'Other' END;
        ALTER TABLE line ADD COLUMN from_port_device TEXT;
        ALTER TABLE line ADD COLUMN from_port INTEGER;
        ALTER TABLE line ADD COLUMN to_port_device TEXT;
        ALTER TABLE line ADD COLUMN to_port INTEGER;
        ALTER TABLE line ADD COLUMN sfp_model TEXT;
        """,
        // Версия 5 (программа 0.6): сметы, утверждённые редакции, условия работ и выпуски — записи entity.
        "ALTER TABLE route_segment ADD COLUMN existing INTEGER NOT NULL DEFAULT 0;",
        // Версия 6 (программа 0.7): подтверждённые данные монтажа — записи entity. Таблицы прежние; номер не даёт старой программе потерять факты.
        "",
    ];

    public static void Write(string path, ProjectState s)
    {
        using var db = Open(path, SqliteOpenMode.ReadWriteCreate);
        Migrate(db);
        using var tx = db.BeginTransaction();
        void Add(string table, params object?[] values) => Exec(db, tx,
            $"INSERT INTO {table} VALUES({string.Join(",", values.Select((_, i) => "$" + i))})", values);

        var k = s.Slack;
        Add("project", s.Id, s.Name, k.Mode, k.Percent, k.Camera, k.Switch, k.Cabinet, k.Socket, k.AccessPoint, k.Other, s.Costs.Wall, s.Costs.Slab, s.Profile.Name, s.Profile.Version, s.Profile.Approved ? 1 : 0);
        foreach (var b in s.Buildings.Values) Add("building", b.Id, b.Name, b.Order);
        foreach (var f in s.Floors.Values) Add("floor", f.Id, f.BuildingId, f.Name, f.Order, f.Elevation);
        foreach (var a in s.Attachments.Values) Add("attachment", a.Id, a.FileName, a.Sha256, a.Size);
        foreach (var p in s.Plans.Values)
        {
            Add("plan", p.Id, p.FloorId, p.AttachmentId, p.Kind, p.PageIndex, p.Width, p.Height, p.MetersPerUnit, p.RotationDeg, p.OffsetX, p.OffsetY,
                p.Calibration?.A.X, p.Calibration?.A.Y, p.Calibration?.B.X, p.Calibration?.B.Y, p.Calibration?.LengthMeters);
            for (int i = 0; i < p.Checks.Length; i++)
                Add("scale_check", p.Checks[i].Id, p.Id, i, p.Checks[i].A.X, p.Checks[i].A.Y, p.Checks[i].B.X, p.Checks[i].B.Y, p.Checks[i].LengthMeters);
        }
        foreach (var d in s.Devices.Values)
            Add("device", d.Id, d.Type, d.Number, d.Name, d.FloorId, d.X, d.Y, d.Z, d.RotationDeg, d.CabinetId, d.SwitchRule, d.OwnSystem, JsonSerializer.Serialize(d.Info, Json));
        foreach (var n in s.Nodes.Values) Add("route_node", n.Id, n.FloorId, n.X, n.Y, n.Z, n.DeviceId);
        foreach (var x in s.Segments.Values) Add("route_segment", x.Id, x.NodeA, x.NodeB, x.Kind, x.Pinned ? 1 : 0, x.TrayTypeId, x.FixedLength, x.Existing ? 1 : 0);
        foreach (var c in s.CableTypes.Values) Add("cable_type", c.Id, c.Name, c.MaxLength, c.LimitSource, c.Percent, c.Order, c.Area, c.Price, c.Twisted ? 1 : 0, c.Medium);
        foreach (var l in s.Lines.Values)
        {
            Add("line", l.Id, l.Number, l.Name, l.FromDeviceId, l.ToDeviceId, l.CableTypeId, l.Mode, l.Percent, l.EndA, l.EndB, l.IndividualSlack, l.OwnSystem,
                l.FromPort?.DeviceId, l.FromPort?.Number, l.ToPort?.DeviceId, l.ToPort?.Number, l.SfpModelId);
            for (int i = 0; i < l.Path.Length; i++) Add("line_segment", l.Id, i, l.Path[i].SegmentId, l.Path[i].Forward ? 1 : -1);
        }
        void Entities<T>(ImmutableDictionary<Guid, T> items) where T : IEntity
        {
            foreach (var x in items.Values) Add("entity", typeof(T).Name, x.Id, JsonSerializer.Serialize(x, Json));
        }
        Entities(s.PlanObjects); Entities(s.TrayTypes); Entities(s.Norms); Entities(s.Adjustments); Entities(s.Stock);
        Entities(s.Models); Entities(s.Links); Entities(s.Networks); Entities(s.Streams); Entities(s.Storages); Entities(s.Rules);
        Entities(s.Estimates); Entities(s.Revisions); Entities(s.Marks); Entities(s.Supplies); Entities(s.Decisions); Entities(s.Releases); Entities(s.Facts);
        if (s.Proposal is { } proposal) Add("entity", nameof(Proposal), proposal.Id, JsonSerializer.Serialize(proposal, Json));
        tx.Commit();
    }

    // Перечисления хранятся именами, чтобы порядок значений в коде не влиял на старые файлы.
    private static readonly JsonSerializerOptions Json = new() { Converters = { new JsonStringEnumConverter() }, IgnoreReadOnlyProperties = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    /// <summary>Читает базу. Рабочая копия во временном каталоге при необходимости мигрирует; исходный файл не меняется.</summary>
    public static ProjectState Read(string path)
    {
        using var db = Open(path, SqliteOpenMode.ReadWrite);
        int version = Convert.ToInt32(Scalar(db, "PRAGMA user_version"), CultureInfo.InvariantCulture);
        Migrate(db);
        ImmutableDictionary<Guid, T> Entities<T>() where T : IEntity =>
            Query(db, $"SELECT json FROM entity WHERE kind = '{typeof(T).Name}'", r => JsonSerializer.Deserialize<T>(r.GetString(0), Json)!).ToImmutableDictionary(x => x.Id);
        var project = Query(db, "SELECT * FROM project", r => (Id: G(r, 0), Name: r.GetString(1), Slack: new SlackSettings(
            E<SlackMode>(r, 2), r.GetDouble(3), r.GetDouble(4), r.GetDouble(5), r.GetDouble(6), r.GetDouble(7), r.GetDouble(8), r.GetDouble(9)),
            Costs: new RouteCosts(r.GetDouble(10), r.GetDouble(11)),
            Profile: new RuleProfile(r.GetString(12), r.GetInt32(13), r.GetInt32(14) == 1))).Single();
        var passes = Query(db, "SELECT line_id, segment_id, direction FROM line_segment ORDER BY line_id, position",
            r => (Line: G(r, 0), Pass: new LinePass(G(r, 1), r.GetInt32(2) == 1))).ToLookup(p => p.Line, p => p.Pass);
        var checks = Query(db, "SELECT plan_id, id, ax, ay, bx, by, length FROM scale_check ORDER BY plan_id, position",
            r => (Plan: G(r, 0), Check: new ScaleCheck(G(r, 1), new(r.GetDouble(2), r.GetDouble(3)), new(r.GetDouble(4), r.GetDouble(5)), r.GetDouble(6)))).ToLookup(c => c.Plan, c => c.Check);
        var state = new ProjectState
        {
            Id = project.Id, Name = project.Name, Slack = project.Slack, Costs = project.Costs, Profile = project.Profile,
            PlanObjects = Entities<PlanObject>(), TrayTypes = Entities<TrayType>(), Norms = Entities<MaterialNorm>(),
            Adjustments = Entities<MaterialAdjustment>(), Stock = Entities<CableStock>(),
            Models = Entities<EquipmentModel>(), Links = Entities<Link>(), Networks = Entities<IpNetwork>(), Streams = Entities<VideoStream>(), Storages = Entities<Storage>(), Rules = Entities<Rule>(),
            Estimates = Entities<EstimateVariant>(), Revisions = Entities<ApprovedEstimate>(), Marks = Entities<ConditionMark>(), Supplies = Entities<MaterialSupply>(), Decisions = Entities<IssueDecision>(), Releases = Entities<ReleaseRecord>(), Facts = Entities<InstallFact>(),
            Proposal = Entities<Proposal>().Values.FirstOrDefault(),
            Buildings = Query(db, "SELECT * FROM building", r => new Building(G(r, 0), r.GetString(1), r.GetInt32(2))).ToImmutableDictionary(b => b.Id),
            Floors = Query(db, "SELECT * FROM floor", r => new Floor(G(r, 0), G(r, 1), r.GetString(2), r.GetInt32(3), r.GetDouble(4))).ToImmutableDictionary(f => f.Id),
            Attachments = Query(db, "SELECT * FROM attachment", r => new Attachment(G(r, 0), r.GetString(1), r.GetString(2), r.GetInt64(3))).ToImmutableDictionary(a => a.Id),
            Plans = Query(db, "SELECT * FROM plan", r => new Plan(G(r, 0), G(r, 1), G(r, 2), E<PlanKind>(r, 3), r.GetInt32(4),
                r.GetDouble(5), r.GetDouble(6), r.GetDouble(7), r.GetDouble(8), r.GetDouble(9), r.GetDouble(10),
                r.IsDBNull(15) ? null : new(new(r.GetDouble(11), r.GetDouble(12)), new(r.GetDouble(13), r.GetDouble(14)), r.GetDouble(15))) { Checks = [.. checks[G(r, 0)]] }).ToImmutableDictionary(p => p.Id),
            Devices = Query(db, "SELECT * FROM device", r => new Device(G(r, 0), E<DeviceType>(r, 1), r.GetInt32(2), r.GetString(3), G(r, 4),
                r.GetDouble(5), r.GetDouble(6), r.GetDouble(7), r.GetDouble(8), r.IsDBNull(9) ? null : G(r, 9), E<SwitchSlackRule>(r, 10)) { OwnSystem = r.IsDBNull(11) ? null : E<SystemKind>(r, 11), Info = r.IsDBNull(12) ? new() : JsonSerializer.Deserialize<DeviceInfo>(r.GetString(12), Json)! }).ToImmutableDictionary(d => d.Id),
            Nodes = Query(db, "SELECT * FROM route_node", r => new RouteNode(G(r, 0), G(r, 1), r.GetDouble(2), r.GetDouble(3), r.GetDouble(4),
                r.IsDBNull(5) ? null : G(r, 5))).ToImmutableDictionary(n => n.Id),
            Segments = Query(db, "SELECT * FROM route_segment", r => new RouteSegment(G(r, 0), G(r, 1), G(r, 2), E<SegmentKind>(r, 3), r.GetInt32(4) == 1) { TrayTypeId = r.IsDBNull(5) ? null : G(r, 5), FixedLength = D(r, 6), Existing = r.GetInt32(7) == 1 }).ToImmutableDictionary(x => x.Id),
            CableTypes = Query(db, "SELECT * FROM cable_type", r => new CableType(G(r, 0), r.GetString(1), D(r, 2), r.IsDBNull(3) ? null : r.GetString(3), D(r, 4), r.GetInt32(5)) { Area = D(r, 6), Price = D(r, 7), Medium = E<CableMedium>(r, 9) }).ToImmutableDictionary(c => c.Id),
            Lines = Query(db, "SELECT * FROM line", r => new CableLine(G(r, 0), r.GetInt32(1), r.GetString(2), G(r, 3), G(r, 4), G(r, 5), [.. passes[G(r, 0)]],
                r.IsDBNull(6) ? null : E<SlackMode>(r, 6), D(r, 7), D(r, 8), D(r, 9), r.GetDouble(10)) { OwnSystem = r.IsDBNull(11) ? null : E<SystemKind>(r, 11), FromPort = Port(r, 12), ToPort = Port(r, 14), SfpModelId = r.IsDBNull(16) ? null : G(r, 16) }).ToImmutableDictionary(l => l.Id),
        };
        // В файлах до версии 3 не было справочников материалов.
        if (version < 3) state = state.WithCatalogs();
        // До версии 4 не было профиля правил и сетей.
        return version < 4 ? state.WithEngineering() : state;
    }

    private static void Migrate(SqliteConnection db)
    {
        int version = Convert.ToInt32(Scalar(db, "PRAGMA user_version"), CultureInfo.InvariantCulture);
        if (version > SchemaVersion) throw new VisitFileException("Проект создан в более новой версии VISIT Project Pro. Обновите программу.");
        for (; version < SchemaVersion; version++)
        {
            using var tx = db.BeginTransaction();
            Exec(db, tx, Migrations[version] + $"PRAGMA user_version = {version + 1};", []);
            tx.Commit();
        }
    }

    private static SqliteConnection Open(string path, SqliteOpenMode mode)
    {
        var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Mode = mode, Pooling = false, ForeignKeys = true }.ToString());
        db.Open();
        return db;
    }

    private static void Exec(SqliteConnection db, SqliteTransaction tx, string sql, object?[] values)
    {
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        for (int i = 0; i < values.Length; i++)
            cmd.Parameters.AddWithValue("$" + i, values[i] switch { null => DBNull.Value, Guid g => g.ToString("D"), Enum e => e.ToString(), var v => v });
        cmd.ExecuteNonQuery();
    }

    private static object? Scalar(SqliteConnection db, string sql)
    {
        using var cmd = db.CreateCommand();
        cmd.CommandText = sql;
        return cmd.ExecuteScalar();
    }

    private static List<T> Query<T>(SqliteConnection db, string sql, Func<SqliteDataReader, T> map)
    {
        using var cmd = db.CreateCommand();
        cmd.CommandText = sql;
        using var r = cmd.ExecuteReader();
        var list = new List<T>();
        while (r.Read()) list.Add(map(r));
        return list;
    }

    private static Guid G(SqliteDataReader r, int i) => Guid.Parse(r.GetString(i));
    private static PortRef? Port(SqliteDataReader r, int i) => r.IsDBNull(i) ? null : new(G(r, i), r.GetInt32(i + 1));
    private static double? D(SqliteDataReader r, int i) => r.IsDBNull(i) ? null : r.GetDouble(i);
    private static T E<T>(SqliteDataReader r, int i) where T : struct, Enum => Enum.Parse<T>(r.GetString(i));
}
