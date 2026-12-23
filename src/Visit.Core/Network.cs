using System.Collections.Immutable;
using System.Net;

namespace Visit.Core;

public enum PortKind { Rj45, Sfp, Bnc, Panel, Optical }

/// <param name="PoeW">Предел PoE порта, Вт: 0 — порт без PoE, null — неизвестно.</param>
public sealed record Port(PortRef Ref, PortKind Kind, double? PoeW, double? Mbps);

public enum PortState { Free, Busy, Reserved, Conflict }

/// <summary>Строка таблицы портов.</summary>
/// <param name="DemandW">Нагрузка на порту, Вт; null — неизвестна или порт не питает устройство.</param>
public sealed record PortRow(Device Owner, Port Port, PortState State, string With, Guid? LineId, double? DemandW, bool DemandUnknown)
{
    public bool Exceeded => DemandW is { } d && d > 0 && Port.PoeW is { } p && d > p + 1e-9;
    public string KindName => Port.Kind switch { PortKind.Rj45 => "RJ-45", PortKind.Sfp => "SFP", PortKind.Bnc => "BNC", PortKind.Panel => "панель", _ => "оптика" };
    public string StateName => State switch { PortState.Free => "Свободен", PortState.Busy => "Занят", PortState.Reserved => "Занят вне проекта", _ => "Назначен дважды" };
}

/// <summary>Одно соединение на пути: кабельная линия, патч-корд или радиоканал.</summary>
public sealed record Hop(Guid Id, bool IsLine, string Name, PortRef From, PortRef To);

/// <summary>Канал между двумя активными портами. Патч-панели и кроссы внутри него прозрачны.</summary>
/// <param name="B">null — путь обрывается; причина в Gap.</param>
/// <param name="Mbps">Наименьшая известная скорость; null — ни одна не задана.</param>
public sealed record Channel(PortRef A, PortRef? B, ImmutableArray<Hop> Hops, double? Mbps, ImmutableArray<string> Missing, string? Gap);

/// <summary>Бюджет PoE коммутатора. Нагрузка и бюджет приведены к порту коммутатора.</summary>
/// <param name="Known">Сумма известных нагрузок, Вт.</param>
/// <param name="Budget">Полный бюджет; null — неизвестен.</param>
/// <param name="Missing">Устройства с неизвестной мощностью.</param>
public sealed record PoeBudget(Device Source, double Known, double Other, double Reserve, double? Budget, IReadOnlyList<(Device Device, string What)> Missing)
{
    public double Load => Known + Other;
    public double Need => Load + Reserve;
    public double? Remainder => Budget - Need;
    public bool Complete => Missing.Count == 0 && Budget is not null;
    /// <summary>Перегрузка доказана уже известными нагрузками.</summary>
    public bool Exceeded => Remainder is { } r && r < -1e-9;
}

public sealed record TrunkLoad(Channel Channel, string Name, double LoadMbps, double? LimitMbps, IReadOnlyList<VideoStream> Flows)
{
    public bool Exceeded => LimitMbps is { } l && LoadMbps > l + 1e-9;
}

/// <summary>Потребность в портах шкафа или отдельного коммутатора.</summary>
/// <param name="Location">Шкаф либо коммутатор вне шкафа.</param>
public sealed record PortBalance(Device Location, int Need, int Free, int Assigned, IReadOnlyList<(CableLine Line, string Reason)> Failed)
{
    public int Deficit => Failed.Count;
}

/// <summary>Порты, соединения и нагрузки одного состояния проекта. Строится заново для каждой редакции.</summary>
public sealed class NetworkMap
{
    private readonly ProjectState _s;
    private readonly Dictionary<Guid, IReadOnlyList<Port>?> _ports = [];
    private readonly Dictionary<PortRef, List<Hop>> _hops = [];
    private readonly Dictionary<Guid, List<Channel>> _channels = [];

