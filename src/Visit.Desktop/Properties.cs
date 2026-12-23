using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using Visit.Application;
using Visit.Core;

namespace Visit.Desktop;

/// <summary>Свойства выделенного объекта. Значения читаются из проекта, запись проходит через историю правок.</summary>
public abstract class PropertiesBase(MainViewModel vm) : ObservableObject
{
    protected MainViewModel Vm => vm;
    protected ProjectState S => vm.State;
    public void Refresh() => OnPropertyChanged(new PropertyChangedEventArgs(""));

    protected void Set(string title, bool same, Func<ProjectState, ProjectState> change)
    {
        if (!same) vm.Try(title, change);
    }

    protected static IReadOnlyList<Choice<SystemKind?>> SystemChoices(bool device) =>
        [new(null, device ? Tr.T("По типу устройства") : Tr.T("По устройству")), .. Systems.All.Select(k => new Choice<SystemKind?>(k, Tr.Text(Systems.Name(k))))];

    // Поле показывает три знака; повторный ввод того же числа не должен округлять точное значение.
    protected static bool Same(double a, double b) => Math.Abs(a - b) < 0.0005;
    protected static bool Same(double? a, double? b) => a is { } x && b is { } y ? Same(x, y) : a is null && b is null;
}

/// <summary>Свойства группы: состав и общие действия.</summary>
public sealed class GroupProperties(MainViewModel vm) : PropertiesBase(vm)
{
    private Group G => Vm.Group;
    public string Title => Tr.F($"Выбрано: {G.Count}");
    public string Content => string.Join("\n", G.Devices.Select(S.Devices.GetValueOrDefault).OfType<Device>().GroupBy(d => d.Type).OrderBy(x => x.Key).Select(x => $"{Tr.Text(ProjectCommands.TypeName(x.Key))}: {x.Count()}")
        .Concat(G.Objects.Select(S.PlanObjects.GetValueOrDefault).OfType<PlanObject>().GroupBy(o => o.Kind).OrderBy(x => x.Key).Select(x => $"{Tr.Text(PlanObject.KindName(x.Key))}: {x.Count()}")));
    public string Inner => Tr.F($"Линий внутри группы: {S.Lines.Values.Count(l => G.Devices.Contains(l.FromDeviceId) && G.Devices.Contains(l.ToDeviceId))}, наружу: {S.Lines.Values.Count(l => G.Devices.Contains(l.FromDeviceId) != G.Devices.Contains(l.ToDeviceId))}");
    public bool HasDevices => G.Devices.Count > 0;
}

public sealed class DeviceProperties(MainViewModel vm, Guid id) : PropertiesBase(vm)
{
    private Device D => S.Devices.TryGetValue(id, out var d) ? d : new(id, DeviceType.Camera, 0, "", default, 0, 0, 0);
    private void Change(string title, bool same, Func<Device, Device> f) =>
        Set(title, same, s => s with { Devices = s.Devices.SetItem(id, f(s.Devices[id])) });

    public string TypeName => Tr.Text(ProjectCommands.TypeName(D.Type));
    public string Name { get => D.Name; set { if (!string.IsNullOrWhiteSpace(value)) Change(Tr.T("Имя устройства"), value == D.Name, d => d with { Name = value.Trim() }); } }
    public double X { get => D.X; set { if (!Same(value, D.X)) Vm.MoveDevice(id, new(value, D.Y)); } }
    public double Y { get => D.Y; set { if (!Same(value, D.Y)) Vm.MoveDevice(id, new(D.X, value)); } }
    public double Z { get => D.Z; set => Change(Tr.T("Высота устройства"), Same(value, D.Z), d => d with { Z = value }); }
    public double Rotation { get => D.RotationDeg; set => Change(Tr.T("Поворот устройства"), Same(value, D.RotationDeg), d => d with { RotationDeg = (value % 360 + 360) % 360 }); }
    public IReadOnlyList<Choice<SystemKind?>> SystemsList { get; } = SystemChoices(true);
    public SystemKind? OwnSystem { get => D.OwnSystem; set => Change(Tr.T("Система устройства"), value == D.OwnSystem, d => d with { OwnSystem = value }); }
    public string Slack => Tr.F($"Запас на конце линии: {Calculator.EndSlack(S, D):0.##} м");

