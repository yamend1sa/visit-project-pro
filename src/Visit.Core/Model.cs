using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace Visit.Core;

public enum DeviceType
{
    Camera, Switch, Cabinet, Socket, AccessPoint, Reader, DoorPhone, FireDetector, MotionDetector, Speaker, Phone, PowerPoint,
    Recorder, Server, Ups, PatchPanel, Organizer, OpticalCross, Pdu, Fan, Shelf, RadioBridge, PoeExtender,
    /// <summary>Только в каталоге: ставится внутрь другого устройства.</summary>
    Disk, Battery, Sfp,
}

/// <summary>Shaft — переход между этажами или корпусами. Он физический и не исчезает вместе с линией.</summary>
public enum SegmentKind { Cable, Tray, Shaft }
public enum SlackMode { Combined, Percent, Fixed, Individual }
public enum SwitchSlackRule { AsCabinet, AsSwitch }
public enum PlanKind { Image, Pdf, Cad }
public enum CableMedium { Other, Twisted, Fiber, Coax }

public readonly record struct Point2(double X, double Y)
{
    public double DistanceTo(Point2 o) => Math.Sqrt((X - o.X) * (X - o.X) + (Y - o.Y) * (Y - o.Y));
}

/// <summary>Ошибка операции, текст которой показывается инженеру без изменений.</summary>
public sealed class DomainException(string message) : Exception(message);

public sealed record Building(Guid Id, string Name, int Order);

/// <param name="Elevation">Отметка пола этажа, м.</param>
public sealed record Floor(Guid Id, Guid BuildingId, string Name, int Order, double Elevation);

/// <param name="Size">Размер исходного файла, байт.</param>
public sealed record Attachment(Guid Id, string FileName, string Sha256, long Size = 0)
{
    /// <summary>Содержимое исходного файла; null, если вложение повреждено или потеряно.</summary>
    [JsonIgnore] public byte[]? Data { get => field ?? Source?.Invoke(); init; }
    /// <summary>Чтение содержимого из файла проекта при первом обращении. Хранит прочитанное тот, кто читает.</summary>
    [JsonIgnore] public Func<byte[]?>? Source { get; init; }
}

/// <summary>Контрольный размер, по которому задан масштаб. Точки в единицах плана.</summary>
public sealed record Calibration(Point2 A, Point2 B, double LengthMeters);

/// <summary>Известный размер для сверки масштаба. На сам масштаб не влияет. Точки в единицах плана.</summary>
public sealed record ScaleCheck(Guid Id, Point2 A, Point2 B, double LengthMeters);

/// <summary>
/// Подложка этажа. Единица плана — пиксель изображения или пункт PDF (1/72 дюйма),
/// поэтому калибровка не зависит от разрешения, с которым подложка показана.
/// </summary>
public sealed record Plan(
    Guid Id, Guid FloorId, Guid AttachmentId, PlanKind Kind, int PageIndex,
    double Width, double Height,
    double MetersPerUnit, double RotationDeg, double OffsetX, double OffsetY,
    Calibration? Calibration)
{
    /// <summary>Контрольные размеры в порядке добавления.</summary>
    public ImmutableArray<ScaleCheck> Checks { get; init; } = [];

    /// <summary>Масштаб задан, и ни один контрольный размер не выходит за допуск.</summary>
    [JsonIgnore] public bool ScaleConfirmed => Calibration is not null && !Checks.Any(c => this.IsOutOfTolerance(c));
}

/// <summary>Координаты X, Y — метры на этаже, Z — высота над полом этажа, м.</summary>
public sealed record Device(
    Guid Id, DeviceType Type, int Number, string Name, Guid FloorId,
    double X, double Y, double Z, double RotationDeg = 0,
    Guid? CabinetId = null, SwitchSlackRule SwitchRule = SwitchSlackRule.AsCabinet)
{
    /// <summary>Система, выбранная инженером; null — по типу устройства.</summary>
    public SystemKind? OwnSystem { get; init; }
    [JsonIgnore] public SystemKind System => OwnSystem ?? Systems.Default(Type);
    public DeviceInfo Info { get; init; } = new();
}

/// <summary>Узел трассы. Узел с DeviceId всегда находится в точке устройства.</summary>
public sealed record RouteNode(Guid Id, Guid FloorId, double X, double Y, double Z, Guid? DeviceId = null);

/// <param name="Pinned">Закреплён инженером: положение концов меняется только после явного согласия.</param>
public sealed record RouteSegment(Guid Id, Guid NodeA, Guid NodeB, SegmentKind Kind, bool Pinned = false)
{
    public Guid? TrayTypeId { get; init; }

    /// <summary>Длина, заданная инженером для перехода между этажами или корпусами; null — по отметкам.</summary>
    public double? FixedLength { get; init; }