    public NetworkMap(ProjectState s)
    {
        _s = s;
        foreach (var d in s.Devices.Values) _ports[d.Id] = PortsOf(s, d);
        foreach (var l in s.Lines.Values.OrderBy(l => l.Number))
        {
            if (!s.CableTypes[l.CableTypeId].IsNetwork || End(l, true) is not { } a || End(l, false) is not { } b) continue;
            if (!s.Devices.ContainsKey(a.DeviceId) || !s.Devices.ContainsKey(b.DeviceId)) continue;
            AddHop(new(l.Id, true, $"линия {l.Name}", a, b));
        }
        foreach (var k in s.Links.Values.OrderBy(k => k.Id))
            if (s.Devices.ContainsKey(k.A.DeviceId) && s.Devices.ContainsKey(k.B.DeviceId)) AddHop(new(k.Id, false, k.Kind == LinkKind.Patch ? "патч-корд" : "радиоканал", k.A, k.B));
        foreach (var d in s.Devices.Values.Where(d => !IsPassive(d.Type)).OrderBy(d => d.Type).ThenBy(d => d.Number))
        {
            var list = _channels[d.Id] = [];
            foreach (var p in _hops.Keys.Where(k => k.DeviceId == d.Id).OrderBy(k => k.Number)) foreach (var h in _hops[p]) list.Add(Walk(p, h));
        }

        void AddHop(Hop h)
        {
            foreach (var p in new[] { h.From, h.To }) if (_hops.TryGetValue(p, out var l)) l.Add(h); else _hops[p] = [h];
        }
    }

    public static bool IsPassive(DeviceType t) => t is DeviceType.PatchPanel or DeviceType.OpticalCross;
    public static bool IsForwarder(DeviceType t) => t is DeviceType.Switch or DeviceType.RadioBridge or DeviceType.PoeExtender;
    public static bool CanFeed(DeviceType t) => t is DeviceType.Switch or DeviceType.Recorder;
    /// <summary>Устройству нужен порт коммутатора.</summary>
    public static bool NeedsPort(DeviceType t) => t is DeviceType.Camera or DeviceType.AccessPoint or DeviceType.DoorPhone or DeviceType.Phone or DeviceType.Socket or DeviceType.Switch
        or DeviceType.Recorder or DeviceType.Server or DeviceType.RadioBridge or DeviceType.PoeExtender;

    /// <summary>Порты устройства по снимку модели; null — число портов неизвестно.</summary>
    private static IReadOnlyList<Port>? PortsOf(ProjectState s, Device d)
    {
        var m = s.ModelOf(d);
        Port P(int n, PortKind k, double? poe, double? speed) => new(new(d.Id, n), k, poe, speed);
        IEnumerable<Port> Many(int from, double? count, PortKind k, double? speed) => Enumerable.Range(from, Math.Clamp((int)(count ?? 0), 0, 1000)).Select(n => P(n, k, 0, speed));
        switch (d.Type)
        {
            case DeviceType.PatchPanel: return m?[Param.Ports] is { } pp ? [.. Many(1, pp, PortKind.Panel, null)] : null;
            case DeviceType.OpticalCross: return m?[Param.Ports] is { } op ? [.. Many(1, op, PortKind.Optical, null)] : null;
            case DeviceType.Switch or DeviceType.Recorder or DeviceType.Server:
                if (m?[Param.Ports] is not { } count) return null;
                double? each = m[Param.PoePerPortW], poePorts = m[Param.PoePorts] ?? (each is not null || m[Param.PoeBudgetW] is not null ? count : null);
                double? Poe(int n) => poePorts is not { } k ? null : n <= k ? each : 0;
                var list = Enumerable.Range(1, Math.Clamp((int)count, 0, 1000)).Select(n => P(n, PortKind.Rj45, Poe(n), m[Param.PortMbps])).ToList();
                list.AddRange(Many(list.Count + 1, m[Param.SfpPorts], PortKind.Sfp, m[Param.SfpMbps]));
                list.AddRange(Many(list.Count + 1, m[Param.BncPorts], PortKind.Bnc, null));
                return list;
            case DeviceType.PoeExtender:
                // Порт 1 — вход, остальные отдают питание дальше.
                return [.. Enumerable.Range(1, (int)Math.Max(2, m?[Param.Ports] ?? 2)).Select(n => P(n, PortKind.Rj45, n == 1 ? 0 : m?[Param.PoePerPortW], m?[Param.PortMbps]))];
            case var t when NeedsPort(t): return [.. Enumerable.Range(1, (int)Math.Max(1, m?[Param.Ports] ?? 1)).Select(n => P(n, PortKind.Rj45, 0, m?[Param.PortMbps]))];
            default: return [];
        }
    }