    public bool FitsRack => Rack.Fits(D.Type);
    public bool InCabinet => D.CabinetId is not null;
    public bool HasRule => D.Type == DeviceType.Switch && InCabinet;
    public IReadOnlyList<Choice<Guid?>> Cabinets =>
        [new(null, Tr.T("Вне шкафа")), .. S.Devices.Values.Where(d => d.Type == DeviceType.Cabinet).OrderBy(d => d.Number).Select(d => new Choice<Guid?>(d.Id, d.Name))];
    public Guid? CabinetId { get => D.CabinetId; set => Set(Tr.T("Шкаф устройства"), value == D.CabinetId, s => EquipmentEditor.PutInCabinet(s, id, value)); }
    public IReadOnlyList<Choice<SwitchSlackRule>> Rules { get; } = [new(SwitchSlackRule.AsCabinet, Tr.T("Как для шкафа")), new(SwitchSlackRule.AsSwitch, Tr.T("Как для коммутатора"))];
    public SwitchSlackRule Rule { get => D.SwitchRule; set => Change(Tr.T("Правило запаса"), value == D.SwitchRule, d => d with { SwitchRule = value }); }

    // ---------- Модель ----------

    private DeviceInfo I => D.Info;
    private void Info(string title, bool same, Func<DeviceInfo, DeviceInfo> f) => Change(title, same, d => d with { Info = f(d.Info) });
    private EquipmentModel? M => S.ModelOf(D);
    public string ModelTitle => M?.Title ?? Tr.T("Модель не выбрана");
    public bool HasModel => M is not null;
    public System.Windows.Media.Imaging.BitmapSource? Photo => M?.PhotoId is { } p && S.Attachments.TryGetValue(p, out var a) && a.Data is { } data ? CatalogWindow.Bitmap(data) : null;
    public bool HasPhoto => M?.PhotoId is not null;
    public string Missing => EquipmentEditor.Missing(S, D) is { Count: > 0 } x && HasModel ? Tr.F($"Не хватает данных: {string.Join(", ", Tr.Text(x))}") : "";
    public bool HasMissing => Missing.Length > 0;

