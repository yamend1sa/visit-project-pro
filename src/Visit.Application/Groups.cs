using System.Collections.Immutable;
using Visit.Core;

namespace Visit.Application;

/// <summary>Выделенная группа: устройства и объекты плана.</summary>
public sealed record Group(ImmutableHashSet<Guid> Devices, ImmutableHashSet<Guid> Objects)
{
    public static readonly Group Empty = new([], []);
    public int Count => Devices.Count + Objects.Count;

    /// <summary>Всё, что показано на этаже. Оборудование внутри шкафа отдельно не выделяется.</summary>
    public static Group OfFloor(ProjectState s, Guid floorId, Func<Device, bool>? device = null, Func<PlanObject, bool>? item = null) =>
        new([.. s.Devices.Values.Where(d => d.FloorId == floorId && !Hidden(s, d) && (device?.Invoke(d) ?? true)).Select(d => d.Id)],
            [.. s.PlanObjects.Values.Where(o => o.FloorId == floorId && (item?.Invoke(o) ?? true)).Select(o => o.Id)]);

    /// <summary>Часть группы, которая ещё есть в проекте.</summary>
    public Group In(ProjectState s) => Devices.All(s.Devices.ContainsKey) && Objects.All(s.PlanObjects.ContainsKey) ? this
        : new([.. Devices.Where(s.Devices.ContainsKey)], [.. Objects.Where(s.PlanObjects.ContainsKey)]);

    public static bool Hidden(ProjectState s, Device d) => d.CabinetId is { } id && s.Devices.TryGetValue(id, out var c) && EquipmentEditor.InsideOf(d, c);
}

/// <summary>Действия над группой. Каждое — одна правка проекта.</summary>
public static class GroupCommands
{
    /// <summary>Сдвигает группу. Трассы между её устройствами идут вместе с ней, трассы наружу тянутся.</summary>
    public static ProjectState Move(ProjectState s, Group g, double dx, double dy)
    {
        if (dx == 0 && dy == 0) return s;
        var inner = s.Lines.Values.Where(l => g.Devices.Contains(l.FromDeviceId) && g.Devices.Contains(l.ToDeviceId)).ToList();
        var nodes = g.Devices.Select(s.NodeOf).OfType<RouteNode>().SelectMany(n => RouteEditor.Stack(s, n.Id)).ToHashSet();
        // Изгиб уходит с группой, если к нему подходят только её трассы и он не закреплён и не ведёт на другой этаж.
        var own = inner.SelectMany(l => l.Path).Select(p => p.SegmentId).Except(s.Lines.Values.Except(inner).SelectMany(l => l.Path).Select(p => p.SegmentId)).ToHashSet();
        var still = s.Segments.Values.Where(x => !own.Contains(x.Id) || x.Pinned || x.Kind == SegmentKind.Shaft).SelectMany(x => new[] { x.NodeA, x.NodeB }).ToHashSet();
        foreach (var id in own.Select(x => s.Segments[x]).SelectMany(x => new[] { x.NodeA, x.NodeB }).Distinct())
            if (!nodes.Contains(id) && RouteEditor.Stack(s, id) is var stack && !stack.Any(n => still.Contains(n) || s.Nodes[n].DeviceId is not null)) nodes.UnionWith(stack);

        s = RouteEditor.MoveNodes(s, nodes, dx, dy);
        var devices = s.Devices.ToBuilder();
        foreach (var id in g.Devices.Where(id => s.NodeOf(id) is null)) devices[id] = devices[id] with { X = devices[id].X + dx, Y = devices[id].Y + dy };
        s = s with { Devices = devices.ToImmutable() };
        foreach (var id in g.Objects) s = ProjectCommands.MoveObject(s, id, dx, dy);
        return s;
    }

    public static ProjectState Delete(ProjectState s, Group g)
    {
        foreach (var id in g.Devices) s = RouteEditor.DeleteDevice(s, id);
        return s with { PlanObjects = s.PlanObjects.RemoveRange(g.Objects) };
    }
}

/// <summary>Результат вставки. Notes — что не перенесено и почему.</summary>
public sealed record Pasted(ProjectState State, Group Group, int Lines, IReadOnlyList<string> Notes);