    public IReadOnlyList<Port>? Ports(Guid device) => _ports.GetValueOrDefault(device);
    public Port? Find(PortRef p) => Ports(p.DeviceId)?.FirstOrDefault(x => x.Ref == p);

    /// <summary>Порт на конце линии: назначенный либо единственный порт самого устройства.</summary>
    public PortRef? End(CableLine l, bool from)
    {
        if ((from ? l.FromPort : l.ToPort) is { } set) return set;
        var d = _s.Devices[from ? l.FromDeviceId : l.ToDeviceId];
        return d.Type is DeviceType.Switch or DeviceType.Recorder or DeviceType.Server or DeviceType.PoeExtender ? null : _ports[d.Id] is { Count: 1 } ? new(d.Id, 1) : null;
    }

    /// <summary>Подпись порта для журнала.</summary>
    public string? PortText(CableLine l, bool from)
    {
        if (!_s.CableTypes[l.CableTypeId].IsNetwork || End(l, from) is not { } p || !_s.Devices.TryGetValue(p.DeviceId, out var d)) return null;
        return p.DeviceId == (from ? l.FromDeviceId : l.ToDeviceId) ? $"{p.Number}" : $"{d.Name}, порт {p.Number}";
    }

    public IReadOnlyList<Hop> HopsAt(PortRef p) => _hops.GetValueOrDefault(p) ?? [];
    /// <summary>У порта панели две стороны: одна линия сзади и один патч-корд спереди.</summary>
    private bool Conflicted(PortRef p) => _hops.TryGetValue(p, out var h) && (IsPassive(_s.Devices[p.DeviceId].Type) ? h.Count(x => x.IsLine) > 1 || h.Count(x => !x.IsLine) > 1 : h.Count > 1);
    public bool IsFree(PortRef p, bool forLine = true)
    {
        var d = _s.Devices[p.DeviceId];
        if (d.Info.BusyPorts.Contains(p.Number)) return false;
        return !_hops.TryGetValue(p, out var h) || IsPassive(d.Type) && h.All(x => x.IsLine != forLine);
    }

    private Channel Walk(PortRef start, Hop first)
    {
        var hops = ImmutableArray.CreateBuilder<Hop>();
        var missing = ImmutableArray.CreateBuilder<string>();
        double? speed = null;
        void Limit(double? v, string? what) { if (v is { } x) speed = speed is { } o ? Math.Min(o, x) : x; else if (what is not null) missing.Add(what); }
        PortRef at = start;
        var h = first;
        // Номер 0 — радиоинтерфейс моста, у него нет кабельного порта.
        if (start.Number > 0) Limit(Find(start)?.Mbps, $"скорость порта «{_s.Devices[start.DeviceId].Name}»");
        for (int guard = 0; guard < 50; guard++)
        {
            var next = h.From == at ? h.To : h.From;
            hops.Add(new(h.Id, h.IsLine, h.Name, at, next));
            if (!h.IsLine && _s.Links[h.Id].Kind == LinkKind.Radio)
                foreach (var e in new[] { at, next }) Limit(_s.ModelOf(_s.Devices[e.DeviceId])?[Param.LinkMbps], $"скорость канала «{_s.Devices[e.DeviceId].Name}»");
            if (h.IsLine && _s.Lines[h.Id].SfpModelId is { } sfp) Limit(_s.Models.GetValueOrDefault(sfp)?[Param.LinkMbps], "скорость SFP-модуля");
            var d = _s.Devices[next.DeviceId];
            if (!IsPassive(d.Type))
            {
                if (next.Number > 0) Limit(Find(next)?.Mbps, $"скорость порта «{d.Name}»");
                return new(start, next, hops.ToImmutable(), speed, missing.ToImmutable(), null);
            }
            var onward = HopsAt(next).Where(x => x.Id != h.Id).ToList();
            if (onward.Count == 0) return new(start, null, hops.ToImmutable(), speed, missing.ToImmutable(), $"порт {next.Number} «{d.Name}» не соединён с активным оборудованием");
            (h, at) = (onward[0], next);
        }
        return new(start, null, hops.ToImmutable(), speed, missing.ToImmutable(), "соединения образуют кольцо");
    }