    public bool IsCamera => D.Type == DeviceType.Camera;
    public double Tilt { get => I.TiltDeg; set => Info(Tr.T("Наклон камеры"), Same(value, I.TiltDeg), i => i with { TiltDeg = value is >= -90 and <= 90 ? value : throw new DomainException(Tr.T("Наклон — от −90 до 90°.")) }); }
    public bool HasZoom => M is { } m && m[Param.FocalMin] is { } a && m[Param.FocalMax] is { } b && b > a;
    public string FocalCaption => HasZoom ? Tr.F($"Фокусное расстояние, мм ({M![Param.FocalMin]:0.##}–{M[Param.FocalMax]:0.##})") : "";
    public double? Focal
    {
        get => I.FocalMm ?? M?[Param.FocalMin];
        set => Info(Tr.T("Объектив камеры"), Same(value, Focal), i => i with { FocalMm = value is null || value >= M![Param.FocalMin] - 1e-9 && value <= M[Param.FocalMax] + 1e-9 ? value : throw new DomainException(Tr.T("Фокусное расстояние вне диапазона объектива.")) });
    }
    public string ViewText => Coverage.View(S, D).View is not { } v ? "" : Tr.F($"Угол {v.Hfov:0.#}°{(v.Vfov is { } h ? $" × {h:0.#}°" : "")}") + (v.ResolutionX is { } n ? Tr.F($". На 10 м: {CameraView.Density(n, CameraView.Strip(v.Hfov, 10)):0} пикс./м, {Tr.Low(Coverage.LevelName(S.Level(CameraView.Density(n, CameraView.Strip(v.Hfov, 10)))))}") : "");

    // ---------- Сеть и питание ----------

    public bool HasNetwork => NetworkMap.NeedsPort(D.Type) && D.Type != DeviceType.Socket || D.Type is DeviceType.Recorder or DeviceType.Server or DeviceType.RadioBridge or DeviceType.Ups;
    public string Ip { get => I.Ip ?? ""; set => Info(Tr.T("IP-адрес"), value.Trim() == Ip, i => i with { Ip = value.Trim() is { Length: > 0 } t ? t : null }); }
    public IReadOnlyList<Choice<Guid?>> Networks => [.. S.Networks.Values.OrderBy(n => n.Order).Select(n => new Choice<Guid?>(n.Id, $"{n.Name} ({n.Subnet})"))];
    public Guid? NetworkId { get => NetworkMap.NetworkOf(S, D)?.Id; set { if (value is not null) Info(Tr.T("Сеть устройства"), value == NetworkId, i => i with { NetworkId = value }); } }
    public string Trace => D.IsActive() && NetworkMap.NeedsPort(D.Type) && S.Devices.ContainsKey(id) ? Tr.F($"Путь: {Vm.Net.Trace(id).Text}") : "";

    public bool IsFeeder => NetworkMap.CanFeed(D.Type);
    public bool HasOtherLoad => IsFeeder || IsUps;
    public string OtherCaption => IsUps ? Tr.T("Нагрузка вне проекта, Вт") : Tr.T("Нагрузка PoE вне проекта, Вт");
    public double OtherLoad { get => I.OtherLoadW; set => Info(Tr.T("Нагрузка вне проекта"), Same(value, I.OtherLoadW), i => i with { OtherLoadW = Plus(value) }); }
    public string Busy
    {
        get => string.Join(", ", I.BusyPorts);
        set
        {
            var list = new SortedSet<int>();
            foreach (var part in value.Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries))
            {
                var ends = part.Split('-');
                if (ends.Length > 2 || !int.TryParse(ends[0], out int a) || !int.TryParse(ends[^1], out int b) || a < 1 || b < a || b > 200) throw new DomainException(Tr.T("Порты записываются так: 1, 2, 10-16."));
                for (int n = a; n <= b; n++) list.Add(n);
            }
            Info(Tr.T("Занятые порты"), string.Join(", ", list) == Busy, i => i with { BusyPorts = [.. list] });
        }
    }
    public string PoeText => IsFeeder && S.Devices.ContainsKey(id) && Vm.Net.Budget(D) is { } b && (b.Load > 0 || b.Budget > 0) ? MainViewModel.BudgetText(D, b) : "";

    public IReadOnlyList<Choice<Guid?>> UpsList => [new(null, Tr.T("Не от ИБП")), .. S.Devices.Values.Where(d => d.Type == DeviceType.Ups && d.Id != id && d.IsActive()).OrderBy(d => d.Number).Select(d => new Choice<Guid?>(d.Id, d.Name))];
    public bool CanUseUps => D.Type is DeviceType.Switch or DeviceType.Recorder or DeviceType.Server && UpsList.Count > 1;
    public Guid? UpsId { get => I.UpsId; set => Info(Tr.T("Питание от ИБП"), value == I.UpsId, i => i with { UpsId = value }); }
    public bool IsUps => D.Type == DeviceType.Ups;
    public double? TargetHours { get => I.TargetHours; set => Info(Tr.T("Время автономной работы"), Same(value, I.TargetHours), i => i with { TargetHours = value is null or > 0 ? value : throw new DomainException(Tr.T("Время должно быть больше нуля.")) }); }
    public string Battery => I.BatteryModelId is { } b && S.Models.TryGetValue(b, out var m) ? m.Title : Tr.T("не выбран");
    public double BatteryCount { get => I.BatteryCount; set => Info(Tr.T("Аккумуляторы"), (int)value == I.BatteryCount, i => i with { BatteryCount = value is >= 0 and <= 100 && value == Math.Floor(value) ? (int)value : throw new DomainException(Tr.T("Число аккумуляторов — целое, от 0 до 100.")) }); }
    public string UpsText => IsUps && S.Devices.ContainsKey(id) ? Vm.UpsText(D) : "";

    // ---------- Шкаф ----------

    public bool IsCabinet => D.Type == DeviceType.Cabinet;
    public double? RackU { get => I.RackU; set => Info(Tr.T("Место в шкафу"), (int?)value == I.RackU, i => i with { RackU = value is null ? null : value is >= 1 and <= 60 ? (int)value : throw new DomainException(Tr.T("Юнит — от 1 до 60.")) }); }
    public bool RackRear { get => I.RackRear; set => Info(Tr.T("Сторона крепления"), value == I.RackRear, i => i with { RackRear = value }); }
    public string Contents
    {
        get
        {
            if (!IsCabinet) return "";
            var inside = S.Devices.Values.Where(d => d.CabinetId == id).OrderBy(d => d.Type).ThenBy(d => d.Number).Select(d => d.Name).ToList();
            return inside.Count == 0 ? Tr.T("В шкафу пусто. Выберите инструмент оборудования и щёлкните по шкафу.") : Tr.F($"В шкафу: {string.Join(", ", inside)}");
        }
    }

    // ---------- Модернизация ----------

    public IReadOnlyList<Choice<Supply>> Supplies { get; } = [.. Enum.GetValues<Supply>().Select(x => new Choice<Supply>(x, Tr.Text(Statuses.Name(x))))];
    public IReadOnlyList<Choice<Condition>> Conditions { get; } = [.. Enum.GetValues<Condition>().Select(x => new Choice<Condition>(x, Tr.Text(Statuses.Name(x))))];
    public IReadOnlyList<Choice<Work>> Works { get; } = [.. Enum.GetValues<Work>().Select(x => new Choice<Work>(x, Tr.Text(Statuses.Name(x))))];
    // Для оборудования объекта монтаж по умолчанию не назначается.
    public Supply Supply { get => I.Supply; set => Info(Tr.T("Источник поставки"), value == I.Supply, i => i with { Supply = value, Work = value == Supply.Existing && i.Work == Work.Install ? Work.None : value != Supply.Existing && i.Work == Work.None ? Work.Install : i.Work, Condition = value == Supply.Existing && i.Condition == Condition.New ? Condition.Working : i.Condition }); }
    public Condition Condition { get => I.Condition; set => Info(Tr.T("Состояние"), value == I.Condition, i => i with { Condition = value }); }
    public Work Work { get => I.Work; set => Set(Tr.T("Назначенная работа"), value == I.Work, s => EquipmentEditor.SetWork(s, id, value)); }
    public string Place { get => I.Place; set => Info(Tr.T("Место"), value.Trim() == I.Place, i => i with { Place = value.Trim() }); }
    public string ExternalId { get => I.ExternalId ?? ""; set => Info(Tr.T("Идентификатор"), value.Trim() == ExternalId, i => i with { ExternalId = value.Trim() is { Length: > 0 } t ? t : null }); }
    public bool CanReplace => D.IsActive() && D.WasBefore();
    public string ReplaceText => string.Join("\n", new[]
    {
        I.ReplacesId is { } old && S.Devices.TryGetValue(old, out var o) ? Tr.F($"Заменяет: {o.Name}, {S.ModelOf(o)?.Title ?? Tr.T("без модели")}") : "",
        S.Devices.Values.FirstOrDefault(d => d.Info.ReplacesId == id) is { } next ? Tr.F($"Заменяется на: {next.Name}, {S.ModelOf(next)?.Title ?? Tr.T("без модели")}") : "",
    }.Where(x => x.Length > 0));
    public bool HasReplace => ReplaceText.Length > 0;

    private static double Plus(double v) => v >= 0 ? v : throw new DomainException(Tr.T("Нужно неотрицательное число."));
}

public sealed class NodeProperties(MainViewModel vm, Guid id) : PropertiesBase(vm)
{
    private RouteNode N => S.Nodes.TryGetValue(id, out var n) ? n : new(id, default, 0, 0, 0);