    /// <summary>Лоток уже стоял на объекте: он не закупается и не монтируется.</summary>
    public bool Existing { get; init; }
}

/// <summary>Проход линии по участку. Forward — от NodeA к NodeB.</summary>
public readonly record struct LinePass(Guid SegmentId, bool Forward);

/// <param name="MaxLength">Допустимая длина подключения, м; null — не ограничена.</param>
/// <param name="Percent">Профиль запаса для типа кабеля, %; null — значение проекта.</param>
public sealed record CableType(Guid Id, string Name, double? MaxLength, string? LimitSource, double? Percent, int Order)
{
    /// <summary>Площадь наружного сечения, мм²; null — не задана.</summary>
    public double? Area { get; init; }
    /// <summary>Цена, ₸/м; null — не задана.</summary>
    public double? Price { get; init; }
    public CableMedium Medium { get; init; }
    private static readonly string[] Colors = ["#1F7A4D", "#1F6FEB", "#7A3EB1", "#0E8A92", "#AD5B00", "#B03A78", "#5B6B1F", "#2B5C9E"];
    /// <summary>Цвет линий на плане и чертежах; всегда дублируется подписью.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public string Color => Colors[(Order - 1 + Colors.Length) % Colors.Length];
    /// <summary>Витая пара: на концах нужны разъёмы.</summary>
    public bool Twisted => Medium == CableMedium.Twisted;
    /// <summary>Линия соединяет сетевые порты.</summary>
    public bool IsNetwork => Medium is CableMedium.Twisted or CableMedium.Fiber or CableMedium.Coax;
}

public sealed record CableLine(
    Guid Id, int Number, string Name, Guid FromDeviceId, Guid ToDeviceId, Guid CableTypeId,
    ImmutableArray<LinePass> Path,
    SlackMode? Mode = null, double? Percent = null, double? EndA = null, double? EndB = null,
    double IndividualSlack = 0)
{
    /// <summary>Система, выбранная инженером; null — по устройству на линии.</summary>
    public SystemKind? OwnSystem { get; init; }
    /// <summary>Порт в начале. Владелец — само устройство или оборудование внутри шкафа, к которому подходит линия.</summary>
    public PortRef? FromPort { get; init; }
    public PortRef? ToPort { get; init; }
    /// <summary>Модель SFP-модулей на обоих концах оптической линии.</summary>
    public Guid? SfpModelId { get; init; }
}

public sealed record SlackSettings(
    SlackMode Mode = SlackMode.Combined, double Percent = 10,
    double Camera = 1, double Switch = 2, double Cabinet = 3, double Socket = 0.5, double AccessPoint = 1, double Other = 1);

/// <summary>Неизменяемое состояние проекта. Каждая правка создаёт новое состояние, прежнее остаётся для отмены.</summary>
public sealed record ProjectState
{
    public required Guid Id { get; init; }
    public required string Name { get; init; }
    public SlackSettings Slack { get; init; } = new();
    public ImmutableDictionary<Guid, Building> Buildings { get; init; } = ImmutableDictionary<Guid, Building>.Empty;
    public ImmutableDictionary<Guid, Floor> Floors { get; init; } = ImmutableDictionary<Guid, Floor>.Empty;
    public ImmutableDictionary<Guid, Attachment> Attachments { get; init; } = ImmutableDictionary<Guid, Attachment>.Empty;
    public ImmutableDictionary<Guid, Plan> Plans { get; init; } = ImmutableDictionary<Guid, Plan>.Empty;
    public ImmutableDictionary<Guid, Device> Devices { get; init; } = ImmutableDictionary<Guid, Device>.Empty;
    public ImmutableDictionary<Guid, RouteNode> Nodes { get; init; } = ImmutableDictionary<Guid, RouteNode>.Empty;
    public ImmutableDictionary<Guid, RouteSegment> Segments { get; init; } = ImmutableDictionary<Guid, RouteSegment>.Empty;
    public ImmutableDictionary<Guid, CableType> CableTypes { get; init; } = ImmutableDictionary<Guid, CableType>.Empty;
    public ImmutableDictionary<Guid, CableLine> Lines { get; init; } = ImmutableDictionary<Guid, CableLine>.Empty;

    public ImmutableDictionary<Guid, PlanObject> PlanObjects { get; init; } = ImmutableDictionary<Guid, PlanObject>.Empty;
    public ImmutableDictionary<Guid, TrayType> TrayTypes { get; init; } = ImmutableDictionary<Guid, TrayType>.Empty;
    public ImmutableDictionary<Guid, MaterialNorm> Norms { get; init; } = ImmutableDictionary<Guid, MaterialNorm>.Empty;
    public ImmutableDictionary<Guid, MaterialAdjustment> Adjustments { get; init; } = ImmutableDictionary<Guid, MaterialAdjustment>.Empty;
    public ImmutableDictionary<Guid, CableStock> Stock { get; init; } = ImmutableDictionary<Guid, CableStock>.Empty;
    public RouteCosts Costs { get; init; } = new();