    public IReadOnlyList<Channel> Channels(Guid device) => _channels.GetValueOrDefault(device) ?? [];
    /// <summary>Каждый законченный канал один раз.</summary>
    public IEnumerable<Channel> AllChannels => _channels.Values.SelectMany(c => c).Where(c => c.B is not null).DistinctBy(c => c.Hops.Select(h => h.Id).Order().Aggregate(0, HashCode.Combine));

    /// <summary>Кратчайший путь между устройствами через коммутаторы, мосты и удлинители.</summary>
    public IReadOnlyList<Channel>? Path(Guid from, Guid to)
    {
        var back = new Dictionary<Guid, (Guid Prev, Channel Via)>();
        var queue = new Queue<Guid>([from]);
        var seen = new HashSet<Guid> { from };
        while (queue.TryDequeue(out var at))
        {
            if (at == to)
            {
                var path = new List<Channel>();
                for (var d = to; d != from; d = back[d].Prev) path.Add(back[d].Via);
                path.Reverse();
                return path;
            }
            if (at != from && !IsForwarder(_s.Devices[at].Type)) continue;
            foreach (var c in Channels(at)) if (c.B is { } b && seen.Add(b.DeviceId)) { back[b.DeviceId] = (at, c); queue.Enqueue(b.DeviceId); }
        }
        return null;
    }

    /// <summary>Путь от устройства до порта ближайшего коммутатора или регистратора словами.</summary>
    public (string Text, PortRef? Port) Trace(Guid device)
    {
        var d = _s.Devices[device];
        if (Channels(device).FirstOrDefault(c => c.B is { } b && _s.Devices[b.DeviceId].Type is DeviceType.Switch or DeviceType.Recorder or DeviceType.PoeExtender) is { } c) return (Text(c), c.B);
        if (Channels(device).FirstOrDefault() is { } open) return ($"{Text(open)}{(open.Gap is { } g ? $" — {g}" : "")}", null);
        var line = _s.Lines.Values.Where(l => (l.FromDeviceId == device || l.ToDeviceId == device) && _s.CableTypes[l.CableTypeId].IsNetwork).OrderBy(l => l.Number).FirstOrDefault();
        if (line is null) return ("нет сетевой линии", null);
        var far = _s.Devices[line.FromDeviceId == device ? line.ToDeviceId : line.FromDeviceId];
        return ($"{d.Name} → линия {line.Name} → {far.Name}: порт не назначен", null);
    }

    public string Text(Channel c)
    {
        string At(PortRef p) => _s.Devices[p.DeviceId].Name + (p.Number > 0 ? $", порт {p.Number}" : "");
        return At(c.A) + string.Concat(c.Hops.Select(h => $" → {h.Name} → {At(h.To)}"));
    }

    // ---------- PoE ----------

    /// <summary>Нужно ли устройству PoE: null — неизвестно.</summary>
    public static bool? UsesPoe(ProjectState s, Device d)
    {
        if (d.Type is not (DeviceType.Camera or DeviceType.AccessPoint or DeviceType.DoorPhone or DeviceType.Phone or DeviceType.RadioBridge or DeviceType.PoeExtender)) return false;
        if (s.ModelOf(d) is not { } m) return null;
        if (m.Text(Param.PowerType) is { } t && !t.Contains("PoE", StringComparison.OrdinalIgnoreCase)) return false;
        return m[Param.PoePortW] is not null || m[Param.PoeInputW] is not null || m.Text(Param.PowerType) is not null ? true : null;
    }

    /// <summary>Нагрузка устройства, приведённая к порту коммутатора.</summary>
    public static double? Demand(ProjectState s, Device d) => s.ModelOf(d) is not { } m ? null : m[Param.PoePortW] ?? (m[Param.PoeInputW] is { } w && s.Get(RuleKey.PoeCableLoss) is { } loss && loss < 100 ? w / (1 - loss / 100) : null);