    public double X { get => N.X; set => Set(Tr.T("Перемещение узла"), Same(value, N.X), s => RouteEditor.MoveNode(s, id, new(value, s.Nodes[id].Y))); }
    public double Y { get => N.Y; set => Set(Tr.T("Перемещение узла"), Same(value, N.Y), s => RouteEditor.MoveNode(s, id, new(s.Nodes[id].X, value))); }
    private RouteSegment? Shaft => S.Segments.Values.FirstOrDefault(x => (x.NodeA == id || x.NodeB == id) && Calculator.IsShaft(S, x));
    public bool IsShaft => Shaft is not null;
    public string ShaftText => Shaft is { } x ? Tr.F($"Переход: {S.FloorTitle(S.Nodes[x.NodeA].FloorId)} ↔ {S.FloorTitle(S.Nodes[x.NodeB].FloorId)}\nДлина: {Calculator.SegmentLength(S, x):0.##} м, кабелей: {RouteEditor.LinesThrough(S, x.Id).Count}") : "";
    public double? ShaftLength
    {
        get => Shaft?.FixedLength;
        set
        {
            if (Shaft is not { } x) return;
            if (value is <= 0) throw new DomainException(Tr.T("Длина перехода должна быть больше нуля."));
            Set(Tr.T("Длина перехода"), Same(value, x.FixedLength), s => s with { Segments = s.Segments.SetItem(x.Id, s.Segments[x.Id] with { FixedLength = value }) });
        }
    }
    public double Z { get => N.Z; set => Set(Tr.T("Высота узла"), Same(value, N.Z), s => s with { Nodes = s.Nodes.SetItem(id, s.Nodes[id] with { Z = value }) }); }
}

public sealed class SegmentProperties(MainViewModel vm, Guid id) : PropertiesBase(vm)
{
    private RouteSegment? Seg => S.Segments.GetValueOrDefault(id);