/// <summary>Скопированная группа. Хранит проект таким, каким он был при копировании, поэтому вставляется и после правок, и в другой проект.</summary>
public sealed class Clip
{
    private readonly ProjectState _from;
    private readonly List<Device> _devices;
    private readonly List<PlanObject> _objects;

    public Clip(ProjectState s, Group g)
    {
        _from = s;
        // Шкаф копируется вместе с содержимым.
        _devices = [.. s.Devices.Values.Where(d => g.Devices.Contains(d.Id) || d.CabinetId is { } c && g.Devices.Contains(c)).OrderBy(d => d.Number)];
        _objects = [.. s.PlanObjects.Values.Where(o => g.Objects.Contains(o.Id)).OrderBy(o => o.Name, StringComparer.CurrentCulture)];
        if (_devices.Count + _objects.Count == 0) throw new DomainException("Выделите устройства или объекты плана.");
        FloorId = _devices.Count > 0 ? _devices[0].FloorId : _objects[0].FloorId;
    }

    public Guid ProjectId => _from.Id;
    public Guid FloorId { get; }
    public int Count => _devices.Count + _objects.Count;

    /// <summary>Середина группы на её этаже, м.</summary>
    public Point2 Center
    {
        get
        {
            var all = _devices.Select(d => new Point2(d.X, d.Y)).Concat(_objects.SelectMany(o => o.Points)).ToList();
            return new((all.Min(p => p.X) + all.Max(p => p.X)) / 2, (all.Min(p => p.Y) + all.Max(p => p.Y)) / 2);
        }
    }