    /// <summary>Нагрузка на порту вместе со всем, что питается через удлинители.</summary>
    private (double Known, List<(Device, string)> Missing, List<Device> Fed) LoadAt(PortRef port, HashSet<Guid> seen)
    {
        double known = 0;
        var missing = new List<(Device, string)>();
        var fed = new List<Device>();
        foreach (var c in Channels(port.DeviceId).Where(c => c.A == port))
        {
            if (c.B is not { } b || !seen.Add(b.DeviceId)) continue;
            var d = _s.Devices[b.DeviceId];
            if (!d.IsActive() || UsesPoe(_s, d) == false) continue;
            fed.Add(d);
            if (Demand(_s, d) is { } w) known += w; else missing.Add((d, d.Info.ModelId is null ? "модель" : "мощность PoE"));
            if (d.Type != DeviceType.PoeExtender) continue;
            foreach (var p in Ports(d.Id) ?? []) if (p.Ref != b)
                {
                    var (k, m, f) = LoadAt(p.Ref, seen);
                    known += k; missing.AddRange(m); fed.AddRange(f);
                }
        }
        return (known, missing, fed);
    }

    public PoeBudget? Budget(Device source)
    {
        if (!CanFeed(source.Type) || !source.IsActive()) return null;
        var ports = Ports(source.Id);
        double known = 0;
        var missing = new List<(Device, string)>();
        bool any = false;
        foreach (var p in ports ?? [])
        {
            if (p.PoeW == 0) continue;
            var load = LoadAt(p.Ref, [source.Id]);
            known += load.Known; missing.AddRange(load.Missing); any |= load.Fed.Count > 0;
        }
        var m = _s.ModelOf(source);
        double other = source.Info.OtherLoadW;
        if (!any && other == 0 && m?[Param.PoeBudgetW] is null) return null;
        double load0 = known + other;
        double reserve = load0 > 0 ? load0 * (_s.Get(RuleKey.PoeReservePercent) ?? 0) / 100 + (_s.Get(RuleKey.PoeReserveW) ?? 0) : 0;
        return new(source, known, other, reserve, m?[Param.PoeBudgetW], missing);
    }

    public IReadOnlyList<PortRow> Table(Device d)
    {
        var rows = new List<PortRow>();
        foreach (var p in Ports(d.Id) ?? [])
        {
            var hops = HopsAt(p.Ref);
            bool reserved = d.Info.BusyPorts.Contains(p.Ref.Number);
            var state = hops.Count == 0 ? reserved ? PortState.Reserved : PortState.Free : Conflicted(p.Ref) || reserved ? PortState.Conflict : PortState.Busy;
            var load = CanFeed(d.Type) ? LoadAt(p.Ref, [d.Id]) : default;
            string with = string.Join("; ", hops.Select(h => { var far = h.From == p.Ref ? h.To : h.From; return $"{_s.Devices[far.DeviceId].Name}, порт {far.Number} ({h.Name})"; }));
            rows.Add(new(d, p, state, with, hops.FirstOrDefault(h => h.IsLine)?.Id, load.Fed is { Count: > 0 } ? load.Known : null, load.Missing is { Count: > 0 }));
        }
        return rows;
    }

    // ---------- Потоки ----------

    public (IReadOnlyList<TrunkLoad> Trunks, IReadOnlyList<(VideoStream Stream, string Reason)> Lost) Traffic()
    {
        var loads = new Dictionary<string, (Channel Channel, double Load, List<VideoStream> Flows)>();
        var lost = new List<(VideoStream, string)>();
        foreach (var v in _s.Streams.Values.OrderBy(v => v.Name, StringComparer.CurrentCulture))
        {
            if (!_s.Devices.TryGetValue(v.CameraId, out var camera) || !camera.IsActive()) continue;
            if (v.RecorderId is not { } to || !_s.Devices.ContainsKey(to)) { lost.Add((v, "не выбран регистратор")); continue; }
            if (v.BitsPerSecond is not { } bits) { lost.Add((v, "не задан битрейт")); continue; }
            if (Path(v.CameraId, to) is not { } path) { lost.Add((v, "нет пути до регистратора: проверьте порты")); continue; }
            foreach (var c in path)
            {
                string key = string.Join("|", c.Hops.Select(h => h.Id).Order());
                var at = loads.TryGetValue(key, out var o) ? o : (c, 0, []);
                at.Flows.Add(v);
                loads[key] = (at.Channel, at.Load + bits / 1e6, at.Flows);
            }
        }
        double? limit = _s.Get(RuleKey.TrunkLimit);
        return ([.. loads.Values.Select(l => new TrunkLoad(l.Channel, $"{_s.Devices[l.Channel.A.DeviceId].Name} — {_s.Devices[l.Channel.B!.Value.DeviceId].Name}", l.Load, l.Channel.Mbps * limit / 100, l.Flows))
            .OrderByDescending(t => t.LoadMbps)], lost);
    }