    public bool IsHorizontal => Seg is { } x && !Calculator.IsVertical(S, x);
    public string Kind => IsHorizontal ? Tr.T("Участок трассы") : Tr.T("Вертикальный участок");
    public string Length => Seg is { } x ? Tr.F($"Полная длина: {Calculator.SegmentLength(S, x):0.###} м") : "";
    public double PlanLength { get => Seg is { } x ? Calculator.PlanLength(S, x) : 0; set => Set(Tr.T("Длина участка"), Same(value, PlanLength), s => RouteEditor.SetSegmentPlanLength(s, id, value)); }

    public string Heights => Seg is { } x ? Tr.F($"{S.Position(x.NodeA).Z:0.##} → {S.Position(x.NodeB).Z:0.##} м") : "";

    /// <summary>Высота прокладки; пусто для наклонного участка, пока высота не задана одинаковой.</summary>
    public double? Height
    {
        get => Seg is { } x && Same(S.Position(x.NodeA).Z, S.Position(x.NodeB).Z) ? S.Position(x.NodeA).Z : null;
        set
        {
            if (value is not { } z || Same(value, Height) || Seg is not { } old) return;
            var (a, b) = (S.Position(old.NodeA).Xy, S.Position(old.NodeB).Xy);
            Vm.Try(Tr.T("Высота участка"), s => RouteEditor.SetSegmentHeight(s, id, z));
            // Участок мог быть пересоздан вместе со стояками: выделение переходит на его замену.
            if (Seg is null && S.Segments.Values.FirstOrDefault(x => S.Position(x.NodeA).Xy == a && S.Position(x.NodeB).Xy == b && Same(S.Position(x.NodeA).Z, z)) is { } now)
                Vm.Selection = new(SelectionKind.Segment, now.Id);
        }
    }

    public bool IsTray { get => Seg?.Kind == SegmentKind.Tray; set => Set(value ? Tr.T("Общий лоток") : Tr.T("Снят признак лотка"), value == IsTray, s => RouteEditor.SetSegmentKind(s, id, value ? SegmentKind.Tray : SegmentKind.Cable, Vm.TrayTypeId == default ? null : Vm.TrayTypeId)); }

    public IReadOnlyList<Choice<Guid>> TrayTypes => Vm.TrayTypes;
    public Guid TrayTypeId
    {
        get => Seg?.TrayTypeId ?? default;
        set => Set(Tr.T("Тип лотка"), value == TrayTypeId || !IsTray, s => s with { Segments = s.Segments.SetItem(id, s.Segments[id] with { TrayTypeId = value == default ? null : value }) });
    }
    public string Fill
    {
        get
        {
            if (Vm.Editor.Result.Trays.FirstOrDefault(t => t.SegmentId == id) is not { Type: { } type } t) return "";
            if (t.Fill is not { } f) return Tr.T("Заполнение не проверено: у кабеля не задано сечение");
            return Tr.F($"Заполнение {f:0.#} % при пределе {type.FillLimit:0.#} %") + (t.Overfilled ? Tr.F($"\nНужно сечение {t.Required:0} мм²{(t.Suggested is { } g ? Tr.F($", подходит «{g.Name}»") : "")}") : "");
        }
    }

    /// <summary>Лоток уже есть на объекте: не закупается и не монтируется.</summary>
    public bool IsExisting { get => Seg?.Existing == true; set => Set(value ? Tr.T("Лоток уже на объекте") : Tr.T("Новый лоток"), value == IsExisting, s => s with { Segments = s.Segments.SetItem(id, s.Segments[id] with { Existing = value }) }); }

    public bool IsPinned { get => Seg?.Pinned == true; set => Set(value ? Tr.T("Закрепление участка") : Tr.T("Открепление участка"), value == IsPinned, s => RouteEditor.SetPinned(s, id, value)); }

    public string Lines
    {
        get
        {
            var lines = RouteEditor.LinesThrough(S, id);
            if (lines.Count == 0 || Seg is not { } x) return Tr.T("Кабелей нет");
            return Tr.F($"Кабелей: {lines.Count}, всего по участку {lines.Count * Calculator.SegmentLength(S, x):0.##} м\n{string.Join(", ", lines.Select(l => l.Name))}");
        }
    }
}

public sealed class LineProperties(MainViewModel vm, Guid id) : PropertiesBase(vm)
{
    private CableLine? L => S.Lines.GetValueOrDefault(id);
    private void Change(string title, bool same, Func<CableLine, CableLine> f) => Set(title, same, s => s with { Lines = s.Lines.SetItem(id, f(s.Lines[id])) });

