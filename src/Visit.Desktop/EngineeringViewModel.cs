using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using Visit.Application;
using Visit.Core;
using Visit.Infrastructure;

namespace Visit.Desktop;

/// <summary>Какое состояние объекта показано на плане.</summary>
public enum Phase { Works, Before, After }

public sealed record EquipmentLine(Device D, string Type, string Model, string Floor, string Marks, string Work, System.Windows.Media.Brush Brush);

public sealed record ArchiveLine(string Recorder, string Name, string Bitrate, string Codec, string Size, string Record, string Schedule, double Hours, double Days, string Volume, bool Total, Guid DeviceId);

public sealed partial class MainViewModel
{
    public CatalogStore Catalog { get; } = new(Path.Combine(App.DataDir, "Catalog"));
    /// <summary>Свои карточки и снимки проекта, которых среди них нет.</summary>
    public IReadOnlyList<EquipmentModel> OwnModels => [.. Catalog.Models, .. State.Models.Values.Where(m => Catalog.Models.All(c => c.Id != m.Id))];
    /// <summary>Всё, из чего можно выбирать: свои карточки, снимки проекта и каталог поставщика.</summary>
    public IReadOnlyList<EquipmentModel> AllModels
    {
        get
        {
            var own = OwnModels;
            var known = own.Select(m => m.Id).ToHashSet();
            return [.. own, .. Goods.Models.Where(m => !known.Contains(m.Id))];
        }
    }
    /// <summary>Модель, выбранная последней: её получают следующие устройства этого типа.</summary>
    public Dictionary<DeviceType, EquipmentModel> LastModels { get; } = [];

    [ObservableProperty] public partial bool ShowCoverage { get; set; } = true;
    [ObservableProperty] public partial bool ShowStatus { get; set; } = true;
    [ObservableProperty] public partial Phase Phase { get; set; }
    public IReadOnlyList<Choice<Phase>> Phases { get; } = [new(Phase.Works, Tr.T("Все работы")), new(Phase.Before, Tr.T("До работ")), new(Phase.After, Tr.T("После работ"))];
    partial void OnShowCoverageChanged(bool value) => Redraw?.Invoke();
    partial void OnShowStatusChanged(bool value) => Redraw?.Invoke();
    partial void OnPhaseChanged(Phase value) { RefreshOutline(); Redraw?.Invoke(); }

    /// <summary>Место устройства в показанном состоянии объекта; null — там его нет.</summary>
    public Placement? Where(Device d) => Phase switch
    {
        Phase.Before when !d.WasBefore() => null,
        Phase.Before => d.Info.MovedFrom ?? new(d.FloorId, d.X, d.Y, d.Z),
        Phase.After when !d.IsActive() => null,
        _ => new(d.FloorId, d.X, d.Y, d.Z),
    };

    private T Cached<T>(ref (ProjectState State, T Value)? cell, Func<T> make)
    {
        // При перетаскивании таблицы не пересчитываются: состав и порты не меняются.
        if (cell is not { } c || !ReferenceEquals(c.State, State) && !Editor.IsPreview) cell = c = (State, make());
        return c.Value;
    }

    private (ProjectState, NetworkMap)? _net;
    private (ProjectState, IReadOnlyList<Issue>)? _issues;
    private (ProjectState, IReadOnlyList<EquipmentLine>)? _equipment;
    private (ProjectState, IReadOnlyList<PortRow>)? _ports;
    private (ProjectState, IReadOnlyList<ArchiveLine>)? _archive;

    public NetworkMap Net => Cached(ref _net, () => new NetworkMap(State));
    public IReadOnlyList<Issue> Issues => Cached(ref _issues, () =>
    {
        var decided = State.Decisions.Values.ToDictionary(d => d.Key, d => d.Text);
        return (IReadOnlyList<Issue>)[.. ProjectCheck.Run(State, Editor.Result, Materials, Cuts).Select(i => decided.TryGetValue(i.Key, out var text) ? i with { Decision = text } : i)];
    });

    public IReadOnlyList<EquipmentLine> EquipmentRows => Cached<IReadOnlyList<EquipmentLine>>(ref _equipment, () => [.. State.Devices.Values.OrderBy(d => d.Type).ThenBy(d => d.Number).Select(d =>
    {
        var marks = Statuses.Marks(d.Info);
        return new EquipmentLine(d, Tr.Text(EquipmentEditor.TypeName(d.Type)), State.ModelOf(d)?.Title ?? Tr.T("не выбрана"), State.FloorTitle(d.FloorId), string.Join(", ", marks.Select(m => Tr.Text(m.Text))), Tr.Text(Statuses.Name(d.Info.Work)), Glyphs.Row(marks[^1].Color));
    })]);

    private static string ModelText(string model) => model == EquipmentEditor.NoModel ? Tr.Text(model) : model;

