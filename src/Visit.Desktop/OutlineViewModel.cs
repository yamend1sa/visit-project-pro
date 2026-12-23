using System.Windows;
using Visit.Application;
using Visit.Core;

namespace Visit.Desktop;

/// <summary>Строка списка объектов этажа. Содержимое шкафа стоит под шкафом с отступом.</summary>
public sealed record OutlineRow(Guid Id, DeviceType Type, string Name, bool Inside)
{
    public Thickness Indent => new(Inside ? 18 : 0, 0, 0, 0);
    public override string ToString() => Name;
}

/// <summary>Список объектов этажа в левой панели.</summary>
public sealed partial class MainViewModel
{
    private IReadOnlyList<OutlineRow> _outline = [];
    public IReadOnlyList<OutlineRow> Outline => _outline;
    public string OutlineTitle => Tr.F($"Объекты этажа: {_outline.Count}");

    /// <summary>Объект выбран в списке: чертёж показывает его.</summary>
    public event Action<Guid>? Revealed;

    public OutlineRow? SelectedOutline
    {
        get => Selection.Kind == SelectionKind.Device ? _outline.FirstOrDefault(r => r.Id == Selection.Id) : null;
        set
        {
            // Список сам снимает выделение, когда его строки заменены: это не выбор пользователя.
            if (value is null || Selection == new Selection(SelectionKind.Device, value.Id)) return;
            Selection = new(SelectionKind.Device, value.Id);
            Revealed?.Invoke(value.Id);
        }
    }

    private void RefreshOutline()
    {
        if (Editor.IsPreview) return;
        var here = State.Devices.Values.Where(d => Where(d) is { } at && at.FloorId == FloorId).ToList();
        var ids = here.Select(d => d.Id).ToHashSet();
        var inside = here.Where(d => d.CabinetId is { } c && c != d.Id && ids.Contains(c)).ToLookup(d => d.CabinetId!.Value);
        List<OutlineRow> next = [];
        foreach (var d in Sorted(here.Where(d => !(d.CabinetId is { } c && c != d.Id && ids.Contains(c)))))
        {
            next.Add(new(d.Id, d.Type, d.Name, false));
            next.AddRange(Sorted(inside[d.Id]).Select(x => new OutlineRow(x.Id, x.Type, x.Name, true)));
        }
        if (!next.SequenceEqual(_outline))
        {
            _outline = next;
            OnPropertyChanged(nameof(Outline));
            OnPropertyChanged(nameof(OutlineTitle));
        }
        OnPropertyChanged(nameof(SelectedOutline));
    }

    // «Камера 2» стоит перед «Камера 10».
    private static IEnumerable<Device> Sorted(IEnumerable<Device> devices) => devices.OrderBy(d => d.Type).ThenBy(d => d.Name.TrimEnd(Digits), StringComparer.CurrentCulture)
        .ThenBy(d => int.TryParse(d.Name.AsSpan(d.Name.TrimEnd(Digits).Length), out int n) ? n : 0).ThenBy(d => d.Name, StringComparer.CurrentCulture);
    private static readonly char[] Digits = [.. "0123456789"];
}