    public string Name { get => L?.Name ?? ""; set { if (!string.IsNullOrWhiteSpace(value)) Change(Tr.T("Маркировка линии"), value == L?.Name, l => l with { Name = value.Trim() }); } }
    public string Route => L is { } l ? $"{S.Devices[l.FromDeviceId].Name} → {S.Devices[l.ToDeviceId].Name}" : "";
    public IReadOnlyList<Choice<Guid>> CableTypes => Vm.CableTypes;
    public Guid CableTypeId { get => L?.CableTypeId ?? default; set { if (value != default) Change(Tr.T("Тип кабеля"), value == L?.CableTypeId, l => l with { CableTypeId = value }); } }
    public IReadOnlyList<Choice<SystemKind?>> SystemsList { get; } = SystemChoices(false);
    public SystemKind? OwnSystem { get => L?.OwnSystem; set => Change(Tr.T("Система линии"), value == L?.OwnSystem, l => l with { OwnSystem = value }); }
    public IReadOnlyList<Choice<SlackMode?>> Modes { get; } =
    [
        new(null, Tr.T("Как в проекте")), new(SlackMode.Combined, Tr.T("Процент и концы")), new(SlackMode.Percent, Tr.T("Только процент")),
        new(SlackMode.Fixed, Tr.T("Только концы")), new(SlackMode.Individual, Tr.T("Своё значение")),
    ];
    public SlackMode? Mode { get => L?.Mode; set => Change(Tr.T("Режим запаса"), value == L?.Mode, l => l with { Mode = value }); }
    private SlackMode Effective => L?.Mode ?? S.Slack.Mode;
    public bool UsesPercent => Effective is SlackMode.Combined or SlackMode.Percent or SlackMode.Individual;
    public bool UsesEnds => Effective is SlackMode.Combined or SlackMode.Fixed;
    public bool UsesOwn => Effective is SlackMode.Individual;
    public double? Percent { get => L?.Percent; set => Change(Tr.T("Процент запаса"), Same(value, L?.Percent), l => l with { Percent = NotNegative(value) }); }
    public double? EndA { get => L?.EndA; set => Change(Tr.T("Запас в начале"), Same(value, L?.EndA), l => l with { EndA = NotNegative(value) }); }
    public double? EndB { get => L?.EndB; set => Change(Tr.T("Запас в конце"), Same(value, L?.EndB), l => l with { EndB = NotNegative(value) }); }
    public double Own { get => L?.IndividualSlack ?? 0; set => Change(Tr.T("Запас линии"), Same(value, L?.IndividualSlack), l => l with { IndividualSlack = NotNegative(value)!.Value }); }

    // ---------- Порты ----------

    public bool IsNetwork => L is { } l && S.CableTypes[l.CableTypeId].IsNetwork;
    public bool IsFiber => L is { } l && S.CableTypes[l.CableTypeId].Medium == CableMedium.Fiber;
    public string FromCaption => L is { } l ? Tr.F($"Порт в начале ({S.Devices[l.FromDeviceId].Name})") : "";
    public string ToCaption => L is { } l ? Tr.F($"Порт в конце ({S.Devices[l.ToDeviceId].Name})") : "";
    public IReadOnlyList<Choice<PortRef?>> FromPorts => Ports(true);
    public IReadOnlyList<Choice<PortRef?>> ToPorts => Ports(false);
    public PortRef? FromPort { get => L?.FromPort; set => Set(Tr.T("Порт линии"), value == L?.FromPort, s => NetworkEditor.SetPort(s, id, true, value)); }
    public PortRef? ToPort { get => L?.ToPort; set => Set(Tr.T("Порт линии"), value == L?.ToPort, s => NetworkEditor.SetPort(s, id, false, value)); }