    /// <summary>Снимки моделей, выбранных в проекте.</summary>
    public ImmutableDictionary<Guid, EquipmentModel> Models { get; init; } = ImmutableDictionary<Guid, EquipmentModel>.Empty;
    public ImmutableDictionary<Guid, Link> Links { get; init; } = ImmutableDictionary<Guid, Link>.Empty;
    public ImmutableDictionary<Guid, IpNetwork> Networks { get; init; } = ImmutableDictionary<Guid, IpNetwork>.Empty;
    public ImmutableDictionary<Guid, VideoStream> Streams { get; init; } = ImmutableDictionary<Guid, VideoStream>.Empty;
    public ImmutableDictionary<Guid, Storage> Storages { get; init; } = ImmutableDictionary<Guid, Storage>.Empty;
    public ImmutableDictionary<Guid, Rule> Rules { get; init; } = ImmutableDictionary<Guid, Rule>.Empty;
    public RuleProfile Profile { get; init; } = new();

    /// <summary>Рабочие варианты сметы.</summary>
    public ImmutableDictionary<Guid, EstimateVariant> Estimates { get; init; } = ImmutableDictionary<Guid, EstimateVariant>.Empty;
    /// <summary>Утверждённые редакции. Не меняются и не удаляются отменой.</summary>
    public ImmutableDictionary<Guid, ApprovedEstimate> Revisions { get; init; } = ImmutableDictionary<Guid, ApprovedEstimate>.Empty;
    public ImmutableDictionary<Guid, ConditionMark> Marks { get; init; } = ImmutableDictionary<Guid, ConditionMark>.Empty;
    public ImmutableDictionary<Guid, MaterialSupply> Supplies { get; init; } = ImmutableDictionary<Guid, MaterialSupply>.Empty;
    public ImmutableDictionary<Guid, IssueDecision> Decisions { get; init; } = ImmutableDictionary<Guid, IssueDecision>.Empty;
    public ImmutableDictionary<Guid, ReleaseRecord> Releases { get; init; } = ImmutableDictionary<Guid, ReleaseRecord>.Empty;
    /// <summary>Подтверждённые данные монтажа. На расчёт и смету не влияют.</summary>
    public ImmutableDictionary<Guid, InstallFact> Facts { get; init; } = ImmutableDictionary<Guid, InstallFact>.Empty;
    /// <summary>Реквизиты и условия предложения; null — не заполнены.</summary>
    public Proposal? Proposal { get; init; }

    public static ProjectState CreateNew(string name)
    {
        var building = new Building(Guid.NewGuid(), "Здание 1", 1);
        var floor = new Floor(Guid.NewGuid(), building.Id, "Этаж 1", 1, 0);
        return new ProjectState
        {
            Id = Guid.NewGuid(), Name = name,
            Buildings = ImmutableDictionary<Guid, Building>.Empty.Add(building.Id, building),
            Floors = ImmutableDictionary<Guid, Floor>.Empty.Add(floor.Id, floor),
        }.WithCatalogs().WithEngineering();
    }

    public Plan? PlanOf(Guid floorId) => Plans.Values.FirstOrDefault(p => p.FloorId == floorId);

    public EquipmentModel? ModelOf(Device d) => d.Info.ModelId is { } id ? Models.GetValueOrDefault(id) : null;

    /// <summary>Вложения, на которые ссылаются планы и модели.</summary>
    public ProjectState WithoutUnusedFiles()
    {
        var used = Plans.Values.Select(p => p.AttachmentId).Concat(Models.Values.Select(m => m.PhotoId).Append(Proposal?.LogoId).Concat(Revisions.Values.Select(r => r.Proposal.LogoId)).OfType<Guid>()).ToHashSet();
        return Attachments.Keys.All(used.Contains) ? this : this with { Attachments = Attachments.RemoveRange(Attachments.Keys.Where(k => !used.Contains(k))) };
    }

    public RouteNode? NodeOf(Guid deviceId) => Nodes.Values.FirstOrDefault(n => n.DeviceId == deviceId);

    /// <summary>Положение узла на этаже: для узла устройства берётся положение самого устройства.</summary>
    public (Point2 Xy, double Z) Position(RouteNode n) =>
        n.DeviceId is { } id ? (new(Devices[id].X, Devices[id].Y), Devices[id].Z) : (new(n.X, n.Y), n.Z);

    public (Point2 Xy, double Z) Position(Guid nodeId) => Position(Nodes[nodeId]);
}