    // ---------- Назначение портов ----------

    /// <summary>Причина, по которой линия не подходит к порту; null — подходит.</summary>
    public string? Mismatch(Port p, CableLine l, Device far)
    {
        if (!Takes(p, l)) return $"кабель «{_s.CableTypes[l.CableTypeId].Name}» не подходит к порту";
        return p.Kind is PortKind.Panel or PortKind.Optical ? null : PoeMismatch(p, far);
    }

    private bool Takes(Port p, CableLine l) => _s.CableTypes[l.CableTypeId].Medium switch
    {
        CableMedium.Twisted => p.Kind is PortKind.Rj45 or PortKind.Panel, CableMedium.Fiber => p.Kind is PortKind.Sfp or PortKind.Optical, CableMedium.Coax => p.Kind == PortKind.Bnc, _ => false,
    };

    private string? PoeMismatch(Port p, Device far)
    {
        if (!CanFeed(_s.Devices[p.Ref.DeviceId].Type) || UsesPoe(_s, far) != true) return null;
        if (p.PoeW == 0) return "порт без PoE";
        return p.PoeW is { } w && Demand(_s, far) is { } d && d > w + 1e-9 ? $"нужно {d:0.##} Вт, порт даёт {w:0.##} Вт" : null;
    }

    /// <summary>Активные порты, доступные линии на её конце.</summary>
    private IEnumerable<Device> Hub(Device location) =>
        location.Type == DeviceType.Cabinet ? _s.Devices.Values.Where(d => d.CabinetId == location.Id && d.IsActive()).OrderBy(d => d.Type).ThenBy(d => d.Number) : [location];

    /// <summary>Линии, которым на этом месте ещё нужен активный порт, и устройство на другом конце.</summary>
    private List<(CableLine Line, bool From, Device Far)> Waiting(Device location)
    {
        var list = new List<(CableLine, bool, Device)>();
        foreach (var l in _s.Lines.Values.Where(l => l.FromDeviceId == location.Id || l.ToDeviceId == location.Id).OrderBy(l => l.Number))
        {
            bool from = l.FromDeviceId == location.Id;
            var far = _s.Devices[from ? l.ToDeviceId : l.FromDeviceId];
            if (!_s.CableTypes[l.CableTypeId].IsNetwork || !far.IsActive() || !(NeedsPort(far.Type) || far.Type == DeviceType.Cabinet)) continue;
            var at = End(l, from);
            if (at is null || _s.Devices.TryGetValue(at.Value.DeviceId, out var owner) && IsPassive(owner.Type) && HopsAt(at.Value).All(h => h.IsLine)) list.Add((l, from, far));
        }
        return list;
    }

    public IEnumerable<Device> Locations => _s.Devices.Values.Where(d => d.IsActive() && (d.Type == DeviceType.Cabinet || d.Type == DeviceType.Switch))
        .Where(d => _s.Lines.Values.Any(l => l.FromDeviceId == d.Id || l.ToDeviceId == d.Id)).OrderBy(d => d.Type).ThenBy(d => d.Number);