    private IReadOnlyList<Choice<PortRef?>> Ports(bool from)
    {
        if (L is not { } l || !IsNetwork) return [];
        var net = Vm.Net;
        var far = S.Devices[from ? l.ToDeviceId : l.FromDeviceId];
        var own = from ? l.FromPort : l.ToPort;
        var list = new List<Choice<PortRef?>> { new(null, net.End(l, from) is { } auto && own is null ? Tr.F($"порт {auto.Number} (единственный)") : Tr.Text(Tables.PortNotChosen)) };
        foreach (var p in net.Choices(l, from))
        {
            bool mine = p.Ref == own;
            if (!mine && !net.IsFree(p.Ref)) continue;
            string? why = net.Mismatch(p, l, far);
            if (!mine && why is not null && why.StartsWith("кабель", StringComparison.Ordinal)) continue;
            list.Add(new(p.Ref, Tr.F($"{S.Devices[p.Ref.DeviceId].Name}, порт {p.Ref.Number}{(why is null ? "" : $" — {Tr.Text(why)}")}")));
        }
        // Назначенный порт мог исчезнуть после смены модели: он остаётся в списке, чтобы его было видно.
        if (own is { } lost && list.All(c => c.Value != lost)) list.Add(new(lost, Tr.F($"порт {lost.Number} — недоступен")));
        return list;
    }

    public string Trace
    {
        get
        {
            if (L is not { } l || !IsNetwork) return "";
            var end = new[] { l.FromDeviceId, l.ToDeviceId }.FirstOrDefault(d => NetworkMap.NeedsPort(S.Devices[d].Type) && S.Devices[d].Type != DeviceType.Switch);
            return end == default ? "" : Tr.F($"Путь: {Vm.Net.Trace(end).Text}");
        }
    }
    public string Sfp => L?.SfpModelId is { } m && S.Models.TryGetValue(m, out var x) ? Tr.F($"SFP-модули: 2 × {x.Title}") : Tr.T("SFP-модули не выбраны");
    public string LimitText => L is { } l && Vm.Editor.Result.Lines.FirstOrDefault(r => r.Line.Id == id) is { } r ? Tr.F($"Для предела: трасса и концы {Tr.Text(Tables.LimitText(S, r))} м. {S.CableTypes[l.CableTypeId].LimitSource}") : "";

    public string Formula
    {
        get
        {
            if (L is not { } l) return "";
            var r = Calculator.Calculate(S, l);
            string parts = UsesOwn ? $"{r.Net:0.##} × {1 + r.Percent / 100:0.00##} + {r.Individual:0.##}" : $"{r.Net:0.##} × {1 + r.Percent / 100:0.00##} + {r.EndA:0.##} + {r.EndB:0.##}";
            return Tr.F($"{parts} = {r.Total:0.##} м");
        }
    }

    private static double? NotNegative(double? v) => v is < 0 ? throw new DomainException(Tr.T("Запас не может быть отрицательным.")) : v;
}

public sealed class CheckProperties(MainViewModel vm, Guid id) : PropertiesBase(vm)
{
    public double Known
    {
        get => Vm.FindCheck(id)?.Check.LengthMeters ?? 0;
        set { if (Vm.FindCheck(id) is { } x) Set(Tr.T("Контрольный размер"), Same(value, x.Check.LengthMeters), s => PlanGeometry.SetCheckLength(s, x.Plan.Id, id, value)); }
    }

    public string Result => Vm.FindCheck(id) is not { } x ? ""
        : Tr.F($"По плану: {x.Plan.Measured(x.Check):0.##} м\nРасхождение: {x.Plan.Deviation(x.Check):0.##} %, {(x.Plan.IsOutOfTolerance(x.Check) ? Tr.T("больше допуска") : Tr.T("в пределах допуска"))} {PlanGeometry.ScaleTolerancePercent:0.##} %");
}

public sealed class PlanObjectProperties(MainViewModel vm, Guid id) : PropertiesBase(vm)
{
    private PlanObject? O => S.PlanObjects.GetValueOrDefault(id);
    private void Change(string title, bool same, Func<PlanObject, PlanObject> f) => Set(title, same, s => s with { PlanObjects = s.PlanObjects.SetItem(id, f(s.PlanObjects[id])) });