    public string NeedSummary => State.Devices.IsEmpty ? Tr.T("Оборудования нет.") : string.Join("\n\n", EquipmentEditor.Need(State).Select(r =>
        Tr.F($"{Tr.Text(r.Type)}: {ModelText(r.Model)}\nвсего {r.Total}{(r.Existing > 0 ? Tr.F($", уже на объекте {r.Existing}") : "")}{(r.Customer > 0 ? Tr.F($", от заказчика {r.Customer}") : "")}{(r.Contractor > 0 ? Tr.F($", у исполнителя {r.Contractor}") : "")}{(r.Buy > 0 ? Tr.F($", купить {r.Buy}") : "")}{(r.Removed > 0 ? Tr.F($", снять {r.Removed}") : "")}")));

    public IReadOnlyList<PortRow> PortRows => Cached<IReadOnlyList<PortRow>>(ref _ports, () => [.. State.Devices.Values.Where(d => d.IsActive() && (NetworkMap.CanFeed(d.Type) || NetworkMap.IsPassive(d.Type) || d.Type is DeviceType.Server or DeviceType.PoeExtender)).OrderBy(d => d.Type).ThenBy(d => d.Number).SelectMany(Net.Table)]);

    public string PortSummary
    {
        get
        {
            var list = new List<string>();
            foreach (var place in Net.Locations)
            {
                var b = Net.Balance(place);
                list.Add(b.Need == 0 ? Tr.F($"{place.Name}: порты всех линий назначены.") : Tr.F($"{place.Name}: нужно портов {b.Need}, подходит свободных {b.Free}{(b.Deficit > 0 ? Tr.F($", НЕ ХВАТАЕТ {b.Deficit}") : "")}. Соединения между коммутаторами не учтены."));
            }
            foreach (var d in State.Devices.Values.Where(d => d.IsActive() && NetworkMap.CanFeed(d.Type)).OrderBy(d => d.Type).ThenBy(d => d.Number))
            {
                if (Net.Ports(d.Id) is null) { list.Add(Tr.F($"{d.Name}: число портов неизвестно, выберите модель.")); continue; }
                if (Net.Budget(d) is { } p && (p.Load > 0 || p.Budget > 0)) list.Add(BudgetText(d, p));
            }
            return list.Count == 0 ? Tr.T("Коммутаторов и шкафов с линиями нет.") : string.Join("\n\n", list);
        }
    }