    /// <summary>
    /// Назначает порты линиям без порта. Устройствам без PoE сначала отдаются порты без PoE.
    /// Соединения между коммутаторами в потребность не входят.
    /// </summary>
    public static (ProjectState State, PortBalance Balance) Assign(ProjectState s, Guid locationId)
    {
        var map = new NetworkMap(s);
        var location = s.Devices[locationId];
        var waiting = map.Waiting(location);
        var hub = map.Hub(location).ToList();
        var active = hub.Where(d => d.Type is DeviceType.Switch or DeviceType.Recorder).ToList();
        var free = active.Where(d => d.Type == DeviceType.Switch || (s.ModelOf(d)?[Param.PoePorts] ?? 0) > 0).SelectMany(d => map.Ports(d.Id) ?? []).Where(p => map.IsFree(p.Ref)).ToList();
        var panels = hub.Where(d => IsPassive(d.Type)).SelectMany(d => map.Ports(d.Id) ?? []).Where(p => map.IsFree(p.Ref)).ToList();
        int total = free.Count(p => waiting.Any(w => map.Mismatch(p, w.Line, w.Far) is null));
        var failed = new List<(CableLine, string)>();
        int done = 0;
        foreach (var (line, from, far) in waiting.OrderByDescending(w => Demand(s, w.Far) ?? 0).ThenBy(w => w.Line.Number))
        {
            bool poe = UsesPoe(s, far) != false && CanFeedLoad(far);
            var port = free.Where(p => map.Mismatch(p, line, far) is null).OrderBy(p => poe ? p.PoeW ?? double.MaxValue : p.PoeW is 0 ? -1 : p.PoeW ?? double.MaxValue).ThenBy(p => active.FindIndex(d => d.Id == p.Ref.DeviceId)).ThenBy(p => p.Ref.Number).FirstOrDefault();
            if (port is null)
            {
                string reason = active.Count == 0 ? "в шкафу нет коммутатора" : active.All(d => map.Ports(d.Id) is null) ? "у коммутатора не задано число портов"
                    : free.Where(p => map.Takes(p, line)).Select(p => map.Mismatch(p, line, far)).FirstOrDefault(x => x is not null) ?? "свободных портов для этого кабеля нет";
                failed.Add((line, reason));
                continue;
            }
            free.Remove(port);
            done++;
            if (map.End(line, from) is { } panel) { s = Patch(s, panel, port.Ref); continue; }
            var medium = s.CableTypes[line.CableTypeId].Medium;
            var slot = panels.FirstOrDefault(p => p.Kind == (medium == CableMedium.Fiber ? PortKind.Optical : PortKind.Panel));
            if (slot is null || medium == CableMedium.Coax) { s = Set(s, line.Id, from, port.Ref); continue; }
            panels.Remove(slot);
            s = Patch(Set(s, line.Id, from, slot.Ref), slot.Ref, port.Ref);
        }
        return (s, new(location, waiting.Count, total, done, failed));

        static bool CanFeedLoad(Device d) => d.Type is not (DeviceType.Socket or DeviceType.Switch or DeviceType.Cabinet or DeviceType.Recorder or DeviceType.Server);
        static ProjectState Set(ProjectState s, Guid id, bool from, PortRef p) => s with { Lines = s.Lines.SetItem(id, from ? s.Lines[id] with { FromPort = p } : s.Lines[id] with { ToPort = p }) };
        static ProjectState Patch(ProjectState s, PortRef a, PortRef b) { var k = new Link(Guid.NewGuid(), LinkKind.Patch, a, b, null, ""); return s with { Links = s.Links.Add(k.Id, k) }; }
    }

    public PortBalance Balance(Device location) => Assign(_s, location.Id).Balance;

    /// <summary>Устройства, порты которых можно назначить концу линии: само устройство или содержимое шкафа.</summary>
    public IReadOnlyList<Port> Choices(CableLine l, bool from)
    {
        var end = _s.Devices[from ? l.FromDeviceId : l.ToDeviceId];
        return [.. Hub(end).SelectMany(d => Ports(d.Id) ?? [])];
    }

    // ---------- Адреса ----------

    public static IpNetwork? NetworkOf(ProjectState s, Device d) => d.Info.NetworkId is { } id && s.Networks.TryGetValue(id, out var n) ? n : s.Networks.Values.MinBy(n => n.Order);

    public static uint? Address(string? text) => text is not null && text.Count(c => c == '.') == 3 && IPAddress.TryParse(text.Trim(), out var ip) && ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork
        ? (uint)IPAddress.HostToNetworkOrder(BitConverter.ToInt32(ip.GetAddressBytes())) : null;

    public static string Show(uint ip) => $"{ip >> 24}.{ip >> 16 & 255}.{ip >> 8 & 255}.{ip & 255}";

    /// <summary>Первый и последний адрес подсети; null — запись не распознана.</summary>
    public static (uint First, uint Last)? Range(string subnet)
    {
        var p = subnet.Split('/');
        if (p.Length != 2 || Address(p[0]) is not { } a || !int.TryParse(p[1], out int bits) || bits is < 8 or > 30) return null;
        uint mask = uint.MaxValue << (32 - bits);
        return (a & mask, a & mask | ~mask);
    }