    public string Kind => O is { } o ? Tr.Text(PlanObject.KindName(o.Kind)) : "";
    public string Name { get => O?.Name ?? ""; set { if (!string.IsNullOrWhiteSpace(value)) Change(Tr.T("Название объекта"), value == O?.Name, o => o with { Name = value.Trim() }); } }
    public bool IsPoint => O?.Kind == PlanObjectKind.WifiPoint;
    public bool IsZone => O?.Kind == PlanObjectKind.Zone;
    public string HeightName => O?.Kind switch { PlanObjectKind.Zone => Tr.T("Высота наблюдения, м"), PlanObjectKind.WifiPoint => Tr.T("Высота точки, м"), _ => Tr.T("Высота, м") };
    public IReadOnlyList<Choice<ViewLevel>> Purposes { get; } = [.. Enum.GetValues<ViewLevel>().Where(l => l != ViewLevel.None).Select(l => new Choice<ViewLevel>(l, Tr.Text(Coverage.LevelName(l))))];
    public ViewLevel Purpose { get => O?.Purpose ?? ViewLevel.Recognition; set => Change(Tr.T("Назначение зоны"), value == Purpose, o => o with { Purpose = value }); }
    public bool Dark { get => O?.Dark == true; set => Change(Tr.T("Освещение зоны"), value == Dark, o => o with { Dark = value }); }
    public double? Measured { get => O?.MeasuredDbm; set => Change(Tr.T("Измеренный уровень"), Same(value, O?.MeasuredDbm), o => o with { MeasuredDbm = value is null or (>= -120 and <= 0) ? value : throw new DomainException(Tr.T("Уровень — от −120 до 0 дБм.")) }); }
    public string WifiText
    {
        get
        {
            if (O is not { Kind: PlanObjectKind.WifiPoint } o) return "";
            var w = Wifi.At(S, o);
            return (w.Dbm is { } v ? Tr.F($"{v:0.#} дБм, {(w.Measured ? Tr.T("измерено") : Tr.T("расчётная оценка"))}. ") : "") + (w.Ok switch { true => Tr.T("Порог выполнен."), false => Tr.T("Ниже порога."), _ => Tr.T("Проверка не выполнена, не хватает данных: ") }) + string.Join("; ", Tr.Text(w.Missing));
        }
    }
    public string ZoneText => O is { Kind: PlanObjectKind.Zone } o ? Vm.Zone(o) is var z ? Tr.F($"Видно {z.Map.Percent:0.#} %, слепая часть {z.Map.Blind:0.#} м²\nПерекрытие камер {z.Map.Overlap:0.#} м²\n{Tr.Text(Coverage.LevelName(o.Purpose))}: {(o.Area > 0 ? 100 * z.Map.AtLeast(o.Purpose) / o.Area : 0):0.#} %{(z.Missing.Count > 0 ? Tr.T("\nДанные неполные: ") + string.Join(", ", z.Missing.Take(3).Select(m => $"{m.Camera.Name} — {Tr.Text(m.What)}")) : "")}\nПороги: {S.SourceOf(RuleKey.DoriDetection)}") : "" : "";
    public bool Resizable => O is { } o && !IsPoint && (o.IsLine || ProjectCommands.IsRectangle(o));
    public bool HasDepth => O is { IsLine: false, Kind: not PlanObjectKind.WifiPoint } o && ProjectCommands.IsRectangle(o);
    public bool HasSize => O?.Kind is PlanObjectKind.Wall or PlanObjectKind.Passage;
    public string SizeName => O?.Kind == PlanObjectKind.Wall ? Tr.T("Толщина, м") : Tr.T("Ширина прохода, м");
    public string WidthName => O is { IsLine: true } ? Tr.T("Длина, м") : Tr.T("Ширина, м");
    public double Width { get => O is { Points.Length: > 1 } o ? o.Points[0].DistanceTo(o.Points[1]) : 0; set => Set(Tr.T("Размер объекта"), Same(value, Width), s => ProjectCommands.ResizeObject(s, id, value, HasDepth ? Depth : null)); }
    public double Depth { get => HasDepth ? O!.Points[0].DistanceTo(O.Points[3]) : 0; set => Set(Tr.T("Размер объекта"), Same(value, Depth), s => ProjectCommands.ResizeObject(s, id, Width, value)); }
    public double Height { get => O?.Height ?? 0; set => Change(Tr.T("Высота объекта"), Same(value, Height), o => o with { Height = Positive(value) }); }
    public double Size { get => O?.Size ?? 0; set => Change(Tr.T("Толщина объекта"), Same(value, Size), o => o with { Size = Positive(value) }); }
    public string Area => O is { IsLine: false, Kind: not PlanObjectKind.WifiPoint } o ? Tr.F($"Площадь: {o.Area:0.##} м²{(Vm.Plan is { ScaleConfirmed: false } ? Tr.T(" (предварительно)") : "")}") : "";
    private static double Positive(double v) => v > 0 ? v : throw new DomainException(Tr.T("Размер должен быть больше нуля."));
}