    public static string BudgetText(Device d, PoeBudget p) => Tr.F($"{d.Name}, PoE: устройства {p.Known:0.##} Вт{(p.Other > 0 ? Tr.F($" + вне проекта {p.Other:0.##}") : "")} + резерв {p.Reserve:0.##} = {p.Need:0.##} Вт; доступно {(p.Budget is { } b ? Tr.F($"{b:0.##} Вт") : Tr.T("неизвестно"))}; ")
        + (p.Remainder is not { } r ? Tr.T("остаток не определён") : r < 0 ? Tr.F($"ДЕФИЦИТ {-r:0.##} Вт") : Tr.F($"остаток {r:0.##} Вт")) + (p.Missing.Count > 0 ? Tr.F($". Неполно: {string.Join(", ", p.Missing.Take(3).Select(m => $"{m.Device.Name} — {Tr.Text(m.What)}"))}{(p.Missing.Count > 3 ? "…" : "")}") : ".");

    public IReadOnlyList<ArchiveLine> ArchiveRows => Cached<IReadOnlyList<ArchiveLine>>(ref _archive, () =>
    {
        var rows = new List<ArchiveLine>();
        ArchiveLine Line(string recorder, StreamVolume v, double days) => new(recorder, v.Stream.Name, v.Stream.BitsPerSecond is { } b ? $"{b / 1e6:0.###}" : Tr.T("неизвестен"), Tr.Text(Archive.CodecName(v.Stream.Codec)), v.Stream.Width is { } w ? Tr.F($"{w} × {v.Stream.Height}, {v.Stream.Fps:0.#} к/с") : "",
            v.Stream.OnMotion ? Tr.F($"по движению, {v.Share * 100:0.#} %") : Tr.T("постоянно"), v.Stream.Windows.IsEmpty ? Tr.T("круглосуточно") : Schedule.Show(v.Stream.Windows), v.SecondsPerWeek / 3600, days,
            v.Bytes is { } x ? Tr.Text(Archive.Show(x)) + (v.Stream.OnMotion ? Tr.F($" (постоянно было бы {Tr.Text(Archive.Show(v.Always!.Value))})") : "") : Tr.T("не определён"), false, v.Stream.CameraId);
        foreach (var d in Archive.Recorders(State))
        {
            var a = Archive.Calculate(State, d);
            rows.AddRange(a.Streams.Select(v => Line(d.Name, v, a.Days)));
            rows.Add(new(d.Name, Tr.F($"ИТОГО потоков {a.Streams.Count}"), "", "", "", a.Estimated ? Tr.T("оценка по активности") : "", "", 0, a.Days, Tr.Text(Archive.Show(a.Need)), true, d.Id));
        }
        foreach (var v in State.Streams.Values.Where(v => v.RecorderId is null)) rows.Add(new(Tr.T("не назначен"), v.Name, v.BitsPerSecond is { } b ? $"{b / 1e6:0.###}" : Tr.T("неизвестен"), Tr.Text(Archive.CodecName(v.Codec)), "", "", "", 0, 0, "", false, v.CameraId));
        return rows;
    });

    public string ArchiveSummary
    {
        get
        {
            var list = new List<string>();
            foreach (var d in Archive.Recorders(State))
            {
                var a = Archive.Calculate(State, d);
                var disk = a.Storage?.DiskModelId is { } id ? State.Models.GetValueOrDefault(id) : null;
                list.Add(Tr.F($"{d.Name}: потоки {Tr.Text(Archive.Show(a.Sum))} + накладные {Tr.Text(Archive.Show(a.Overhead))} + запас {Tr.Text(Archive.Show(a.Reserve))} = {Tr.Text(Archive.Show(a.Need))} на {a.Days:0.##} сут.\n")
                    + (disk is null ? Tr.T("Диски не выбраны.") : Tr.F($"{a.Storage!.DiskCount} × {disk.Title}, {Tr.Text(Archive.RaidName(a.Storage.Raid))}: полезно {(a.Usable is { } u ? Tr.Text(Archive.Show(u)) : Tr.T("неизвестно"))}{(a.Remainder is { } r ? r < 0 ? Tr.F($", НЕ ХВАТАЕТ {Tr.Text(Archive.Show(-r))}") : Tr.F($", остаток {Tr.Text(Archive.Show(r))}") : "")}"))
                    + string.Concat(Archive.Loads(State, d).Select(l => Tr.F($"\n{Tr.Text(l.Name)}: {(l.Load is { } x ? $"{x:0.##}" : Tr.T("неизвестно"))} из {(l.Limit is { } y ? $"{y:0.##}" : "?")} {Tr.Text(l.Unit)}{(l.Exceeded ? Tr.T(" — ПРЕВЫШЕНО") : "")}")))
                    + (a.Missing.Count > 0 ? Tr.F($"\nНе хватает данных: {string.Join(", ", Tr.Text(a.Missing))}") : ""));
            }
            foreach (var d in State.Devices.Values.Where(d => d.Type == DeviceType.Ups && d.IsActive()).OrderBy(d => d.Number)) list.Add(UpsText(d));
            return list.Count == 0 ? Tr.T("Регистраторов и видеосерверов нет.") : string.Join("\n\n", list) + Tr.T("\n\n1 ТБ = 1000 ГБ = 10¹² байт.");
        }
    }

    public string UpsText(Device d)
    {
        var u = Ups.Calculate(State, Net, d);
        return Tr.F($"{d.Name}: нагрузка {u.Need:0.##} Вт{(u.LimitW is { } l ? Tr.F($" из {l:0.##}") : "")}, энергия {(u.EnergyWh is { } e ? Tr.F($"{e:0.##} Вт·ч") : Tr.T("неизвестна"))}. ")
            + (u.Hours is { } h ? Tr.F($"Работа {h:0.##} ч") + (u.TargetHours is { } t ? u.Shortage is { } x ? Tr.F($" при требуемых {t:0.##} — НЕ ХВАТАЕТ {x:0.##} ч") : Tr.F($" при требуемых {t:0.##}") : "") + "." : Tr.T("Время работы не определено."))
            + (u.Missing.Count > 0 ? Tr.F($" Не хватает данных: {string.Join(", ", Tr.Text(u.Missing))}.") : "");
    }

    public EquipmentLine? SelectedEquipment
    {
        get => Selection.Kind == SelectionKind.Device ? EquipmentRows.FirstOrDefault(r => r.D.Id == Selection.Id) : null;
        set { if (value is not null) GoTo(value.D.Id); }
    }

    public ArchiveLine? SelectedArchive { get => null; set { if (value is not null) GoTo(value.DeviceId); } }

    [ObservableProperty] public partial PortRow? SelectedPort { get; set; }
    partial void OnSelectedPortChanged(PortRow? value)
    {
        if (value is null) return;
        if (value.LineId is { } line && State.Lines.ContainsKey(line)) Selection = new(SelectionKind.Line, line);
        else GoTo(value.Owner.Id);
    }

    // Покрытие зоны нужно плану и свойствам, поэтому хранится до следующей правки.
    private ProjectState? _zonesOf;
    private readonly Dictionary<Guid, ZoneCoverage> _zones = [];
    public ZoneCoverage Zone(PlanObject zone)
    {
        if (!ReferenceEquals(_zonesOf, State)) { _zones.Clear(); _zonesOf = State; }
        if (_zones.TryGetValue(zone.Id, out var z)) return z;
        // При перетаскивании сетка крупнее, точный расчёт выполняется после отпускания кнопки.
        return _zones[zone.Id] = Coverage.Of(State, zone, Editor.IsPreview ? Math.Max(0.1, Math.Sqrt(zone.Area / 1500)) : null);
    }

    public void GoTo(Guid device)
    {
        if (!State.Devices.TryGetValue(device, out var d)) return;
        FloorId = d.FloorId;
        Selection = new(SelectionKind.Device, device);
    }
}