    /// <summary>Предлагает адреса устройствам сети, у которых их нет. Заданные адреса не меняются.</summary>
    public static ProjectState PlanAddresses(ProjectState s, Guid networkId)
    {
        var net = s.Networks[networkId];
        if (Range(net.Subnet) is not { } r) throw new DomainException($"Подсеть «{net.Subnet}» не распознана. Пример: 192.168.1.0/24.");
        var mine = s.Devices.Values.Where(d => d.IsActive() && NeedsPort(d.Type) && d.Type != DeviceType.Socket && d.Type != DeviceType.PoeExtender && NetworkOf(s, d)?.Id == networkId).ToList();
        var used = mine.Select(d => Address(d.Info.Ip)).OfType<uint>().ToHashSet();
        if (Address(net.Gateway) is { } g) used.Add(g);
        var devices = s.Devices.ToBuilder();
        uint next = r.First + 1;
        foreach (var d in mine.Where(d => string.IsNullOrWhiteSpace(d.Info.Ip)).OrderBy(d => d.Type switch { DeviceType.Switch => 0, DeviceType.Recorder => 1, DeviceType.Server => 2, _ => 3 + (int)d.Type }).ThenBy(d => d.Number))
        {
            while (used.Contains(next)) next++;
            if (next >= r.Last) throw new DomainException($"В подсети «{net.Subnet}» не хватает адресов для всех устройств.");
            used.Add(next);
            devices[d.Id] = d with { Info = d.Info with { Ip = Show(next) } };
        }
        return s with { Devices = devices.ToImmutable() };
    }
}

/// <summary>Правки портов и соединений с проверкой занятости.</summary>
public static class NetworkEditor
{
    /// <summary>Назначает порт концу линии; null снимает назначение.</summary>
    public static ProjectState SetPort(ProjectState s, Guid lineId, bool from, PortRef? port)
    {
        var l = s.Lines[lineId];
        var cleared = s with { Lines = s.Lines.SetItem(lineId, from ? l with { FromPort = null } : l with { ToPort = null }) };
        if (port is not { } p) return cleared;
        var map = new NetworkMap(cleared);
        var found = map.Choices(l, from).FirstOrDefault(x => x.Ref == p) ?? throw new DomainException("У выбранного оборудования нет такого порта.");
        if (!map.IsFree(p)) throw new DomainException($"Порт {p.Number} «{s.Devices[p.DeviceId].Name}» занят. Выберите свободный порт или снимите прежнее подключение.");
        var far = s.Devices[from ? l.ToDeviceId : l.FromDeviceId];
        // Превышение мощности не запрещает назначение: его покажет проверка. Физически несовместимый порт недоступен.
        if (map.Mismatch(found, l, far) is { } why && why.StartsWith("кабель", StringComparison.Ordinal)) throw new DomainException($"Порт {p.Number} не подходит: {why}.");
        return s with { Lines = s.Lines.SetItem(lineId, from ? l with { FromPort = p } : l with { ToPort = p }) };
    }

    public static (ProjectState State, Guid Id) Connect(ProjectState s, LinkKind kind, PortRef a, PortRef b)
    {
        if (a.DeviceId == b.DeviceId) throw new DomainException("Выберите порты двух разных устройств.");
        var map = new NetworkMap(s);
        foreach (var p in new[] { a, b })
        {
            if (kind == LinkKind.Patch && map.Find(p) is null) throw new DomainException($"У «{s.Devices[p.DeviceId].Name}» нет порта {p.Number}.");
            if (kind == LinkKind.Patch && !map.IsFree(p, forLine: false)) throw new DomainException($"Порт {p.Number} «{s.Devices[p.DeviceId].Name}» занят.");
        }
        if (kind == LinkKind.Radio && new[] { a, b }.Any(p => s.Devices[p.DeviceId].Type != DeviceType.RadioBridge)) throw new DomainException("Радиоканал соединяет два радиомоста.");
        var k = new Link(Guid.NewGuid(), kind, a, b, null, "");
        return (s with { Links = s.Links.Add(k.Id, k) }, k.Id);
    }

    /// <summary>Назначает порты во всех шкафах и коммутаторах.</summary>
    public static (ProjectState State, IReadOnlyList<PortBalance> Balances) AssignAll(ProjectState s)
    {
        var list = new List<PortBalance>();
        foreach (var d in new NetworkMap(s).Locations.ToList()) { (s, var b) = NetworkMap.Assign(s, d.Id); if (b.Need > 0) list.Add(b); }
        return (s, list);
    }
}