    /// <summary>Вставляет копию со сдвигом. Идентификаторы и номера новые; адреса, порты и данные учёта не повторяются.</summary>
    public Pasted Paste(ProjectState s, Guid floorId, double dx, double dy)
    {
        var from = _from;
        bool home = s.Id == from.Id;
        var notes = new List<string>();
        var ids = _devices.ToDictionary(d => d.Id, _ => Guid.NewGuid());
        var elements = ids.ToDictionary(); // старый элемент → новый, для условий сложности
        Guid? Ours(Guid? id) => id is { } x && ids.TryGetValue(x, out var y) ? y : null;

        // ---------- Устройства ----------
        var names = s.Devices.Values.Select(d => d.Name).ToHashSet(StringComparer.CurrentCultureIgnoreCase);
        var next = s.Devices.Values.GroupBy(d => d.Type).ToDictionary(g => g.Key, g => g.Max(d => d.Number));
        var differ = new SortedSet<string>(StringComparer.CurrentCulture);
        var modules = _from.Models;
        Guid? Model(Guid? id)
        {
            if (id is not { } x || !modules.TryGetValue(x, out var m)) return null;
            if (s.Models.TryGetValue(x, out var own)) { if (!home && !own.Specs.SequenceEqual(m.Specs)) differ.Add(m.Title); return x; }
            s = EquipmentEditor.AddModel(s, m with { PhotoId = null }, m.PhotoId is { } photo ? from.Attachments.GetValueOrDefault(photo) : null);
            return x;
        }
        foreach (var d in _devices)
        {
            int number = next[d.Type] = next.GetValueOrDefault(d.Type) + 1;
            var i = d.Info;
            var copy = d with
            {
                Id = ids[d.Id], Number = number, FloorId = floorId, X = d.X + dx, Y = d.Y + dy, CabinetId = Ours(d.CabinetId),
                Name = d.Name == $"{EquipmentEditor.TypeName(d.Type)} {d.Number}" ? Free($"{EquipmentEditor.TypeName(d.Type)} {number}", names) : Free(d.Name, names),
                Info = i with
                {
                    ModelId = Model(i.ModelId), BatteryModelId = Model(i.BatteryModelId), UpsId = Ours(i.UpsId),
                    NetworkId = i.NetworkId is { } n && s.Networks.ContainsKey(n) ? n : null, Ip = null, BusyPorts = [], OtherLoadW = 0,
                    ExternalId = null, ReplacesId = null, MovedFrom = null, RackU = Ours(d.CabinetId) is null ? null : i.RackU,
                    // Перенос и замена относятся к исходному устройству.
                    Work = i.Work is Work.Move or Work.Replace ? i.Supply == Supply.Existing ? Work.None : Work.Install : i.Work,
                },
            };
            s = s with { Devices = s.Devices.Add(copy.Id, copy) };
        }

        // ---------- Трассы ----------
        bool Near(CableLine l) => l.Path.All(p => from.Segments[p.SegmentId] is var x && from.Nodes[x.NodeA].FloorId == FloorId && from.Nodes[x.NodeB].FloorId == FloorId);
        var touching = from.Lines.Values.Where(l => ids.ContainsKey(l.FromDeviceId) || ids.ContainsKey(l.ToDeviceId)).ToList();
        var both = touching.Where(l => ids.ContainsKey(l.FromDeviceId) && ids.ContainsKey(l.ToDeviceId)).ToList();
        var lines = both.Where(Near).OrderBy(l => l.Number).ToList();
        var nodes = new Dictionary<Guid, Guid>();
        foreach (var id in lines.SelectMany(l => l.Path).Select(p => p.SegmentId).Distinct())
        {
            var x = from.Segments[id];
            var copy = new RouteSegment(Guid.NewGuid(), Node(x.NodeA), Node(x.NodeB), x.Kind) { TrayTypeId = Tray(x.TrayTypeId) };
            elements[id] = copy.Id;
            s = s with { Segments = s.Segments.Add(copy.Id, copy) };
        }
        Guid Node(Guid id)
        {
            if (nodes.TryGetValue(id, out var known)) return known;
            var n = from.Nodes[id];
            var (p, z) = from.Position(n);
            var copy = new RouteNode(nodes[id] = Guid.NewGuid(), floorId, p.X + dx, p.Y + dy, z, Ours(n.DeviceId));
            s = s with { Nodes = s.Nodes.Add(copy.Id, copy) };
            return copy.Id;
        }
        Guid? Tray(Guid? id)
        {
            if (id is not { } x || !from.TrayTypes.TryGetValue(x, out var t)) return null;
            if (s.TrayTypes.ContainsKey(x)) return x;
            if (s.TrayTypes.Values.FirstOrDefault(y => y.Name == t.Name) is { } same) return same.Id;
            s = s with { TrayTypes = s.TrayTypes.Add(x, t with { Order = s.TrayTypes.Values.Select(y => y.Order).DefaultIfEmpty().Max() + 1 }) };
            return x;
        }
        Guid Cable(Guid id)
        {
            var c = from.CableTypes[id];
            if (s.CableTypes.ContainsKey(id)) return id;
            if (s.CableTypes.Values.FirstOrDefault(y => y.Name == c.Name) is { } same) return same.Id;
            s = s with { CableTypes = s.CableTypes.Add(id, c with { Order = s.CableTypes.Values.Select(y => y.Order).DefaultIfEmpty().Max() + 1 }) };
            return id;
        }
        int last = s.Lines.Values.Select(l => l.Number).DefaultIfEmpty().Max();
        var marks = s.Lines.Values.Select(l => l.Name).ToHashSet(StringComparer.CurrentCultureIgnoreCase);
        foreach (var l in lines)
        {
            var copy = l with
            {
                Id = Guid.NewGuid(), Number = ++last, Name = l.Name == $"Л{l.Number}" ? Free($"Л{last}", marks) : Free(l.Name, marks), FromDeviceId = ids[l.FromDeviceId], ToDeviceId = ids[l.ToDeviceId],
                CableTypeId = Cable(l.CableTypeId), Path = [.. l.Path.Select(p => new LinePass(elements[p.SegmentId], p.Forward))], FromPort = null, ToPort = null, SfpModelId = Model(l.SfpModelId),
            };
            elements[l.Id] = copy.Id;
            s = s with { Lines = s.Lines.Add(copy.Id, copy) };
        }

        // ---------- Объекты плана, видео и архив ----------
        var added = ImmutableHashSet.CreateBuilder<Guid>();
        var titles = s.PlanObjects.Values.Select(o => o.Name).ToHashSet(StringComparer.CurrentCultureIgnoreCase);
        foreach (var o in _objects)
        {
            var copy = o with { Id = Guid.NewGuid(), FloorId = floorId, Name = Free(o.Name, titles), Points = [.. o.Points.Select(p => new Point2(p.X + dx, p.Y + dy))], MeasuredDbm = null };
            added.Add(elements[o.Id] = copy.Id);
            s = s with { PlanObjects = s.PlanObjects.Add(copy.Id, copy) };
        }
        foreach (var v in from.Streams.Values.Where(v => ids.ContainsKey(v.CameraId)))
        {
            var copy = v with { Id = Guid.NewGuid(), CameraId = ids[v.CameraId], RecorderId = Ours(v.RecorderId), Name = v.Name == from.Devices[v.CameraId].Name ? s.Devices[ids[v.CameraId]].Name : v.Name };
            s = s with { Streams = s.Streams.Add(copy.Id, copy) };
        }
        foreach (var x in from.Storages.Values.Where(x => ids.ContainsKey(x.RecorderId)))
        {
            var copy = x with { Id = Guid.NewGuid(), RecorderId = ids[x.RecorderId], DiskModelId = Model(x.DiskModelId) };
            s = s with { Storages = s.Storages.Add(copy.Id, copy) };
        }
        var conditions = from.Marks.Values.Where(m => elements.ContainsKey(m.ElementId)).ToList();
        if (home) s = s with { Marks = s.Marks.AddRange(conditions.Select(m => m with { Id = Guid.NewGuid(), ElementId = elements[m.ElementId] }).Select(m => KeyValuePair.Create(m.Id, m))) };

        // ---------- Что не перенесено ----------
        if (touching.Count > both.Count) notes.Add($"Линии к устройствам вне группы не скопированы: {touching.Count - both.Count}.");
        if (both.Count > lines.Count) notes.Add($"Линии через другие этажи не скопированы: {both.Count - lines.Count}.");
        int addresses = _devices.Count(d => !string.IsNullOrEmpty(d.Info.Ip));
        if (addresses > 0) notes.Add($"IP-адреса не скопированы: {addresses}. Назначьте новые.");
        if (lines.Any(l => l.FromPort is not null || l.ToPort is not null) || from.Links.Values.Any(k => ids.ContainsKey(k.A.DeviceId) || ids.ContainsKey(k.B.DeviceId))) notes.Add("Назначения портов, патч-корды и радиоканалы не скопированы.");
        if (_devices.Any(d => d.Info.BusyPorts.Length > 0 || d.Info.OtherLoadW > 0)) notes.Add("Занятые порты и нагрузка оборудования вне проекта не скопированы.");
        if (_devices.Any(d => d.Info.UpsId is not null && Ours(d.Info.UpsId) is null)) notes.Add("Питание от ИБП вне группы не скопировано.");
        if (from.Streams.Values.Any(v => ids.ContainsKey(v.CameraId) && v.RecorderId is not null && Ours(v.RecorderId) is null)) notes.Add("Запись на регистратор вне группы не скопирована.");
        if (_devices.Any(d => !string.IsNullOrEmpty(d.Info.ExternalId)) || from.Facts.Values.Any(f => elements.ContainsKey(f.ElementId))) notes.Add("Учётные и серийные номера и подтверждения монтажа не скопированы.");
        if (lines.SelectMany(l => l.Path).Any(p => from.Segments[p.SegmentId].Pinned)) notes.Add("Закрепление участков не скопировано.");
        if (_objects.Any(o => o.MeasuredDbm is not null)) notes.Add("Замеры Wi-Fi не скопированы.");
        if (!home && conditions.Count > 0) notes.Add("Условия сложности работ не скопированы: они относятся к смете первого проекта.");
        if (differ.Count > 0) notes.Add($"В этом проекте уже есть свои данные моделей, взяты они: {string.Join(", ", differ)}.");
        return new(s, new([.. _devices.Where(d => !Group.Hidden(from, d)).Select(d => ids[d.Id])], added.ToImmutable()), lines.Count, notes);
    }

    /// <summary>Свободное имя: само имя либо следующий номер после него.</summary>
    private static string Free(string name, HashSet<string> taken)
    {
        if (taken.Add(name)) return name;
        string head = name.TrimEnd("0123456789".ToCharArray()), tail = name[head.Length..];
        if (tail.Length is 0 or > 6) (head, tail) = (name + " ", "1");
        for (int n = int.Parse(tail, System.Globalization.CultureInfo.InvariantCulture) + 1; ; n++)
            if (n.ToString(System.Globalization.CultureInfo.InvariantCulture).PadLeft(tail.Length, '0') is var x && taken.Add(head + x)) return head + x;
    }
}
